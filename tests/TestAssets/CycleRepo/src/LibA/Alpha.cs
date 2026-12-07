using LibB;

namespace LibA;

/// <summary>One half of the type-level dependency cycle (ADR-015 D2, scenario 8).</summary>
public class Alpha
{
    private Beta? _beta;

    /// <summary>Handles an integer.</summary>
    /// <param name="value">A value.</param>
    public void Handle(int value)
    {
    }

    /// <summary>Handles text. Same name, same arity: an ambiguity Tier 1 must report, not resolve.</summary>
    /// <param name="value">A value.</param>
    public void Handle(string value)
    {
    }

    /// <summary>Calls the ambiguous overload pair (AC-60a).</summary>
    public void Run()
    {
        Handle(1);
    }
}
