namespace Acme.Core;

/// <summary>A scheduled unit; a struct, to pin ADR-010 D1's Struct node kind.</summary>
public struct JobTicket
{
    /// <summary>The scheduling mode (property/field type reference, REQ-DC002-56).</summary>
    public JobKind Kind;
}
