namespace Acme.Partial;

/// <summary>
/// First half of a partial class split across two files (REQ-DC002-59 / DEF-003 cross-file declaration
/// probe). The <c>Open</c> creation site's containing type is recorded in this file; the sibling
/// declaration in <c>Session.Details.cs</c> must resolve against the same type node even though its
/// relationship site physically lives in a different file.
/// </summary>
public partial class Session
{
    /// <summary>Opens a session by creating a ledger (partial declaration site, half one).</summary>
    public void Open()
    {
        var ledger = new Ledger();
    }
}
