namespace Acme.App;

/// <summary>
/// The container abstraction the composition root talks to. The method is deliberately named like a
/// container registration so the DI-registration rule (AC-55b) has an in-repo call site whose receiver
/// Tier 1 can actually type.
/// </summary>
public interface IRegistry
{
    /// <summary>Registers a service/implementation pair.</summary>
    /// <typeparam name="TService">Service type.</typeparam>
    /// <typeparam name="TImplementation">Implementation type.</typeparam>
    public void AddSingleton<TService, TImplementation>();
}
