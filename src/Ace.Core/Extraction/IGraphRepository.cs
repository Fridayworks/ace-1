using Ace.Core.Graph;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 7 of the extraction pipeline (REQ-DC002-10, ADR-009 D3/D4, ADR-012 D4).
/// Implemented <b>directly</b> by <see cref="JsonGraphStore"/> — there is no wrapper or adapter type
/// (design §2.2 rule 1, clarifying ADR-009 D2's table label).
/// </summary>
/// <remarks>
/// The four members are exactly what the facade uses today plus the one new member the repair path needs.
/// The legacy <c>ICodeGraph</c> overloads (<c>JsonGraphStore.cs:37</c>, <c>:117</c>) stay public on the class
/// and are deliberately <b>not</b> in the interface: DC-002 must not widen the contract surface without a
/// requirement. <see cref="Delete"/> is for explicit repair commands only — a rejected artefact is never
/// auto-deleted (ADR-012 D4, NFR-04).
/// </remarks>
public interface IGraphRepository
{
    /// <summary>Loads the persisted snapshot, or null when absent, foreign or rejected by a staleness gate.</summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="policy">Staleness gates (schema-major, analyzer, revision) — unchanged semantics (ADR-016 D5).</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    RelationshipGraph? Load(string repositoryRoot, GraphLoadPolicy policy, string indexDirectory = ".ace");

    /// <summary>Persists the single graph artefact atomically (temp file + replace).</summary>
    /// <param name="graph">Normalised snapshot.</param>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    void Save(RelationshipGraph graph, string repositoryRoot, string indexDirectory = ".ace");

    /// <summary>True when a graph artefact exists for the repository.</summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    bool Exists(string repositoryRoot, string indexDirectory = ".ace");

    /// <summary>Explicitly removes the artefact; reserved for repair commands, never automatic (ADR-012 D4).</summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    /// <returns>True when an artefact was present and removed.</returns>
    bool Delete(string repositoryRoot, string indexDirectory = ".ace");
}
