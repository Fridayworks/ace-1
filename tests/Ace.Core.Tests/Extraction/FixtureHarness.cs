using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Services;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// Builds a committed fixture corpus through the <b>production</b> path — <see cref="AceEngineFacade"/> →
/// <see cref="GraphExtractor"/> — and hands back everything the Phase B assertions need: the snapshot, the
/// build info (completeness, stage accounting), the diagnostics surface and the status surface.
/// </summary>
/// <remarks>
/// <para>
/// ADR-015 D7: every corpus is copied to a temp directory first, because a build writes
/// <c>.ace/graph.json</c> into the repository root and the tracked fixtures must stay pristine. The
/// harness owns the copies and deletes them on dispose.
/// </para>
/// <para>
/// This is deliberately facade-driven rather than a hand-wired pipeline: AC-81 expectations must describe
/// what the shipped product derives, which is the point of the "no parallel implementations" boundary.
/// </para>
/// </remarks>
internal sealed class FixtureHarness : IDisposable
{
    private readonly List<string> _roots = [];

    /// <summary>A fresh temp copy of a committed corpus; the harness deletes it on dispose.</summary>
    /// <param name="fixtureName">Directory name under <c>tests/TestAssets</c>.</param>
    /// <returns>The temp root path.</returns>
    public string CopyOf(string fixtureName)
    {
        var root = TestPaths.CreateTempCopyOfFixture(fixtureName);
        _roots.Add(root);
        return root;
    }

    /// <summary>Builds a corpus through the facade and returns every observation surface at once.</summary>
    /// <param name="fixtureName">Directory name under <c>tests/TestAssets</c>.</param>
    /// <param name="facade">Optional facade (pass one to observe reuse across calls).</param>
    public async Task<FixtureBuild> BuildAsync(string fixtureName, AceEngineFacade? facade = null)
    {
        var root = CopyOf(fixtureName);
        return await BuildAtAsync(root, facade ?? new AceEngineFacade());
    }

    /// <summary>Builds an already-copied root (used by the tests that observe a second load).</summary>
    /// <param name="root">Repository root.</param>
    /// <param name="facade">Facade instance to drive.</param>
    public static async Task<FixtureBuild> BuildAtAsync(string root, AceEngineFacade facade)
    {
        var info = await facade.BuildGraphAsync(root);
        var graph = await facade.GetGraphAsync(root);
        var report = await facade.GetGraphDiagnosticsAsync(root);
        var status = await facade.GetStatusAsync(root);
        return new FixtureBuild(root, facade, graph, info, report, status);
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            TestPaths.DeleteDirectoryQuietly(root);
        }

        _roots.Clear();
    }
}

/// <summary>One production-path build of a fixture corpus.</summary>
/// <param name="Root">Temp repository root the build ran against.</param>
/// <param name="Facade">The facade that produced it (so a test can re-query the same session).</param>
/// <param name="Graph">The stage-6 snapshot projection.</param>
/// <param name="Info">Build accounting: completeness, stage durations, persisted flag.</param>
/// <param name="Report">Diagnostics surface (capped samples + rejection).</param>
/// <param name="Status">Status surface (healthy / degraded / counts).</param>
internal sealed record FixtureBuild(
    string Root,
    AceEngineFacade Facade,
    GraphSnapshot Graph,
    GraphBuildInfo Info,
    GraphDiagnosticsReport Report,
    AceStatus Status)
{
    /// <summary>Every relationship edge, i.e. the edges Phase B extracts (CONTAINS is structural).</summary>
    public IReadOnlyList<GraphEdgeView> Relationships
        => Graph.Edges.Where(e => e.Relationship != EdgeType.Contains).ToList();

    /// <summary>Relationship edges of one kind.</summary>
    /// <param name="type">The family to filter.</param>
    /// <returns>Matching edges in snapshot order.</returns>
    public IReadOnlyList<GraphEdgeView> With(EdgeType type)
        => Relationships.Where(e => e.Relationship == type).ToList();

    /// <summary>The authored-set projection of every relationship edge.</summary>
    public IReadOnlyCollection<EdgeFact> RelationshipFacts
        => Relationships.Select(EdgeFact.Of).ToList();

    /// <summary>Nodes of a given type, ordered by id (deterministic for assertion messages).</summary>
    /// <param name="type">Node type to select.</param>
    /// <returns>Matching node views.</returns>
    public IReadOnlyList<GraphNodeView> NodesOf(NodeType type)
        => Graph.Nodes.Where(n => n.Type == type).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();

    /// <summary>Diagnostics of one category, in persisted order.</summary>
    /// <param name="category">Category to filter.</param>
    /// <returns>Matching diagnostics.</returns>
    public IReadOnlyList<ExtractionDiagnostic> Diagnostics(ExtractionDiagnosticCategory category)
        => Report.Diagnostics.Where(d => d.Category == category).ToList();
}

/// <summary>
/// The identity of a relationship edge for bidirectional corpus assertions: kind, endpoints, the mechanism
/// string that justifies it and the site it was derived from (ADR-011). Deliberately excludes
/// <c>RelationshipId</c>/<c>ConfidenceScore</c> so a set comparison stays readable; those are asserted
/// separately where a family needs them.
/// </summary>
internal readonly record struct EdgeFact(
    EdgeType Relationship,
    string SourceId,
    string TargetId,
    string Evidence,
    string Location)
{
    /// <summary>Projects a snapshot edge onto its comparable identity.</summary>
    /// <param name="edge">The persisted edge view.</param>
    /// <returns>The fact tuple used by the corpus expectations.</returns>
    public static EdgeFact Of(GraphEdgeView edge) => new(
        edge.Relationship,
        edge.SourceId,
        edge.TargetId,
        edge.Evidence ?? string.Empty,
        edge.Location ?? string.Empty);
}
