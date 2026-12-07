using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ace.Core.Services;
using Ace.Core.Tests.Extraction;

namespace Ace.Core.Tests.Benchmarking;

/// <summary>
/// ADR-014 D6 — the committed, soft-fail extraction benchmark. Four corpus scales (D1):
/// S0 = SampleRepo as committed (regression anchor vs DC-001's 23 ms), S1 = 10× S0 via the
/// ADR-015 D4 generator, S2 = ACE's own <c>src/</c> (a real in-tree corpus), S3 = 10× S2-equivalent
/// via the generator. Default mode <b>records and reports</b>; it never fails the suite (B4's
/// flakiness lesson, RCA R1). Wall-clock budgets (D2) are asserted only with an explicit opt-in
/// (<c>ACE_PERF_ASSERT=1</c>), for release verification runs.
/// </summary>
/// <remarks>
/// Gating: the heavy scales run only when <c>ACE_PERF_RUN=1</c> is set; otherwise they skip, which
/// keeps the ordinary CI pass fast without an invocation filter (the trait is still emitted for
/// tooling). Results land in a machine-readable JSON file under <c>ACE_PERF_OUT</c> (temp default)
/// per D6, and are echoed to the test output. The D6 determinism interlock (NFR-01: build S0 twice,
/// compare GraphId) is machine-independent and therefore always runs.
/// </remarks>
[Trait("Category", "Benchmark")]
public sealed class ExtractionBenchmarkTests
{
    /// <summary>Set to <c>1</c> to execute the recording scales (they are otherwise skipped).</summary>
    private const string RunEnvVar = "ACE_PERF_RUN";

    /// <summary>Set to <c>1</c> to additionally assert the ADR-014 D2 budgets (release verification mode).</summary>
    private const string AssertEnvVar = "ACE_PERF_ASSERT";

    /// <summary>Output directory for the result JSON; defaults to <c>%TEMP%\ace-bench</c>.</summary>
    private const string OutDirEnvVar = "ACE_PERF_OUT";

    /// <summary>Provisional D2 wall-clock budgets, ms, per scale. S0 is cold; the warm target (40 ms) is checked on the second build.</summary>
    private static readonly Dictionary<string, long> BudgetMs = new()
    {
        ["S0"] = 150, ["S1"] = 1_200, ["S2"] = 2_500, ["S3"] = 25_000,
    };

