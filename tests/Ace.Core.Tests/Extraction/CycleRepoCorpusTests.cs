using System.Text.Json;
using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Services;
using Xunit;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// The pathological corpus (ADR-015 D2): scenarios <b>8</b> dependency cycles, <b>9</b> missing references,
/// <b>11</b> duplicate symbols, plus the malformed project/solution cases of design §5.3.
/// </summary>
/// <remarks>
/// This root exists because those scenarios must not share a corpus with canonical expectations: a type
/// named twice, a project that is not on disk and an unparseable <c>.sln</c> are precisely what would poison
/// <c>SampleRepo</c>'s readable baseline (AC-80d). The assertions here are mostly <i>negative</i> — the point
/// is not "the cycle was found" but "nothing was invented, nothing was dropped silently, and every failure
/// became data instead of an exception" (DC2-C4, AC-46, AC-60a, AC-59b).
/// </remarks>
public sealed class CycleRepoCorpusTests
{
    /// <summary>
    /// The complete authored relationship set. Every other name written in this corpus is ambiguous,
    /// external or unresolvable and must appear as a diagnostic instead of an edge.
    /// </summary>
    private static EdgeFact[] AuthoredRelationships() =>
    [
        // src/LibA/LibA.csproj: <ProjectReference Include="..\LibB\LibB.csproj" /> (cycle leg 1)
        new(EdgeType.DependsOn, "LibA", "LibB", "project-reference", "src/LibA/LibA.csproj"),
        // src/LibB/LibB.csproj: <ProjectReference Include="..\LibA\LibA.csproj" /> (cycle leg 2)
        new(EdgeType.DependsOn, "LibB", "LibA", "project-reference", "src/LibB/LibB.csproj"),
        // src/LibA/Alpha.cs:8  private Beta? _beta;
        new(EdgeType.References, "LibA:LibA.Alpha", "LibB:LibB.Beta", "field-type", "src/LibA/Alpha.cs:8"),
        // src/LibB/Beta.cs:11  private Alpha _alpha;
        new(EdgeType.References, "LibB:LibB.Beta", "LibA:LibA.Alpha", "field-type", "src/LibB/Beta.cs:11"),
        // src/LibB/Beta.cs:18  _alpha.Run();  (Run is unambiguous, unlike Handle)
        new(EdgeType.Calls, "LibB:LibB.Beta#Touch", "LibA:LibA.Alpha#Run", "invocation", "src/LibB/Beta.cs:18"),
    ];

    private const string DupA = "LibA:LibA.Shared.Dup";
    private const string DupB = "LibB:LibB.Other.Dup";

    // ─── scenario 8: cycles are represented, not collapsed or guessed ──────────────────────────

    [Fact]
    public async Task CycleRepo_RelationshipEdges_AreExactlyTheAuthoredSet()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        var expected = AuthoredRelationships().ToHashSet();
        var actual = build.RelationshipFacts.ToHashSet();

        Assert.True(expected.SetEquals(actual),
            $"cycle corpus drifted.{Environment.NewLine}missing:{Environment.NewLine}" +
            string.Join(Environment.NewLine, expected.Except(actual).Select(Describe)) +
            Environment.NewLine + "unexpected:" + Environment.NewLine +
            string.Join(Environment.NewLine, actual.Except(expected).Select(Describe)));

