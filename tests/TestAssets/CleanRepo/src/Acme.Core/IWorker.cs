namespace Acme.Core;

/// <summary>A unit of work the graph can point at (interface implementation fixture, AC-45).</summary>
public interface IWorker
{
    /// <summary>Performs the work.</summary>
    public void DoWork();
}
