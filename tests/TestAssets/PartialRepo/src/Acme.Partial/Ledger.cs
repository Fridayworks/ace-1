namespace Acme.Partial;

/// <summary>
/// A collaborator created from both a cross-file partial declaration site and a nested declaration site.
/// It is the shared target of every DEF-003 probe edge, so a silently dropped site would show up as a
/// missing edge into this type.
/// </summary>
public class Ledger
{
}
