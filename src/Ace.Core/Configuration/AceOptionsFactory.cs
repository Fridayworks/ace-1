using Microsoft.Extensions.Configuration;

namespace Ace.Core.Configuration;

/// <summary>
/// Creates <see cref="AceOptions"/> for both the CLI and the MCP server.
/// Layering (later sources win):
/// <list type="number">
///   <item>Built-in defaults</item>
///   <item><c>ace.json</c> in the repository root (optional; values under an <c>"ace"</c> section)</item>
///   <item><c>ACE__*</c> environment variables mapped into the <c>ace</c> section
///         (e.g. <c>ACE__INDEXPATH</c>, <c>ACE__MAXPARALLELISM</c>, <c>ACE__ENABLEGITANALYSIS</c>,
///         <c>ACE__EXCLUSIONPATTERNS__0</c>)</item>
/// </list>
/// </summary>
public static class AceOptionsFactory
{
    /// <summary>Well-known file name for per-repository ACE configuration.</summary>
    public const string ConfigFileName = "ace.json";

    /// <summary>
    /// Loads ACE options. <paramref name="repositoryPath"/> selects the repository whose
    /// <c>ace.json</c> is consulted; pass <c>null</c> for defaults + environment only.
    /// Never throws for missing/invalid configuration files — invalid files are ignored
    /// so ACE keeps working with defaults.
    /// </summary>
    public static AceOptions Load(string? repositoryPath = null)
        => LoadCore(repositoryPath, environmentOverlay: null);

    /// <summary>
    /// Testable overload: supplies configuration values in-memory instead of reading process
    /// environment variables. Keys use the same colon-delimited format that
    /// <c>AddEnvironmentVariables</c> produces after <c>__→:</c> translation
    /// (e.g. <c>"ace:indexPath"</c>, <c>"ace:maxParallelism"</c>).
    /// When <paramref name="environmentOverlay"/> is non-null it REPLACES the environment layer
    /// entirely, giving deterministic precedence without global state.
    /// Production callers should use <see cref="Load(string?)"/>.
    /// </summary>
    public static AceOptions Load(string? repositoryPath, IDictionary<string, string?> environmentOverlay)
        => LoadCore(repositoryPath, environmentOverlay);

    private static AceOptions LoadCore(string? repositoryPath, IDictionary<string, string?>? environmentOverlay)
    {
        var options = new AceOptions();

        var builder = new ConfigurationBuilder();

        if (!string.IsNullOrWhiteSpace(repositoryPath))
        {
            var configPath = Path.Combine(Path.GetFullPath(repositoryPath), ConfigFileName);
            if (File.Exists(configPath))
            {
                try
                {
                    builder.AddJsonFile(configPath, optional: true, reloadOnChange: false);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
                {
                    // Malformed/unreadable ace.json must not break ACE; continue with defaults.
                }
            }
        }

        // Layer the environment (or explicit test overlay) above file config so it wins.
        if (environmentOverlay is not null)
        {
            builder.AddInMemoryCollection(environmentOverlay);
        }
        else
        {
            // ACE__INDEXPATH -> ace:indexpath, ACE__MAXPARALLELISM -> ace:maxparallelism, ...
            builder.AddEnvironmentVariables();
        }

        try
        {
            var section = builder.Build().GetSection(AceOptions.SectionName);
            if (section.Exists())
            {
                section.Bind(options);

                // The configuration binder merges into existing collections; ACE wants
                // replacement semantics for pattern lists.
                OverrideStringList(section, "exclusionPatterns", options.ExclusionPatterns);
                OverrideStringList(section, "sensitiveFilePatterns", options.SensitiveFilePatterns);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unbindable or malformed configuration falls back to defaults.
        }

        options.Normalize();
        return options;
    }

    private static void OverrideStringList(IConfigurationSection section, string key, List<string> target)
    {
        var child = section.GetSection(key);
        if (!child.Exists())
        {
            return;
        }

        target.Clear();
        foreach (var item in child.GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(item.Value))
            {
                target.Add(item.Value);
            }
        }
    }
}
