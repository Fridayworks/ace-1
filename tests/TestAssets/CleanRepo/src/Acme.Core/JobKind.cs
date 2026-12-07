namespace Acme.Core;

/// <summary>How a ticket is scheduled (ADR-010 D1: enum values are data, never nodes).</summary>
public enum JobKind
{
    /// <summary>Run immediately.</summary>
    Immediate = 0,

    /// <summary>Run later.</summary>
    Queued = 1,
}
