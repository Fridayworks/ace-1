using Acme.Core;

namespace Acme.App;

/// <summary>Executes a worker; the constructor-injection fixture (AC-55a, AC-55c).</summary>
public class Runner
{
    private readonly IWorker _worker;

    /// <summary>Injects the worker.</summary>
    /// <param name="worker">The worker to run.</param>
    public Runner(IWorker worker)
    {
        _worker = worker;
    }

    /// <summary>Runs the injected worker.</summary>
    public void Run()
    {
        _worker.DoWork();
    }
}
