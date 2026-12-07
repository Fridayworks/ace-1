using Ace.Core.Extraction;
using Ace.Core.Models;

namespace Ace.Core.Graph;

/// <summary>
/// Production stage 6 (design §2.2 stage 6, §2.5 row 6, REQ-DC002-10): the interface form of
/// <see cref="RelationshipGraph.Create(ICodeGraph, GraphBuildRequest)"/>. Behaviourally unchanged from
/// DC-001 — referential-integrity gate, <c>rel_</c> dedup, deterministic ordering, <c>GraphId</c> — with the
/// DC-002 addition that completeness and capped diagnostics ride in on the request (design §2.7 correction 2).
/// </summary>
/// <remarks>
/// The id formulas are not touched here (DC2-C6) and neither <c>Completeness</c> nor <c>Diagnostics</c> is an
/// identity input (AC-75d, ADR-016 D4), so wrapping the factory cannot move a <c>GraphId</c>. This class
/// exists so <see cref="GraphExtractor"/> can be handed a stage-6 collaborator at all; it holds no logic of
/// its own, which is why it is internal.
/// </remarks>
internal sealed class DefaultGraphNormalizer : IGraphNormalizer
{
    /// <inheritdoc />
    public RelationshipGraph Normalize(ICodeGraph graph, GraphBuildRequest request)
        => RelationshipGraph.Create(graph, request);
}
