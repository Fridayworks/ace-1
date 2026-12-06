namespace Ace.Core.Configuration;

/// <summary>
/// One allowed-layer-direction rule for architecture analysis (FR-011).
/// Layers are ordered outer-to-inner (e.g. Controller, Service, Repository);
/// a component in layer i may depend only on layers with a higher index.
/// </summary>
public sealed record ArchitectureRule
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Layers ordered from outermost to innermost.</summary>
    public List<string> Layers { get; set; } = [];
}

/// <summary>
/// How much semantic resolution the extractor performs (ADR-008 D2). Named values are persisted as
/// strings on <c>AnalysisCompleteness.SemanticDepth</c>, so the member names are part of the artefact
/// vocabulary and must not be renamed (DC2-C6).
/// </summary>
public enum SemanticDepthMode
{
    /// <summary>Tier 1 floor: syntax-only parsing plus the repository-wide symbol table (ADR-008 D1). Today's behaviour.</summary>
    SyntaxOnly,

    /// <summary>Repository-internal semantic model; requires retained trees (ADR-008 D2, not implemented in Phase A).</summary>
    InRepo,

    /// <summary>Tier 2: a shared <c>CSharpCompilation</c> with reference probing (ADR-008 D4/D5, opt-in, default off).</summary>
    Compilation,
}

/// <summary>
/// Which declared members become graph nodes (ADR-010 D7). REQ-DC002-37 asks for public Property
/// symbols, not for every private member, so the default keeps node counts bounded (NFR-05).
/// </summary>
public enum MemberInclusionMode
{
    /// <summary>Public methods, constructors and properties. Today's effective behaviour plus the DC-002 additions.</summary>
    Public,

    /// <summary>Every declared member, including private ones. Not the default: graph-size bound (NFR-05).</summary>
    All,
}

/// <summary>
/// ACE configuration (SRS §19). Loaded by <see cref="AceOptionsFactory"/> from
/// defaults → optional <c>ace.json</c> in the repository root → <c>ACE__*</c>
/// environment variables (later sources win).
/// </summary>
public sealed class AceOptions
{
    /// <summary>Configuration section name used by ace.json and ACE__* environment variables.</summary>
    public const string SectionName = "ace";

    /// <summary>Directory (relative to the repository root) where ACE stores index and graph data.</summary>
    public string IndexPath { get; set; } = ".ace";

    /// <summary>Maximum degree of parallelism for enumeration/hashing/parsing. Clamped to 1..64.</summary>
    public int MaxParallelism { get; set; } = ClampParallelism(Environment.ProcessorCount);

    /// <summary>Whether ACE may shell out to git for change detection (FR-007).</summary>
    public bool EnableGitAnalysis { get; set; }

    /// <summary>Whether architecture-rule analysis is enabled (FR-011). Defaults to true (SRS §19).</summary>
    public bool EnableArchitectureAnalysis { get; set; } = true;

    /// <summary>Directory names excluded from discovery/indexing. Compared case-insensitively.</summary>
    public List<string> ExclusionPatterns { get; set; } =
    [
        ".git",
        "bin",
        "obj",
        "node_modules",
        "packages",
        ".vscode",
        ".idea",
    ];

    /// <summary>
    /// Glob-style patterns for files ACE must never index or expose (SR-006).
    /// Compared case-insensitively.
    /// </summary>
    public List<string> SensitiveFilePatterns { get; set; } =
    [
        ".env",
        "*.key",
        "*.pem",
        "secrets.json",
        "credentials.json",
    ];

    /// <summary>Allowed-layer-direction rules for architecture analysis.</summary>
    public List<ArchitectureRule> ArchitectureRules { get; set; } = [];

    /// <summary>
    /// Resolution tier of the extractor (ADR-008 D2). Default <see cref="SemanticDepthMode.SyntaxOnly"/>:
    /// ADR-008 recommends <c>InRepo</c>, but ACE-DC-002 Phase A keeps today's observable behaviour exactly
    /// and the option is inert plumbing until Phase B/C flip the consumers.
    /// </summary>
    public SemanticDepthMode SemanticDepth { get; set; } = SemanticDepthMode.SyntaxOnly;

    /// <summary>
    /// Whether a persisted-but-incomplete graph triggers one bounded rebuild (ADR-012 D5, RCA R4).
    /// Default <c>true</c>; consumed by the facade rebuild predicate in Phase B, inert in Phase A.
    /// </summary>
    public bool RetryIncomplete { get; set; } = true;

    /// <summary>Which declared members become nodes (ADR-010 D7). Default <see cref="MemberInclusionMode.Public"/>.</summary>
    public MemberInclusionMode MemberInclusion { get; set; } = MemberInclusionMode.Public;

    /// <summary>
    /// Upper bound of persisted diagnostic samples per category; counts stay exact (ADR-012 D6, AC-74d).
    /// Default 200. Consumed by the persistence path in Phase B.
    /// </summary>
    public int MaxDiagnosticsPersisted { get; set; } = 200;

    /// <summary>
    /// Tier-2 file cap: above it the extractor degrades to Tier 1 with an
    /// <c>IncompleteSemanticAnalysis</c> diagnostic instead of failing (ADR-014 D3). Default 2,000.
    /// </summary>
    public int Tier2MaxFiles { get; set; } = 2_000;

    /// <summary>
    /// Tier-2 source-byte cap (ADR-014 D3). Default 64 MB. Degrades to Tier 1 rather than throwing.
    /// </summary>
    public long Tier2MaxSourceBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>
    /// Explicit reference-assembly directory used as ADR-008 D4 probe step (iii); empty means auto-probe.
    /// Never required in Tier 1, so the default empty value keeps behaviour unchanged.
    /// </summary>
    public string ReferenceAssemblyPath { get; set; } = string.Empty;

    /// <summary>Lower bound for <see cref="MaxParallelism"/>.</summary>
    public const int MinParallelism = 1;

    /// <summary>Upper bound for <see cref="MaxParallelism"/>.</summary>
    public const int MaxAllowedParallelism = 64;

    /// <summary>Clamps a parallelism value into the supported 1..64 range.</summary>
    public static int ClampParallelism(int value) => Math.Clamp(value, MinParallelism, MaxAllowedParallelism);

    /// <summary>Re-applies invariants after external binding (config files, environment).</summary>
    public void Normalize()
    {
        MaxParallelism = ClampParallelism(MaxParallelism);

        // Containment (SR-005): the index directory must be a plain root-relative name —
        // rooted paths or '.'/'..' segments would move ACE artifacts outside the repository.
        if (string.IsNullOrWhiteSpace(IndexPath) ||
            Path.IsPathRooted(IndexPath) ||
            ContainsTraversalSegment(IndexPath))
        {
            IndexPath = ".ace";
        }

        ExclusionPatterns ??= [];
        SensitiveFilePatterns ??= [];
        ArchitectureRules ??= [];

        // Extraction options (ADR-008/-010/-012/-014): a non-positive value is a misconfiguration, not a
        // policy, so it falls back to the documented default instead of disabling the guard.
        if (MaxDiagnosticsPersisted <= 0)
        {
            MaxDiagnosticsPersisted = 200;
        }

        if (Tier2MaxFiles <= 0)
        {
            Tier2MaxFiles = 2_000;
        }

        if (Tier2MaxSourceBytes <= 0)
        {
            Tier2MaxSourceBytes = 64L * 1024 * 1024;
        }

        ReferenceAssemblyPath ??= string.Empty;
    }

    /// <summary>True when any path segment is '.' or '..'.</summary>
    private static bool ContainsTraversalSegment(string path)
        => path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment is "." or "..");
}
