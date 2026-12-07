namespace LibB;

/// <summary>
/// ADR-015 scenario 11 applied to the TESTS family (REQ-DC002-51, AC-49b): by the naming convention this
/// type's subject is <c>Dup</c>, which CycleRepo declares twice (LibA.Shared.Dup and LibB.Other.Dup).
/// A first-match heuristic would emit an edge to whichever declaration was scanned first; the extractor
/// reports the ambiguity and emits nothing.
/// </summary>
/// <remarks>
/// It lives under <c>src/LibB</c> rather than a <c>tests/</c> directory on purpose: the corpus must not
/// grow a fourth project, and the TESTS classification is a type convention, not a path one
/// (<c>GraphInventory.IsTestType</c>).
/// </remarks>
public class DupTests
{
    /// <summary>Has no body worth referencing: the finding under test is the subject name itself.</summary>
    public void BothDupCandidatesMatch()
    {
    }
}
