namespace Acme.Core;

/// <summary>
/// Derives from <see cref="WorkerBase"/> and implements <see cref="IWorker"/>, takes its collaborator
/// through the constructor and assigns it to a field: the AC-45 / AC-55a / AC-55c fixture.
/// </summary>
public class FastWorker : WorkerBase, IWorker
{
    private readonly WorkerBase _inner;

    /// <summary>Wraps an inner worker.</summary>
    /// <param name="inner">The delegate.</param>
    public FastWorker(WorkerBase inner)
    {
        _inner = inner;
    }

    /// <summary>Runs the inner worker, then counts a pass.</summary>
    public void DoWork()
    {
        _inner.Begin();
        Count();
    }

    /// <summary>Counts one pass.</summary>
    public void Count()
    {
    }
}
