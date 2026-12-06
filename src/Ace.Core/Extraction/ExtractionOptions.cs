using Ace.Core.Configuration;

namespace Ace.Core.Extraction;

/// <summary>
/// The extraction-facing projection of <see cref="AceOptions"/> (design §2.4). Keeping it a separate
/// record means the pipeline never reads process-wide configuration and stays deterministic in tests
/// (DC2-C1: configuration reaches ACE only through <c>AceOptionsFactory.Load(path, overlay)</c>).
/// </summary>
/// <remarks>
/// <b>Phase A:</b> these values are plumbing — nothing consumes <see cref="SemanticDepth"/>,
/// <see cref="MemberInclusion"/> or the Tier-2 caps yet, and the defaults reproduce today's behaviour
/// (ADR-008 D2's recommended <c>InRepo</c> is intentionally not the shipped default until Phase B).
/// </remarks>
/// <param name="SemanticDepth">Resolution tier for the run.</param>
/// <param name="RetryIncomplete">Whether an incomplete artefact may be rebuilt once per revision (ADR-012 D5).</param>
/// <param name="MemberInclusion">Which declared members become nodes (ADR-010 D7).</param>
/// <param name="MaxDiagnosticsPersisted">Per-category diagnostic sample cap (ADR-012 D6).</param>
/// <param name="Tier2MaxFiles">Tier-2 file cap; beyond it the run degrades to Tier 1 (ADR-014 D3).</param>
/// <param name="Tier2MaxSourceBytes">Tier-2 source-byte cap (ADR-014 D3).</param>
/// <param name="ReferenceAssemblyPath">Explicit reference directory, or empty to auto-probe (ADR-008 D4).</param>
public sealed record ExtractionOptions(
    SemanticDepthMode SemanticDepth = SemanticDepthMode.SyntaxOnly,
    bool RetryIncomplete = true,
    MemberInclusionMode MemberInclusion = MemberInclusionMode.Public,
    int MaxDiagnosticsPersisted = 200,
    int Tier2MaxFiles = 2_000,
    long Tier2MaxSourceBytes = 64L * 1024 * 1024,
    string ReferenceAssemblyPath = "")
{
    /// <summary>The documented defaults, identical to <see cref="AceOptions"/>'s.</summary>
    public static ExtractionOptions Default { get; } = new();

    /// <summary>Projects repository configuration onto the extraction-facing option record.</summary>
    /// <param name="options">Loaded ACE options (already normalized).</param>
    public static ExtractionOptions From(AceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new ExtractionOptions(
            options.SemanticDepth,
            options.RetryIncomplete,
            options.MemberInclusion,
            options.MaxDiagnosticsPersisted,
            options.Tier2MaxFiles,
            options.Tier2MaxSourceBytes,
            options.ReferenceAssemblyPath);
    }
}
