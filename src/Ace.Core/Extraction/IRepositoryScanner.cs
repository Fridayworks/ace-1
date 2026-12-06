using Ace.Core.Discovery;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 1 of the extraction pipeline (REQ-DC002-10, ADR-009 D1).
/// Carved around the existing <c>RepositoryDiscovery.Discover(string rootPath) → DiscoveryResult</c>
/// seam (<c>Discovery/RepositoryDiscovery.cs:96</c>): the scanner enumerates a repository and classifies
/// files without parsing them.
/// </summary>
/// <remarks>
/// Declared in Phase A as a contract only; <c>RepositoryDiscovery</c> remains the production implementation
/// and is unchanged (design §1.4, "UNCHANGED (interface declaration only)"). Implementations must be
/// side-effect-free: discovery never writes into the scanned repository.
/// </remarks>
public interface IRepositoryScanner
{
    /// <summary>Scans <paramref name="repositoryRoot"/> and returns the classified file set.</summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="ct">Cancellation token.</param>
    DiscoveryResult Scan(string repositoryRoot, CancellationToken ct = default);
}
