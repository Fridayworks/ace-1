namespace Customer.Domain;

/// <summary>
/// ADR-015 scenario 6 (overloads): one name declared twice with different arity. Each declaration
/// becomes its own member node, and the call resolver distinguishes them by name + arity (ADR-008 D1)
/// instead of taking the first candidate that shares a name (<c>pool[0]</c>).
/// </summary>
public class PricingPolicy
{
    /// <summary>Unit price of a customer's spend.</summary>
    /// <param name="customer">The customer being priced.</param>
    /// <returns>The unit price.</returns>
    public decimal Price(Customer customer) => customer.TotalSpent;

    /// <summary>Price of a quantity of the customer's spend.</summary>
    /// <param name="customer">The customer being priced.</param>
    /// <param name="quantity">How many units.</param>
    /// <returns>The line total.</returns>
    public decimal Price(Customer customer, int quantity) => customer.TotalSpent * quantity;
}

/// <summary>
/// Consumes <see cref="PricingPolicy"/> so scenario 6 also produces call candidates: the two calls
/// differ only in arity, which is exactly the input the arity-matched resolver needs.
/// </summary>
public class OrderPricer
{
    private readonly PricingPolicy _policy;

    /// <summary>Injects the pricing policy (constructor-dependency family).</summary>
    /// <param name="policy">The policy to use.</param>
    public OrderPricer(PricingPolicy policy)
    {
        _policy = policy;
    }

    /// <summary>Prices a single unit.</summary>
    /// <param name="customer">The customer being priced.</param>
    /// <returns>The unit price.</returns>
    public decimal Single(Customer customer) => _policy.Price(customer);

    /// <summary>Prices a line of two units.</summary>
    /// <param name="customer">The customer being priced.</param>
    /// <returns>The line total.</returns>
    public decimal Bulk(Customer customer) => _policy.Price(customer, 2);
}
