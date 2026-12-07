namespace Acme.Partial;

/// <summary>
/// Second half of <see cref="Session"/> declared in a different file. This is the DEF-003 reproducer: the
/// <c>Close</c> creation site's containing type is <c>Session</c> but the site lives here, not in the file
/// that owns the first declaration. A declaration index keyed only to a single owning file would drop this
/// edge silently, violating the confirmed-edges-only ledger (REQ-DC002-59, AC-59b).
/// </summary>
public partial class Session
{
    /// <summary>Closes the session by creating a ledger (partial declaration site, half two).</summary>
    public void Close()
    {
        var ledger = new Ledger();
    }
}
