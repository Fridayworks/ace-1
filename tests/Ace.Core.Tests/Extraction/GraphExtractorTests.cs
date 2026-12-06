using Ace.Core.Configuration;
using Ace.Core.Discovery;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Indexing;
using Ace.Core.Models;
using Ace.Core.Parsing;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// Unit tests for the extraction orchestrator (ACE-DC-002 task item 1, design §2.4, REQ-DC002-13).
/// </summary>
/// <remarks>
/// Every collaborator is a hand-built stub, so the whole pipeline is driven with no build and no disk
/// except for the content reader seam (design §2.5). The behaviours under test are the two §2.4
/// guarantees: <b>stage accounting in data-dependency order</b> and <b>failure containment</b> (a stage
/// exception becomes an <see cref="ExtractionDiagnosticCategory.ExtractionFailure"/> plus an incomplete
/// run, never a propagated throw — RCA R3).
/// </remarks>
public sealed class GraphExtractorTests
{
    private const string Root = "/repo";
    private const string WidgetFile = "Demo/Widget.cs";
    private const string ConsumerFile = "Demo/Consumer.cs";

    private static readonly DateTime Pinned = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly RepositoryIdentity Identity = RepositoryIdentity.Create(Root, "rev-orch");

    // ------------------------------------------------------------- stage collaborators

    private sealed class ProjectStub : IProjectExtractor
    {
        private readonly bool _throwing;
        public List<string> Log { get; }
        public IReadOnlyList<CsprojInfo> Projects { get; init; } = [];
        public IReadOnlyList<SlnInfo> Solutions { get; init; } = [];

        public ProjectStub(List<string> log, bool throwing = false)
        {
            Log = log;
            _throwing = throwing;
        }

        public IReadOnlyList<CsprojInfo> ExtractProjects(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default)
        {
            Log.Add("projects");
            return _throwing ? throw Boom() : Projects;
        }

        public IReadOnlyList<SlnInfo> ExtractSolutions(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default)
        {
            Log.Add("solutions");
            return _throwing ? throw Boom() : Solutions;
        }
    }

    private sealed class SymbolStub : ISymbolExtractor
    {
        private readonly bool _throwing;
        private readonly Func<string, FileAnalysis>? _produce;
        public List<string> Log { get; }
        public List<string> Analyzed { get; } = [];

        public SymbolStub(List<string> log, bool throwing = false, Func<string, FileAnalysis>? produce = null)
        {
            Log = log;
            _throwing = throwing;
            _produce = produce;
        }

        public string Language => "C#";

        public string Version => "stub/1.0";

        public bool CanHandle(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

        public Task<FileAnalysis> AnalyzeAsync(string path, string content, CancellationToken cancellationToken = default)
        {
            Log.Add("symbols");
            Analyzed.Add(path);
            if (_throwing)
            {
                throw Boom();
            }

            return Task.FromResult(_produce?.Invoke(path) ?? SingleTypeAnalysis(path));
        }
    }

    private sealed class RelationshipStub : IRelationshipExtractor
    {
        private readonly bool _throwing;
        public List<string> Log { get; }
        public IResolutionContext? SeenResolution { get; private set; }
        public IReadOnlyList<AnalyzedFile>? SeenFiles { get; private set; }
        public RelationshipExtractResult Result { get; init; } = new([], [], 0);

        public RelationshipStub(List<string> log, bool throwing = false)
        {
            Log = log;
            _throwing = throwing;
        }

        public string Language => "C#";

        public RelationshipExtractResult Extract(
            IReadOnlyList<AnalyzedFile> files,
            IReadOnlyList<CsprojInfo> projects,
            IResolutionContext resolution,
            CancellationToken ct = default)
        {
            Log.Add("relationships");
            SeenFiles = files;
            SeenResolution = resolution;
            return _throwing ? throw Boom() : Result;
        }
    }

    private sealed class AssemblerStub : IGraphAssembler
    {
        private readonly bool _throwing;
        public List<string> Log { get; }
        public IReadOnlyList<SlnInfo>? SeenSolutions { get; private set; }
        public RepositoryIdentity? SeenIdentity { get; private set; }
        public int NodeCount { get; init; } = 2;

