using System.Text;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Services;

namespace Ace.Core.Tests.Graph;

/// <summary>TEMPORARY (Phase B authoring probe, deleted before commit): dumps the real pipeline output
/// for each committed fixture corpus so hand-authored expectations can be checked against behaviour.</summary>
public sealed class ProbeDumpTests
{
    [Theory]
    [InlineData("CleanRepo")]
    [InlineData("CycleRepo")]
    [InlineData("SampleRepo")]
    public async Task Dump(string fixture)
    {
        var root = TestPaths.CreateTempCopyOfFixture(fixture);
        try
        {
            var facade = new AceEngineFacade();
            var info = await facade.BuildGraphAsync(root);
            var snapshot = await facade.GetGraphAsync(root);
            var report = await facade.GetGraphDiagnosticsAsync(root);
            var status = await facade.GetStatusAsync(root);

            var sb = new StringBuilder();
            sb.AppendLine($"##### {fixture} graphId={status.GraphId} healthy={status.Healthy}");
            sb.AppendLine($"##### degraded={status.DegradedReason}");
            sb.AppendLine($"##### completeness={info.Completeness}");
            sb.AppendLine($"##### nodes={snapshot.Nodes.Count} edges={snapshot.Edges.Count}");
            sb.AppendLine("-- NODES --");
            foreach (var n in snapshot.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
            {
                sb.AppendLine($"  {n.Type,-12} {n.Id}");
            }

            sb.AppendLine("-- NON-CONTAINS EDGES --");
            foreach (var e in snapshot.Edges
                         .Where(e => e.Relationship != EdgeType.Contains)
                         .OrderBy(e => e.SourceId, StringComparer.Ordinal)
                         .ThenBy(e => e.TargetId, StringComparer.Ordinal)
                         .ThenBy(e => e.Relationship))
            {
                sb.AppendLine($"  {e.Relationship,-10} {e.SourceId} -> {e.TargetId} [{e.DiscoveryMethod} {e.ConfidenceScore:F2} ev={e.Evidence} loc={e.Location}]");
            }

            sb.AppendLine("-- CONTAINS EDGE COUNT BY TYPE PAIR --");
            foreach (var group in snapshot.Edges.Where(e => e.Relationship == EdgeType.Contains)
                         .GroupBy(e => e.SourceId)
                         .OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                sb.AppendLine($"  {group.Key} -> {group.Count()}");
            }

            sb.AppendLine("-- DIAGNOSTICS --");
            foreach (var d in report.Diagnostics)
            {
                sb.AppendLine($"  {d.Category,-26} {d.Severity,-7} {d.Stage,-12} {d.RelativePath}:{d.Line}:{d.Column} sym={d.Symbol} :: {d.Message}");
            }

            sb.AppendLine("-- COUNTS --");
            foreach (var kvp in status.DiagnosticCounts)
            {
                sb.AppendLine($"  {kvp.Key} = {kvp.Value}");
            }

            var outPath = Path.Combine(TestPaths.RepoRoot, ".aisf", "tmp", $"probe-{fixture}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            File.WriteAllText(outPath, sb.ToString());
            Assert.True(true);
        }
        finally
        {
            TestPaths.DeleteDirectoryQuietly(root);
        }
    }
}
