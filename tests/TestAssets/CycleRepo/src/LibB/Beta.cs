using LibA;

namespace LibB;

/// <summary>
/// The other half of the cycle, and the holder of the duplicate-name ambiguity
/// (ADR-015 D2, scenario 11).
/// </summary>
public class Beta
{
    private Alpha _alpha;

    private Dup _dup;

    /// <summary>Touches the cycle partner.</summary>
    public void Touch()
    {
        _alpha.Run();
    }
}
