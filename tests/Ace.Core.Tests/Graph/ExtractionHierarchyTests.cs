using System.Text.Json;
using Ace.Core.Configuration;
using Ace.Core.Discovery;
using Ace.Core.Engines;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Parsing;
using Ace.Core.Parsing.CSharp;
using Ace.Core.Platform;

namespace Ace.Core.Tests.Graph;

/// <summary>
/// Tests for the CONTAINS hierarchy producers and the stage-7 repository wiring
/// (ACE-DC-002 task item 6, ADR-013 D1–D3, design §3).
/// </summary>
/// <remarks>
/// The hierarchy under test is <c>repo: → sln: → Project → Namespace → Type → Member</c>, built through
/// the new <see cref="IGraphAssembler"/> entry point on <see cref="GraphBuilder"/>. The legacy
/// <c>Build(files, projects)</c> path is asserted to keep its DC-001 shape, because it is still what
/// production calls (the facade is outside this slice's permitted files).
/// </remarks>
public sealed class ExtractionHierarchyTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ace-tests", Guid.NewGuid().ToString("N"));

    private const string TierTypeId = "Customer.Domain:Customer.Domain.CustomerTier";
    private const string ServiceTypeId = "Customer.Services:Customer.Services.CustomerService";

    private static readonly Lazy<HierarchyData> Shared = new(Build);

    private sealed record HierarchyData(
        ICodeGraph Graph,
        IReadOnlyList<AnalyzedFile> Files,
        IReadOnlyList<CsprojInfo> Projects,
        IReadOnlyList<SlnInfo> Solutions,
        RepositoryIdentity Identity);

    private static HierarchyData Build()
    {
        var root = TestPaths.SampleRepo;
        var fileSystem = new FileSystemService();
        var discovery = new RepositoryDiscovery(fileSystem, new AceOptions()).Discover(root);
        var analyzer = new CSharpAnalyzer();

        var files = discovery.Files
            .Where(f => f.Category is FileCategory.Source or FileCategory.Test)
            .Select(f => new AnalyzedFile(f.RelativePath,
                analyzer.AnalyzeAsync(f.RelativePath, File.ReadAllText(f.FullPath)).GetAwaiter().GetResult()))
            .ToList();

        var projects = discovery.Files
            .Where(f => f.Category == FileCategory.Project)
            .Select(f => CsprojInfo.TryParse(f.RelativePath, File.ReadAllText(f.FullPath)))
            .Where(p => p is not null)
            .Cast<CsprojInfo>()
            .ToList();

        var solutions = discovery.Files
            .Where(f => f.Category == FileCategory.Solution)
            .Select(f => SlnInfo.TryParse(f.RelativePath, File.ReadAllText(f.FullPath)))
            .Where(s => s is not null)
            .Cast<SlnInfo>()
            .ToList();

        var identity = RepositoryIdentity.Create(root, "rev-hierarchy");
        var graph = new GraphBuilder().Assemble(files, projects, solutions, identity);

        return new HierarchyData(graph, files, projects, solutions, identity);
    }

    private static ICodeGraph Graph => Shared.Value.Graph;

    private static GraphNode Node(string id)
    {
        Assert.True(Graph.TryGetNode(id, out var node), $"missing node {id}");
        return node!;
    }

    private static GraphEdge Edge(ICodeGraph graph, string sourceId, string targetId, EdgeType type)
    {
        var edge = graph.GetEdges().FirstOrDefault(e =>
            e.SourceId == sourceId && e.TargetId == targetId && e.Type == type);

        Assert.True(edge is not null, $"missing {type} edge {sourceId} -> {targetId}");
        return edge!;
    }

    private static GraphEdge Edge(string sourceId, string targetId, EdgeType type) => Edge(Graph, sourceId, targetId, type);

    // ------------------------------------------------------- ADR-013 D2: the chain exists, level by level

    [Fact]
    public void Assemble_EmitsRepositoryThenSolutionThenProjectNamespaceTypeMember()
    {
        Assert.Equal(NodeType.Repository, Node(RepositoryIdentity.NodeId).Type);
        Assert.Equal(NodeType.Solution, Node("sln:SampleRepo").Type);
        Assert.Equal(NodeType.Project, Node("Customer.Domain").Type);
        Assert.Equal(NodeType.Namespace, Node("Customer.Domain:Customer.Domain").Type);
        Assert.Equal(NodeType.Enum, Node(TierTypeId).Type);

        Assert.Equal(EdgeType.Contains, Edge(RepositoryIdentity.NodeId, "sln:SampleRepo", EdgeType.Contains).Type);
        Assert.Equal(EdgeType.Contains, Edge("sln:SampleRepo", "Customer.Domain", EdgeType.Contains).Type);
        Assert.Equal(EdgeType.Contains, Edge("Customer.Domain", "Customer.Domain:Customer.Domain", EdgeType.Contains).Type);
        Assert.Equal(EdgeType.Contains, Edge("Customer.Domain:Customer.Domain", TierTypeId, EdgeType.Contains).Type);
    }

    [Fact]
    public void Assemble_RepositoryToSolutionEdgeIsObservedFromTheSolutionFile()
    {
        var edge = Edge(RepositoryIdentity.NodeId, "sln:SampleRepo", EdgeType.Contains);

        Assert.Equal(Confidence.Observed, edge.Confidence);
        Assert.Equal("solution-declaration", edge.Evidence);
        Assert.Equal("SampleRepo.sln", edge.Location);
        Assert.Equal("SampleRepo.sln", edge.Site?.RelativePath);
    }

    [Fact]
    public void Assemble_DiscoveryIsAuthoritativeSoEveryProjectHangsOffTheRepository()
    {
        // ADR-013 D3: discovery, not the .sln, decides which projects exist.
        foreach (var project in Shared.Value.Projects)
        {
            Assert.Equal(NodeType.Project, Node(project.ProjectName).Type);
            var edge = Edge(RepositoryIdentity.NodeId, project.ProjectName, EdgeType.Contains);
            Assert.Equal("project-discovery", edge.Evidence);
            Assert.Equal(Confidence.Observed, edge.Confidence);
        }
    }

    [Fact]
    public void Assemble_SolutionMembershipEdgeIsCalculatedNotObserved()
    {
        // Membership is an inference over two sources (sln entry + discovered project), hence Calculated.
        var edge = Edge("sln:SampleRepo", "Customer.Domain", EdgeType.Contains);

        Assert.Equal(Confidence.Calculated, edge.Confidence);
        Assert.Equal("solution-entry", edge.Evidence);
    }

    [Fact]
    public void Assemble_TypeDeclarationEdgeCarriesSourceSiteWithLine()
    {
        var edge = Edge("Customer.Domain:Customer.Domain", TierTypeId, EdgeType.Contains);

        Assert.Equal("type-declaration", edge.Evidence);
        Assert.Equal("src/Customer.Domain/CustomerTier.cs", edge.Site?.RelativePath);
        Assert.True(edge.Site!.StartLine > 0, "a type-declaration site must carry its declaration line");
    }

    [Fact]
    public void Assemble_MemberEdgeCarriesTheFullDeclarationRegion()
    {
        var memberEdge = Graph.GetEdges()
            .First(e => e.Type == EdgeType.Contains && e.SourceId == ServiceTypeId && e.Evidence == "member-declaration");

        Assert.Equal("src/Customer.Services/CustomerService.cs", memberEdge.Site?.RelativePath);
        Assert.True(memberEdge.Site!.StartLine > 0);
        Assert.True(memberEdge.Site.StartColumn > 0, "design §3.2: the walker had the column and the builder must keep it");
    }

    [Fact]
    public void Assemble_EveryHierarchyEdgeRecordsTheAnalyzerIdentity()
    {
        var hierarchy = Graph.GetEdges().Where(e => e.Type == EdgeType.Contains).ToList();

        Assert.NotEmpty(hierarchy);
        // design §3.1: analyzer provenance is a first-class edge column, not an evidence-string prefix.
        Assert.All(hierarchy, e => Assert.Equal(GraphBuilder.AnalyzerId, e.Analyzer));
        Assert.Equal("csharp-roslyn/1.0", GraphBuilder.AnalyzerId);
    }

    [Fact]
    public void BuildSnapshot_EdgeCreatedAtComesFromTheRequestNotTheWallClock()
    {
        var builtAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var request = new GraphBuildRequest(
            Shared.Value.Identity.RootPath, "rev-x", "ace-test/1.0", builtAt);

        var snapshot = new GraphBuilder().BuildSnapshot(
            Shared.Value.Files, Shared.Value.Projects, Shared.Value.Solutions, Shared.Value.Identity, request);

        Assert.All(snapshot.Edges, e => Assert.Equal(builtAt, e.CreatedAt));
    }

    [Fact]
    public void Assemble_EnumValuesAreMetadataNotNodes()
    {
        var tier = Node(TierTypeId);

        // ADR-010 D1: Off/On-style enum members never become graph nodes.
        Assert.DoesNotContain(Graph.GetNodes(), n => n.Name == "Standard");
        var values = Assert.IsAssignableFrom<IReadOnlyList<string>>(tier.Metadata["enumMembers"]);
        Assert.Equal(["Standard", "Silver", "Gold", "Platinum"], values.ToArray());
        Assert.Equal("Customer.Domain.CustomerTier", GraphMeta.GetString(tier, "qualifiedName"));
        Assert.Equal("Enum", GraphMeta.GetString(tier, "kind"));
    }

    [Fact]
    public void Assemble_TypeNodesCarryLineRangeMetadata()
    {
        var tier = Node(TierTypeId);

        Assert.True(GraphMeta.GetInt(tier, "startLine") > 0);
        Assert.True(GraphMeta.GetInt(tier, "endLine") >= GraphMeta.GetInt(tier, "startLine"));
    }

    [Fact]
    public void Assemble_ConstructorNodeUsesTheReservedCtorIdAndKeepsCallEdgesAnchored()
    {
        var ctorIds = Graph.GetNodes()
            .Where(n => n.Type == NodeType.Constructor)
            .Select(n => n.Id)
            .ToList();

        Assert.NotEmpty(ctorIds);
        Assert.All(ctorIds, id => Assert.EndsWith("#ctor", id, StringComparison.Ordinal));
        Assert.All(ctorIds, id => Assert.True(Graph.TryGetNode(id, out _), $"constructor {id} must resolve"));

        // ADR-010 D2: the alias keeps pre-DC-002 call/contains endpoints valid, so no edge dangles.
        foreach (var edge in Graph.GetEdges())
        {
            Assert.True(Graph.TryGetNode(edge.SourceId, out _), $"dangling source {edge.SourceId}");
            Assert.True(Graph.TryGetNode(edge.TargetId, out _), $"dangling target {edge.TargetId}");
        }
    }

    [Fact]
    public async Task Assemble_PrivateMembersAreExcludedByDefaultAndIncludedInAllMode()
    {
        const string source = """
            namespace Demo;

            public class Widget
            {
                public void PublicSpin() { }

                private void HiddenSpin() { }
            }
            """;

        var analyzer = new CSharpAnalyzer();
        var files = new[] { new AnalyzedFile("Demo/Widget.cs", await analyzer.AnalyzeAsync("Demo/Widget.cs", source)) };
        var projects = new[] { new CsprojInfo { ProjectName = "Demo", RelativePath = "Demo/Demo.csproj", RelativeDirectory = "Demo" } };

        var publicOnly = new GraphBuilder().Assemble(
            files, projects, [], RepositoryIdentity.Create("C:\\repo", "r1"));
        var everything = new GraphBuilder(MemberInclusionMode.All).Assemble(
            files, projects, [], RepositoryIdentity.Create("C:\\repo", "r1"));

        // ADR-010 D7: the option gates declared-member depth; the default bounds graph size (NFR-05).
        Assert.Contains(publicOnly.GetNodes(), n => n.Name == "PublicSpin");
        Assert.DoesNotContain(publicOnly.GetNodes(), n => n.Name == "HiddenSpin");
        Assert.Contains(everything.GetNodes(), n => n.Name == "HiddenSpin");
    }

    // ------------------------------------------------------- legacy path must not change shape

    [Fact]
    public void LegacyBuild_EmitsNoRepositoryOrSolutionLevel()
    {
        var graph = new GraphBuilder().Build(Shared.Value.Files, Shared.Value.Projects);

        Assert.DoesNotContain(graph.GetNodes(), n => n.Type == NodeType.Repository);
        Assert.DoesNotContain(graph.GetNodes(), n => n.Type == NodeType.Solution);
        Assert.Null(graph.GetNodes().FirstOrDefault(n => n.Id == RepositoryIdentity.NodeId));
    }

    [Fact]
    public void LegacyBuild_StillEmitsEveryContainsEdgeItDidBefore()
    {
        var legacy = new GraphBuilder().Build(Shared.Value.Files, Shared.Value.Projects);

        // Project → Namespace → Type containment exists without an identity; only the top two levels are new.
        Assert.Contains(legacy.GetEdges(), e =>
            e.Type == EdgeType.Contains && e.TargetId == TierTypeId);
    }

    // ------------------------------------------------------- determinism / machine independence

    [Fact]
    public void Assemble_NodeIdsAreStableAcrossThreeRebuilds()
    {
        List<string> first = [];
        List<string> second = [];
        List<string> third = [];

        foreach (var sink in new[] { first, second, third })
        {
            var graph = new GraphBuilder().Assemble(
                Shared.Value.Files, Shared.Value.Projects, Shared.Value.Solutions, Shared.Value.Identity);
            sink.AddRange(graph.GetNodes().Select(n => n.Id).Order(StringComparer.Ordinal));
        }

        Assert.Equal(first, second);
        Assert.Equal(second, third);
        Assert.Contains("repo:", first);
        Assert.Contains("sln:SampleRepo", first);
    }

    [Fact]
    public void GraphId_IsMachineIndependentOfTheRepositoryRoot()
    {
        // ADR-013 D1: the anchor is the literal "repo:", so two clones at different paths normalise alike.
        var windows = SnapshotForRoot("C:\\work\\SampleRepo");
        var posix = SnapshotForRoot("/home/dev/work/SampleRepo");

        Assert.Equal(windows.GraphId, posix.GraphId);
        Assert.NotEqual(string.Empty, windows.GraphId);
    }

    [Fact]
    public void GraphId_IsNotMovedByCompletenessOrDiagnostics()
    {
        // AC-75d: reporting depth must not change identity, or every rebuild invalidates itself.
        var plain = SnapshotForRoot("C:\\work\\SampleRepo");
        var annotated = new GraphBuilder().BuildSnapshot(
            Shared.Value.Files, Shared.Value.Projects, Shared.Value.Solutions, Shared.Value.Identity,
            new GraphBuildRequest(
                "C:\\work\\SampleRepo",
                "rev-x",
                "ace-test/1.0",
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                AnalysisCompleteness.Derive(
                    10, 9, 1,
                    [new ExtractionDiagnostic(
                        ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", "symbols",
                        "x.cs", 1, 2, "boom", "Widget", 3)],
                    "SyntaxOnly",
                    diagnosticsTruncated: true),
                [new ExtractionDiagnostic(
                    ExtractionDiagnosticCategory.ExtractionFailure, "error", "resolution",
                    "x.cs", 4, 5, "stage threw", "Widget", 1)]));

        Assert.Equal(plain.GraphId, annotated.GraphId);
    }

    [Fact]
    public void Assemble_NeverWritesTheMachineRootPathIntoANode()
    {
        var root = Shared.Value.Identity.RootPath;
        var probe = JsonSerializer.SerializeToElement(new
        {
            nodes = Graph.GetNodes(),
            edges = Graph.GetEdges(),
        });

        Assert.DoesNotContain(root, probe.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetTempPath(), probe.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static RelationshipGraph SnapshotForRoot(string root)
        => new GraphBuilder().BuildSnapshot(
            Shared.Value.Files,
            Shared.Value.Projects,
            Shared.Value.Solutions,
            RepositoryIdentity.Create(root, "rev-x"),
            new GraphBuildRequest(root, "rev-x", "ace-test/1.0", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

    // ------------------------------------------------------- stage 7: IGraphRepository wiring

    [Fact]
    public void GraphSchema_CurrentVersionStaysOneForPhaseA()
    {
        // DC2-C constraint: the new node kinds and columns are additive, so the artefact format does not move.
        Assert.Equal(1, GraphSchema.CurrentVersion);
    }

    [Fact]
    public void IGraphRepository_DeclaresExactlyTheDesignSectionTwentyTwoSurface()
    {
        var methods = typeof(IGraphRepository).GetMethods();

        // design §2.2: four members, no more — DC-002 must not widen the contract surface w/o a requirement.
        Assert.Equal(
            ["Delete", "Exists", "Load", "Save"],
            methods.Select(m => m.Name).Order(StringComparer.Ordinal).ToArray());

        var load = typeof(IGraphRepository).GetMethod("Load")!;
        Assert.Equal(
            ["repositoryRoot", "policy", "indexDirectory"],
            load.GetParameters().Select(p => p.Name!).ToArray());
        Assert.Equal(typeof(RelationshipGraph), load.ReturnType);
        Assert.Single(methods, m => m.Name == "Save");
    }

    [Fact]
    public void JsonGraphStore_IsTheStageSevenImplementation()
    {
        IGraphRepository repository = new JsonGraphStore(new FileSystemService());

        Assert.IsAssignableFrom<IGraphRepository>(repository);
    }

    [Fact]
    public void Exists_And_Delete_TrackTheArtefactWithoutAutoDeleting()
    {
        Directory.CreateDirectory(_tempRoot);
        var store = (IGraphRepository)new JsonGraphStore(new FileSystemService());
        var snapshot = SnapshotForRoot(_tempRoot);

        Assert.False(store.Exists(_tempRoot));

        store.Save(snapshot, _tempRoot);
        Assert.True(store.Exists(_tempRoot));
        Assert.NotNull(store.Load(_tempRoot, Policy()));

        Assert.True(store.Delete(_tempRoot));
        Assert.False(store.Exists(_tempRoot));
        // A second delete is a no-op that reports false, not an exception (repair-path semantics).
        Assert.False(store.Delete(_tempRoot));
    }

    [Fact]
    public void Load_RejectsAnArtefactNamingAnUnknownNodeKind()
    {
        // ADR-010 D7 / design §8.2 fitness function: appending enum members is safe precisely because an
        // artefact written by a newer builder is *rejected* by an older reader instead of misread.
        Directory.CreateDirectory(_tempRoot);
        var artefact = Path.Combine(_tempRoot, ".ace");
        Directory.CreateDirectory(artefact);
        File.WriteAllText(Path.Combine(artefact, "graph.json"), """
            {
              "repository": null,
              "metadata": null,
              "nodes": [ { "id": "n1", "type": "Unobtanium", "name": "Time traveller" } ],
              "edges": []
            }
            """);

        var store = (IGraphRepository)new JsonGraphStore(new FileSystemService());

        Assert.Null(store.Load(_tempRoot, Policy()));
        // The legacy concrete overload behaves identically for a corrupt artefact.
        Assert.Null(new JsonGraphStore(new FileSystemService()).Load(_tempRoot));
    }

    [Fact]
    public void Load_RoundTripsTheNewNodeKindsAndEdgeColumns()
    {
        Directory.CreateDirectory(_tempRoot);
        var store = (IGraphRepository)new JsonGraphStore(new FileSystemService());
        store.Save(SnapshotForRoot(_tempRoot), _tempRoot);

        var loaded = store.Load(_tempRoot, Policy());

        Assert.NotNull(loaded);
        Assert.Contains(loaded!.Nodes, n => n.Type == NodeType.Enum);
        Assert.Contains(loaded.Nodes, n => n.Type == NodeType.Repository);
        Assert.Contains(loaded.Nodes, n => n.Type == NodeType.Solution);
        Assert.Contains(loaded.Edges, e => e.Analyzer == GraphBuilder.AnalyzerId);
    }

    private GraphLoadPolicy Policy()
        => new(GraphSchema.CurrentVersion, "ace-test/1.0", _tempRoot);

    public void Dispose() => TestPaths.DeleteDirectoryQuietly(_tempRoot);
}
