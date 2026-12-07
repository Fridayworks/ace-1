using Ace.Core.Discovery;
using Ace.Core.Extraction;

namespace Ace.Core.Graph;

/// <summary>
/// Production stage 2 (design §2.2 stage 2, §2.5 row 2, ADR-013 D4, REQ-DC002-10): turns discovered
/// <c>.csproj</c> / <c>.sln</c> entries into <see cref="CsprojInfo"/> and <see cref="SlnInfo"/> using the
/// existing MSBuild-free readers, so the pipeline needs no new package (DC2-C7).
/// </summary>
/// <remarks>
/// <para>
/// <b>Totality (§2.2 rule 3, task item 5).</b> Malformed solution or project text must reach the run record
/// as data, never as an exception. <see cref="SlnInfo.TryParse"/> is already total for recognisable input;
/// this stage additionally wraps both readers so that even an unexpected reader fault degrades to one
/// <see cref="ExtractionDiagnosticCategory.ExtractionFailure"/> diagnostic plus a skipped file. A file that
/// cannot be read is a skip, not a failure (the caller's reader returns <c>null</c>).
/// </para>
/// <para>
/// Content is obtained through <paramref name="readContent"/> rather than by opening files here: the design
/// puts file I/O and its parallelism in the facade (§5 flow step 5, §2.4 bullet 3, §7.3 "single knob"), and
/// a stage that reads the disk itself could not be unit-tested "with no build and no disk" (§2.5).
/// </para>
/// <para>
/// Findings are exposed through <see cref="Diagnostics"/> because the frozen
/// <see cref="IProjectExtractor"/> signature returns only the two lists (§2.6: contracts conform, do not
/// redesign); <c>GraphExtractor</c> collects them through <see cref="IStageDiagnosticsSource"/>.
/// </para>
/// </remarks>
/// <param name="readContent">Content provider for one discovered file; <c>null</c> means unreadable.</param>
internal sealed class ProjectFileExtractor(Func<DiscoveredFile, string?> readContent) : IProjectExtractor, IStageDiagnosticsSource
{
    private readonly List<ExtractionDiagnostic> _diagnostics = [];

    /// <inheritdoc />
    public IReadOnlyList<ExtractionDiagnostic> Diagnostics => _diagnostics;

    /// <inheritdoc />
    public IReadOnlyList<CsprojInfo> ExtractProjects(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var results = new List<CsprojInfo>();
        foreach (var file in files.Where(f => f.Category == FileCategory.Project)
                     .OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var content = Read(file);
            if (content is null)
            {
                continue;
            }

            try
            {
                if (CsprojInfo.TryParse(file.RelativePath, content) is { } info)
                {
                    results.Add(info);
                }
                else
                {
                    // An unreadable-as-project .csproj is a real gap: it must be reported, because the
                    // projects it would have contributed are missing from the graph (ADR-012 D2).
                    Add(ExtractionDiagnosticCategory.UnsupportedSyntax, "error", file.RelativePath,
                        $"The file is classified as a project but is not parsable MSBuild; its " +
                        "references contribute no edges.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Add(ExtractionDiagnosticCategory.ExtractionFailure, "error", file.RelativePath,
                    $"Project parsing faulted for '{file.RelativePath}': {ex.GetType().Name}: {ex.Message}");
            }
        }

        return results;
    }

    /// <inheritdoc />
    public IReadOnlyList<SlnInfo> ExtractSolutions(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var results = new List<SlnInfo>();
        foreach (var file in files.Where(f => f.Category == FileCategory.Solution)
                     .OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var content = Read(file);
            if (content is null)
            {
                continue;
            }

            try
            {
                var solution = SlnInfo.TryParse(file.RelativePath, content);
                if (solution is null)
                {
                    // Not recognisable as a solution at all: a finding, never a throw (task item 5). The
                    // category follows the design's failure matrix ("§5.3 row 3: .sln malformed / BOM / CRLF →
                    // SlnInfo.TryParse returns null → MissingProjectReference, no exception", ADR-013 D5),
                    // i.e. what the solution was supposed to contribute is unreachable.
                    Add(ExtractionDiagnosticCategory.MissingProjectReference, "error", file.RelativePath,
                        $"'{file.RelativePath}' is classified as a solution but is not readable as one; " +
                        "no Solution node or solution CONTAINS edges are produced from it.");
                    continue;
                }

                results.Add(solution);
                foreach (var message in solution.Diagnostics)
                {
                    Add(ExtractionDiagnosticCategory.MissingProjectReference, "warning", file.RelativePath, message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Add(ExtractionDiagnosticCategory.ExtractionFailure, "error", file.RelativePath,
                    $"Solution parsing faulted for '{file.RelativePath}': {ex.GetType().Name}: {ex.Message}");
            }
        }

        return results;
    }

    private string? Read(DiscoveredFile file)
    {
        try
        {
            return readContent(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Add(ExtractionDiagnosticCategory category, string severity, string relativePath, string message)
        => _diagnostics.Add(new ExtractionDiagnostic(
            category, severity, "projects", relativePath, 0, 0, message, null, 1));
}

/// <summary>
/// A stage that accumulates findings outside its frozen return type (design §2.2 rule 3). Internal on
/// purpose: <see cref="IProjectExtractor"/>'s signature is frozen (§2.6) and widening it for one
/// collaborator would force every implementer to carry the list.
/// </summary>
internal interface IStageDiagnosticsSource
{
    /// <summary>Findings recorded by the stage during the most recent run, in emission order.</summary>
    IReadOnlyList<ExtractionDiagnostic> Diagnostics { get; }
}