        public AssemblerStub(List<string> log, bool throwing = false)
        {
            Log = log;
            _throwing = throwing;
        }

        public ICodeGraph Assemble(
            IReadOnlyList<AnalyzedFile> files,
            IReadOnlyList<CsprojInfo> projects,
            IReadOnlyList<SlnInfo> solutions,
            RepositoryIdentity identity,
            CancellationToken ct = default)
        {
            Log.Add("assemble");
            SeenSolutions = solutions;
            SeenIdentity = identity;
            if (_throwing)
            {
                throw Boom();
            }

            var graph = new InMemoryCodeGraph();
            for (var i = 0; i < NodeCount; i++)
            {
                graph.AddNode(new GraphNode { Id = $"Demo:N{i}", Type = NodeType.Class, Name = $"N{i}" });
            }

            return graph;
        }
    }

    private sealed class NormalizerStub : IGraphNormalizer
    {
        private readonly bool _throwing;
        public List<string> Log { get; }
        public GraphBuildRequest? SeenRequest { get; private set; }

        public NormalizerStub(List<string> log, bool throwing = false)
        {
            Log = log;
            _throwing = throwing;
        }

        public RelationshipGraph Normalize(ICodeGraph graph, GraphBuildRequest request)
        {
            Log.Add("normalize");
            SeenRequest = request;
            if (_throwing)
            {
                throw Boom();
            }

            return RelationshipGraph.Create(graph, request);
        }
    }

    private static InvalidOperationException Boom() => new("stage exploded");

    private static FileAnalysis SingleTypeAnalysis(string path) => new()
    {
        FilePath = path,
        Language = "C#",
        Types = [new TypeInfo { Name = "Widget", Kind = TypeKind.Class, Namespace = "Demo" }],
    };

    private static DiscoveryResult Discovered(params string[] paths) => new()
    {
        RootPath = Root,
        Files = paths
            .Select(p => new DiscoveredFile(p, Root + "/" + p, FileCategory.Source))
            .ToList(),
        Context = new RepositoryContext { RepositoryPath = Root, SourceFileCount = paths.Length },
    };

    private readonly record struct Rig(
        List<string> Log,
        ProjectStub Projects,
        SymbolStub Symbols,
        RelationshipStub Relationships,
        AssemblerStub Assembler,
        NormalizerStub Normalizer,
        GraphExtractor Extractor);

    private static Rig Build(
        DiscoveryResult discovered,
        Func<DiscoveredFile, string?>? readContent = null,
        Func<string, FileAnalysis>? produce = null,
        ExtractionOptions? options = null,
        bool throwProjects = false,
        bool throwSymbols = false,
        bool throwRelationships = false,
        bool throwAssembler = false,
        bool throwNormalizer = false)
    {
        var log = new List<string>();
        var projects = new ProjectStub(log, throwProjects);
        var symbols = new SymbolStub(log, throwSymbols, produce);
        var relationships = new RelationshipStub(log, throwRelationships);
        var assembler = new AssemblerStub(log, throwAssembler);
        var normalizer = new NormalizerStub(log, throwNormalizer);
        var extractor = new GraphExtractor(projects, symbols, relationships, assembler, normalizer,
            options ?? ExtractionOptions.Default)
        {
            ReadContent = readContent ?? (_ => "class Widget { }"),
            BuiltAtClock = () => Pinned,
        };

        return new Rig(log, projects, symbols, relationships, assembler, normalizer, extractor);
    }

    // ------------------------------------------------------------- stage accounting

    [Fact]
    public async Task StageOrder_IsTheSixDeclaredLabelsInDataDependencyOrder()
    {
        Assert.Equal(
            ["projects", "symbols", "resolution", "relationships", "assemble", "normalize"],
            GraphExtractor.StageOrder);

        var rig = Build(Discovered(WidgetFile));
        var result = await rig.Extractor.RunAsync(Discovered(WidgetFile), Identity);

        Assert.Equal(GraphExtractor.StageOrder, result.Stages.Select(s => s.StageName).ToArray());
    }

