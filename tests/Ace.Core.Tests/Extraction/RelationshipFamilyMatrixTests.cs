using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Services;
using Xunit;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// The AC-81a family matrix: one committed-fixture proof per relationship family, each with hand-authored
/// expected edges (the <c>justifiedBy</c> citation is in the call, not inferred from output) and at least one
/// unresolved case that must yield an <see cref="ExtractionDiagnostic"/> instead of an edge.
/// </summary>
/// <remarks>
/// <para>
/// Resolution tiers (ADR-008 D1) as actually produced by the Tier-1 path:
/// </para>
/// <list type="table">
/// <item><description>INHERITS / IMPLEMENTS — <c>base-list</c>, scoped symbol-table → Calculated 1.0</description></item>
/// <item><description>DEPENDS_ON — <c>project-reference</c> / <c>package-reference</c>, read off the file → Observed 1.0</description></item>
/// <item><description>REFERENCES — <c>field-type</c> / <c>property-type</c> / <c>parameter-type</c> / <c>di-registration</c> → Calculated 1.0</description></item>
/// <item><description>CALLS — <c>invocation</c> / <c>object-creation</c>, name+arity match → Inferred 0.6</description></item>
/// <item><description>Constructor dependencies — <c>field-assignment</c> + <c>di-registration</c> → Calculated 1.0</description></item>
/// <item><description>TESTS — <c>naming-convention</c> → Inferred 0.8</description></item>
/// </list>
/// <para>
/// Corpora are built through the facade (production path), never a hand-wired pipeline, so what is asserted
/// here is what ships (task item 3 / AC-81 "committed fixture" requirement).
/// </para>
/// </remarks>
public sealed class RelationshipFamilyMatrixTests
{
    // ═══════════════════════════════════════ 1. INHERITS ═══════════════════════════════════════

