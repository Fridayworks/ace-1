using Ace.Core.Configuration;
using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Parsing;

namespace Ace.Core.Graph;

/// <summary>
/// Builds the ACE code graph from analyzer output plus csproj metadata (FR-004/FR-005).
/// Observed facts (CONTAINS, DEPENDS_ON) carry <see cref="Confidence.Observed"/>;
/// deterministic derivations (INHERITS, IMPLEMENTS, REFERENCES) carry
/// <see cref="Confidence.Calculated"/>; name-heuristic edges (CALLS, TESTS) carry
/// <see cref="Confidence.Inferred"/> with a score below 1.0 and file:line evidence (§4.3).
/// </summary>
/// <remarks>
/// ACE-DC-002 Phase B (design §1.4 “EXTENDED / reduced”, §2.2 stage 5, ADR-009 D2): the builder is the
/// stage-5 <see cref="IGraphAssembler"/>. Node identifiers and the declared-symbol indexes are derived by
/// <see cref="GraphInventory"/> — the same owner stage 4 resolves endpoints against — so the assembler and
/// the extractor cannot disagree about an endpoint id. The five relationship families that used to live
/// here (<c>AddInheritanceEdges</c>, <c>AddReferenceEdges</c>, <c>AddCallEdges</c>,
/// <c>AddProjectDependencyEdges</c>, <c>AddTestEdges</c>) are gone: they moved to
/// <see cref="CSharpRelationshipExtractor"/> and arrive as <see cref="RelationshipCandidate"/>s. As a
/// consequence no arbitrary-winner lookup survives in this file (neither <c>pool[0]</c> nor <c>ids[0]</c>,
/// DC2-C4), and every edge carries a structured <see cref="GraphEdge.Site"/> with <c>Location</c> derived
/// from it (ADR-011 D2).
/// </remarks>
public sealed class GraphBuilder : IGraphAssembler, IRelationshipAwareAssembler, IStageDiagnosticsSource
{
    /// <summary>Analyzer label recorded on edges produced from C# syntax analysis.</summary>
    public const string AnalyzerId = "csharp-roslyn/1.0";

    /// <summary>Reserved constructor member suffix (ADR-010 D2: id <c>{typeId}#ctor</c>).</summary>
    public const string ConstructorSuffix = "ctor";

    /// <summary>Confidence score for name-heuristic CALLS edges (§4.3).</summary>
    public const double CallConfidenceScore = 0.6;

    /// <summary>Confidence score for TESTS edges derived from the naming convention.</summary>
    public const double TestNamingConfidenceScore = 0.8;

    private readonly InMemoryCodeGraph _graph = new();
    private readonly HashSet<string> _nodeIds = new(StringComparer.Ordinal);
    private readonly HashSet<(string Source, string Target, EdgeType Type)> _edgeKeys = new();

    // The single source of node ids and declaration indexes for this build (design §3.1). It replaced the
    // builder's ten parallel dictionaries, which were the duplicate of what the symbol table already knew.
    private GraphInventory _inventory = null!;

    // Stage 4 collaborator (ADR-009 D2, design line 1099: "GraphBuilder stays the assembler; stage 4
    // extracted from it"). Injected where a composition root exists, defaulted so the shipped
    // `new GraphBuilder()` call sites keep working without a parallel implementation.
    private readonly IRelationshipExtractor _relationshipExtractor;

    private int _prunedCandidates;

    /// <summary>
    /// The repository-wide Tier-1 symbol registry (ADR-008 D1, design §1.3 stage 3.5) filled during this
    /// build. Phase B makes it load-bearing: it is the <see cref="IResolutionContext"/> the relationship
    /// extractor resolves every endpoint through.
    /// </summary>
    private readonly RepositorySymbolTable _symbols = new();

    private IReadOnlyList<SlnInfo> _solutions = [];
    private RepositoryIdentity? _identity;