    [Fact]
    public async Task RunAsync_CallsEachStageOnceAndReportsItsOwnCount()
    {
        var discovered = Discovered(WidgetFile, ConsumerFile);
        var rig = Build(discovered);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Equal(1, rig.Log.Count(l => l == "projects"));
        Assert.Equal(1, rig.Log.Count(l => l == "solutions"));
        Assert.Equal(2, rig.Log.Count(l => l == "symbols"));
        Assert.Equal(1, rig.Log.Count(l => l == "relationships"));
        Assert.Equal(1, rig.Log.Count(l => l == "assemble"));
        Assert.Equal(1, rig.Log.Count(l => l == "normalize"));

        // Per-stage output counts, i.e. what a status surface renders (REQ-DC002-13).
        Assert.Equal(0, Stage(result, "projects").ItemsProduced);   // stub returns no projects
        Assert.Equal(2, Stage(result, "symbols").ItemsProduced);
        Assert.Equal(1, Stage(result, "resolution").ItemsProduced); // both files declare Demo.Widget
        Assert.Equal(2, Stage(result, "assemble").ItemsProduced);   // stub graph nodes
        Assert.Equal(0, Stage(result, "normalize").ItemsProduced);  // stub graph has no edges
    }

    private static ExtractionStageResult Stage(ExtractionRunResult result, string name)
        => result.Stages.Single(s => s.StageName == name);

    [Fact]
    public async Task RunAsync_HandsStageFourTheStageThreeFiveResolverAndStageThreeOutput()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        // Stage 3.5's product is the repository symbol table, handed to stage 4 as the resolver seam.
        Assert.IsType<RepositorySymbolTable>(rig.Relationships.SeenResolution);
        Assert.Single(rig.Relationships.SeenFiles!);
        Assert.Equal(WidgetFile, rig.Relationships.SeenFiles![0].RelativePath);
        Assert.Empty(result.Diagnostics);
        Assert.True(result.Completeness.IsComplete);
    }

    // ------------------------------------------------------------- failure containment (R3)

