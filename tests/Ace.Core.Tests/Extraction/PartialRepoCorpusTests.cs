using Ace.Core.Models;
using Ace.Core.Services;
using Xunit;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// DEF-003 / F-4 regression corpus (REQ-DC002-59, AC-59b) over the committed <c>PartialRepo</c> fixture.
/// </summary>
/// <remarks>
/// <para>
/// The code review raised a latent concern: <c>CSharpRelationshipExtractor</c> indexes declarations by
/// <c>{relativePath}|{simpleName}</c>, and four relationship handlers <c>return</c>/<c>continue</c> when
/// that lookup misses. The worry was that a <b>partial</b> or <b>nested</b> cross-file declaration site
/// would fall through that guard and be dropped without a candidate, a diagnostic or a
/// <c>_candidateSiteCount</c> increment — a silent drop, the one thing the confirmed-edges ledger forbids.
/// </para>
/// <para>
/// The reviewers recorded "no reproducer" and declined a speculative fix that could perturb the tested
/// AC-59b ledger. This corpus is the "partial-class corpus first" that finding demanded: it turns the
/// speculation into a locked, executed invariant. Each half of a <c>partial</c> class declares the type in
/// its own file, and a nested type is registered by the walker in the file that declares it, so every
/// site's containing type is present in the index and its edge is emitted rather than dropped.
/// </para>
/// <para>
/// Expectations were authored from the fixture source (which declaration line each site is on) and then
/// reconciled against a real production-path build, never copied out of a generated graph (ADR-015 D3).
/// </para>
/// </remarks>
public sealed class PartialRepoCorpusTests
{
    private const string P = "Acme.Partial:Acme.Partial.";

    /// <summary>The complete authored relationship set for PartialRepo — three cross-scope creation sites.</summary>
    private static EdgeFact[] AuthoredRelationships() =>
    [
        // src/Acme.Partial/Session.cs:14 — partial half one
        new(EdgeType.Calls, P + "Session#Open", P + "Ledger", "object-creation", "src/Acme.Partial/Session.cs:14"),
        // src/Acme.Partial/Session.Details.cs:14 — partial half two, declared in a DIFFERENT file (the DEF-003 probe)
        new(EdgeType.Calls, P + "Session#Close", P + "Ledger", "object-creation", "src/Acme.Partial/Session.Details.cs:14"),
        // src/Acme.Partial/Container.cs:16 — a site inside a NESTED type (the other half of DEF-003)
        new(EdgeType.Calls, P + "Node#Link", P + "Ledger", "object-creation", "src/Acme.Partial/Container.cs:16"),
    ];

    // ─── DEF-003 core: neither a cross-file partial nor a nested site is silently dropped ────────

    [Fact]
    public async Task PartialRepo_CrossFilePartialAndNestedSites_AreNotSilentlyDropped()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("PartialRepo");

        var facts = build.RelationshipFacts;

        // The secondary partial file's site (Close) resolves against the same type node as the primary
        // file's site (Open); if the declaration index were keyed to a single owning file, Close would be
        // absent here.
        Assert.True(facts.Any(EdgeFactOf("Session#Open")), "Session#Open edge missing (partial half one)");
        Assert.True(facts.Any(EdgeFactOf("Session#Close")), "Session#Close edge missing (cross-file partial half two — the DEF-003 probe)");
        Assert.True(facts.Any(EdgeFactOf("Node#Link")), "Node#Link edge missing (nested type)");

        // Nothing was hidden behind a drop: the build is provably complete, so a missing edge is a real
        // missing edge, not a site swallowed by the guard.
        var c = build.Info.Completeness;
        Assert.NotNull(c);
        Assert.True(c!.IsComplete, $"expected a complete build, got: {c}");
        Assert.Equal(0, c.UnresolvedSymbols);
        Assert.Equal(0, c.ExtractionFailures);
        Assert.Equal(0, c.IncompleteSemanticAnalysis);
        Assert.Empty(build.Report.Diagnostics);
        Assert.True(build.Status.Healthy, $"degraded: {build.Status.DegradedReason}");
    }

    // ─── AC-81a style: the authored set is exact, in both directions ──────────────────────────────

    [Fact]
    public async Task PartialRepo_RelationshipEdges_AreExactlyTheAuthoredSet()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("PartialRepo");

        var expected = AuthoredRelationships().ToHashSet();
        var actual = build.RelationshipFacts.ToHashSet();

        var missing = expected.Except(actual).OrderBy(e => e.SourceId, StringComparer.Ordinal).ToList();
        var unexpected = actual.Except(expected).OrderBy(e => e.SourceId, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, $"expected relationships are absent:{Environment.NewLine}" +
            string.Join(Environment.NewLine, missing.Select(m => $"  {m.Relationship} {m.SourceId} -> {m.TargetId} [{m.Evidence} @{m.Location}]")));
        Assert.True(unexpected.Count == 0, $"unexpected relationships were produced:{Environment.NewLine}" +
            string.Join(Environment.NewLine, unexpected.Select(u => $"  {u.Relationship} {u.SourceId} -> {u.TargetId} [{u.Evidence} @{u.Location}]")));
    }

    // ─── Negative control: the invariant assertion is not vacuous ─────────────────────────────────

    /// <summary>
    /// Proves the "edge present" check above could actually fail: the DEF-003 predicate must discriminate
    /// — matching exactly one real edge per site and zero for a member that never appears — so the
    /// "not silently dropped" assertion cannot pass vacuously. Guards the DEF-003 assertion against tautology.
    /// </summary>
    [Fact]
    public async Task PartialRepo_ComparisonFailsOnAFabricatedEdge()
    {
        using var harness = new FixtureHarness();
        var build = await harness.BuildAsync("PartialRepo");

        var facts = build.RelationshipFacts;

        // The predicate the invariant test relies on is genuinely discriminative, not always-true.
        Assert.Equal(1, facts.Count(EdgeFactOf("Session#Open")));
        Assert.Equal(1, facts.Count(EdgeFactOf("Session#Close")));
        Assert.Equal(1, facts.Count(EdgeFactOf("Node#Link")));
        Assert.Equal(0, facts.Count(EdgeFactOf("Session#Ghost")));

        var fabricated = new EdgeFact(EdgeType.Calls, P + "Session#Ghost", P + "Ledger", "object-creation", "src/Acme.Partial/Session.cs:99");
        Assert.DoesNotContain(fabricated, facts.ToHashSet());

        var withFabrication = AuthoredRelationships().Append(fabricated).ToHashSet();
        Assert.NotEmpty(withFabrication.Except(facts.ToHashSet()));
    }

    /// <summary>Projects a <see cref="EdgeFact"/> shape keyed only on the source member (for Contains).</summary>
    private static Func<EdgeFact, bool> EdgeFactOf(string sourceMember) => fact =>
        fact.Relationship == EdgeType.Calls
        && fact.Evidence == "object-creation"
        && fact.SourceId.EndsWith(sourceMember, StringComparison.Ordinal)
        && fact.TargetId.EndsWith("Ledger", StringComparison.Ordinal);
}
