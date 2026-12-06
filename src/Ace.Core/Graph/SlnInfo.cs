using System.Text.RegularExpressions;

namespace Ace.Core.Graph;

/// <summary>
/// One <c>Project("{"type-guid"}") = "name", "path", "{"guid}"</c> entry of a solution file,
/// after filtering to entries that name an addressable project (ADR-013 D4).
/// </summary>
/// <param name="Name">Project name as written in the solution.</param>
/// <param name="RelativePath">Project path, normalised to forward slashes and solution-directory relative.</param>
/// <param name="TypeGuid">Project-type GUID, lower-case with braces.</param>
/// <param name="ProjectGuid">Project GUID, lower-case with braces.</param>
public sealed record SlnProjectEntry(string Name, string RelativePath, string TypeGuid, string ProjectGuid);

/// <summary>
/// Lightweight, MSBuild-free view of a <c>.sln</c> file: enough to emit the
/// <c>repo: → sln: → Project</c> CONTAINS levels (ADR-013 D1/D2, design §3.3).
/// Line-oriented and tolerant, mirroring the shape of <see cref="CsprojInfo.TryParse"/>
/// (<c>Graph/CsprojInfo.cs:35-79</c>) — no XML parser, no new package (DC2-C7).
/// </summary>
/// <remarks>
/// Deliberately <b>not</b> interpreted: <c>GlobalSection(ProjectConfigurationPlatforms)</c> and other
/// solution sections are skipped, never parsed (ADR-013 D4, design §2.2 exclusions).
/// </remarks>
public sealed record SlnInfo
{
    /// <summary>Project-type GUID of a solution folder; folders never become graph nodes (ADR-013 D4).</summary>
    public const string SolutionFolderTypeGuid = "{2150e333-8fdc-42a3-9474-1a3956d46de8}";

    /// <summary>Project extensions the reader recognises — the classification set of <c>RepositoryDiscovery.cs:213</c>.</summary>
    public static readonly IReadOnlyList<string> ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];

    /// <summary><c>Project("...") = "name", "relative\path.csproj", "{guid}"</c> — the fixture's exact shape.</summary>
    private static readonly Regex ProjectLine = new(
        "^Project\\(\"(\\{[0-9A-Fa-f-]+\\})\"\\)\\s*=\\s*\"([^\"]*)\",\\s*\"([^\"]*)\",\\s*\"([^\"]*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Solution name (file name without extension).</summary>
    public required string SolutionName { get; init; }

    /// <summary>Repository-relative solution path, forward slashes.</summary>
    public required string RelativePath { get; init; }

    /// <summary>Repository-relative directory of the solution, forward slashes, no trailing slash.</summary>
    public required string RelativeDirectory { get; init; }

    /// <summary>CONTAINS anchor id: <c>sln:{SolutionName}</c> (ADR-013 D1, design §3.3).</summary>
    public string NodeId => "sln:" + SolutionName;

    /// <summary>Addressable project entries, in file order (deterministic, ADR-003).</summary>
    public IReadOnlyList<SlnProjectEntry> Projects { get; init; } = [];

    /// <summary>
    /// Human-readable read findings — malformed <c>Project(...)</c> lines, unresolvable entry paths.
    /// Non-empty never means the reader threw (ADR-013 D4, design §2.2 rule 3).
    /// </summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    /// <summary>True when the file looks like a solution at all (header, project line or Global block).</summary>
    /// <param name="content">Raw solution text.</param>
    public static bool LooksLikeSolution(string content)
        => content.Contains("Microsoft Visual Studio Solution File", StringComparison.OrdinalIgnoreCase) ||
           content.Contains("Project(\"{", StringComparison.Ordinal) ||
           Regex.IsMatch(content, @"^\s*Global\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Parses solution content; returns <c>null</c> when the text is not recognisable as a solution,
    /// and a partial result carrying <see cref="Diagnostics"/> when it is malformed but recognisable.
    /// Never throws for bad input content (ADR-013 D4).
    /// </summary>
    /// <param name="relativePath">Repository-relative path of the <c>.sln</c> file.</param>
    /// <param name="content">Raw file text (BOM, CRLF/LF, tabs tolerated).</param>
    public static SlnInfo? TryParse(string relativePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(content);

        try
        {
            var normalizedPath = relativePath.Replace('\\', '/');
            var directory = normalizedPath.Contains('/')
                ? normalizedPath[..normalizedPath.LastIndexOf('/')]
                : string.Empty;
            var name = Path.GetFileNameWithoutExtension(normalizedPath);

            if (string.IsNullOrWhiteSpace(name) || !LooksLikeSolution(content))
            {
                return null;
            }

            var projects = new List<SlnProjectEntry>();
            var diagnostics = new List<string>();
            var lineNo = 0;

            foreach (var rawLine in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                lineNo++;
                // BOM (only ever on the first line), tabs and leading whitespace are tolerated.
                var line = (lineNo == 1 ? rawLine.TrimStart('\uFEFF') : rawLine).Trim();
                if (!line.StartsWith("Project(", StringComparison.Ordinal))
                {
                    continue;
                }

                var match = ProjectLine.Match(line);
                if (!match.Success)
                {
                    // Malformed but recognised: report it, keep the rest of the solution usable.
                    diagnostics.Add($"Unparseable Project declaration at line {lineNo}.");
                    continue;
                }

                var typeGuid = match.Groups[1].Value.ToLowerInvariant();
                var entryName = match.Groups[2].Value;
                var entryPath = match.Groups[3].Value.Replace('\\', '/');
                var projectGuid = match.Groups[4].Value.ToLowerInvariant();

                if (typeGuid == SolutionFolderTypeGuid)
                {
                    continue; // solution folders carry no code (ADR-013 D4)
                }

                if (string.IsNullOrWhiteSpace(entryPath))
                {
                    diagnostics.Add($"Project entry '{entryName}' at line {lineNo} has no path.");
                    continue;
                }

                if (!IsProjectPath(entryPath))
                {
                    // vcxproj/sqlproj/etc. degrade quietly instead of inventing nodes.
                    continue;
                }

                projects.Add(new SlnProjectEntry(entryName, entryPath, typeGuid, projectGuid));
            }

            return new SlnInfo
            {
                SolutionName = name,
                RelativePath = normalizedPath,
                RelativeDirectory = directory,
                Projects = projects,
                Diagnostics = diagnostics,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="entryPath"/> names one of the recognised project extensions.</summary>
    /// <param name="entryPath">Forward-slash project path from a solution entry.</param>
    public static bool IsProjectPath(string entryPath)
    {
        if (string.IsNullOrWhiteSpace(entryPath))
        {
            return false;
        }

        var extension = Path.GetExtension(entryPath.TrimEnd('/'));
        foreach (var candidate in ProjectExtensions)
        {
            if (string.Equals(extension, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves a solution entry path against the solution directory into a repository-relative path,
    /// so entries can be reconciled against <c>DiscoveredFile.RelativePath</c> (ADR-013 D3).
    /// </summary>
    /// <param name="entry">The solution entry to resolve.</param>
    public string ResolveEntryPath(SlnProjectEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var combined = RelativeDirectory.Length > 0
            ? RelativeDirectory + "/" + entry.RelativePath
            : entry.RelativePath;

        return NormaliseSeparators(combined);
    }

    /// <summary>Collapses <c>../</c> segments and drops a leading <c>./</c>; forward slashes out.</summary>
    /// <param name="path">Any slash-separated repository-relative path.</param>
    private static string NormaliseSeparators(string path)
    {
        var segments = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == ".." && segments.Count > 0)
            {
                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }
}
