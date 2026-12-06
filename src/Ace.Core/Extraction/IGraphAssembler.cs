using Ace.Core.Graph;
using Ace.Core.Parsing;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 5 of the extraction pipeline (REQ-DC002-10, ADR-009 D1, ADR-013 D1/D2). Carved around
/// <c>GraphBuilder.Build(IReadOnlyCollection&lt;AnalyzedFile&gt;, IReadOnlyCollection&lt;CsprojInfo&gt;)</c>
/// (<c>Graph/GraphBuilder.cs:53</c>) plus the two new hierarchy inputs: solutions (ADR-013) and the
/// repository identity that anchors <c>repo:</c>.
/// </summary>
public interface IGraphAssembler
{
    /// <summary>Assembles the node/edge graph, including the CONTAINS hierarchy.</summary>
    /// <param name="files">Stage-3 outputs.</param>
    /// <param name="projects">Stage-2 project metadata (drives Project/Namespace nodes, DEPENDS_ON).</param>
    /// <param name="solutions">NEW input (ADR-013) — the only additive parameter: solution membership.</param>
    /// <param name="identity">Repository identity backing the path-free <c>repo:</c> anchor node.</param>
    /// <param name="ct">Cancellation token.</param>
    ICodeGraph Assemble(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        CancellationToken ct = default);
}

/// <summary>
/// Machine-independent repository identity for the hierarchy anchor (ADR-013 D1).
/// The <c>repo:</c> node id is a <b>literal constant</b> — deliberately path-free so <c>GraphId</c>
/// cannot become machine-dependent — while <see cref="RootPath"/> rides on node metadata, which is
/// never an identity input (<c>RelationshipGraph.cs:167-182</c>).
/// </summary>
/// <param name="RootPath">Absolute repository root (display / metadata only).</param>
/// <param name="Name">Directory name of the root, used as the anchor node's display name.</param>
/// <param name="Revision">Repository revision per ADR-006 (git sha, or a <c>ch:</c> content hash).</param>
public sealed record RepositoryIdentity(string RootPath, string Name, string Revision)
{
    /// <summary>The literal, path-free CONTAINS anchor id (ADR-013 D1).</summary>
    public const string NodeId = "repo:";

    /// <summary>Builds an identity from a root path, deriving the display name from its directory.</summary>
    /// <param name="rootPath">Absolute repository root.</param>
    /// <param name="revision">Repository revision (ADR-006: never empty).</param>
    public static RepositoryIdentity Create(string rootPath, string revision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        var trimmed = rootPath.TrimEnd('/', '\\');
        var name = Path.GetFileName(trimmed);
        return new RepositoryIdentity(trimmed, name.Length > 0 ? name : trimmed, revision);
    }
}
