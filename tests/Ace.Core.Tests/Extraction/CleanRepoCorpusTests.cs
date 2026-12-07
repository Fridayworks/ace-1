using System.Text.Json;
using Ace.Core.Models;
using Ace.Core.Services;
using Xunit;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// AC-75b / AC-81a / AC-81c / AC-81d / ADR-011 / ADR-008 over the <c>CleanRepo</c> corpus (ADR-015 D7).
/// </summary>
/// <remarks>
/// <para>
/// CleanRepo is the one committed corpus that must build with <b>zero</b> diagnostics under Tier 1, which is
/// what makes the bidirectional assertion meaningful: "expected ⊆ actual AND actual ⊆ expected" can only be
/// stated where the author has read every line of the corpus. SampleRepo cannot carry it — it deliberately
/// ships a malformed file (<c>LegacyNotes.cs</c>, REQ-DC002-82) and external BCL/framework names that Tier 1
/// cannot resolve.
/// </para>
/// <para>
/// Every expectation below is hand-authored from the fixture source and cites the declaration or usage site
/// that justifies it (ADR-015 D3, AC-76c). They were authored <i>before</i> reading pipeline output, then
/// reconciled against it; nothing here was copied out of a generated graph.
/// </para>
/// </remarks>
public sealed class CleanRepoCorpusTests
{
    private const string Core = "Acme.Core:Acme.Core.";
    private const string App = "Acme.App:Acme.App.";

    /// <summary>
    /// The complete authored relationship set for CleanRepo. Nothing more is expected, nothing less.
    /// </summary>
    private static EdgeFact[] AuthoredRelationships() =>
    [
        // ── DEPENDS_ON (project + package references, read off the project file) ──────────────
        // src/Acme.App/Acme.App.csproj: <ProjectReference Include="..\Acme.Core\Acme.Core.csproj" />
        new(EdgeType.DependsOn, "Acme.App", "Acme.Core", "project-reference", "src/Acme.App/Acme.App.csproj"),

        // ── INHERITS (base list resolving to an in-repo class) ─────────────────────────────────
        // src/Acme.Core/FastWorker.cs:7  public class FastWorker : WorkerBase, IWorker
        new(EdgeType.Inherits, Core + "FastWorker", Core + "WorkerBase", "base-list", "src/Acme.Core/FastWorker.cs:7"),

        // ── IMPLEMENTS (base list resolving to an in-repo interface) ───────────────────────────
        // src/Acme.Core/FastWorker.cs:7  same declaration, interface side
        new(EdgeType.Implements, Core + "FastWorker", Core + "IWorker", "base-list", "src/Acme.Core/FastWorker.cs:7"),

        // ── REFERENCES (type references from declarations) ─────────────────────────────────────
        // src/Acme.App/Composition.cs:10  public static void Register(IRegistry registry)
        new(EdgeType.References, App + "Composition", App + "IRegistry", "parameter-type", "src/Acme.App/Composition.cs:10"),
        // src/Acme.App/Runner.cs:8  private readonly IWorker _worker;
        new(EdgeType.References, App + "Runner", Core + "IWorker", "field-type", "src/Acme.App/Runner.cs:8"),
        // src/Acme.Core/FastWorker.cs:9  private readonly WorkerBase _inner;
        new(EdgeType.References, Core + "FastWorker", Core + "WorkerBase", "field-type", "src/Acme.Core/FastWorker.cs:9"),
        // src/Acme.Core/JobTicket.cs:7  public JobKind Kind;
        new(EdgeType.References, Core + "JobTicket", Core + "JobKind", "field-type", "src/Acme.Core/JobTicket.cs:7"),
        // src/Acme.Core/WorkerBase.cs:17  public JobTicket Ticket { get; set; }
        new(EdgeType.References, Core + "WorkerBase", Core + "JobTicket", "property-type", "src/Acme.Core/WorkerBase.cs:17"),

        // ── REFERENCES (constructor dependency injection) ──────────────────────────────────────
        // src/Acme.App/Composition.cs:12  registry.AddSingleton(typeof(IWorker), typeof(FastWorker))
        new(EdgeType.References, App + "Composition#Register", Core + "IWorker", "di-registration", "src/Acme.App/Composition.cs:12"),
        new(EdgeType.References, App + "Composition#Register", Core + "FastWorker", "di-registration", "src/Acme.App/Composition.cs:12"),
        // src/Acme.App/Runner.cs:14  _worker = worker;         (ctor body assignment to a field)
        new(EdgeType.References, App + "Runner#ctor", Core + "IWorker", "field-assignment", "src/Acme.App/Runner.cs:14"),
        // src/Acme.Core/FastWorker.cs:15  _inner = inner;
        new(EdgeType.References, Core + "FastWorker#ctor", Core + "WorkerBase", "field-assignment", "src/Acme.Core/FastWorker.cs:15"),

        // ── CALLS (method invocations) ─────────────────────────────────────────────────────────
        // src/Acme.App/Composition.cs:12  registry.AddSingleton(...)
        new(EdgeType.Calls, App + "Composition#Register", App + "IRegistry#AddSingleton", "invocation", "src/Acme.App/Composition.cs:12"),
        // src/Acme.App/Runner.cs:20  _worker.DoWork()
        new(EdgeType.Calls, App + "Runner#Run", Core + "IWorker#DoWork", "invocation", "src/Acme.App/Runner.cs:20"),
        // src/Acme.Core/FastWorker.cs:21  _inner.Begin();  (receiver is a field of in-repo type)
        new(EdgeType.Calls, Core + "FastWorker#DoWork", Core + "WorkerBase#Begin", "invocation", "src/Acme.Core/FastWorker.cs:21"),
        // src/Acme.Core/FastWorker.cs:22  Count();         (implicit this, same-type member)
        new(EdgeType.Calls, Core + "FastWorker#DoWork", Core + "FastWorker#Count", "invocation", "src/Acme.Core/FastWorker.cs:22"),
    ];

