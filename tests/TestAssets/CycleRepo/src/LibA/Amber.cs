namespace LibA;

/// <summary>
/// ADR-015 scenario 11 applied to the inheritance family: the written base name <c>Dup</c> is declared
/// twice in the repository (LibA.Shared.Dup and LibB.Other.Dup) and neither the enclosing namespace nor
/// the file's usings place it, so an INHERITS endpoint must be reported as ambiguous — never guessed.
/// </summary>
public class Amber : Dup
{
}
