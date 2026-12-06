using System.Text.Json;
using Ace.Core.Configuration;
using Ace.Core.Models;

namespace Ace.Core.Tests.Configuration;

/// <summary>
/// Tests for AceOptions defaults, ace.json loading and ACE__* environment overrides.
/// BLK-02: uses the testable <see cref="AceOptionsFactory.Load(string?, IDictionary{string, string?})"/>
/// overload to supply configuration in-memory; no process-wide env mutation.
/// </summary>
public class AceOptionsTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup.
            }
        }
    }

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ace-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    /// <summary>
    /// Builds an in-memory overlay dictionary mirroring the key format that
    /// AddEnvironmentVariables() produces after __→: translation.
    /// </summary>
    private static IDictionary<string, string?> EnvOverlay(params (string Key, string Value)[] entries)
    {
        var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in entries)
        {
            // Convert ACE__X__Y → ace:x:y (same as the real config system does).
            var configKey = key
                .Replace("__", ":")
                .ToLowerInvariant();
            // Ensure it's under the "ace" section.
            if (!configKey.StartsWith("ace:", StringComparison.OrdinalIgnoreCase))
            {
                configKey = "ace:" + configKey;
            }
            dict[configKey] = value;
        }
        return dict;
    }

    // ─── Defaults ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Defaults_MatchSpecification()
    {
        var options = new AceOptions();

        Assert.Equal(".ace", options.IndexPath);
        Assert.InRange(options.MaxParallelism, AceOptions.MinParallelism, AceOptions.MaxAllowedParallelism);
        Assert.False(options.EnableGitAnalysis);
        Assert.True(options.EnableArchitectureAnalysis); // SRS §19: enabled by default
        Assert.Contains(".git", options.ExclusionPatterns);
        Assert.Contains("bin", options.ExclusionPatterns);
        Assert.Contains("obj", options.ExclusionPatterns);
        Assert.Contains("node_modules", options.ExclusionPatterns);
        Assert.Contains("packages", options.ExclusionPatterns);
        Assert.Contains(".vscode", options.ExclusionPatterns);
        Assert.Contains(".idea", options.ExclusionPatterns);
        Assert.Contains(".env", options.SensitiveFilePatterns);
        Assert.Contains("*.key", options.SensitiveFilePatterns);
        Assert.Contains("*.pem", options.SensitiveFilePatterns);
        Assert.Contains("secrets.json", options.SensitiveFilePatterns);
        Assert.Contains("credentials.json", options.SensitiveFilePatterns);
        Assert.Empty(options.ArchitectureRules);
    }

    // ─── Environment overlay overrides defaults (no global state) ───────────────────────────

    [Fact]
    public void EnvironmentVariables_OverrideDefaults()
    {
        var overlay = EnvOverlay(
            ("ACE__INDEXPATH", ".custom-ace"),
            ("ACE__MAXPARALLELISM", "3"),
            ("ACE__ENABLEGITANALYSIS", "true"));

        var options = AceOptionsFactory.Load(repositoryPath: null, overlay);

        Assert.Equal(".custom-ace", options.IndexPath);
        Assert.Equal(3, options.MaxParallelism);
        Assert.True(options.EnableGitAnalysis);
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("1000", 64)]
    public void MaxParallelism_IsClampedToOneThroughSixtyFour(string envValue, int expected)
    {
        var overlay = EnvOverlay(("ACE__MAXPARALLELISM", envValue));

        var options = AceOptionsFactory.Load(repositoryPath: null, overlay);

        Assert.Equal(expected, options.MaxParallelism);
    }

    // ─── ace.json file loading ─────────────────────────────────────────────────────────────

    [Fact]
    public void AceJsonInRepositoryRoot_IsLoaded()
    {
        var repo = CreateTempDir();
        var config = new
        {
            ace = new
            {
                indexPath = "custom-index",
                maxParallelism = 2,
                enableGitAnalysis = true,
                enableArchitectureAnalysis = true,
                exclusionPatterns = new[] { "target", "dist" },
                architectureRules = new[]
                {
                    new { name = "layers", layers = new[] { "Controller", "Service", "Repository" } },
                },
            },
        };

        File.WriteAllText(Path.Combine(repo, "ace.json"), JsonSerializer.Serialize(config, AceJson.Options));

        var options = AceOptionsFactory.Load(repo);

        Assert.Equal("custom-index", options.IndexPath);
        Assert.Equal(2, options.MaxParallelism);
        Assert.True(options.EnableGitAnalysis);
        Assert.True(options.EnableArchitectureAnalysis);
        Assert.Equal(new[] { "target", "dist" }, options.ExclusionPatterns);
        var rule = Assert.Single(options.ArchitectureRules);
        Assert.Equal("layers", rule.Name);
        Assert.Equal(new[] { "Controller", "Service", "Repository" }, rule.Layers);
    }

    // ─── Environment overlay wins over ace.json (precedence) ───────────────────────────────

    [Fact]
    public void EnvironmentVariables_WinOverAceJson()
    {
        var repo = CreateTempDir();
        File.WriteAllText(
            Path.Combine(repo, "ace.json"),
            """{ "ace": { "indexPath": "from-file" } }""");

        var overlay = EnvOverlay(("ACE__INDEXPATH", "from-env"));

        var options = AceOptionsFactory.Load(repo, overlay);

        Assert.Equal("from-env", options.IndexPath);
    }

    // ─── Factory precedence guard test (BLK-02 requirement 4) ──────────────────────────────

    [Fact]
    public void FactoryPrecedence_EnvOverlay_Over_File_Over_Default()
    {
        // Proves: environment overlay > ace.json file > built-in default.
        // There is no separate "explicit args" layer in AceOptionsFactory by design;
        // the caller's own AceOptions property-set is the explicit layer (tested via Normalize).
        // This test validates the two real configurable layers + default fallback.
        var repo = CreateTempDir();
        File.WriteAllText(
            Path.Combine(repo, "ace.json"),
            """{ "ace": { "indexPath": "from-file", "maxParallelism": 4 } }""");

        // Layer 1: file beats default.
        var fileOnly = AceOptionsFactory.Load(repo, EnvOverlay());
        Assert.Equal("from-file", fileOnly.IndexPath);
        Assert.Equal(4, fileOnly.MaxParallelism);

        // Layer 2: overlay beats file.
        var overlayWins = AceOptionsFactory.Load(repo, EnvOverlay(("ACE__INDEXPATH", "from-overlay")));
        Assert.Equal("from-overlay", overlayWins.IndexPath);
        // Non-overridden key still comes from file:
        Assert.Equal(4, overlayWins.MaxParallelism);

        // Layer 3: default when neither file nor overlay supplies a value.
        var empty = CreateTempDir();
        var defaults = AceOptionsFactory.Load(empty, EnvOverlay());
        Assert.Equal(".ace", defaults.IndexPath);
    }

    // ─── Fallback / resilience ─────────────────────────────────────────────────────────────

    [Fact]
    public void MissingConfigFile_FallsBackToDefaults()
    {
        var repo = CreateTempDir();

        var options = AceOptionsFactory.Load(repo, EnvOverlay());

        Assert.Equal(".ace", options.IndexPath);
    }

    [Fact]
    public void MalformedAceJson_FallsBackToDefaults()
    {
        var repo = CreateTempDir();
        File.WriteAllText(Path.Combine(repo, "ace.json"), "{ this is not valid json ");

        var options = AceOptionsFactory.Load(repo, EnvOverlay());

        Assert.Equal(".ace", options.IndexPath);
    }

    // ─── Path traversal / normalization ────────────────────────────────────────────────────

    [Theory]
    [InlineData("..\\_evil")]
    [InlineData("../_evil")]
    [InlineData("nested\\..\\escape")]
    [InlineData(".")]
    [InlineData(".\\.ace")]
    public void IndexPath_WithTraversalSegments_ResetsToDefault(string maliciousIndexPath)
    {
        var options = new AceOptions { IndexPath = maliciousIndexPath };

        options.Normalize();

        Assert.Equal(".ace", options.IndexPath);
    }

    [Theory]
    [InlineData("C:\\temp\\_evil")]
    [InlineData("\\\\attacker\\share\\ace")]
    public void IndexPath_WhenRooted_ResetsToDefault(string maliciousIndexPath)
    {
        var options = new AceOptions { IndexPath = maliciousIndexPath };

        options.Normalize();

        Assert.Equal(".ace", options.IndexPath);
    }

    [Fact]
    public void IndexPath_PlainRelativeName_IsKept()
    {
        var options = new AceOptions { IndexPath = "custom-index" };

        options.Normalize();

        Assert.Equal("custom-index", options.IndexPath);
    }

    // ─── Overlay with exclusion patterns (replaces file list) ──────────────────────────────

    [Fact]
    public void EnvironmentOverlay_ExclusionPatterns_ReplaceFileList()
    {
        var repo = CreateTempDir();
        File.WriteAllText(
            Path.Combine(repo, "ace.json"),
            """{ "ace": { "exclusionPatterns": ["from-file"] } }""");

        var overlay = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ace:exclusionPatterns:0"] = "from-overlay",
        };

        var options = AceOptionsFactory.Load(repo, overlay);

        Assert.Equal(new[] { "from-overlay" }, options.ExclusionPatterns);
    }
}
