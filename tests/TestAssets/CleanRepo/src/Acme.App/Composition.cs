using Acme.Core;

namespace Acme.App;

/// <summary>Composition root: the DI-registration fixture (AC-55b).</summary>
public class Composition
{
    /// <summary>Registers the application's workers.</summary>
    /// <param name="registry">The container.</param>
    public void Register(IRegistry registry)
    {
        registry.AddSingleton<IWorker, FastWorker>();
    }
}
