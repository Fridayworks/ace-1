namespace LibB;

/// <summary>
/// ADR-015 scenario 11 applied to the reference and constructor families: every written <c>Dup</c> here
/// is ambiguous (LibA.Shared.Dup vs LibB.Other.Dup), so the field type, the constructor parameter and
/// the field assignment each produce an unresolved-symbol finding and no edge (AC-60a, AC-59b).
/// </summary>
public class Gamma
{
    private readonly Dup _dup;

    /// <summary>Attempts to inject an ambiguous type.</summary>
    /// <param name="dup">The duplicate-named collaborator.</param>
    public Gamma(Dup dup)
    {
        _dup = dup;
    }
}
