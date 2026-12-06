using Ace.Core.Discovery;
using Ace.Core.Graph;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 2 of the extraction pipeline (REQ-DC002-10, ADR-009 D1, ADR-013 D4).
/// Content-in, object-out: this stage performs <b>no file I/O</b> — callers hand it the already
/// discovered file list plus the text they read, so the stage is unit-testable without a disk
/// (design §2.5 row 2).
/// </summary>
/// <remarks>
/// Mirrors <c>CsprojInfo.TryParse(string relativePath, string content) → CsprojInfo?</c>
/// (<c>Graph/CsprojInfo.cs:35</c>) and the new <c>SlnInfo.TryParse</c>. Malformed project or solution
/// content yields a null/partial result and a diagnostic, never an exception (design §2.2 rule 3).
/// </remarks>
public interface IProjectExtractor
{
    /// <summary>Extracts project metadata from the discovered project files.</summary>
    /// <param name="files">Discovered files (all categories; the extractor filters).</param>
    /// <param name="ct">Cancellation token.</param>
    IReadOnlyList<CsprojInfo> ExtractProjects(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default);

    /// <summary>Extracts solution membership from the discovered solution files (ADR-013).</summary>
    /// <param name="files">Discovered files (all categories; the extractor filters).</param>
    /// <param name="ct">Cancellation token.</param>
    IReadOnlyList<SlnInfo> ExtractSolutions(IReadOnlyList<DiscoveredFile> files, CancellationToken ct = default);
}