    [Theory]
    [InlineData("S0")]
    [InlineData("S1")]
    [InlineData("S2")]
    [InlineData("S3")]
    public async Task Scale_FullExtraction_RecordsMetricsAndOptionallyAssertsBudget(string scale)
    {
        if (Environment.GetEnvironmentVariable(RunEnvVar) != "1")
        {
            // Soft skip: xunit v2 has no runtime Assert.Skip and adding a skip package is out of
            // scope (no-new-NuGet constraint), so the opt-out passes without doing work and echoes
            // the reason (ADR-014 D6: "skipped in the ordinary CI run").
            Console.WriteLine($"SKIPPED {nameof(Scale_FullExtraction_RecordsMetricsAndOptionallyAssertsBudget)}({scale}): " +
                $"benchmarks are opt-in — set {RunEnvVar}=1 to record, {AssertEnvVar}=1 to assert budgets.");
            return;
        }

        var root = scale switch
        {
            "S0" => CopySample(),
            "S1" => GenerateScaledCorpus(10, baseFrom: CopySample()),
            "S2" => CopyAceSrc(),
            "S3" => GenerateScaledCorpus(10, baseFrom: CopyAceSrc()),
            _ => throw new ArgumentOutOfRangeException(nameof(scale)),
        };

        try
        {
            var csFiles = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
            var observedLoc = csFiles.Sum(f => File.ReadAllLines(f).Length);
            var peakBefore = GC.GetTotalMemory(forceFullCollection: true);
            var facade = new AceEngineFacade();

            var info = await facade.BuildGraphAsync(root);
            var graph = await facade.GetGraphAsync(root);

            var record = new Dictionary<string, object?>
            {
                ["scale"] = scale,
                ["machine"] = Environment.MachineName,
                ["utc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["csFiles"] = csFiles.Length,
                ["loc"] = observedLoc,
                ["durationMs"] = info.DurationMs,
                ["stageDurationsMs"] = info.StageDurations,
                ["nodes"] = info.NodeCount,
                ["edges"] = info.EdgeCount,
                ["graphId"] = graph.Metadata.GraphId,
                ["persisted"] = info.Persisted,
                ["isComplete"] = info.Completeness?.IsComplete,
                ["artifactBytes"] = File.Exists(info.PersistedPath)
                    ? new FileInfo(info.PersistedPath).Length : -1,
                ["bytesPerNode"] = File.Exists(info.PersistedPath) && info.NodeCount > 0
                    ? new FileInfo(info.PersistedPath).Length / info.NodeCount : -1,
                ["bytesPerEdge"] = File.Exists(info.PersistedPath) && info.EdgeCount > 0
                    ? new FileInfo(info.PersistedPath).Length / info.EdgeCount : -1,
                ["gcMemoryDeltaBytes"] = GC.GetTotalMemory(forceFullCollection: false) - peakBefore,
                ["peakWorkingSetBytes"] = Process.GetCurrentProcess().PeakWorkingSet64,
            };

            // Warm-cache figure (D2 S0 row): a second call on the same facade must reuse the session.
            var warm = Stopwatch.StartNew();
            await facade.GetStatusAsync(root);
            record["warmStatusMs"] = warm.ElapsedMilliseconds;

            WriteResult(record);
            Console.WriteLine(JsonSerializer.Serialize(record));

            if (Environment.GetEnvironmentVariable(AssertEnvVar) == "1")
            {
                Assert.True(info.DurationMs <= BudgetMs[scale],
                    $"{scale} full extraction took {info.DurationMs} ms, budget {BudgetMs[scale]} ms (ADR-014 D2, provisional)");
            }
        }
        finally
        {
            TestPaths.DeleteDirectoryQuietly(root);
        }
    }

    /// <summary>
    /// D6 determinism interlock (NFR-01): S0 built twice through fresh facades yields the same
    /// GraphId. Machine-independent and cheap, so unlike the recording scales it always runs.
    /// </summary>
    [Fact]
    public async Task Determinism_S0BuiltTwice_YieldsSameGraphId()
    {
        var first = await FixtureHarness.BuildAtAsync(CopySample(), new AceEngineFacade());
        var second = await FixtureHarness.BuildAtAsync(CopySample(), new AceEngineFacade());
        try
        {
            Assert.Equal(first.Graph.Metadata.GraphId, second.Graph.Metadata.GraphId);
        }
        finally
        {
            TestPaths.DeleteDirectoryQuietly(first.Root);
            TestPaths.DeleteDirectoryQuietly(second.Root);
        }
    }

    // --------------------------------------------------------------- corpora

    private static string CopySample() => TestPaths.CreateTempCopyOfFixture("SampleRepo");

    /// <summary>S2 (ADR-014 D1): a temp copy of this repository's own <c>src/</c> tree.</summary>
    private static string CopyAceSrc()
    {
        var src = Path.Combine(TestPaths.RepoRoot, "src");
        Assert.True(Directory.Exists(src), $"ACE src not found for S2: {src}");
        var target = Path.Combine(Path.GetTempPath(), "ace-bench-src-" + Guid.NewGuid().ToString("N")[..8]);
        CopyTree(src, target);
        return target;
    }

    /// <summary>
    /// ADR-015 D4 generator: deterministic duplication of a base corpus with distinct
    /// namespace/type names — every PascalCase identifier is prefixed with a per-copy token.
    /// Built in temp, never committed (committing ~1,000 files would bloat the repository).
    /// </summary>
    private static string GenerateScaledCorpus(int factor, string baseFrom)
    {
        var root = Path.Combine(Path.GetTempPath(), "ace-bench-gen-" + Guid.NewGuid().ToString("N")[..8]);
        var baseFiles = Directory.GetFiles(baseFrom, "*.cs", SearchOption.AllDirectories);
        for (var copy = 0; copy < factor; copy++)
        {
            var token = "G" + copy.ToString("X4", CultureInfo.InvariantCulture);
            foreach (var file in baseFiles)
            {
                var text = File.ReadAllText(file);
                var renamed = Regex.Replace(text, @"\b[A-Z][A-Za-z0-9]*\b", m => token + m.Value);
                var relative = Path.GetRelativePath(baseFrom, file);
                var target = Path.Combine(root, "Gen" + copy, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, renamed, new UTF8Encoding(false));
            }

            // One bare project file per copy so the corpora carry project structure like S0.
            File.WriteAllText(Path.Combine(root, "Gen" + copy, "Gen" + copy + ".csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        }

        TestPaths.DeleteDirectoryQuietly(baseFrom); // caller handed ownership of the temp copy
        return root;
    }

    private static void CopyTree(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue; // build outputs are not source corpus
            }

            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private static void WriteResult(IReadOnlyDictionary<string, object?> record)
    {
        var dir = Environment.GetEnvironmentVariable(OutDirEnvVar)
            ?? Path.Combine(Path.GetTempPath(), "ace-bench");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"extraction-benchmark-{record["scale"]}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
    }
}