    /// <summary>
    /// Timestamp written to <c>GraphEdge.CreatedAt</c>. Supplied from <see cref="GraphBuildRequest.BuiltAtUtc"/>
    /// by <see cref="BuildSnapshot"/> so a rebuild of unchanged content stays byte-stable for a fixed request;
    /// null on the legacy <see cref="Build"/> path (the member is omitted by the serializer).
    /// </summary>
    private DateTime? _edgeCreatedAt;

    private readonly MemberInclusionMode _memberInclusion;

    // Stage-5 findings (design §5.3). Kept separate from the extractor's list because they are about the
    // repository structure a solution declares, not about a symbol the analysis could not place.
    private readonly List<ExtractionDiagnostic> _diagnostics = [];

    /// <summary>
    /// Creates a builder. <paramref name="memberInclusion"/> controls declared-member depth
    /// (ADR-010 D7); the default reproduces the shipped method/constructor set plus public properties.
    /// </summary>
    /// <param name="memberInclusion">Which members become nodes. <see cref="MemberInclusionMode.Public"/> is the default.</param>
    public GraphBuilder(MemberInclusionMode memberInclusion = MemberInclusionMode.Public)
        : this(memberInclusion, new CSharpRelationshipExtractor(memberInclusion))
    {
    }

    /// <summary>
    /// Creates a builder with an explicit stage-4 extractor (design §2.4: collaborators are injected, never
    /// <c>new</c>ed inside the call chain). The extractor's member inclusion must match
    /// <paramref name="memberInclusion"/> or a resolved endpoint would name a node this build never emits.
    /// </summary>
    /// <param name="memberInclusion">Which members become nodes.</param>
    /// <param name="relationshipExtractor">Stage-4 relationship extractor.</param>
    public GraphBuilder(MemberInclusionMode memberInclusion, IRelationshipExtractor relationshipExtractor)
    {
        _memberInclusion = memberInclusion;
        _relationshipExtractor = relationshipExtractor ?? throw new ArgumentNullException(nameof(relationshipExtractor));
    }

    /// <summary>The symbol table this build resolved against, available after assembly (design §2.2 stage 3.5).</summary>
    public RepositorySymbolTable SymbolTable => _symbols;

    /// <summary>
    /// The stage-4 output this build consumed: candidates, their diagnostics and the candidate-site count
    /// AC-59b is asserted over. Null before assembly. Exposed because the orchestrator and the status
    /// surface report on the run that produced the persisted graph, not on a second extraction.
    /// </summary>
    public RelationshipExtractResult? Relationships => _relationships;

    /// <summary>
    /// Candidates dropped because an endpoint is not a node of this graph (§5.2 prune-before-normalise).
    /// Non-zero means the extractor and the assembler disagree about the node set — a defect to surface,
    /// never to hide inside the integrity gate.
    /// </summary>
    public int PrunedCandidateCount => _prunedCandidates;

    /// <summary>
    /// Stage-5 diagnostics of the last assembly: currently the solution entries naming a project the
    /// scanner never returned (<see cref="ExtractionDiagnosticCategory.MissingProjectReference"/>). Read
    /// by <c>GraphExtractor</c> so a structural gap reaches the persisted run record.
    /// </summary>
    public IReadOnlyList<ExtractionDiagnostic> Diagnostics => _diagnostics;

    private RelationshipExtractResult? _relationships;

    /// <summary>Builds the graph for a repository's analyzed files and project files.</summary>
    /// <remarks>
    /// Signature frozen (design §2.5 stage 5 — called at <c>AceEngineFacade.cs:692-694</c>): the legacy
    /// entry point yields no Repository/Solution level because it carries no <see cref="RepositoryIdentity"/>.
    /// </remarks>
    public ICodeGraph Build(IReadOnlyCollection<AnalyzedFile> analyzedFiles, IReadOnlyCollection<CsprojInfo> projectFiles)
        => BuildCore(analyzedFiles, projectFiles, [], null, null);