    // ─── AC-75b: the clean corpus is provably complete ────────────────────────────────────────

    [Fact]
    public async Task CleanRepo_BuildsCompleteWithZeroDiagnostics()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        var completeness = build.Info.Completeness;
        Assert.NotNull(completeness);
        var c = completeness!;
        Assert.True(c.IsComplete, $"expected a complete build, got: {c}");
        Assert.Equal(0, c.FilesSkipped);
        Assert.Equal(0, c.UnsupportedSyntax);
        Assert.Equal(0, c.UnresolvedSymbols);
        Assert.Equal(0, c.MissingProjectReferences);
        Assert.Equal(0, c.CompilationErrors);
        Assert.Equal(0, c.ExtractionFailures);
        // ADR-012 D5: the non-gating count is zero too — CleanRepo is clean, not merely "clean enough".
        Assert.Equal(0, c.IncompleteSemanticAnalysis);
        Assert.Equal(c.FilesDiscovered, c.FilesAnalyzed);
        Assert.False(c.DiagnosticsTruncated);

        Assert.Empty(build.Report.Diagnostics);
        Assert.True(build.Report.Found);
        Assert.Null(build.Report.Rejection);

        // AC-75a/AC-75c on the status surface.
        Assert.True(build.Status.Healthy, $"expected a healthy build, degraded reason: {build.Status.DegradedReason}");
        Assert.Null(build.Status.DegradedReason);
        Assert.True(build.Status.Indexed);
        Assert.All(build.Status.DiagnosticCounts, pair => Assert.Equal(0, pair.Value));
        Assert.True(build.Info.Persisted);
    }

    // ─── AC-81a / AC-81c: bidirectional, no unexpected edges ──────────────────────────────────

    [Fact]
    public async Task CleanRepo_RelationshipEdges_AreExactlyTheAuthoredSet()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        var expected = AuthoredRelationships().ToHashSet();
        var actual = build.RelationshipFacts.ToHashSet();

        // Both directions, as ADR-015 D3 requires: a missing edge and a spurious edge both fail.
        var missing = expected.Except(actual).OrderBy(e => e.SourceId, StringComparer.Ordinal)
            .ThenBy(e => e.Relationship).ToList();
        var unexpected = actual.Except(expected).OrderBy(e => e.SourceId, StringComparer.Ordinal)
            .ThenBy(e => e.Relationship).ToList();

        Assert.True(missing.Count == 0, $"expected relationships are absent:{Environment.NewLine}" +
            string.Join(Environment.NewLine, missing.Select(m => $"  {m.Relationship} {m.SourceId} -> {m.TargetId} [{m.Evidence} @{m.Location}]")));
        Assert.True(unexpected.Count == 0, $"unexpected relationships were produced:{Environment.NewLine}" +
            string.Join(Environment.NewLine, unexpected.Select(u => $"  {u.Relationship} {u.SourceId} -> {u.TargetId} [{u.Evidence} @{u.Location}]")));

        Assert.Equal(expected.Count, actual.Count);
        // Every family the corpus is meant to prove is present at least once.
        Assert.Contains(EdgeType.Inherits, build.Relationships.Select(e => e.Relationship));
        Assert.Contains(EdgeType.Implements, build.Relationships.Select(e => e.Relationship));
        Assert.Contains(EdgeType.DependsOn, build.Relationships.Select(e => e.Relationship));
        Assert.Contains(EdgeType.References, build.Relationships.Select(e => e.Relationship));
        Assert.Contains(EdgeType.Calls, build.Relationships.Select(e => e.Relationship));
    }

    /// <summary>
    /// AC-81c's negative control: a bidirectional subset assertion is vacuous unless a wrong expectation is
    /// <i>proven</i> to fail. This injects a fabricated edge (a relationship CleanRepo does not contain) and
    /// asserts the same comparison rejects it — without touching production code.
    /// </summary>
    [Fact]
    public async Task CleanRepo_ComparisonFailsOnAFabricatedExpectation()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        var fabricated = new EdgeFact(
            EdgeType.Calls, App + "Runner#Run", Core + "FastWorker#DoWork", "invocation", "src/Acme.App/Runner.cs:20");

        var actual = build.RelationshipFacts.ToHashSet();
        Assert.Contains(actual, e => e.Relationship == EdgeType.Calls);   // sanity: the corpus has CALLS edges
        Assert.DoesNotContain(fabricated, actual);                        // but not this one

        var withFabrication = AuthoredRelationships().Append(fabricated).ToHashSet();
        Assert.NotEqual(withFabrication.Count, actual.Count);
        Assert.NotEmpty(withFabrication.Except(actual));
    }

    // ─── ADR-011 / task item 2: Site is the primary evidence, Location is derived ─────────────

    [Fact]
    public async Task CleanRepo_PersistedRelationshipEdges_CarrySitesWithDerivedLocations()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        var path = Path.Combine(build.Root, ".ace", "graph.json");
        Assert.True(File.Exists(path), "expected the persisted artefact to exist for the site assertion");

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var edges = doc.RootElement.GetProperty("edges").Deserialize<List<GraphEdge>>(AceJson.Options);
        Assert.NotNull(edges);

        var relationship = edges!.Where(e => e.Type != EdgeType.Contains).ToList();
        Assert.NotEmpty(relationship);

        foreach (var edge in relationship)
        {
            var site = edge.Site;
            Assert.NotNull(site);
            Assert.False(string.IsNullOrWhiteSpace(site!.RelativePath), $"{edge.Type} {edge.SourceId} has no site path");
            Assert.False(Path.IsPathRooted(site.RelativePath), $"site path must stay repository-relative: {site.RelativePath}");
            Assert.False(site.RelativePath.Contains('\\'), $"site path must use forward slashes: {site.RelativePath}");
            Assert.True(site.StartLine >= 0, $"1-based line, 0 = unknown ({edge.SourceId} -> {edge.TargetId})");

            // ADR-011 D2: Location is the derived display string of the site, never an independent value.
            var derived = site.StartLine > 0 ? $"{site.RelativePath}:{site.StartLine}" : site.RelativePath;
            Assert.Equal(derived, edge.Location);
        }

        // The TODO that Phase B closes: file-level facts (project references) carry a site with an unknown
        // line rather than a fabricated one, so the derived location degrades to the bare path.
        var projectReference = relationship.Single(e => e.Evidence == "project-reference");
        Assert.Equal(0, projectReference.Site!.StartLine);
        Assert.Equal("src/Acme.App/Acme.App.csproj", projectReference.Location);

        // Every relationship edge also carries the analyzer + creation stamp Phase A wired for nodes
        // (task item 2, "same treatment for relationship edges"), and the stamp is the build's own
        // timestamp — one clock read per run, not a per-edge wall clock (NFR-01).
        var builtAt = doc.RootElement.GetProperty("metadata").GetProperty("builtAtUtc").GetDateTime();
        Assert.All(relationship, e => Assert.False(string.IsNullOrWhiteSpace(e.Analyzer)));
        Assert.All(relationship, e => Assert.NotNull(e.CreatedAt));
        Assert.All(relationship, e => Assert.Equal(builtAt, e.CreatedAt));

        // The snapshot view (the renderer-neutral DTO) exposes the same derived location.
        foreach (var view in build.Relationships)
        {
            Assert.False(string.IsNullOrWhiteSpace(view.Location), $"{view.Relationship} {view.SourceId} lost its location");
            Assert.False(string.IsNullOrWhiteSpace(view.Evidence), $"{view.Relationship} {view.SourceId} lost its evidence");
        }
    }

    // ─── ADR-008 / ADR-001: confidence follows the resolution tier ─────────────────────────────

    [Fact]
    public async Task CleanRepo_ConfidenceFollowsResolutionTier()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        foreach (var edge in build.Relationships)
        {
            var evidence = edge.Evidence ?? string.Empty;
            if (evidence is "invocation" or "object-creation")
            {
                // Receiver/member-name heuristics are Tier-1 inferences: they must say so, and score < 1.
                Assert.Equal(Confidence.Inferred, edge.DiscoveryMethod);
                Assert.True(edge.ConfidenceScore < 1.0, $"{evidence} edge scored {edge.ConfidenceScore}");
                continue;
            }

            // Symbol-table-verified facts are Observed (read off project files) or Calculated (a rule over
            // declarations); neither may be presented as an inference, and neither scores below 1.
            Assert.Equal(1.0, edge.ConfidenceScore);
            Assert.True(
                edge.DiscoveryMethod is Confidence.Observed or Confidence.Calculated,
                $"{evidence} edge was labelled {edge.DiscoveryMethod}, expected Observed/Calculated");

            if (evidence is "project-reference" or "package-reference")
            {
                Assert.Equal(Confidence.Observed, edge.DiscoveryMethod);
            }
            else
            {
                Assert.Equal(Confidence.Calculated, edge.DiscoveryMethod);
            }
        }

        // ADR-008 Tier 1: a corpus whose every written name resolves through the symbol table must produce
        // no name-matched edge at all. The ":name-match" suffix is the surviving-heurism marker; its absence
        // here is the proof that CleanRepo is resolved, not guessed.
        Assert.DoesNotContain(build.Relationships, e => (e.Evidence ?? string.Empty).Contains(":name-match", StringComparison.Ordinal));
    }

    // ─── ADR-015 D5: node kind correctness, not mere presence ──────────────────────────────────

    [Fact]
    public async Task CleanRepo_NodeKinds_AreDerivedFromSyntax()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CleanRepo");

        var kindById = build.Graph.Nodes.ToDictionary(n => n.Id, n => n.Type, StringComparer.Ordinal);

        // src/Acme.Core/JobKind.cs:3 enum → Enum (ADR-010 D1: pre-DC-002 this was Class).
        Assert.Equal(NodeType.Enum, kindById[Core + "JobKind"]);
        // src/Acme.Core/JobTicket.cs:5 struct → Struct.
        Assert.Equal(NodeType.Struct, kindById[Core + "JobTicket"]);
        // src/Acme.Core/IWorker.cs:6 interface → Interface.
        Assert.Equal(NodeType.Interface, kindById[Core + "IWorker"]);
        // src/Acme.Core/WorkerBase.cs:17 property → Property node (Must-level per ADR-015 D5).
        Assert.Equal(NodeType.Property, kindById[Core + "WorkerBase#Ticket"]);
        // Constructors are their own node kind with the #ctor id suffix (ADR-010 D2).
        Assert.Equal(NodeType.Constructor, kindById[App + "Runner#ctor"]);
        Assert.Equal(NodeType.Constructor, kindById[Core + "FastWorker#ctor"]);
        // Hierarchy roots of ADR-013.
        Assert.Equal(NodeType.Repository, kindById["repo:"]);
        Assert.Equal(NodeType.Solution, kindById["sln:CleanRepo"]);
        Assert.Equal(NodeType.Project, kindById["Acme.App"]);
        Assert.Equal(NodeType.Namespace, kindById["Acme.App:Acme.App"]);

        // Enum members are metadata, never nodes (ADR-010 D1).
        Assert.DoesNotContain(kindById.Keys, id => id.Contains("JobKind.High", StringComparison.Ordinal));
        Assert.DoesNotContain(kindById.Keys, id => id.Contains("JobKind.Low", StringComparison.Ordinal));
    }

    // ─── AC-75d: completeness/diagnostics never feed the graph identity ────────────────────────

    [Fact]
    public async Task CleanRepo_GraphIdentity_IsIndependentOfTheDiagnosticsSurface()
    {
        using var harness = new FixtureHarness();
        var root = harness.CopyOf("CleanRepo");

        var first = await FixtureHarness.BuildAtAsync(root, new AceEngineFacade());
        var second = await FixtureHarness.BuildAtAsync(root, new AceEngineFacade());

        Assert.Equal(first.Graph.Metadata.GraphId, second.Graph.Metadata.GraphId);

        // The identity is content-derived and stable across reloads of unchanged sources; the completeness
        // and diagnostics blocks ride alongside it without participating in it (AC-75d).
        var path = Path.Combine(root, ".ace", "graph.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var meta = doc.RootElement.GetProperty("metadata");
        Assert.True(meta.TryGetProperty("completeness", out _), "completeness must persist alongside the id");
        Assert.Equal(first.Graph.Metadata.GraphId, meta.GetProperty("graphId").GetString());
        Assert.Equal(first.Info.Completeness!.IsComplete, second.Info.Completeness!.IsComplete);
    }
}
