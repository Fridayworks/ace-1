namespace LibB;

/// <summary>
/// ADR-015 scenario 9 applied to the implementation family: the written base is an external BCL
/// interface, which Tier 1 cannot see. The site is attempted and reported as a depth limit (AC-46),
/// never emitted as an edge to an invented node.
/// </summary>
public class Widget : IComparable<Widget>
{
    /// <summary>A plain value property, so the file contributes no other relationship site.</summary>
    public int Sequence { get; set; }

    /// <summary>
    /// The property-type twin of <c>Beta._dup</c>: a property whose type name is declared twice must
    /// produce a property-type unresolved finding, not an edge to whichever <c>Dup</c> was scanned first
    /// (REQ-DC002-58, AC-60a).
    /// </summary>
    public Dup? Partner { get; set; }
}
