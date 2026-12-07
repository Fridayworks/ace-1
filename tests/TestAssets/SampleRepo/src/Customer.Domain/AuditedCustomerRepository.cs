namespace Customer.Domain;

/// <summary>
/// ADR-015 scenario 3 (in-repo inheritance): the base type is declared inside this repository, so
/// <c>INHERITS</c> resolves through the symbol table instead of stopping at <c>System.Object</c>.
/// </summary>
public class AuditedCustomerRepository : InMemoryCustomerRepository
{
    private readonly AuditTrail _trail = new();

    /// <summary>Writes through the base repository after recording the audit entry.</summary>
    /// <param name="customer">The customer to persist.</param>
    public void SaveAudited(Customer customer)
    {
        _trail.Record(customer);
    }
}

/// <summary>
/// A minimal in-repo collaborator, so the derived type also yields a resolved <c>CALLS</c> target
/// and a <c>REFERENCES</c> target rather than only an inheritance fact.
/// </summary>
public class AuditTrail
{
    /// <summary>Records one audit entry.</summary>
    /// <param name="customer">The customer the entry refers to.</param>
    public void Record(Customer customer)
    {
    }
}
