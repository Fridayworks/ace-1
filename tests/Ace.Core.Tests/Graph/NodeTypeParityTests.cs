using Ace.Core.Engines;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Parsing;
using Ace.Core.Parsing.CSharp;

namespace Ace.Core.Tests.Graph;

/// <summary>
/// ADR-010 D5 impact-parity gate for the ACE-DC-002 NodeType appends (architect risk RR-1).
/// </summary>
/// <remarks>
/// <para>
/// Appending <c>Struct</c>, <c>Enum</c> and <c>Constructor</c> to <see cref="NodeType"/> is only half the
/// change: every consumer that filters on node kind must keep the new kinds visible, or the new nodes
/// silently stop seeding impact and stop appearing in search. No DC-001 test catches that, because no
/// DC-001 graph contained one of those node types. These tests are the enforcement class the ADR names:
/// a C# switch <i>expression</i> over an enum must keep a catch-all under TreatWarningsAsErrors (CS8524),
/// so the "appending breaks the build" mechanism D3 hoped for is unavailable and the tests carry it.
/// </para>
/// <para>
/// Fixtures are inline sources rather than new files under <c>tests/TestAssets/SampleRepo</c>: adding a
/// <c>.cs</c> file there would force three unrelated exact-count assertions in
/// <c>RepositoryDiscoveryTests</c> to move for no analytical gain, and the struct/enum/ctor shapes need no
/// repository-level fixture to prove the classification (task contract: fixture changes only if a needed
/// element is missing — it is not).
/// </para>
/// </remarks>
public sealed class NodeTypeParityTests
{
    private const string WidgetFile = "Demo/Widget.cs";
    private const string ConsumerFile = "Demo/Consumer.cs";
    private const string WidgetTypeId = "Demo:Demo.Widget";

    /// <summary>A class declaring one method, consumed by another type through a field, a ctor parameter and a call.</summary>
    private const string ClassSource = """
        namespace Demo;

        public class Widget
        {
            public void Spin() { }
        }

        public class Consumer
        {
            private readonly Widget _widget;

            public Consumer(Widget widget)
            {
                _widget = widget;
            }

            public void Go()
            {
                _widget.Spin();
            }
        }
        """;

    /// <summary>Byte-identical to <see cref="ClassSource"/> except for the single declaration keyword.</summary>
    private static readonly string StructSource = ClassSource.Replace("public class Widget", "public struct Widget");

    /// <summary>An enum used as a field type, so it participates in the same relationship families.</summary>
    private const string EnumSource = """
        namespace Demo;

        public enum Widget
        {
            Off,
            On,
        }

        public class Consumer
        {
            private readonly Widget _widget;

            public Consumer(Widget widget)
            {
                _widget = widget;
            }
        }
        """;

    /// <summary>A type whose constructor is the only thing a second type depends on.</summary>
    private const string ConstructorSource = """
        namespace Demo;

        public class Widget
        {
            public Widget() { }

            public void Spin() { }
        }

        public class Consumer
        {
            public Consumer()
            {
                var widget = new Widget();
                widget.Spin();
            }
        }
        """;

    /// <summary>Widget declaration alone, so a changed-file set can isolate it from its consumer.</summary>
    private const string WidgetClassAlone = """
        namespace Demo;

        public class Widget
        {
            public void Spin() { }
        }
        """;

    /// <summary>Same bytes as <see cref="WidgetClassAlone"/> apart from the declaration keyword.</summary>
    private static readonly string WidgetStructAlone = WidgetClassAlone.Replace("public class Widget", "public struct Widget");

    /// <summary>An enum declaration on its own.</summary>
    private const string WidgetEnumAlone = """
        namespace Demo;

        public enum Widget
        {
            Off,
            On,
        }
        """;

    /// <summary>A type whose only interesting member is its constructor.</summary>
    private const string WidgetConstructorAlone = """
        namespace Demo;

        public class Widget
        {
            public Widget() { }

            public void Spin() { }
        }
        """;

    /// <summary>A type carrying a public auto-property (the kind that was metadata-only before DC-002).</summary>
    private const string WidgetPropertyAlone = """
        namespace Demo;

        public class Widget
        {
            public int Size { get; set; }
        }
        """;

