using Ace.Core.Discovery;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Parsing;
using Ace.Core.Services;

namespace Ace.Core.Tests.Services;

/// <summary>
/// RCA R3 (design §4.3): an integrity rejection at normalisation must surface as a <b>typed degraded
/// outcome</b>, never as the pre-DC-002 <c>catch (GraphIntegrityException) { return (null, null); }</c>
/// that let <c>GetStatusAsync</c> report <c>Indexed = true</c> for a graph that was never written.
/// </summary>
/// <remarks>
/// <para>
/// <b>Reconciled from ACE-DC-001 (N-2).</b> These tests drove the defensive branch through the then-private
/// <c>AttachSnapshot</c> helper <c>AceEngineFacade.BuildSnapshotSafely(ICodeGraph, GraphMetadata, ILogger)</c>.
/// Phase B moves normalisation into pipeline stage 6 (design §5.1 step 5), so that helper no longer exists —
/// keeping it would be a second, dead normalisation path, which the task forbids. The same guarantee is now
/// asserted one level up, against the seams that actually produce it:
/// <see cref="GraphExtractor.OnGraphRejected"/> (the raw graph survives, NFR-10),
/// <see cref="AceEngineFacade.RejectionFrom"/> (the reason survives) and the facade's status/build surfaces
/// (the degradation survives). The fake graph below is unchanged: a shape no analyzer produces, reachable
/// only through the seam.
/// </para>
/// </remarks>
public sealed class AceEngineFacadeSnapshotTests : IDisposable
{
    private readonly string _repo = TestPaths.CreateTempCopyOfSampleRepo();

    public void Dispose() => TestPaths.DeleteDirectoryQuietly(_repo);

    // ------------------------------------------------------------ reason preservation

    [Fact]
    public void RejectionFrom_GraphIntegrityException_KeepsReasonAndOffenders()
    {
        var exception = new GraphIntegrityException("Graph contains 2 edge(s) referencing unknown nodes.")
        {
            OffendingRelationships = ["rel_aaaa", "rel_bbbb"],
        };

        var rejection = AceEngineFacade.RejectionFrom(exception, graphIdAttempted: "g_deadbeefcafebabe");

        // The defect was that this information died with the catch block.
        Assert.Equal(ExtractionDiagnosticCategory.ExtractionFailure, rejection.Category);
        Assert.Contains("2 edge(s)", rejection.Reason, StringComparison.Ordinal);
        Assert.Contains("rel_aaaa", rejection.Reason, StringComparison.Ordinal);
        Assert.Contains("rel_bbbb", rejection.Reason, StringComparison.Ordinal);
        Assert.Equal("g_deadbeefcafebabe", rejection.GraphIdAttempted);

        var diagnostic = rejection.ToDiagnostic();
        Assert.Equal("error", diagnostic.Severity);
        Assert.Equal("persist", diagnostic.Stage);
        Assert.Equal(ExtractionDiagnosticCategory.ExtractionFailure, diagnostic.Category);
    }

    [Fact]
    public void RejectionFrom_Null_throws()
        => Assert.Throws<ArgumentNullException>(() => AceEngineFacade.RejectionFrom(null!));

    // --------------------------------------------------------- end-to-end degraded state

    [Fact]
    public async Task BuildGraph_IntegrityRejection_ReportsTypedDegradationAndPersistsNothing()
    {
        var facade = new AceEngineFacade(graphAssembler: new DanglingEdgeAssembler());
        var graphPath = Path.Combine(_repo, ".ace", "graph.json");

        var info = await facade.BuildGraphAsync(_repo);

        // "built" vs "built and saved": the field R3 was filed against.
        Assert.False(info.Persisted);
        Assert.False(File.Exists(graphPath));

        // AC-75c: Indexed keeps its DC-001 meaning, so the degradation must be carried by the NEW fields.
        var status = await facade.GetStatusAsync(_repo);
        Assert.True(status.Indexed);
        Assert.False(status.Healthy);
        Assert.StartsWith("graph rejected: ", status.DegradedReason, StringComparison.Ordinal);
        Assert.Contains("referencing unknown nodes", status.DegradedReason, StringComparison.Ordinal);
        Assert.Null(status.GraphId);
        Assert.True(status.DiagnosticCounts["extractionFailures"] >= 1,
            $"expected the rejection in the ledger, got {status.DiagnosticCounts["extractionFailures"]}");

        // DC2-C9: a diagnostic never becomes a failed file.
        Assert.Empty(status.FailedFiles);
    }

    [Fact]
    public async Task BuildGraph_IntegrityRejection_DiagnosticsSurfaceCarriesTheRejection()
    {
        var facade = new AceEngineFacade(graphAssembler: new DanglingEdgeAssembler());

        await facade.BuildGraphAsync(_repo);
        var report = await facade.GetGraphDiagnosticsAsync(_repo);

        Assert.True(report.Found);
        Assert.NotNull(report.Rejection);
        Assert.Equal(ExtractionDiagnosticCategory.ExtractionFailure, report.Rejection!.Category);
        Assert.Contains(report.Diagnostics, d => d.Category == ExtractionDiagnosticCategory.ExtractionFailure);
    }