    [Fact]
    public async Task ProjectStageThrow_IsContainedIntoAnExtractionFailureAndAnIncompleteRun()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered, throwProjects: true);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        var failure = Assert.Single(result.Diagnostics,
            d => d.Category == ExtractionDiagnosticCategory.ExtractionFailure);
        Assert.Equal("projects", failure.Stage);
        Assert.Equal("error", failure.Severity);
        Assert.Contains("InvalidOperationException", failure.Message);
        Assert.Equal(1, result.Completeness.ExtractionFailures);
        Assert.False(result.Completeness.IsComplete);
        Assert.Equal(0, Stage(result, "projects").ItemsProduced);
        Assert.Equal(1, Stage(result, "projects").DiagnosticCount);
    }

    [Fact]
    public async Task SymbolStageThrow_SkipsEveryCandidateFileButStillReturnsAGraph()
    {
        var discovered = Discovered(WidgetFile, ConsumerFile);
        var rig = Build(discovered, throwSymbols: true);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Equal(2, result.Completeness.FilesSkipped);
        Assert.Equal(2, result.Completeness.ExtractionFailures);
        Assert.Equal(0, result.Completeness.FilesAnalyzed);
        Assert.False(result.Completeness.IsComplete);
        Assert.Equal(2, Stage(result, "symbols").ItemsSkipped);
        Assert.NotNull(result.Graph); // contained, not propagated
    }

    [Fact]
    public async Task AssemblerThrow_IsContainedToAnEmptyGraphRatherThanAPropagatedException()
    {
        // Design §2.4 bullet 2 covers stage 5 exactly like stages 2-4.
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered, throwAssembler: true);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Empty(result.Graph.Nodes);
        var failure = Assert.Single(result.Diagnostics,
            d => d.Category == ExtractionDiagnosticCategory.ExtractionFailure);
        Assert.Equal("assemble", failure.Stage);
        Assert.False(result.Completeness.IsComplete);
        Assert.Equal(1, Stage(result, "assemble").DiagnosticCount);
    }

    [Fact]
    public async Task NormalizerThrow_FallsBackToTheShippedDefaultNormalisationAndReportsFailure()
    {
        // Design §2.4 bullet 2 + §2.5 row 6: a broken seam degrades to the shipped normalisation.
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered, throwNormalizer: true);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.NotNull(result.Graph);
        var failure = Assert.Single(result.Diagnostics,
            d => d.Category == ExtractionDiagnosticCategory.ExtractionFailure);
        Assert.Equal("normalize", failure.Stage);
        Assert.False(result.Completeness.IsComplete);
        Assert.Equal(1, result.Completeness.ExtractionFailures);
        Assert.Equal(RepositoryIndex.CurrentAnalyzerVersion, result.Graph.Metadata.AnalyzerVersion);
        // The returned result must report the failure it contained, not the pre-stage-6 view.
        Assert.False(result.Graph.Metadata.Completeness!.IsComplete);
        Assert.Equal(1, result.Graph.Metadata.Completeness.ExtractionFailures);
    }

    [Fact]
    public async Task NoStageThrowEscapes_WhateverTheStage()
    {
        var discovered = Discovered(WidgetFile);

        foreach (var which in new[] { "projects", "symbols", "relationships", "assemble", "normalize" })
        {
            var rig = Build(discovered,
                throwProjects: which == "projects",
                throwSymbols: which == "symbols",
                throwRelationships: which == "relationships",
                throwAssembler: which == "assemble",
                throwNormalizer: which == "normalize");

            var result = await rig.Extractor.RunAsync(discovered, Identity);

            Assert.NotNull(result);
            Assert.Contains(result.Diagnostics, d => d.Stage == which &&
                d.Category == ExtractionDiagnosticCategory.ExtractionFailure);
            Assert.False(result.Completeness.IsComplete);
        }
    }

    [Fact]
    public async Task Cancellation_IsPropagatedNotContained()
    {
        // A cancel is not a data error (design §2.4): it must surface, not become a diagnostic.
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await rig.Extractor.RunAsync(discovered, Identity, cts.Token));
    }

    // ------------------------------------------------------------- skip / parse / cap accounting

    [Fact]
    public async Task UnreadableFile_IsCountedAsSkippedNeverAsAFailure()
    {
        var discovered = Discovered(WidgetFile, ConsumerFile);
        var rig = Build(discovered, readContent: f => f.RelativePath == ConsumerFile ? null : "class Widget { }");

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Equal(1, result.Completeness.FilesSkipped);
        Assert.Equal(1, result.Completeness.FilesAnalyzed);
        Assert.Equal(0, result.Completeness.ExtractionFailures);
        Assert.Empty(result.Diagnostics);
        Assert.False(result.Completeness.IsComplete); // a skip alone is an incomplete analysis
        Assert.Equal(1, Stage(result, "symbols").ItemsSkipped);
    }

    [Fact]
    public async Task ParseErrorBecomesUnsupportedSyntaxCarryingLineAndColumn()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered, produce: path => new FileAnalysis
        {
            FilePath = path,
            Language = "C#",
            Diagnostics = [new ParseDiagnostic("CS1002", "; expected", 7, "error", 12)],
        });

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ExtractionDiagnosticCategory.UnsupportedSyntax, diagnostic.Category);
        Assert.Equal("symbols", diagnostic.Stage);
        Assert.Equal(WidgetFile, diagnostic.RelativePath);
        Assert.Equal(7, diagnostic.Line);
        Assert.Equal(12, diagnostic.Column); // ADR-011 D4: the column the parser already had
        Assert.Equal(1, result.Completeness.UnsupportedSyntax);
        Assert.False(result.Completeness.IsComplete);
    }

    [Fact]
    public async Task WarningsAreNotReportedAsUnsupportedSyntax()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered, produce: path => new FileAnalysis
        {
            FilePath = path,
            Language = "C#",
            Diagnostics = [new ParseDiagnostic("CS0168", "unused variable", 3, "warning", 4)],
        });

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Empty(result.Diagnostics);
        Assert.Equal(0, result.Completeness.UnsupportedSyntax);
        Assert.True(result.Completeness.IsComplete);
    }

    [Fact]
    public async Task DiagnosticsAreCappedPerCategoryWhileCountsStayExact()
    {
        // ADR-012 D6 / design §4.6 line "Exact counts always; ≤200 sampled entries per category".
        var discovered = Discovered(WidgetFile, ConsumerFile);
        var rig = Build(discovered,
            readContent: _ => "x",
            produce: path => new FileAnalysis
            {
                FilePath = path,
                Language = "C#",
                Diagnostics =
                [
                    new ParseDiagnostic("CS1002", "a", 1, "error", 1),
                    new ParseDiagnostic("CS1002", "b", 2, "error", 1),
                    new ParseDiagnostic("CS1002", "c", 3, "error", 1),
                ],
            },
            options: new ExtractionOptions(MaxDiagnosticsPersisted: 2));

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Equal(6, result.Completeness.UnsupportedSyntax); // 3 per file × 2 files, exact
        Assert.Equal(2, result.Diagnostics.Count(d => d.Category == ExtractionDiagnosticCategory.UnsupportedSyntax));
        Assert.True(result.Completeness.DiagnosticsTruncated);
        Assert.False(result.Completeness.IsComplete);
    }

    [Fact]
    public async Task NonPositiveDiagnosticCapStillKeepsOneSamplePerCategory()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered,
            produce: path => new FileAnalysis
            {
                FilePath = path,
                Language = "C#",
                Diagnostics =
                [
                    new ParseDiagnostic("CS1002", "a", 1, "error", 1),
                    new ParseDiagnostic("CS1002", "b", 2, "error", 1),
                ],
            },
            options: new ExtractionOptions(MaxDiagnosticsPersisted: 0));

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Single(result.Diagnostics);
        Assert.Equal(2, result.Completeness.UnsupportedSyntax);
    }

    [Fact]
    public async Task RelationshipCandidatesAndTheirDiagnosticsAreHonoured()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered);
        var result0 = await rig.Extractor.RunAsync(discovered, Identity);
        Assert.Equal(0, Stage(result0, "relationships").ItemsProduced);

        // Stage 4 is invoked through the seam and its output is accounted for, even though Phase B owns
        // injecting the candidates into stage 5 (task contract boundary).
        var log = new List<string>();
        var relationships = new RelationshipStub(log)
        {
            Result = new RelationshipExtractResult(
                [
                    new RelationshipCandidate("Demo:N0", "Demo:N1", EdgeType.Calls, Confidence.Observed, 1.0, "invocation", null, null),
                    new RelationshipCandidate("Demo:N1", "Demo:N0", EdgeType.Calls, Confidence.Observed, 1.0, "invocation", null, "unresolved receiver"),
                ],
                [new ExtractionDiagnostic(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", "relationships",
                    WidgetFile, 4, 8, "receiver type unknown", "Widget", 1)],
                CandidateSiteCount: 2),
        };
        var extractor = new GraphExtractor(
            new ProjectStub(log), new SymbolStub(log), relationships,
            new AssemblerStub(log), new NormalizerStub(log), ExtractionOptions.Default)
        {
            ReadContent = _ => "class Widget { }",
            BuiltAtClock = () => Pinned,
        };

        var result = await extractor.RunAsync(discovered, Identity);

        Assert.Equal(2, Stage(result, "relationships").ItemsProduced);
        Assert.Equal(1, Stage(result, "relationships").DiagnosticCount);
        Assert.Equal(1, result.Completeness.UnresolvedSymbols);
        Assert.False(result.Completeness.IsComplete);
    }

    // ------------------------------------------------------------- identity & determinism

    [Fact]
    public async Task BuiltAtClockFeedsTheSnapshotAndNeverTheWallClock()
    {
        var discovered = Discovered(WidgetFile);
        var rig = Build(discovered);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Equal(Pinned, result.Graph.Metadata.BuiltAtUtc);
        Assert.Equal(Pinned, rig.Normalizer.SeenRequest!.BuiltAtUtc);
        Assert.Equal("rev-orch", rig.Normalizer.SeenRequest.RepositoryRevision);
        Assert.Equal(Root, rig.Normalizer.SeenRequest.RepositoryRoot);
    }

    [Fact]
    public async Task TwoIdenticalRuns_ProduceTheSameGraphIdAndNodeIds()
    {
        var discovered = Discovered(WidgetFile, ConsumerFile);

        var first = await Build(discovered).Extractor.RunAsync(discovered, Identity);
        var second = await Build(discovered).Extractor.RunAsync(discovered, Identity);

        Assert.Equal(first.Graph.GraphId, second.Graph.GraphId);
        Assert.Equal(
            first.Graph.Nodes.Select(n => n.Id).Order(StringComparer.Ordinal),
            second.Graph.Nodes.Select(n => n.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task CompletenessAndDiagnosticsNeverMoveTheGraphId()
    {
        // AC-75d (ADR-016 D4): the identity inputs are node ids + rel ids only, so a run that reports
        // more findings still addresses the same graph.
        var discovered = Discovered(WidgetFile);
        var clean = await Build(discovered).Extractor.RunAsync(discovered, Identity);

        var dirty = await Build(discovered, produce: path => new FileAnalysis
        {
            FilePath = path,
            Language = "C#",
            Diagnostics = [new ParseDiagnostic("CS1002", "; expected", 7, "error", 12)],
        }).Extractor.RunAsync(discovered, Identity);

        Assert.NotEmpty(dirty.Diagnostics);
        Assert.Equal(clean.Graph.GraphId, dirty.Graph.GraphId);
    }

    // ------------------------------------------------------------- configuration plumbing

    [Fact]
    public void ExtractionOptions_DefaultsReproduceTodaysBehaviour()
    {
        var options = ExtractionOptions.Default;

        // ADR-008 D2 gate decision for Phase A: the shipped default stays the today-equivalent tier.
        Assert.Equal(SemanticDepthMode.SyntaxOnly, options.SemanticDepth);
        Assert.Equal(MemberInclusionMode.Public, options.MemberInclusion);
        Assert.True(options.RetryIncomplete);
        Assert.Equal(200, options.MaxDiagnosticsPersisted);
        Assert.Equal(2_000, options.Tier2MaxFiles);
        Assert.Equal(64L * 1024 * 1024, options.Tier2MaxSourceBytes);
        Assert.Equal(string.Empty, options.ReferenceAssemblyPath);
    }

    [Fact]
    public void ExtractionOptions_ProjectEveryFieldFromAceOptions()
    {
        var ace = new AceOptions
        {
            SemanticDepth = SemanticDepthMode.InRepo,
            RetryIncomplete = false,
            MemberInclusion = MemberInclusionMode.All,
            MaxDiagnosticsPersisted = 17,
            Tier2MaxFiles = 41,
            Tier2MaxSourceBytes = 4096,
            ReferenceAssemblyPath = "/refs",
        };

        var projected = ExtractionOptions.From(ace);

        Assert.Equal(new ExtractionOptions(
            SemanticDepthMode.InRepo, false, MemberInclusionMode.All, 17, 41, 4096, "/refs"), projected);
        Assert.Equal(ace.SemanticDepth, projected.SemanticDepth);
        Assert.Equal(ace.ReferenceAssemblyPath, projected.ReferenceAssemblyPath);
    }

    [Fact]
    public async Task RunAsync_RejectsNullDiscoveryAndNullIdentity()
    {
        var rig = Build(Discovered());

        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await rig.Extractor.RunAsync(null!, Identity));
        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await rig.Extractor.RunAsync(Discovered(), null!));
    }

    [Fact]
    public async Task RunAsync_WithNoAnalyzableFiles_YieldsAnEmptyButWellFormedRun()
    {
        var discovered = Discovered("docs/readme.md");
        var rig = Build(discovered);

        var result = await rig.Extractor.RunAsync(discovered, Identity);

        Assert.Empty(rig.Symbols.Analyzed);
        Assert.Equal(0, result.Completeness.FilesDiscovered);
        Assert.Equal(0, result.Completeness.FilesAnalyzed);
        Assert.Equal(2, Stage(result, "assemble").ItemsProduced); // the stub graph is what stage 5 returned
        Assert.True(result.Completeness.IsComplete);
        Assert.Null(result.ChangeSummary);
    }
}