    [Fact]
    public async Task Inherits_ResolvedBaseList_EmitsEdgePerFixture()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.Core/FastWorker.cs:7  public class FastWorker : WorkerBase, IWorker
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.Inherits,
            "Acme.Core:Acme.Core.FastWorker", "Acme.Core:Acme.Core.WorkerBase",
            "base-list", "src/Acme.Core/FastWorker.cs:7", Confidence.Calculated, 1.0);

        // justifiedBy: SampleRepo src/Customer.Domain/AuditedCustomerRepository.cs:7
        //              public class AuditedCustomerRepository : InMemoryCustomerRepository
        // (ADR-015 D1 scenario 3: before this fixture SampleRepo had only an EXTERNAL base,
        //  CustomerController.cs:10 : ControllerBase, which Tier 1 cannot resolve.)
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.Inherits,
            "Customer.Domain:Customer.Domain.AuditedCustomerRepository",
            "Customer.Domain:Customer.Domain.InMemoryCustomerRepository",
            "base-list", "src/Customer.Domain/AuditedCustomerRepository.cs:7", Confidence.Calculated, 1.0);
    }

    [Fact]
    public async Task Inherits_AmbiguousBase_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();
        var cycle = await harness.BuildAsync("CycleRepo");

        // justifiedBy: CycleRepo src/LibA/Amber.cs:8  public class Amber : Dup   (Dup declared twice)
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibA/Amber.cs", 8, "Dup");
        AssertNoEdge(cycle, EdgeType.Inherits, "LibA:LibA.Amber");
    }

    // ══════════════════════════════════════ 2. IMPLEMENTS ══════════════════════════════════════

    [Fact]
    public async Task Implements_ResolvedInterfaceList_EmitsEdgePerFixture()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.Core/FastWorker.cs:7 (interface side of the same base list)
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.Implements,
            "Acme.Core:Acme.Core.FastWorker", "Acme.Core:Acme.Core.IWorker",
            "base-list", "src/Acme.Core/FastWorker.cs:7", Confidence.Calculated, 1.0);

        // justifiedBy: SampleRepo src/Customer.Domain/InMemoryCustomerRepository.cs:4
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.Implements,
            "Customer.Domain:Customer.Domain.InMemoryCustomerRepository",
            "Customer.Domain:Customer.Domain.ICustomerRepository",
            "base-list", "src/Customer.Domain/InMemoryCustomerRepository.cs:4", Confidence.Calculated, 1.0);
    }

    [Fact]
    public async Task Implements_ExternalInterface_EmitsDepthDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibB/Widget.cs:8  public class Widget : IComparable<Widget>
        // Tier 1 has no reference assembly, so IComparable is not a repository symbol (AC-46).
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "src/LibB/Widget.cs", 8, "IComparable");
        AssertNoEdge(cycle, EdgeType.Implements, "LibB:LibB.Widget");
    }

    // ═════════════════════════════════════ 3. DEPENDS_ON ═══════════════════════════════════════

    [Fact]
    public async Task DependsOn_ProjectAndPackageReferences_EmitObservedEdges()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.App/Acme.App.csproj <ProjectReference Include="..\Acme.Core\Acme.Core.csproj" />
        // A file-level fact: the site carries a path and no line, so the location is the bare path (ADR-011 D4).
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.DependsOn, "Acme.App", "Acme.Core",
            "project-reference", "src/Acme.App/Acme.App.csproj", Confidence.Observed, 1.0);

        // justifiedBy: SampleRepo tests/Customer.Services.Tests/Customer.Services.Tests.csproj
        //              <PackageReference Include="xunit" ... />
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.DependsOn, "Customer.Services.Tests", "package:xunit",
            "package-reference", "tests/Customer.Services.Tests/Customer.Services.Tests.csproj",
            Confidence.Observed, 1.0);
    }

    [Fact]
    public async Task DependsOn_UndiscoveredProjectReference_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibA/LibA.csproj <ProjectReference Include="..\LibC\LibC.csproj" />
        // ... and src/LibC/LibC.csproj does not exist. No LibC node may be invented (ADR-013 D3).
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.MissingProjectReference, "src/LibA/LibA.csproj", 0, "LibC");
        AssertNoEdge(cycle, EdgeType.DependsOn, "LibA", "LibC");
        Assert.DoesNotContain(cycle.Graph.Nodes.Select(n => n.Id), id => id == "LibC");
    }

    // ═════════════════════════════════════ 4. REFERENCES ═══════════════════════════════════════

    [Fact]
    public async Task References_DeclarationTypes_EmitCalculatedEdges_IncludingGenericArguments()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.App/Composition.cs:10  Register(IRegistry registry)
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.References,
            "Acme.App:Acme.App.Composition", "Acme.App:Acme.App.IRegistry",
            "parameter-type", "src/Acme.App/Composition.cs:10", Confidence.Calculated, 1.0);

        // justifiedBy: SampleRepo src/Customer.Domain/TieredCache.cs:38
        //              private readonly TieredCache<Customer> _cache;
        // ADR-015 D1 scenario 7 (generics): the constructed type is normalised by cutting at '<', so the
        // edge points at TieredCache — the generic DEFINITION, not an invented closed type.
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.References,
            "Customer.Domain:Customer.Domain.LoyaltyCache", "Customer.Domain:Customer.Domain.TieredCache",
            "field-type", "src/Customer.Domain/TieredCache.cs:38", Confidence.Calculated, 1.0);
        Assert.DoesNotContain(sample.Graph.Nodes.Select(n => n.Id), id => id.Contains("<", StringComparison.Ordinal));
    }

    [Fact]
    public async Task References_AmbiguousFieldType_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibB/Beta.cs:13  private Dup _dup;
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/Beta.cs", 13, "Dup");
        AssertNoEdge(cycle, EdgeType.References, "LibB:LibB.Beta", "LibA:LibA.Shared.Dup");
        AssertNoEdge(cycle, EdgeType.References, "LibB:LibB.Beta", "LibB:LibB.Other.Dup");
    }

    // ═══════════════════════════════════════ 5. CALLS ══════════════════════════════════════════

    [Fact]
    public async Task Calls_Invocations_EmitEdgesThroughFieldReceiversAndImplicitThis()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.App/Runner.cs:20  _worker.DoWork()
        // (receiver resolved through the field's declared type, then by name+arity)
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.Calls,
            "Acme.App:Acme.App.Runner#Run", "Acme.Core:Acme.Core.IWorker#DoWork",
            "invocation", "src/Acme.App/Runner.cs:20", Confidence.Inferred, 0.6);

        // justifiedBy: CleanRepo src/Acme.Core/FastWorker.cs:22  Count();  (implicit this)
        AssertEdge(clean, EdgeType.Calls,
            "Acme.Core:Acme.Core.FastWorker#DoWork", "Acme.Core:Acme.Core.FastWorker#Count",
            "invocation", "src/Acme.Core/FastWorker.cs:22", Confidence.Inferred, 0.6);

        // justifiedBy: SampleRepo src/Customer.Domain/PricingPolicy.cs:40  _policy.Price(customer);
        //              SampleRepo src/Customer.Domain/PricingPolicy.cs:45  _policy.Price(customer, 2);
        // THE regression guard for the removed pool[0] heurism: the two call sites bind to the two
        // overloads by arity, not to whichever declaration was collected first.
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.Calls,
            "Customer.Domain:Customer.Domain.OrderPricer#Single", "Customer.Domain:Customer.Domain.PricingPolicy#Price",
            "invocation", "src/Customer.Domain/PricingPolicy.cs:40", Confidence.Inferred, 0.6);
        AssertEdge(sample, EdgeType.Calls,
            "Customer.Domain:Customer.Domain.OrderPricer#Bulk", "Customer.Domain:Customer.Domain.PricingPolicy#Price#2",
            "invocation", "src/Customer.Domain/PricingPolicy.cs:45", Confidence.Inferred, 0.6);
    }

    [Fact]
    public async Task Calls_AmbiguousOverload_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibA/Alpha.cs:25  Handle(1);  against Handle(int) and Handle(string):
        // same name AND same arity, so Tier 1 cannot choose and must not (AC-60a).
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibA/Alpha.cs", 25, "Handle");
        AssertNoEdge(cycle, EdgeType.Calls, "LibA:LibA.Alpha#Run");
    }

    // ═════════════════════════════ 6. CONSTRUCTOR DEPENDENCIES ═════════════════════════════════

    [Fact]
    public async Task ConstructorDependencies_InjectionAndDiRegistration_EmitEdges()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.App/Runner.cs:14  _worker = worker;  (ctor parameter → field)
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.References,
            "Acme.App:Acme.App.Runner#ctor", "Acme.Core:Acme.Core.IWorker",
            "field-assignment", "src/Acme.App/Runner.cs:14", Confidence.Calculated, 1.0);

        // justifiedBy: CleanRepo src/Acme.App/Composition.cs:12
        //              registry.AddSingleton(typeof(IWorker), typeof(FastWorker));
        // Existing DI-registration facts are honoured as constructor-dependency evidence.
        AssertEdge(clean, EdgeType.References,
            "Acme.App:Acme.App.Composition#Register", "Acme.Core:Acme.Core.IWorker",
            "di-registration", "src/Acme.App/Composition.cs:12", Confidence.Calculated, 1.0);
        AssertEdge(clean, EdgeType.References,
            "Acme.App:Acme.App.Composition#Register", "Acme.Core:Acme.Core.FastWorker",
            "di-registration", "src/Acme.App/Composition.cs:12", Confidence.Calculated, 1.0);

        // justifiedBy: SampleRepo src/Customer.Api/Startup.cs:12-13
        //              services.AddSingleton<ICustomerRepository, InMemoryCustomerRepository>();
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.References,
            "Customer.Api:Customer.Api.Startup#ConfigureServices", "Customer.Domain:Customer.Domain.ICustomerRepository",
            "di-registration", "src/Customer.Api/Startup.cs:13", Confidence.Calculated, 1.0);
        AssertEdge(sample, EdgeType.References,
            "Customer.Api:Customer.Api.Startup#ConfigureServices", "Customer.Domain:Customer.Domain.InMemoryCustomerRepository",
            "di-registration", "src/Customer.Api/Startup.cs:12", Confidence.Calculated, 1.0);
    }

    [Fact]
    public async Task ConstructorDependencies_AmbiguousParameter_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibB/Gamma.cs:14  public Gamma(Dup dup)   (parameter, ambiguous)
        //              CycleRepo src/LibB/Gamma.cs:16  _dup = dup;             (assignment, ambiguous)
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/Gamma.cs", 14, "Dup");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/Gamma.cs", 16, "Dup");
        AssertNoEdge(cycle, EdgeType.References, "LibB:LibB.Gamma#ctor");
    }

    // ═══════════════════ 7. PROPERTY & FIELD TYPE REFERENCES (member type facts) ════════════════

    [Fact]
    public async Task MemberTypeReferences_FieldAndPropertyBothReported()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CleanRepo src/Acme.Core/JobTicket.cs:7  public JobKind Kind;
        var clean = await harness.BuildAsync("CleanRepo");
        AssertEdge(clean, EdgeType.References,
            "Acme.Core:Acme.Core.JobTicket", "Acme.Core:Acme.Core.JobKind",
            "field-type", "src/Acme.Core/JobTicket.cs:7", Confidence.Calculated, 1.0);

        // justifiedBy: CleanRepo src/Acme.Core/WorkerBase.cs:17  public JobTicket Ticket { get; set; }
        AssertEdge(clean, EdgeType.References,
            "Acme.Core:Acme.Core.WorkerBase", "Acme.Core:Acme.Core.JobTicket",
            "property-type", "src/Acme.Core/WorkerBase.cs:17", Confidence.Calculated, 1.0);

        // Enum members are metadata on the enum node, never reference targets of their own (ADR-010 D1).
        Assert.DoesNotContain(clean.Relationships, e => e.TargetId.Contains("JobKind.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MemberTypeReferences_AmbiguousMemberType_EmitsDiagnosticPerSiteAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibB/Gamma.cs:10  private readonly Dup _dup;      (field)
        //              CycleRepo src/LibB/Widget.cs:18  public Dup? Partner { get; set; } (property)
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/Gamma.cs", 10, "Dup");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/Widget.cs", 18, "Dup");
        AssertNoEdge(cycle, EdgeType.References, "LibB:LibB.Widget");
        AssertNoEdge(cycle, EdgeType.References, "LibB:LibB.Gamma");
    }

    // ═══════════════════════════════════════ 8. TESTS ══════════════════════════════════════════

    [Fact]
    public async Task Tests_NamingConvention_EmitsInferredEdgeBelowOne()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: SampleRepo tests/Customer.Services.Tests/CustomerServiceTests.cs:7
        //              public class CustomerServiceTests  →  subject CustomerService
        var sample = await harness.BuildAsync("SampleRepo");
        AssertEdge(sample, EdgeType.Tests,
            "Customer.Services.Tests:Customer.Services.Tests.CustomerServiceTests",
            "Customer.Services:Customer.Services.CustomerService",
            "naming-convention", "tests/Customer.Services.Tests/CustomerServiceTests.cs:7",
            Confidence.Inferred, 0.8);
    }

    [Fact]
    public async Task Tests_AmbiguousSubject_EmitsDiagnosticAndNoEdge()
    {
        using var harness = new FixtureHarness();

        // justifiedBy: CycleRepo src/LibB/DupTests.cs:14  class DupTests → subject "Dup", declared twice.
        var cycle = await harness.BuildAsync("CycleRepo");
        AssertDiagnostic(cycle, ExtractionDiagnosticCategory.UnresolvedSymbol, "src/LibB/DupTests.cs", 14, "Dup");
        AssertNoEdge(cycle, EdgeType.Tests, "LibB:LibB.DupTests");
    }

    // ─── helpers ────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Asserts exactly one edge of <paramref name="type"/> between the two ids and that it carries the
    /// authored evidence, derived location, confidence tier and score (ADR-001/ADR-008/ADR-011).
    /// </summary>
    private static void AssertEdge(
        FixtureBuild build,
        EdgeType type,
        string sourceId,
        string targetId,
        string evidence,
        string location,
        Confidence confidence,
        double score)
    {
        var matches = build.Relationships
            .Where(e => e.Relationship == type && e.SourceId == sourceId && e.TargetId == targetId)
            .ToList();

        Assert.True(matches.Count == 1,
            $"expected exactly one {type} edge {sourceId} -> {targetId}, found {matches.Count} " +
            $"(corpus edges of that pair: {string.Join(", ", matches.Select(m => m.Evidence))})");

        var edge = matches[0];
        Assert.Equal(evidence, edge.Evidence);
        Assert.Equal(location, edge.Location);
        Assert.Equal(confidence, edge.DiscoveryMethod);
        Assert.Equal(score, edge.ConfidenceScore);
        Assert.StartsWith("rel_", edge.RelationshipId, StringComparison.Ordinal);

        // A heuristic tier must disclose itself (ADR-001/ADR-008): Inferred edges either name the
        // convention that produced them or carry the :name-match marker.
        if (confidence == Confidence.Inferred)
        {
            Assert.True(score < 1.0, $"Inferred edge scored {score} — ADR-008 forbids a 1.0 inference");
        }
    }

    /// <summary>Asserts an unresolved site became a diagnostic, with the cited file:line and symbol.</summary>
    private static void AssertDiagnostic(
        FixtureBuild build,
        ExtractionDiagnosticCategory category,
        string relativePath,
        int line,
        string symbol)
    {
        Assert.Contains(build.Report.Diagnostics, d =>
            d.Category == category && d.RelativePath == relativePath && d.Line == line && d.Symbol == symbol);
    }

    /// <summary>Asserts no edge of the given kind leaves (optionally reaches) the node: ambiguity is not a licence to guess.</summary>
    private static void AssertNoEdge(
        FixtureBuild build,
        EdgeType type,
        string sourceId,
        string? targetId = null)
    {
        var offenders = build.Relationships
            .Where(e => e.Relationship == type && e.SourceId == sourceId &&
                        (targetId is null || e.TargetId == targetId))
            .ToList();

        Assert.True(offenders.Count == 0,
            $"{type} edges from {sourceId}{(targetId is null ? string.Empty : " -> " + targetId)} were emitted: " +
            string.Join(", ", offenders.Select(o => $"{o.TargetId} [{o.Evidence}]")));
    }
}