    /// <summary>
    /// Stage 5 (design §2.2): assembles the full CONTAINS hierarchy
    /// <c>repo: → sln: → Project → Namespace → Type → Member</c> (ADR-013 D2) from the extracted symbol
    /// set, the project files, the solution files and the repository identity.
    /// </summary>
    /// <param name="files">Analyzer output, one entry per source file.</param>
    /// <param name="projects">Parsed project files.</param>
    /// <param name="solutions">Parsed solution files (may be empty).</param>
    /// <param name="identity">Repository identity supplying the path-free <c>repo:</c> anchor (ADR-013 D1).</param>
    /// <param name="ct">Cancellation token.</param>
    public ICodeGraph Assemble(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        CancellationToken ct = default)
        => AssembleWithRelationships(files, projects, solutions, identity, null, builtAtUtc: null, ct: ct);

    /// <summary>
    /// Stage 5 with the stage-4 output supplied by the orchestrator (design §2.4: the pipeline is the real
    /// path, not a parallel implementation). Passing the result is what stops a build from extracting
    /// relationships twice — and it makes the edges in the graph provably the candidates AC-59b was
    /// asserted over, not a second opinion of the same source.
    /// </summary>
    /// <param name="files">Stage-3 outputs.</param>
    /// <param name="projects">Stage-2 project metadata.</param>
    /// <param name="solutions">Parsed solution files (may be empty).</param>
    /// <param name="identity">Repository identity for the <c>repo:</c> anchor.</param>
    /// <param name="relationships">Stage-4 result to apply, or null to extract inline.</param>
    /// <param name="builtAtUtc">Build timestamp the orchestrator will stamp the snapshot with, so an edge's
    /// <see cref="GraphEdge.CreatedAt"/> is the same fact as the <c>metadata.builtAtUtc</c> it ships inside
    /// (ADR-011 D2 / task item 2). Null leaves whatever timestamp the caller already staged; the
    /// <c>BuildSnapshot</c> overloads stage <c>request.BuiltAtUtc</c> before assembling.</param>
    /// <param name="ct">Cancellation token.</param>
    public ICodeGraph AssembleWithRelationships(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        RelationshipExtractResult? relationships,
        DateTime? builtAtUtc = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(solutions);
        ArgumentNullException.ThrowIfNull(identity);

        if (builtAtUtc is { } stamp)
        {
            _edgeCreatedAt = stamp;
        }

        return BuildCore(files, projects, solutions, identity, relationships);
    }

    private ICodeGraph BuildCore(
        IReadOnlyCollection<AnalyzedFile> analyzedFiles,
        IReadOnlyCollection<CsprojInfo> projectFiles,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity? identity,
        RelationshipExtractResult? relationships)
    {
        ArgumentNullException.ThrowIfNull(analyzedFiles);
        ArgumentNullException.ThrowIfNull(projectFiles);

        var files = analyzedFiles.ToList();
        var projects = projectFiles.ToList();
        _identity = identity;
        _solutions = solutions;
        _prunedCandidates = 0;
        _relationships = null;

        // One owner for every node id, built from the same inputs the extractor sees (design §3.1).
        _inventory = GraphInventory.Build(files, projects, _memberInclusion);

        AddRepositoryNode();
        AddSolutionNodes();
        AddProjectNodes();
        AddSolutionReconciliationDiagnostics();

        foreach (var file in files.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            _symbols.Add(file.Analysis);
        }

        AddTypeNodes();
        AddMemberNodes();

        // Stage 4. Reuse the orchestrator's result when it supplied one; otherwise run the injected
        // extractor here. Both paths funnel through ApplyRelationships, so there is one edge emitter.
        _relationships = relationships ?? _relationshipExtractor.Extract(
            files, projects, _symbols, CancellationToken.None);
        ApplyRelationships(_relationships);

        return _graph;
    }

    /// <summary>
    /// Produces an immutable RelationshipGraph snapshot from an already-built ICodeGraph
    /// with metadata, relationship IDs and referential-integrity validation (T3, REQ-DC001-20/21).
    /// </summary>
    public RelationshipGraph BuildSnapshot(
        IReadOnlyCollection<AnalyzedFile> analyzedFiles,
        IReadOnlyCollection<CsprojInfo> projectFiles,
        GraphBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Edge CreatedAt rides on the request timestamp rather than a wall clock, so two builds of the
        // same content with the same request stay byte-equal (NFR-01) and CreatedAt never enters an
        // identity formula (ADR-003, ADR-016 D4).
        _edgeCreatedAt = request.BuiltAtUtc;
        var graph = Build(analyzedFiles, projectFiles);
        return RelationshipGraph.Create(graph, request);
    }