    /// <summary>The consuming half in its own file: a field, a ctor parameter, a call and a creation site.</summary>
    private const string ConsumerAlone = """
        namespace Demo;

        public class Consumer
        {
            private readonly Widget _widget;

            public Consumer(Widget widget)
            {
                _widget = widget;
            }

            public void Go()
            {
                _widget.Spin();
            }
        }
        """;

    private static ICodeGraph Build(string source) => Build((WidgetFile, source));

    /// <summary>Builds a one-project graph from explicit file paths (files are built in the given order).</summary>
    private static ICodeGraph Build(params (string Path, string Source)[] files)
    {
        var analyzer = new CSharpAnalyzer();
        var analyzed = files
            .Select(f => new AnalyzedFile(f.Path, analyzer.AnalyzeAsync(f.Path, f.Source).GetAwaiter().GetResult()))
            .ToList();
        var project = new CsprojInfo
        {
            ProjectName = "Demo",
            RelativePath = "Demo/Demo.csproj",
            RelativeDirectory = "Demo",
        };

        return new GraphBuilder().Build(analyzed, [project]);
    }

    private static GraphNode NodeOfType(ICodeGraph graph, NodeType type)
        => graph.GetNodes().First(n => n.Type == type);

    // ------------------------------------------------------------- D5a: impact seeding parity

    [Fact]
    public void MapChangedFilesToNodes_StructNodeSeedsLikeEquivalentClassNode()
    {
        var classGraph = Build(ClassSource);
        var structGraph = Build(StructSource);

        Assert.Equal(NodeType.Class, NodeOfType(classGraph, NodeType.Class).Type);
        Assert.Equal(NodeType.Struct, NodeOfType(structGraph, NodeType.Struct).Type);

        var classSeeds = ImpactEngine.MapChangedFilesToNodes(classGraph, [WidgetFile]);
        var structSeeds = ImpactEngine.MapChangedFilesToNodes(structGraph, [WidgetFile]);

        // Same ids, same names: only the node kind differs, so the seed sets must be identical.
        Assert.Equal(classSeeds, structSeeds);
        Assert.Contains(WidgetTypeId, structSeeds);
    }

