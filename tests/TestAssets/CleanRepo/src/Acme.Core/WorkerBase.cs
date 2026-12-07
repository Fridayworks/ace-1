namespace Acme.Core;

/// <summary>Shared behaviour that <see cref="FastWorker"/> derives from (in-repo inheritance, AC-45).</summary>
public abstract class WorkerBase
{
    /// <summary>Marks the start of a run.</summary>
    public void Begin()
    {
    }

    /// <summary>Performs one step of a run.</summary>
    public void Step()
    {
    }

    /// <summary>The ticket this worker runs (property-type reference, REQ-DC002-56).</summary>
    public JobTicket Ticket { get; set; }
}