    /// <summary>
    /// Stage-5 snapshot entry point: assembles the hierarchy-aware graph and normalises it
    /// (design §2.2 stage 5/6 wiring, ADR-009 D6 ordering).
    /// </summary>
    /// <param name="files">Analyzer output.</param>
    /// <param name="projects">Parsed project files.</param>
    /// <param name="solutions">Parsed solution files.</param>
    /// <param name="identity">Repository identity.</param>
    /// <param name="request">Snapshot build request (revision, analyzer version, timestamp, completeness).</param>
    /// <param name="ct">Cancellation token.</param>
    public RelationshipGraph BuildSnapshot(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        GraphBuildRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _edgeCreatedAt = request.BuiltAtUtc;
        var graph = Assemble(files, projects, solutions, identity, ct);
        return RelationshipGraph.Create(graph, request);
    }

    // ---------------------------------------------------------------- nodes

    /// <summary>
    /// Emits the path-free <c>repo:</c> root node (ADR-013 D1) — only when an identity was supplied, so the
    /// legacy <see cref="Build"/> entry point keeps its DC-001 shape. No machine path is written into the
    /// node: identity is a constant, which is what keeps the id stable across machines.
    /// </summary>
    private void AddRepositoryNode()
    {
        if (_identity is null || !_nodeIds.Add(RepositoryIdentity.NodeId))
        {
            return;
        }

        _graph.AddNode(new GraphNode
        {
            Id = RepositoryIdentity.NodeId,
            Type = NodeType.Repository,
            Name = _identity.Name,
        });
    }

    /// <summary>
    /// Emits one <c>sln:{SolutionName}</c> node per parsed solution (name = file name, extension
    /// stripped) plus the <c>repo: → sln:</c> CONTAINS edge (ADR-013 D1/D2, design §3.3).
    /// </summary>
    private void AddSolutionNodes()
    {
        if (_identity is null)
        {
            return;
        }

        foreach (var solution in _solutions
                     .OrderBy(s => s.RelativePath, StringComparer.Ordinal)
                     .Where(s => _nodeIds.Add(s.NodeId)))
        {
            _graph.AddNode(new GraphNode
            {
                Id = solution.NodeId,
                Type = NodeType.Solution,
                Name = solution.SolutionName,
                FilePath = solution.RelativePath,
            });

            AddEdge(
                RepositoryIdentity.NodeId,
                solution.NodeId,
                EdgeType.Contains,
                Confidence.Observed,
                "solution-declaration",
                GraphSites.Create(solution.RelativePath));
        }
    }

