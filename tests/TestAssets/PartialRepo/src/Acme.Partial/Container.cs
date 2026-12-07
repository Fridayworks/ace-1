namespace Acme.Partial;

/// <summary>
/// A type containing a nested type, exercising the other half of DEF-003 (REQ-DC002-59). Tier 1 flattens a
/// nested type's namespace, but a relationship site declared inside the nested type must still bind to a
/// declaration entry and emit its edge rather than vanish without a diagnostic.
/// </summary>
public class Container
{
    /// <summary>A nested type hosting a relationship site.</summary>
    public class Node
    {
        /// <summary>Links by creating a ledger from within a nested type (nested declaration site).</summary>
        public void Link()
        {
            var ledger = new Ledger();
        }
    }
}
