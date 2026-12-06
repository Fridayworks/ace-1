using Ace.Core.Graph;
using Ace.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ace.Core.Engines;

/// <summary>
/// Regression intelligence (FR-010): composes impact, risk and test impact into a
/// recommended regression scope with human-readable reasoning.
/// </summary>
public sealed class RegressionEngine
{
    private static readonly HashSet<NodeType> TestLikeTypes = [NodeType.Test];

    /// <summary>
    /// Structural nodes that are never production components (ADR-010 D4). Derived from one classification
    /// over every <see cref="NodeType"/> — the same "derived, not declared" discipline the impact seed and
    /// component lists use — so appending a node kind cannot leave a new structural level (Repository,
    /// Solution) leaking into the regression scope as if it were production code (architect risk RR-1).
    /// Enforcement class: <c>NodeTypeParityTests</c> (ADR-010 D5b), because a switch expression over an
    /// enum must keep a catch-all under TreatWarningsAsErrors (CS8524).
    /// </summary>
    private static readonly HashSet<NodeType> StructuralNodeTypes =
        new(Enum.GetValues<NodeType>().Where(IsStructuralNodeType));

    /// <summary>
    /// Classifies the containment vocabulary. Repository and Solution are included because DC-002 adds
    /// them as real graph nodes (ADR-013); note they could not reach a closure anyway, since
    /// <c>EdgeType.Contains</c> is not in <see cref="ImpactEngine.ImpactEdgeTypes"/> — that is relied on
    /// here and asserted by a test rather than left implicit.
    /// </summary>
    /// <param name="type">Node kind to classify.</param>
    internal static bool IsStructuralNodeType(NodeType type) => type switch
    {
        NodeType.Repository => true,
        NodeType.Solution => true,
        NodeType.Project => true,
        NodeType.Namespace => true,
        NodeType.Package => true,
        NodeType.Configuration => true,
        NodeType.Class => false,
        NodeType.Interface => false,
        NodeType.Record => false,
        NodeType.Struct => false,
        NodeType.Enum => false,
        NodeType.Method => false,
        NodeType.Constructor => false,
        NodeType.Property => false,
        NodeType.Field => false,
        NodeType.Api => false,
        NodeType.Database => false,
        NodeType.Table => false,
        NodeType.StoredProcedure => false,
        NodeType.Test => false,
        _ => true,
    };

    private readonly ImpactEngine _impactEngine;
    private readonly RiskEngine _riskEngine;
    private readonly TestImpactEngine _testImpactEngine;
    private readonly ILogger<RegressionEngine> _logger;

    public RegressionEngine(
        ImpactEngine? impactEngine = null,
        RiskEngine? riskEngine = null,
        TestImpactEngine? testImpactEngine = null,
        ILogger<RegressionEngine>? logger = null)
    {
        _impactEngine = impactEngine ?? new ImpactEngine();
        _riskEngine = riskEngine ?? new RiskEngine();
        _testImpactEngine = testImpactEngine ?? new TestImpactEngine(_impactEngine);
        _logger = logger ?? NullLogger<RegressionEngine>.Instance;
    }

    /// <summary>Produces the recommended regression scope for a change set.</summary>
    public RegressionScope Analyze(ICodeGraph graph, string repositoryPath, IEnumerable<string> changedFiles)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentNullException.ThrowIfNull(changedFiles);

        var analysis = _impactEngine.AnalyzeDetailed(graph, repositoryPath, changedFiles);
        var impact = analysis.Report;
        var facts = RiskFacts.From(graph, analysis);
        var risk = _riskEngine.Analyze(impact, facts);
        var testReport = _testImpactEngine.Analyze(graph, repositoryPath, analysis.ChangedFiles);

        // Production components = affected closure nodes that are neither tests (or members
        // of test types) nor structural nodes (ADR-010 D4: the structural set is derived, and now
        // covers the Repository/Solution/Configuration levels DC-002 introduces).
        var productionComponents = analysis.Closure
            .Where(kv => kv.Value > 0)
            .Select(kv => kv.Key)
            .Where(id => !IsMemberOfTestType(graph, id))
            .Select(graph.GetNode)
            .Where(node => !TestLikeTypes.Contains(node.Type) && !StructuralNodeTypes.Contains(node.Type))
            .Select(node => ImpactEngine.DisplayName(graph, node.Id))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var productionCount = productionComponents.Count;
        var testCount = testReport.AffectedTests.Count;

        var recommendedScope = risk.RiskLevel switch
        {
            RiskLevel.Low when testCount > 0 => "Run affected unit tests",
            RiskLevel.Low => "No automated tests mapped; review change manually",
            RiskLevel.Medium => "Run affected unit and integration tests",
            _ => "Full regression recommended",
        };

        var notes = new List<string>
        {
            $"Change touches {impact.ChangedComponents.Count} component(s) in {analysis.ChangedFiles.Count} file(s); " +
            $"referenced by {productionCount} production component(s) and {testCount} test component(s) " +
            $"across {impact.AffectedProjects.Count} project(s).",
            $"Risk {risk.RiskLevel} (score {risk.RiskScore}/100): " +
            string.Join("; ", risk.Factors
                .Where(factor => factor.Weight > 0)
                .OrderByDescending(factor => factor.Weight)
                .Select(factor => $"{factor.Name} +{factor.Weight:0.#}")),
        };

        if (impact.Truncated)
        {
            notes.Add("Impact traversal was truncated at the visit/depth cap; results may be incomplete.");
        }

        if (impact.AffectedApis.Count > 0)
        {
            notes.Add($"Public API surface affected: {string.Join(", ", impact.AffectedApis.Take(5))}.");
        }

        _logger.LogDebug(
            "Regression scope: {Level}, {Tests} test(s), {Components} production component(s)",
            risk.RiskLevel, testCount, productionCount);

        return new RegressionScope
        {
            RiskLevel = risk.RiskLevel,
            RecommendedScope = recommendedScope,
            ChangedFiles = analysis.ChangedFiles,
            PotentialImpact = productionComponents,
            AffectedTests = testReport.AffectedTests,
            Notes = notes,
        };
    }

    /// <summary>True for member nodes ("Type#Member") declared on a Test-type node.</summary>
    private static bool IsMemberOfTestType(ICodeGraph graph, string nodeId)
    {
        var hashIndex = nodeId.IndexOf('#');
        if (hashIndex < 0)
        {
            return false;
        }

        return graph.TryGetNode(nodeId[..hashIndex], out var declaringType) &&
               declaringType?.Type == NodeType.Test;
    }
}