    private void AddProjectNodes()
    {
        foreach (var project in _inventory.Projects)
        {
            AddProjectNode(project.ProjectName, project.RelativePath);
        }

        // Files outside every declared project hang off the synthetic "_repo" project. Iterating the type
        // entries reproduces the old lazy order: the node appears at the first orphan declaration.
        foreach (var name in _inventory.Types.Select(t => t.ProjectName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            AddProjectNode(name, null);
        }

        foreach (var package in _inventory.Packages)
        {
            if (!_nodeIds.Add(package.NodeId))
            {
                continue;
            }

            _graph.AddNode(new GraphNode
            {
                Id = package.NodeId,
                Type = NodeType.Package,
                Name = package.PackageId,
                Metadata = new Dictionary<string, object?>
                {
                    ["version"] = package.Version,
                },
            });
        }
    }

    private void AddProjectNode(string projectName, string? filePath)
    {
        if (!_nodeIds.Add(projectName))
        {
            return;
        }

        _graph.AddNode(new GraphNode
        {
            Id = projectName,
            Type = NodeType.Project,
            Name = projectName,
            FilePath = filePath,
            Project = projectName,
        });

        if (_identity is null)
        {
            return;
        }

        // Discovery is authoritative (ADR-013 D3): every project the scanner found hangs off the repository.
        // The synthetic "_repo" project has no declaring file, so its site — and therefore its derived
        // Location — stays absent rather than becoming an empty string.
        AddEdge(
            RepositoryIdentity.NodeId,
            projectName,
            EdgeType.Contains,
            Confidence.Observed,
            "project-discovery",
            filePath is null ? null : GraphSites.Create(filePath));

        // Membership additionally links a solution to the projects it lists. An entry whose path discovery
        // never returned is a finding (§5.3), never an invented node.
        foreach (var solution in _solutions.OrderBy(s => s.RelativePath, StringComparer.Ordinal))
        {
            foreach (var entry in solution.Projects)
            {
                var resolvedPath = solution.ResolveEntryPath(entry);
                if (_inventory.ProjectIdsByPath.TryGetValue(resolvedPath, out var listedProjectId) &&
                    listedProjectId == projectName)
                {
                    AddEdge(
                        solution.NodeId,
                        projectName,
                        EdgeType.Contains,
                        Confidence.Calculated,
                        "solution-entry",
                        GraphSites.Create(solution.RelativePath));
                }
            }
        }
    }

    /// <summary>
    /// Records one <see cref="ExtractionDiagnosticCategory.MissingProjectReference"/> per solution entry
    /// that names a project the scanner never returned (design §5.3, ADR-013 D3). The entry produces no
    /// node and no edge; the reason survives as data instead of degrading quietly.
    /// </summary>
    private void AddSolutionReconciliationDiagnostics()
    {
        if (_identity is null)
        {
            return; // the legacy entry point carries no solution level, so nothing to reconcile
        }

        foreach (var solution in _solutions.OrderBy(s => s.RelativePath, StringComparer.Ordinal))
        {
            foreach (var entry in solution.Projects.OrderBy(e => e.RelativePath, StringComparer.Ordinal))
            {
                var resolvedPath = solution.ResolveEntryPath(entry);
                if (_inventory.ProjectIdsByPath.ContainsKey(resolvedPath))
                {
                    continue;
                }

                _diagnostics.Add(new ExtractionDiagnostic(
                    ExtractionDiagnosticCategory.MissingProjectReference,
                    "warning",
                    "assemble",
                    solution.RelativePath,
                    0,
                    0,
                    $"Solution '{solution.SolutionName}' lists project '{entry.Name}' at " +
                    $"'{resolvedPath}', which the scanner did not discover; no node or CONTAINS edge is " +
                    "emitted for it.",
                    entry.Name,
                    Occurrences: 1));
            }
        }
    }

    private void AddTypeNodes()
    {
        foreach (var entry in _inventory.Types)
        {
            var type = entry.Type;

            if (_nodeIds.Add(entry.NamespaceId))
            {
                _graph.AddNode(new GraphNode
                {
                    Id = entry.NamespaceId,
                    Type = NodeType.Namespace,
                    Name = entry.NamespaceName,
                    Project = entry.ProjectName,
                    FilePath = entry.RelativePath,
                });

                AddEdge(
                    entry.ProjectId,
                    entry.NamespaceId,
                    EdgeType.Contains,
                    Confidence.Observed,
                    "namespace-declaration",
                    GraphSites.Create(entry.RelativePath));
            }

            if (_nodeIds.Add(entry.TypeId))
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["kind"] = type.Kind.ToString(),
                    ["isPublic"] = type.IsPublic,
                    ["attributes"] = type.Attributes,
                    ["startLine"] = type.StartLine,
                    ["endLine"] = type.EndLine,
                    // design §3.2: the namespace-qualified name is a metadata key, never a second id form.
                    ["qualifiedName"] = GraphInventory.QualifiedName(type.Namespace, type.Name),
                };

                if (type.Kind == TypeKind.Enum)
                {
                    // ADR-010 D1: enum values are data on the Enum node, never graph nodes of their own.
                    metadata["enumMembers"] = type.Members
                        .Where(m => m.Kind == MemberKind.EnumMember)
                        .Select(m => m.Name)
                        .ToList();
                }

                _graph.AddNode(new GraphNode
                {
                    Id = entry.TypeId,
                    Type = entry.IsTest ? NodeType.Test : GraphInventory.MapNodeType(type.Kind),
                    Name = type.Name,
                    FilePath = entry.RelativePath,
                    Project = entry.ProjectName,
                    Namespace = type.Namespace,
                    Metadata = metadata,
                });
            }

            AddEdge(
                entry.NamespaceId,
                entry.TypeId,
                EdgeType.Contains,
                Confidence.Observed,
                "type-declaration",
                GraphSites.Create(entry.RelativePath, type.StartLine));
        }
    }

    private void AddMemberNodes()
    {
        foreach (var entry in _inventory.Members)
        {
            var member = entry.Member;
            _nodeIds.Add(entry.MemberId);

            var ownerId = entry.TypeId;
            _graph.AddNode(new GraphNode
            {
                Id = entry.MemberId,
                Type = entry.NodeType,
                Name = member.Name,
                FilePath = entry.RelativePath,
                Project = _graph.GetNode(ownerId).Project,
                Namespace = _graph.GetNode(ownerId).Namespace,
                Metadata = new Dictionary<string, object?>
                {
                    ["signature"] = member.Signature,
                    ["memberKind"] = member.Kind.ToString(),
                    ["isPublic"] = member.IsPublic,
                    ["startLine"] = member.StartLine,
                    ["attributes"] = member.Attributes,
                    // design §3.2: the walker already extracted the whole region; the builder used to
                    // drop it, which is the depth loss this slice closes.
                    ["startColumn"] = member.StartColumn,
                    ["endLine"] = member.EndLine,
                    ["endColumn"] = member.EndColumn,
                },
            });

            AddEdge(
                ownerId,
                entry.MemberId,
                EdgeType.Contains,
                Confidence.Observed,
                "member-declaration",
                GraphSites.Create(
                    entry.RelativePath, member.StartLine, member.StartColumn, member.EndLine, member.EndColumn));
        }
    }

    // ---------------------------------------------------------------- relationships

    /// <summary>
    /// Turns stage-4 candidates into edges. This is the only place <see cref="GraphBuilder"/> emits a
    /// non-CONTAINS relationship, so a candidate that is dropped here is dropped for a stated reason
    /// (counted in <see cref="PrunedCandidateCount"/>), never silently.
    /// </summary>
    /// <param name="result">The stage-4 output.</param>
    private void ApplyRelationships(RelationshipExtractResult result)
    {
        foreach (var candidate in result.Candidates)
        {
            if (candidate.UnresolvedReason is not null)
            {
                continue; // DC2-C4: a candidate carrying a reason is a finding, not an edge
            }

            // Prune-before-normalise (design §5.2). Sending an unknown endpoint to stage 6 would throw
            // GraphIntegrityException and reject the whole snapshot — the R3 failure mode. An endpoint the
            // assembler did not emit is a mismatch between stage 4 and stage 5, so it is counted and
            // surfaced rather than absorbed.
            if (!_nodeIds.Contains(candidate.SourceId) || !_nodeIds.Contains(candidate.TargetId))
            {
                _prunedCandidates++;
                continue;
            }

            AddEdge(
                candidate.SourceId,
                candidate.TargetId,
                candidate.Type,
                candidate.Confidence,
                candidate.Evidence,
                candidate.Site,
                candidate.ConfidenceScore);
        }
    }

    // ---------------------------------------------------------------- edges
    //
    // ACE-DC-002 Phase B: the five relationship families that used to be built here
    // (AddInheritanceEdges, AddReferenceEdges, AddCallEdges, AddProjectDependencyEdges, AddTestEdges) now
    // live in <see cref="CSharpRelationshipExtractor"/> and enter this class only through
    // <see cref="ApplyRelationships"/>. The lookups they depended on (ResolveType, ResolveMethodTarget,
    // SimplifyTypeName, IsTestType, StripTestSuffix) are deleted rather than left behind as dead code —
    // keeping both paths would be exactly the parallel implementation the task forbids.

    /// <summary>
    /// Emits an edge. It is the only writer of <see cref="GraphEdge"/>s in this class, and the only
    /// producer of <c>Location</c>: ADR-011 D2 makes <see cref="GraphEdge.Site"/> the stored fact and the
    /// <c>"path:line"</c> string a projection of it, which resolves the Phase A TODO and removes the seven
    /// hand-concatenated location strings the design inventory counted (REQ-DC002-57).
    /// </summary>
    /// <remarks>
    /// None of Analyzer, CreatedAt or Site is an input to any id formula (ADR-003, ADR-016 D4, AC-75d), so
    /// populating them cannot move a relationship or graph identifier.
    /// </remarks>
    /// <param name="sourceId">Tail-end node id.</param>
    /// <param name="targetId">Head-end node id.</param>
    /// <param name="type">Relationship kind.</param>
    /// <param name="confidence">Evidence strength (ADR-004 vocabulary).</param>
    /// <param name="evidence">Why the edge exists.</param>
    /// <param name="site">Structured source region; null when the fact has no file (e.g. the synthetic
    /// <c>_repo</c> project), in which case <c>Location</c> stays absent as before.</param>
    /// <param name="confidenceScore">Explicit score for heuristic edges, else derived from confidence.</param>
    private void AddEdge(
        string sourceId,
        string targetId,
        EdgeType type,
        Confidence confidence,
        string evidence,
        SourceLocation? site,
        double? confidenceScore = null)
    {
        if (sourceId == targetId || !_edgeKeys.Add((sourceId, targetId, type)))
        {
            return;
        }

        _graph.AddEdge(new GraphEdge
        {
            SourceId = sourceId,
            TargetId = targetId,
            Type = type,
            Confidence = confidence,
            ConfidenceScore = confidenceScore ?? (confidence == Confidence.Inferred ? CallConfidenceScore : 1.0),
            Evidence = evidence,
            // ADR-011 D2: Site is the single writer; Location is derived from it, so the two can never
            // disagree and no call site concatenates a path and a line again.
            Location = GraphSites.LocationOf(site),
            Analyzer = AnalyzerId,
            CreatedAt = _edgeCreatedAt,
            Site = site,
        });
    }
}