        // Both cycle legs survive as data (the graph is cyclic by construction; nothing prunes it).
        Assert.Contains(build.Relationships, e => e.Relationship == EdgeType.DependsOn && e.SourceId == "LibA" && e.TargetId == "LibB");
        Assert.Contains(build.Relationships, e => e.Relationship == EdgeType.DependsOn && e.SourceId == "LibB" && e.TargetId == "LibA");
    }

    [Fact]
    public async Task CycleRepo_TypeCycleIsBidirectional_AndTraversalTerminates()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        var graph = build.Graph;
        Assert.Contains(graph.Edges, e => e.SourceId == "LibA:LibA.Alpha" && e.TargetId == "LibB:LibB.Beta");
        Assert.Contains(graph.Edges, e => e.SourceId == "LibB:LibB.Beta" && e.TargetId == "LibA:LibA.Alpha");

        // A cyclic corpus must not hang or blow the stack in the query engines that walk it.
        var impacted = await build.Facade.AnalyzeImpactAsync(build.Root, ["src/LibA/Alpha.cs"]);
        Assert.NotNull(impacted);
        var paths = await build.Facade.FindRelationshipPathAsync(
            build.Root, "LibA:LibA.Alpha", "LibB:LibB.Beta");
        Assert.True(paths.Found);
        Assert.Contains("LibA:LibA.Alpha", paths.NodeIds);
        Assert.Contains("LibB:LibB.Beta", paths.NodeIds);
    }

    // ─── scenario 11: duplicate symbols are ambiguity, never a first match ──────────────────────

    [Fact]
    public async Task CycleRepo_DuplicateSymbols_ProduceDiagnosticsAndNoEdges()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        // Both declarations survive as distinct nodes (ids are namespace-qualified, ADR-010 D2).
        var ids = build.Graph.Nodes.Select(n => n.Id).ToList();
        Assert.Contains(DupA, ids);
        Assert.Contains(DupB, ids);
        Assert.Equal(2, build.NodesOf(NodeType.Class).Count(n => n.Id.EndsWith(".Dup", StringComparison.Ordinal)));

        var unresolved = build.Diagnostics(ExtractionDiagnosticCategory.UnresolvedSymbol);
        foreach (var site in new[]
        {
            ("src/LibA/Amber.cs", 8, "Dup"),      // base type, ambiguous
            ("src/LibB/Beta.cs", 13, "Dup"),      // field type, ambiguous
            ("src/LibB/Gamma.cs", 10, "Dup"),     // field type, ambiguous
            ("src/LibB/Gamma.cs", 14, "Dup"),     // constructor parameter, ambiguous
            ("src/LibB/Gamma.cs", 16, "Dup"),     // field assignment, ambiguous
            ("src/LibB/Widget.cs", 18, "Dup"),     // property type, ambiguous
            ("src/LibB/DupTests.cs", 14, "Dup"),  // TESTS subject, ambiguous
        })
        {
            Assert.Contains(unresolved, d =>
                d.RelativePath == site.Item1 && d.Line == site.Item2 && d.Symbol == site.Item3 &&
                d.Category == ExtractionDiagnosticCategory.UnresolvedSymbol && d.Severity == "warning");
        }

        // AC-60a / DC2-C4: an ambiguous site yields NO edge. Not one relationship edge may touch either Dup.
        Assert.DoesNotContain(build.Relationships, e => e.SourceId.StartsWith(DupA, StringComparison.Ordinal) ||
            e.TargetId == DupA || e.SourceId.StartsWith(DupB, StringComparison.Ordinal) || e.TargetId == DupB);
        Assert.DoesNotContain(build.Relationships, e => e.Relationship == EdgeType.Inherits);
        Assert.DoesNotContain(build.Relationships, e => e.Relationship == EdgeType.Tests);
    }

    [Fact]
    public async Task CycleRepo_OverloadAmbiguity_IsReportedRatherThanFirstMatched()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        // Two same-arity overloads collide on the member id, so the second is re-keyed (AC-35b): the
        // collision id itself is the proof that no "ids[0]" shortcut folded them together.
        var memberIds = build.Graph.Nodes.Select(n => n.Id).ToList();
        Assert.Contains("LibA:LibA.Alpha#Handle", memberIds);
        Assert.Contains("LibA:LibA.Alpha#Handle#2", memberIds);

        var handle = build.Diagnostics(ExtractionDiagnosticCategory.UnresolvedSymbol)
            .Single(d => d.RelativePath == "src/LibA/Alpha.cs");
        Assert.Equal(25, handle.Line);
        Assert.Equal("Handle", handle.Symbol);
        Assert.Contains("2 overloads of arity 1", handle.Message, StringComparison.Ordinal);

        // src/LibA/Alpha.cs:25 calls Handle(1). Tier 1 cannot pick an overload, so no CALLS edge exists —
        // pre-DC-002 this is exactly where pool[0] silently bound the call to the first declaration.
        Assert.DoesNotContain(build.Relationships, e =>
            e.Relationship == EdgeType.Calls && e.SourceId == "LibA:LibA.Alpha#Run");
    }

    // ─── scenario 9 + §5.3: missing / malformed project metadata is data, not a throw ───────────

    [Fact]
    public async Task CycleRepo_MissingProjectReferences_DiagnoseWithoutInventingNodes()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        var missing = build.Diagnostics(ExtractionDiagnosticCategory.MissingProjectReference);
        Assert.Equal(3, missing.Count);
        Assert.Equal(3, build.Status.DiagnosticCounts["missingProjectReferences"]);

        // (a) A dangling <ProjectReference> to a project discovery never found (the old GraphBuilder case).
        Assert.Contains(missing, d => d.RelativePath == "src/LibA/LibA.csproj" && d.Symbol == "LibC" &&
            d.Stage == "relationships" && d.Message.Contains("did not find", StringComparison.Ordinal));
        // (b) A .sln entry naming a .csproj that does not exist (ADR-013 D3).
        Assert.Contains(missing, d => d.RelativePath == "CycleRepo.sln" && d.Symbol == "Ghost" &&
            d.Stage == "assemble" && d.Message.Contains("did not discover", StringComparison.Ordinal));
        // (c) A malformed .sln line (§5.3: a diagnostic, never a throw).
        Assert.Contains(missing, d => d.RelativePath == "broken/Broken.sln" &&
            d.Message.Contains("Unparseable Project declaration at line 2", StringComparison.Ordinal));

        // Discovery is authoritative: no node and no edge for what was not found.
        var ids = build.Graph.Nodes.Select(n => n.Id).ToList();
        Assert.DoesNotContain("LibC", ids);
        Assert.DoesNotContain("Ghost", ids);
        Assert.DoesNotContain(build.Relationships, e => e.TargetId is "LibC" or "Ghost");

        // The unparseable solution is still a node, and the malformed project file is its own category.
        Assert.Contains("sln:Broken", ids);
        var orphan = build.Diagnostics(ExtractionDiagnosticCategory.UnsupportedSyntax).Single();
        Assert.Equal("src/Orphan/Orphan.csproj", orphan.RelativePath);
        Assert.Equal("projects", orphan.Stage);
        Assert.Equal("error", orphan.Severity);
    }

    [Fact]
    public async Task CycleRepo_MalformedSolutionAndProject_DoNotAbortTheRun()
    {
        using var harness = new FixtureHarness();
        // The contract of §5.3: an unreadable/malformed build manifest degrades one fact, not the build.
        var build = await harness.BuildAsync("CycleRepo");

        Assert.True(build.Report.Found);
        Assert.True(build.Info.NodeCount > 0);
        Assert.Equal(8, build.Info.Completeness!.FilesDiscovered);
        Assert.Equal(8, build.Info.Completeness.FilesAnalyzed);
        Assert.Equal(0, build.Info.Completeness.ExtractionFailures);
        Assert.Equal(0, build.Status.DiagnosticCounts["extractionFailures"]);
    }

    // ─── AC-46: an external base is a depth limit, not an invented implements edge ──────────────

    [Fact]
    public async Task CycleRepo_ExternalBaseType_IsDepthLimitNotEdge()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        var depth = Assert.Single(build.Diagnostics(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis));
        Assert.Equal("src/LibB/Widget.cs", depth.RelativePath);
        Assert.Equal(8, depth.Line);
        Assert.Equal("IComparable", depth.Symbol);
        Assert.Equal("info", depth.Severity);

        Assert.DoesNotContain(build.Relationships, e => e.SourceId == "LibB:LibB.Widget");
        Assert.DoesNotContain(build.Graph.Nodes.Select(n => n.Id), id => id.Contains("IComparable", StringComparison.Ordinal));

        // The non-gating category keeps IsComplete's meaning intact: IncompleteSemanticAnalysis alone does
        // not make a build incomplete (ADR-012 D3), the unresolved/unsupported/missing counts do.
        Assert.Equal(1, build.Info.Completeness!.IncompleteSemanticAnalysis);
        Assert.False(build.Info.Completeness.IsComplete);
        Assert.True(build.Info.Completeness.UnsupportedSyntax > 0 || build.Info.Completeness.UnresolvedSymbols > 0);
    }

    // ─── RCA R3/R4 surface: a degraded build says so ────────────────────────────────────────────

    [Fact]
    public async Task CycleRepo_IsReportedDegradedWithExactCounts_NotSilentlyHealthy()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("CycleRepo");

        Assert.False(build.Status.Healthy);
        Assert.NotNull(build.Status.DegradedReason);
        Assert.StartsWith("analysis incomplete:", build.Status.DegradedReason, StringComparison.Ordinal);
        Assert.Contains("unresolvedSymbols=8", build.Status.DegradedReason, StringComparison.Ordinal);
        Assert.Contains("missingProjectReferences=3", build.Status.DegradedReason, StringComparison.Ordinal);
        Assert.Contains("unsupportedSyntax=1", build.Status.DegradedReason, StringComparison.Ordinal);
        Assert.Empty(build.Status.FailedFiles);   // an unreadable file is a skip; a malformed one is a diagnostic

        // Indexed (the DC-001 claim) stays true: "an index exists" and "the graph is sound" are different
        // assertions (AC-75c), which is why Healthy had to be additive.
        Assert.True(build.Status.Indexed);

        // Exact counts, not sample lengths (ADR-012 D6).
        Assert.Equal(8, build.Status.DiagnosticCounts["unresolvedSymbols"]);
        Assert.Equal(3, build.Status.DiagnosticCounts["missingProjectReferences"]);
        Assert.Equal(1, build.Status.DiagnosticCounts["unsupportedSyntax"]);
        Assert.False(build.Report.Truncated);

        // Completeness and diagnostics are persisted, so a later process can detect the partial build.
        var path = Path.Combine(build.Root, ".ace", "graph.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var meta = doc.RootElement.GetProperty("metadata");
        Assert.True(meta.TryGetProperty("completeness", out var completeness));
        Assert.False(completeness.GetProperty("isComplete").GetBoolean());
        Assert.True(meta.TryGetProperty("diagnostics", out var diagnostics));
        Assert.Equal(13, diagnostics.GetArrayLength());   // 8 unresolved + 3 missing-reference + 1 syntax + 1 depth
        Assert.False(meta.TryGetProperty("failedFiles", out _), "diagnostics never populate failedFiles (DC2-C9)");
    }

    private static string Describe(EdgeFact fact) =>
        $"  {fact.Relationship} {fact.SourceId} -> {fact.TargetId} [{fact.Evidence} @{fact.Location}]";
}
