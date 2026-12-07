using System.Diagnostics;
using Ace.Core.Discovery;
using Ace.Core.Graph;
using Ace.Core.Indexing;
using Ace.Core.Parsing;

namespace Ace.Core.Extraction;

/// <summary>
/// The extraction orchestrator (design §2.4, REQ-DC002-10/-13, ADR-009 D1/D6/D8): the one genuinely new
/// class of ACE-DC-002. It composes the approved stage contracts in their data-dependency order —
/// projects (2) → symbols (3) → scoped resolution (3.5) → relationships (4) → assemble (5) → normalise (6)
/// — and returns per-stage accounting plus derived completeness instead of an opaque graph.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ordering is structural, not a registry</b> (ADR-009 D6): each stage consumes the previous stage's
/// output, so the sequence cannot be reordered by configuration. There is deliberately <i>no</i> caching,
/// <i>no</i> parallelism and <i>no</i> staleness logic here (design §2.4 bullet 3): file parallelism stays
/// in the facade and load-time gates stay in <c>GraphLoadPolicy</c> / <see cref="IGraphRepository"/>.
/// </para>
/// <para>
/// <b>Failure containment</b> (design §2.4 bullet 2, RCA R3): a throw escaping <i>any</i> of stages 2–6 is
/// converted into an <see cref="ExtractionDiagnosticCategory.ExtractionFailure"/> diagnostic and a run whose
/// <c>IsComplete</c> is false; the run still returns a usable (possibly empty) result. The orchestrator
/// therefore never propagates a stage exception, which is what previously let a failure reach the
/// absorb-to-null path in persistence. Only cancellation propagates (a cancel is not a data error), plus the
/// pathological case where even the shipped default normalisation cannot produce a snapshot at all.
/// </para>
/// <para>
/// <b>Phase B (task item 3, design §2.4 / §5 flow):</b> stage 4's <i>candidates</i> are handed to stage 5
/// through <see cref="IRelationshipAwareAssembler"/> instead of being dropped, so the graph contains exactly
/// the candidate set the AC-59b invariant is checked over — one extraction per run, never two. An assembler
/// that does not implement the seam still extracts inline, which is why the seam is optional rather than
/// mandatory (§2.6: conform to the frozen contracts, do not redesign them).
/// </para>
/// </remarks>
/// <param name="projects">Stage 2: project/solution metadata from discovered files.</param>
/// <param name="symbols">Stage 3: language symbol extractor.</param>
/// <param name="relationships">Stage 4: relationship candidate extractor.</param>
/// <param name="assembler">Stage 5: graph assembly including the CONTAINS hierarchy.</param>
/// <param name="normalizer">Stage 6: normalisation and identity stamping.</param>
/// <param name="options">Extraction-facing configuration projection (design §2.4).</param>
public sealed class GraphExtractor(
    IProjectExtractor projects,
    ISymbolExtractor symbols,
    IRelationshipExtractor relationships,
    IGraphAssembler assembler,
    IGraphNormalizer normalizer,
    ExtractionOptions options)
{
    /// <summary>Stage labels, in execution order (REQ-DC002-13). Public so status surfaces and tests share them.</summary>
    public static readonly string[] StageOrder =
    [
        "projects", "symbols", "resolution", "relationships", "assemble", "normalize",
    ];

    /// <summary>
    /// Content reader used to feed stage 3. Design §2.4 gives the orchestrator no file-system collaborator,
    /// so reads default to <see cref="System.IO.File.ReadAllText(string)"/> and are replaceable for tests.
    /// Returning <c>null</c> means "unreadable": the file is counted as skipped, never as a failure.
    /// </summary>
    public Func<DiscoveredFile, string?> ReadContent { get; init; } = ReadFromDisk;

    /// <summary>
    /// Clock for the build timestamp, read once per run and handed to stage 5 (edge
    /// <see cref="Ace.Core.Models.GraphEdge.CreatedAt"/>) and stage 6
    /// (<c>GraphBuildRequest.BuiltAtUtc</c>) alike. Pinned in determinism tests; production uses UTC now.
    /// The value never enters an id formula (AC-75d), so it cannot move a <c>GraphId</c>.
    /// </summary>
    public Func<DateTime> BuiltAtClock { get; init; } = static () => DateTime.UtcNow;

    /// <summary>
    /// Receives the stage-5 graph when stage 6 refuses to normalise it at all (design §4.3, RCA R3).
    /// Without this the caller would lose the raw graph it must keep serving while it reports the typed
    /// degraded state (NFR-10), because <see cref="ExtractionRunResult"/> only exists for a successful run.
    /// Additive init-only seam in the same style as <see cref="ReadContent"/>: it changes no contract record
    /// shape (design §2.3) and caches nothing — it is invoked once, at the moment of rejection.
    /// </summary>
    public Action<ICodeGraph, GraphIntegrityException>? OnGraphRejected { get; init; }

    /// <summary>
    /// Runs the pipeline over an already-discovered repository and returns the normalised snapshot with
    /// stage accounting, capped diagnostics and derived completeness (ADR-012 D3/D6/D7).
    /// </summary>
    /// <param name="discovered">Stage-1 output (the scanner ran in the caller, per design §2.4).</param>
    /// <param name="identity">Repository identity anchoring the <c>repo:</c> CONTAINS root (ADR-013 D1).</param>
    /// <param name="ct">Cancellation token; cancellation propagates (it is not a data error).</param>
    public async Task<ExtractionRunResult> RunAsync(
        DiscoveryResult discovered,
        RepositoryIdentity identity,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(discovered);
        ArgumentNullException.ThrowIfNull(identity);
        ct.ThrowIfCancellationRequested();

        var stages = new List<ExtractionStageResult>();
        var diagnostics = new List<ExtractionDiagnostic>();
        var filesSkipped = 0;

        // --- stage 2: project + solution metadata -------------------------------------------------------
        IReadOnlyList<CsprojInfo> projectFiles;
        IReadOnlyList<SlnInfo> solutions;
        var sw2 = Stopwatch.StartNew();
        try
        {
            projectFiles = projects.ExtractProjects(discovered.Files, ct);
            solutions = projects.ExtractSolutions(discovered.Files, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            projectFiles = [];
            solutions = [];
            diagnostics.Add(Failure("projects", ex));
        }

        // Stage 2 reports malformed project/solution text. The frozen IProjectExtractor signature returns
        // only the two lists, so its findings are collected through the internal diagnostics seam (§5.3).
        if (projects is IStageDiagnosticsSource projectFindings)
        {
            diagnostics.AddRange(projectFindings.Diagnostics);
        }
        sw2.Stop();
        stages.Add(new ExtractionStageResult(
            "projects", projectFiles.Count + solutions.Count, 0,
            CountFor(diagnostics, "projects"), sw2.ElapsedMilliseconds));

        // --- stage 3: symbols -------------------------------------------------------------------------
        var analyzed = new List<AnalyzedFile>();
        var sw3 = Stopwatch.StartNew();
        var candidates = discovered.Files
            .Where(f => symbols.CanHandle(f.RelativePath))
            .OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToList();

        foreach (var file in candidates)
        {
            ct.ThrowIfCancellationRequested();
            string? content;
            try
            {
                content = ReadContent(file);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                content = null;
            }

            if (content is null)
            {
                // Unreadable is a skip, not a silent drop: it must show up in completeness (ADR-012 D3).
                filesSkipped++;
                continue;
            }

            try
            {
                var analysis = await symbols.AnalyzeAsync(file.RelativePath, content, ct).ConfigureAwait(false);
                analyzed.Add(new AnalyzedFile(file.RelativePath, analysis));
                foreach (var parse in analysis.Diagnostics)
                {
                    if (string.Equals(parse.Severity, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        diagnostics.Add(new ExtractionDiagnostic(
                            ExtractionDiagnosticCategory.UnsupportedSyntax, "error", "symbols",
                            file.RelativePath, parse.Line, parse.Column, parse.Message, null, 1));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                filesSkipped++;
                diagnostics.Add(Failure("symbols", ex, file.RelativePath));
            }
        }
        sw3.Stop();
        stages.Add(new ExtractionStageResult(
            "symbols", analyzed.Count, filesSkipped,
            CountFor(diagnostics, "symbols"), sw3.ElapsedMilliseconds));

        // --- stage 3.5: repository-wide scoped resolution ----------------------------------------------
        var sw35 = Stopwatch.StartNew();
        var resolution = new RepositorySymbolTable();
        foreach (var file in analyzed)
        {
            resolution.Add(file.Analysis);
        }
        sw35.Stop();
        stages.Add(new ExtractionStageResult(
            "resolution", resolution.TypeCount, 0,
            CountFor(diagnostics, "resolution"), sw35.ElapsedMilliseconds));

        // --- stage 4: relationship candidates -----------------------------------------------------------
        var candidateCount = 0;
        RelationshipExtractResult? extracted = null;
        var sw4 = Stopwatch.StartNew();
        try
        {
            extracted = relationships.Extract(analyzed, projectFiles, resolution, ct);
            candidateCount = extracted.Candidates.Count;
            diagnostics.AddRange(extracted.Diagnostics);

            // AC-59b (design §4.2, task item 5): every counted candidate site must land on exactly one
            // side of the ledger — a candidate or a diagnostic. A site producing neither is a silent drop,
            // which is the defect class this feature exists to close, so the breach is recorded as data and
            // makes the run incomplete (AnalysisCompleteness.Derive gates IsComplete on ExtractionFailure).
            if (extracted.Candidates.Count + extracted.Diagnostics.Count < extracted.CandidateSiteCount)
            {
                diagnostics.Add(new ExtractionDiagnostic(
                    ExtractionDiagnosticCategory.ExtractionFailure, "error", CSharpRelationshipExtractor.StageLabel,
                    null, 0, 0,
                    $"AC-59b breached: {extracted.CandidateSiteCount} candidate sites were counted but only " +
                    $"{extracted.Candidates.Count} candidates and {extracted.Diagnostics.Count} diagnostics " +
                    "were returned, so at least one site was dropped without being reported.",
                    null, extracted.CandidateSiteCount - extracted.Candidates.Count - extracted.Diagnostics.Count));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            diagnostics.Add(Failure("relationships", ex));
        }
        sw4.Stop();
        stages.Add(new ExtractionStageResult(
            "relationships", candidateCount, 0,
            CountFor(diagnostics, "relationships"), sw4.ElapsedMilliseconds));

        // --- stage 5: assembly --------------------------------------------------------------------------
        // Design §2.4 failure containment covers <i>every</i> stage, so 5 and 6 are wrapped exactly like
        // 2–4: a throwing seam degrades to an empty graph plus an ExtractionFailure diagnostic, and the run
        // is reported incomplete instead of propagating (RCA R3).
        var sw5 = Stopwatch.StartNew();
        ICodeGraph graph;
        // One timestamp for the whole build, taken before stage 5 so the edges and the metadata they end up
        // inside agree (ADR-011 D2). It is not an identity input anywhere (AC-75d, ADR-016 D4).
        var builtAtUtc = BuiltAtClock();
        try
        {
            // The stage-4 output is injected when the assembler accepts it (design §2.4: the pipeline is the
            // real path). Passing null would make GraphBuilder extract a second time and the edges in the
            // graph would no longer be the set AC-59b was asserted over.
            graph = assembler is IRelationshipAwareAssembler aware
                ? aware.AssembleWithRelationships(analyzed, projectFiles, solutions, identity, extracted, builtAtUtc, ct)
                : assembler.Assemble(analyzed, projectFiles, solutions, identity, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            graph = new InMemoryCodeGraph();
            diagnostics.Add(Failure("assemble", ex));
        }

        // Stage-5 structural findings (a solution entry naming an undiscovered project, §5.3 / ADR-013 D3).
        if (assembler is IStageDiagnosticsSource assemblerFindings)
        {
            diagnostics.AddRange(assemblerFindings.Diagnostics);
        }
        sw5.Stop();
        var nodeCount = graph.GetNodes().Count();
        stages.Add(new ExtractionStageResult(
            "assemble", nodeCount, 0, CountFor(diagnostics, "assemble"), sw5.ElapsedMilliseconds));

        // --- completeness + diagnostic capping (ADR-012 D3/D6) -----------------------------------------
        // Design §4.6: "Exact counts always; ≤200 sampled entries per category". The counts therefore come
        // from the full list, while only the persisted <i>samples</i> are capped (Derive's own contract:
        // "All diagnostics of the run; counts are derived from them").
        var capped = CapDiagnostics(diagnostics, options.MaxDiagnosticsPersisted, out var truncated);
        var completeness = AnalysisCompleteness.Derive(
            filesDiscovered: candidates.Count,
            filesAnalyzed: analyzed.Count,
            filesSkipped: filesSkipped,
            diagnostics: diagnostics,
            semanticDepth: options.SemanticDepth.ToString(),
            diagnosticsTruncated: truncated);
        var request = new GraphBuildRequest(
            identity.RootPath,
            identity.Revision,
            RepositoryIndex.CurrentAnalyzerVersion,
            builtAtUtc,
            completeness,
            capped);

        // --- stage 6: normalisation ---------------------------------------------------------------------
        var sw6 = Stopwatch.StartNew();
        RelationshipGraph snapshot;
        try
        {
            snapshot = normalizer.Normalize(graph, request);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            diagnostics.Add(Failure("normalize", ex));
            // Re-derive so the returned result reports the failure it contained, then fall back to the
            // shipped default normalisation (design §2.5 row 6) rather than returning nothing.
            capped = CapDiagnostics(diagnostics, options.MaxDiagnosticsPersisted, out truncated);
            completeness = AnalysisCompleteness.Derive(
                filesDiscovered: candidates.Count,
                filesAnalyzed: analyzed.Count,
                filesSkipped: filesSkipped,
                diagnostics: diagnostics,
                semanticDepth: options.SemanticDepth.ToString(),
                diagnosticsTruncated: truncated);
            request = request with { Completeness = completeness, Diagnostics = capped };
            try
            {
                snapshot = RelationshipGraph.Create(graph, request);
            }
            catch (GraphIntegrityException rejected)
            {
                // The pathological case named in the remarks: even the shipped default normalisation cannot
                // produce a snapshot. Hand the raw graph to the caller and let the exception reach it — the
                // facade converts it into a SnapshotRejection (§4.3) instead of today's silent (null, null).
                OnGraphRejected?.Invoke(graph, rejected);
                throw;
            }
        }
        sw6.Stop();
        stages.Add(new ExtractionStageResult(
            "normalize", snapshot.Metadata.EdgeCount, 0,
            CountFor(diagnostics, "normalize"), sw6.ElapsedMilliseconds));

        return new ExtractionRunResult(snapshot, stages, capped, completeness, ChangeSummary: null);
    }

    private static string? ReadFromDisk(DiscoveredFile file)
    {
        try
        {
            return File.Exists(file.FullPath) ? File.ReadAllText(file.FullPath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ExtractionDiagnostic Failure(string stage, Exception ex, string? relativePath = null)
        => new(ExtractionDiagnosticCategory.ExtractionFailure, "error", stage, relativePath, 0, 0,
            $"{stage} stage failed: {ex.GetType().Name}: {ex.Message}", null, 1);

    private static int CountFor(IReadOnlyList<ExtractionDiagnostic> diagnostics, string stage)
        => diagnostics.Count(d => string.Equals(d.Stage, stage, StringComparison.Ordinal));

    /// <summary>
    /// Caps persisted samples per category while keeping exact totals reachable through
    /// <see cref="AnalysisCompleteness"/> (ADR-012 D6, AC-74d). Ordering is the documented stable sort
    /// <c>(Category, RelativePath, Line, Column, Symbol)</c>, so the sample set itself is deterministic.
    /// </summary>
    private static IReadOnlyList<ExtractionDiagnostic> CapDiagnostics(
        IReadOnlyList<ExtractionDiagnostic> diagnostics, int maxPerCategory, out bool truncated)
    {
        truncated = false;
        if (maxPerCategory <= 0)
        {
            maxPerCategory = 1;
        }

        var ordered = diagnostics
            .OrderBy(d => d.Category)
            .ThenBy(d => d.RelativePath, StringComparer.Ordinal)
            .ThenBy(d => d.Line)
            .ThenBy(d => d.Column)
            .ThenBy(d => d.Symbol, StringComparer.Ordinal)
            .ToList();

        var kept = new List<ExtractionDiagnostic>(ordered.Count);
        var perCategory = new Dictionary<ExtractionDiagnosticCategory, int>();
        foreach (var diagnostic in ordered)
        {
            if (!perCategory.TryGetValue(diagnostic.Category, out var seen))
            {
                perCategory[diagnostic.Category] = 1;
                kept.Add(diagnostic);
                continue;
            }

            if (seen >= maxPerCategory)
            {
                truncated = true;
                continue;
            }

            perCategory[diagnostic.Category] = seen + 1;
            kept.Add(diagnostic);
        }

        return kept;
    }
}