/// <summary>
/// Stage 5 with the stage-4 output supplied by its caller (design §2.4, ADR-009 D2). Declared
/// separately from <see cref="IGraphAssembler"/> rather than added to it: §2.2 freezes
/// <c>Assemble(files, projects, solutions, identity, ct)</c> as the public stage-5 contract, and
/// threading a <see cref="RelationshipExtractResult"/> through it would widen that contract for every
/// implementer to serve one composition root. The orchestrator type-tests for this seam and falls back
/// to the frozen method for any other assembler, which still extracts inline (design line 1099).
/// </summary>
internal interface IRelationshipAwareAssembler
{
    /// <summary>Assembles a graph from an already-extracted relationship result.
    /// Passing the result is what makes the pipeline single-pass: the edges in the graph are provably
    /// the candidates AC-59b was asserted over, not a second extraction of the same sources.</summary>
    /// <param name="files">Stage-3 outputs.</param>
    /// <param name="projects">Stage-2 project metadata.</param>
    /// <param name="solutions">Parsed solution files.</param>
    /// <param name="identity">Repository identity.</param>
    /// <param name="relationships">Stage-4 result to apply, or null to extract inline.</param>
    /// <param name="builtAtUtc">Build timestamp for <see cref="GraphEdge.CreatedAt"/>, when the orchestrator
    /// has one; null keeps whatever the caller staged.</param>
    /// <param name="ct">Cancellation token.</param>
    ICodeGraph AssembleWithRelationships(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        RelationshipExtractResult? relationships,
        DateTime? builtAtUtc = null,
        CancellationToken ct = default);
}
