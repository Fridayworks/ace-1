using Ace.Core.Models;

namespace Ace.Core.Graph;

/// <summary>
/// The ONE writer of an edge's source site and the ONE reader that derives its legacy
/// <c>GraphEdge.Location</c> string from it (ADR-011 D2). Before Phase B every call site formatted its
/// own <c>$"{path}:{line}"</c> string, so the string could disagree with the structured site and the
/// graph had two sources of truth for one fact.
/// </summary>
/// <remarks>
/// design §2.4 / ADR-011 Amendment 2: <c>Location</c> stays populated for existing consumers, but it is
/// now <i>derived</i>. The derived form is deliberately identical to the pre-Phase-B string
/// (<c>path:line</c> when a line is known, bare <c>path</c> otherwise) so the DC-001 expectations about
/// evidence strings keep holding; the structured <c>Site</c> is the authoritative field.
/// </remarks>
internal static class GraphSites
{
    /// <summary>
    /// Builds a site. A zero line/column means "unknown" and is omitted from the derived location,
    /// which is how a file-level fact (a solution declaration) differs from a line-level one.
    /// </summary>
    /// <param name="relativePath">Repository-relative path with forward slashes.</param>
    /// <param name="startLine">1-based start line, or 0 when the fact is file-level.</param>
    /// <param name="startColumn">1-based start column, or 0 when unknown.</param>
    /// <param name="endLine">1-based end line, or 0 when unknown.</param>
    /// <param name="endColumn">1-based end column, or 0 when unknown.</param>
    /// <returns>The structured site; never null.</returns>
    internal static SourceLocation Create(
        string relativePath,
        int startLine = 0,
        int startColumn = 0,
        int endLine = 0,
        int endColumn = 0)
        => new()
        {
            RelativePath = relativePath,
            StartLine = startLine,
            StartColumn = startColumn,
            EndLine = endLine,
            EndColumn = endColumn,
        };

    /// <summary>
    /// Derives the legacy evidence string from a site: <c>path:line</c> when a line is known, bare
    /// <c>path</c> for a file-level fact, empty when there is no site at all.
    /// </summary>
    /// <param name="site">The structured site, or null.</param>
    /// <returns>The derived location string.</returns>
    internal static string LocationOf(SourceLocation? site)
    {
        if (site is null || string.IsNullOrEmpty(site.RelativePath))
        {
            return string.Empty;
        }

        return site.StartLine > 0 ? $"{site.RelativePath}:{site.StartLine}" : site.RelativePath;
    }
}