    [Fact]
    public void Analyze_StructAndClassFixtures_ProduceEqualAffectedClosures()
    {
        var engine = new ImpactEngine();

        var classAnalysis = engine.AnalyzeDetailed(Build(ClassSource), "repo", [WidgetFile]);
        var structAnalysis = engine.AnalyzeDetailed(Build(StructSource), "repo", [WidgetFile]);

        Assert.NotEmpty(structAnalysis.Closure);
        Assert.Equal(
            classAnalysis.Closure.Keys.OrderBy(k => k, StringComparer.Ordinal),
            structAnalysis.Closure.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(
            classAnalysis.Closure.Values.OrderBy(v => v),
            structAnalysis.Closure.Values.OrderBy(v => v));
    }

    [Fact]
    public void MapChangedFilesToNodes_EnumNodeSeedsAndPropagatesToItsConsumer()
    {
        var graph = Build((WidgetFile, WidgetEnumAlone), (ConsumerFile, ConsumerAlone));
        var enumNode = NodeOfType(graph, NodeType.Enum);

        var seeds = ImpactEngine.MapChangedFilesToNodes(graph, [WidgetFile]);
        Assert.Contains(enumNode.Id, seeds);

        var analysis = new ImpactEngine().AnalyzeDetailed(graph, "repo", [WidgetFile]);
        Assert.Contains(analysis.Closure.Keys, id => id == enumNode.Id);

        // Seeds are reported as changed; the consumer that references the enum is reached at depth 1.
        Assert.Contains(enumNode.Name, analysis.Report.ChangedComponents);
        Assert.Contains("Consumer", analysis.Report.AffectedComponents);
    }

    [Fact]
    public void MapChangedFilesToNodes_ConstructorNodeSeedsAndPropagatesImpact()
    {
        var graph = Build((WidgetFile, WidgetConstructorAlone), (ConsumerFile, ConsumerAlone));
        var ctorId = $"{WidgetTypeId}#ctor";
        Assert.True(graph.TryGetNode(ctorId, out var ctorNode), $"missing constructor node {ctorId}");

        // ADR-010 D2: reserved id form, not the declaration-name form the pre-DC-002 builder emitted.
        Assert.Equal("Widget", ctorNode!.Name);
        Assert.Equal(NodeType.Constructor, ctorNode.Type);

        Assert.Contains(ctorId, ImpactEngine.MapChangedFilesToNodes(graph, [WidgetFile]));

        var analysis = new ImpactEngine().AnalyzeDetailed(graph, "repo", [WidgetFile]);
        Assert.Contains(analysis.Closure.Keys, id => id == ctorId);
        Assert.Contains("Consumer", analysis.Report.AffectedComponents);

        // ADR-010 D3/D7: a constructor seeds and is named exactly as the Method-typed node was named
        // before DC-002 ("Widget.Widget"), so report text is preserved; but it is NOT a component, so it
        // is never counted as a separately affected component alongside its owning type.
        Assert.Equal("Widget.Widget", ImpactEngine.DisplayName(graph, ctorId));
        Assert.Contains("Widget.Widget", analysis.Report.ChangedComponents);
        Assert.DoesNotContain("Widget.Widget", analysis.Report.AffectedComponents);
        Assert.False(ImpactEngine.IsComponentNodeType(NodeType.Constructor));
    }

    [Fact]
    public void PropertyNodes_SeedImpactAndBecomeComponents()
    {
        var graph = Build((WidgetFile, WidgetPropertyAlone), (ConsumerFile, ConsumerAlone));
        var propertyNode = graph.GetNodes().Single(n => n.Type == NodeType.Property);

        Assert.Contains(propertyNode.Id, ImpactEngine.MapChangedFilesToNodes(graph, [WidgetFile]));

        var report = new ImpactEngine().Analyze(graph, "repo", [WidgetFile]);

        // A public property is declared code and a component: it is listed, never silently metadata.
        Assert.Contains("Widget.Size", report.ChangedComponents);
        Assert.True(ImpactEngine.IsComponentNodeType(NodeType.Property));
    }

    [Fact]
    public void StructNode_PropagatesImpactToItsConsumer_ExactlyLikeTheClassFixture()
    {
        var classReport = new ImpactEngine().Analyze(
            Build((WidgetFile, WidgetClassAlone), (ConsumerFile, ConsumerAlone)), "repo", [WidgetFile]);
        var structReport = new ImpactEngine().Analyze(
            Build((WidgetFile, WidgetStructAlone), (ConsumerFile, ConsumerAlone)), "repo", [WidgetFile]);

        // The whole parity claim in one line: changing a struct is reported exactly like changing a class.
        Assert.Equal(classReport.ChangedComponents, structReport.ChangedComponents);
        Assert.Equal(classReport.AffectedComponents, structReport.AffectedComponents);
        Assert.Equal(classReport.DirectAffectedComponents, structReport.DirectAffectedComponents);
        Assert.Equal(classReport.MaxDepthReached, structReport.MaxDepthReached);
        Assert.Contains("Consumer", structReport.AffectedComponents);
    }

    // ------------------------------------------------------------- D5b: structural containment

    [Fact]
    public void RegressionScope_StructuralLevelsNeverAppearAsProductionComponents()
    {
        var identity = RepositoryIdentity.Create("C:\\repos\\demo", "abc123");
        var solution = SlnInfo.TryParse("demo.sln", MinimalSolution)!;

        var assembled = new GraphBuilder().Assemble(
            [Analyzed(ClassSource)],
            [DemoProject],
            [solution],
            identity);

        Assert.Contains(assembled.GetNodes(), n => n.Type == NodeType.Repository);
        Assert.Contains(assembled.GetNodes(), n => n.Type == NodeType.Solution);

        var scope = new RegressionEngine().Analyze(assembled, "C:\\repos\\demo", [WidgetFile]);

        // The structural vocabulary (incl. the two new levels) is excluded by classification, not by luck.
        foreach (var structural in new[]
                 {
                     NodeType.Repository, NodeType.Solution, NodeType.Project,
                     NodeType.Namespace, NodeType.Package, NodeType.Configuration,
                 })
        {
            Assert.True(RegressionEngine.IsStructuralNodeType(structural), $"{structural} must be structural");
        }

        // RegressionScope.PotentialImpact is the production-component list (Models/Reports.cs).
        Assert.DoesNotContain("demo", scope.PotentialImpact, StringComparer.Ordinal);
        Assert.DoesNotContain("repo:", scope.PotentialImpact, StringComparer.Ordinal);
        Assert.DoesNotContain("abc123", scope.PotentialImpact, StringComparer.Ordinal);
    }

    [Fact]
    public void NewNodeKinds_AreNotClassifiedAsStructural()
    {
        foreach (var declared in new[]
                 {
                     NodeType.Class, NodeType.Struct, NodeType.Enum, NodeType.Constructor,
                     NodeType.Property, NodeType.Method, NodeType.Test, NodeType.Interface, NodeType.Record,
                 })
        {
            Assert.False(RegressionEngine.IsStructuralNodeType(declared), $"{declared} is declared code");
        }
    }

    [Fact]
    public void ImpactEdgeTypes_DoNotIncludeContains_SoHierarchyNodesCannotEnterAClosure()
    {
        // ADR-010 D4 relies on this: because EdgeType.Contains is not traversed, the repo:/sln: levels
        // cannot leak into an impact closure. Asserted rather than assumed.
        Assert.DoesNotContain(EdgeType.Contains, ImpactEngine.ImpactEdgeTypes);
    }

    // ------------------------------------------------------------- D5c: search-kind fidelity

    [Fact]
    public void CodeSearch_ReportsStructEnumAndConstructorKinds()
    {
        var search = new CodeSearchService();

        var structHit = search.Search(Build(StructSource), "Widget").Single(l => l.Id == WidgetTypeId);
        Assert.Equal("Struct", structHit.Kind);

        var enumHit = search.Search(Build(EnumSource), "Widget").Single(l => l.Id == WidgetTypeId);
        Assert.Equal("Enum", enumHit.Kind);

        var ctorHit = search.Search(Build(ConstructorSource), "Widget")
            .Single(l => l.Id == $"{WidgetTypeId}#ctor");
        Assert.Equal("Constructor", ctorHit.Kind);
    }

    [Fact]
    public void CodeSearch_StructAndEnumNodesAreFindableByNameAtAll()
    {
        var search = new CodeSearchService();

        Assert.Contains(search.Search(Build(StructSource), "widget"), l => l.Id == WidgetTypeId);
        Assert.Contains(search.Search(Build(EnumSource), "WIDG"), l => l.Id == WidgetTypeId);
    }

    // ------------------------------------------------------------- classification completeness gate

    /// <summary>
    /// The mechanism ADR-010 D3 wanted the compiler to provide, realised as a test (D5): every declared
    /// <see cref="NodeType"/> value must appear in the expected classification table below, and the engine
    /// must agree with it. Appending a node type without deciding its classification fails here — that is
    /// precisely the "silently stops seeding" defect architect risk RR-1 describes.
    /// </summary>
    [Fact]
    public void EveryNodeTypeValue_IsExplicitlyClassifiedByImpactAndRegressionSets()
    {
        var all = Enum.GetValues<NodeType>();

        // Coverage gate: the tables are exhaustive over the enum, so a new member breaks this first.
        Assert.Equal(all.Length, ExpectedSeed.Count);
        Assert.Equal(all.Length, ExpectedComponent.Count);
        Assert.Equal(all.Length, ExpectedStructural.Count);

        foreach (var type in all)
        {
            Assert.True(ExpectedSeed.ContainsKey(type), $"{type} is not classified as an impact seed");
            Assert.True(ExpectedComponent.ContainsKey(type), $"{type} is not classified as a component");
            Assert.True(ExpectedStructural.ContainsKey(type), $"{type} is not classified as structural");

            Assert.Equal(ExpectedSeed[type], ImpactEngine.IsSeedNodeType(type));
            Assert.Equal(ExpectedComponent[type], ImpactEngine.IsComponentNodeType(type));
            Assert.Equal(ExpectedStructural[type], RegressionEngine.IsStructuralNodeType(type));
        }
    }

    /// <summary>Expected <see cref="ImpactEngine"/> seed classification, one entry per <see cref="NodeType"/>.</summary>
    private static readonly IReadOnlyDictionary<NodeType, bool> ExpectedSeed = new Dictionary<NodeType, bool>
    {
        [NodeType.Repository] = false,
        [NodeType.Solution] = false,
        [NodeType.Project] = false,
        [NodeType.Package] = false,
        [NodeType.Namespace] = false,
        [NodeType.Class] = true,
        [NodeType.Interface] = true,
        [NodeType.Record] = true,
        [NodeType.Method] = true,
        [NodeType.Property] = true,
        [NodeType.Field] = false,
        [NodeType.Api] = true,
        [NodeType.Database] = false,
        [NodeType.Table] = false,
        [NodeType.StoredProcedure] = false,
        [NodeType.Test] = true,
        [NodeType.Configuration] = false,
        [NodeType.Struct] = true,
        [NodeType.Enum] = true,
        [NodeType.Constructor] = true,
    };

    /// <summary>Expected <see cref="ImpactEngine"/> component-report classification (ADR-010 D3).</summary>
    private static readonly IReadOnlyDictionary<NodeType, bool> ExpectedComponent = new Dictionary<NodeType, bool>
    {
        [NodeType.Repository] = false,
        [NodeType.Solution] = false,
        [NodeType.Project] = false,
        [NodeType.Package] = false,
        [NodeType.Namespace] = false,
        [NodeType.Class] = true,
        [NodeType.Interface] = true,
        [NodeType.Record] = true,
        [NodeType.Method] = true,
        [NodeType.Property] = true,
        [NodeType.Field] = false,
        [NodeType.Api] = true,
        [NodeType.Database] = true,
        [NodeType.Table] = false,
        [NodeType.StoredProcedure] = true,
        [NodeType.Test] = true,
        [NodeType.Configuration] = false,
        [NodeType.Struct] = true,
        [NodeType.Enum] = true,
        // A constructor is reported through its owning type, so it seeds but is never a component.
        [NodeType.Constructor] = false,
    };

    /// <summary>Expected <see cref="RegressionEngine"/> structural-exclusion classification (ADR-010 D4).</summary>
    private static readonly IReadOnlyDictionary<NodeType, bool> ExpectedStructural = new Dictionary<NodeType, bool>
    {
        [NodeType.Repository] = true,
        [NodeType.Solution] = true,
        [NodeType.Project] = true,
        [NodeType.Package] = true,
        [NodeType.Namespace] = true,
        [NodeType.Class] = false,
        [NodeType.Interface] = false,
        [NodeType.Record] = false,
        [NodeType.Method] = false,
        [NodeType.Property] = false,
        [NodeType.Field] = false,
        [NodeType.Api] = false,
        [NodeType.Database] = false,
        [NodeType.Table] = false,
        [NodeType.StoredProcedure] = false,
        [NodeType.Test] = false,
        [NodeType.Configuration] = true,
        [NodeType.Struct] = false,
        [NodeType.Enum] = false,
        [NodeType.Constructor] = false,
    };

    [Fact]
    public void AppendedKinds_ParticipateInImpactWhereAdrRequires()
    {
        Assert.True(ImpactEngine.IsSeedNodeType(NodeType.Struct));
        Assert.True(ImpactEngine.IsSeedNodeType(NodeType.Enum));
        Assert.True(ImpactEngine.IsSeedNodeType(NodeType.Constructor));
        Assert.True(ImpactEngine.IsSeedNodeType(NodeType.Property));
        Assert.True(ImpactEngine.IsComponentNodeType(NodeType.Struct));
        Assert.True(ImpactEngine.IsComponentNodeType(NodeType.Enum));
        Assert.True(ImpactEngine.IsComponentNodeType(NodeType.Property));
        Assert.False(ImpactEngine.IsComponentNodeType(NodeType.Constructor));
    }

    private static readonly CsprojInfo DemoProject = new()
    {
        ProjectName = "Demo",
        RelativePath = "Demo/Demo.csproj",
        RelativeDirectory = "Demo",
    };

    private const string MinimalSolution = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Demo", "Demo\Demo.csproj", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Global
        EndGlobal
        """;

    private static AnalyzedFile Analyzed(string source)
    {
        var analysis = new CSharpAnalyzer().AnalyzeAsync(WidgetFile, source).GetAwaiter().GetResult();
        return new AnalyzedFile(WidgetFile, analysis);
    }
}