    [Fact]
    public async Task BuildGraph_IntegrityRejection_LegacyEngineQueriesStillWork()
    {
        // NFR-10: the raw ICodeGraph is still served while the snapshot is refused — the pipeline hands it
        // back through GraphExtractor.OnGraphRejected precisely so this keeps being true.
        var facade = new AceEngineFacade(graphAssembler: new DanglingEdgeAssembler());
        await facade.BuildGraphAsync(_repo);

        var results = await facade.SearchCodeAsync(_repo, "Alpha");
        Assert.NotEmpty(results);

        // The snapshot-bound query surface is the one that is unavailable, and it fails typed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => facade.GetGraphAsync(_repo));
    }

    [Fact]
    public async Task BuildGraph_PipelineSucceeds_SnapshotIsPersistedAndHealthy()
    {
        // The complement of the tests above: with the production composition, a build both persists and
        // reports its completeness, and the rejection field stays null (no false degradation).
        var facade = new AceEngineFacade();
        var graphPath = Path.Combine(_repo, ".ace", "graph.json");

        var info = await facade.BuildGraphAsync(_repo);

        Assert.True(info.Persisted);
        Assert.True(File.Exists(graphPath));
        Assert.NotNull(info.Completeness);
        Assert.NotEmpty(info.StageDurations);

        var status = await facade.GetStatusAsync(_repo);
        Assert.NotNull(status.Completeness);
        Assert.Equal(info.Completeness!.IsComplete, status.Completeness.IsComplete);
        Assert.Equal(status.Healthy, status.Completeness.IsComplete);
        Assert.Null((await facade.GetGraphDiagnosticsAsync(_repo)).Rejection);
    }

    // --------------------------------------------------------------------- fixtures

    /// <summary>
    /// Stage-5 assembler that returns a graph the referential-integrity gate must reject. Only reachable
    /// through the seam: <c>GraphBuilder</c> prunes candidates with unknown endpoints before normalisation
    /// (design §5.2), so the production assembler cannot emit this shape.
    /// </summary>
    private sealed class DanglingEdgeAssembler : IGraphAssembler
    {
        public ICodeGraph Assemble(
            IReadOnlyList<AnalyzedFile> files,
            IReadOnlyList<CsprojInfo> projects,
            IReadOnlyList<SlnInfo> solutions,
            RepositoryIdentity identity,
            CancellationToken ct = default)
            => new DanglingEdgeGraph();
    }

    /// <summary>
    /// Fake <see cref="ICodeGraph"/> seam (mirrors the fixture-graph pattern used by the persistence tests):
    /// one node plus one edge whose target is absent.
    /// </summary>
    private sealed class DanglingEdgeGraph : ICodeGraph
    {
        public const string NodeId = "P1:N.Alpha";

        private const string MissingTargetId = "P1:N.Missing";

        private readonly InMemoryCodeGraph _inner = new();

        public DanglingEdgeGraph()
        {
            _inner.AddNode(new GraphNode { Id = NodeId, Type = NodeType.Class, Name = "Alpha", Project = "P1" });
            _inner.AddEdge(new GraphEdge
            {
                SourceId = NodeId,
                TargetId = MissingTargetId,
                Type = EdgeType.References,
                Confidence = Confidence.Observed,
            });
        }

        public void AddNode(GraphNode node) => _inner.AddNode(node);

        public void AddEdge(GraphEdge edge) => _inner.AddEdge(edge);

        public bool TryGetNode(string id, out GraphNode? node) => _inner.TryGetNode(id, out node);

        public GraphNode GetNode(string id) => _inner.GetNode(id);

        public IReadOnlyCollection<GraphNode> GetNodes() => _inner.GetNodes();

        public IReadOnlyCollection<GraphEdge> GetEdges() => _inner.GetEdges();

        public IReadOnlyList<GraphNode> GetNeighbors(
            string nodeId,
            IReadOnlyCollection<EdgeType>? edgeTypes = null,
            EdgeDirection direction = EdgeDirection.Both)
            => _inner.GetNeighbors(nodeId, edgeTypes, direction);

        public IReadOnlyList<GraphNode> FindNodesByName(string query) => _inner.FindNodesByName(query);

        public IReadOnlyDictionary<string, int> TransitiveClosure(
            IEnumerable<string> seedIds,
            IReadOnlyCollection<EdgeType>? edgeTypes = null,
            EdgeDirection direction = EdgeDirection.Outgoing,
            int maxDepth = 3,
            int maxVisits = 10_000)
            => _inner.TransitiveClosure(seedIds, edgeTypes, direction, maxDepth, maxVisits);
    }
}
