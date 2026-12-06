using Ace.Core.Extraction;

namespace Ace.Core.Parsing;

/// <summary>
/// A type known to the repository, in the form the symbol table keys on.
/// </summary>
/// <param name="QualifiedName">Namespace-qualified type name, e.g. <c>Customer.Domain.Customer</c>.</param>
/// <param name="SimpleName">Unqualified declaration name.</param>
/// <param name="Namespace">Declaring namespace, empty for the global namespace.</param>
/// <param name="RelativePath">Repository-relative path of the declaring file.</param>
/// <param name="Kind">Syntactic type kind.</param>
public sealed record TypeSymbol(
    string QualifiedName,
    string SimpleName,
    string Namespace,
    string RelativePath,
    TypeKind Kind);

/// <summary>
/// Repository-wide, scope-aware Tier-1 symbol registry (ADR-008 D1 Option A, design §1.3 stage 3.5,
/// design §1.4 <c>Parsing/RepositorySymbolTable.cs</c>). It is built from the already-collected
/// <see cref="AnalyzedFile"/> set — no compilation, no new package, no file I/O — and answers the two
/// questions the graph needs: which qualified type does this written name denote, and does this type
/// declare this member.
/// </summary>
/// <remarks>
/// <para>
/// It exists to retire the two arbitrary-winner heurisms in the builder
/// (<c>GraphBuilder.cs:508</c> <c>pool[0]</c>, <c>:524</c> <c>ids[0]</c>). Those two expressions live in the
/// <em>relationship</em> path, whose migration to this table is Phase B (task contract boundaries:
/// "NO relationship-extractor migration … keep both call-sites compiling"). In this slice the table is the
/// authoritative inventory of the <em>node/hierarchy</em> path: <c>GraphBuilder</c> fills it while it emits
/// type nodes, and its answers are exposed for resolution and reporting.
/// </para>
/// <para>
/// <b>DC2-C4:</b> ambiguity is reported, never guessed past. <see cref="ResolveType"/> and
/// <see cref="ResolveMethod"/> return a null id plus the candidate list whenever more than one symbol is
/// equally plausible, so the caller emits an <c>UnresolvedSymbol</c> diagnostic instead of inventing an
/// edge (AC-60a, AC-59b).
/// </para>
/// <para>
/// Determinism (ADR-003): every candidate list is sorted with <see cref="StringComparer.Ordinal"/>, and
/// lookup never depends on insertion order, file-system order or machine state. Single-writer by design;
/// callers populate it after per-file analysis, not concurrently.
/// </para>
/// </remarks>
public sealed class RepositorySymbolTable : IResolutionContext
{
    /// <summary>Separator between a type key and a member name in a member key.</summary>
    public const char MemberSeparator = '#';

    private readonly Dictionary<string, TypeSymbol> _typesByQualifiedName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeSymbol>> _typesBySimpleName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _membersByTypeKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _usingsByFile = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ambiguousNames = new(StringComparer.Ordinal);

    /// <summary>Number of distinct types registered (used by completeness reporting and tests).</summary>
    public int TypeCount => _typesByQualifiedName.Count;

    /// <summary>Registers one file's extracted symbols. Idempotent for repeated identical content.</summary>
    /// <param name="analysis">Analyzer output for a single file.</param>
    public void Add(FileAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);

        _usingsByFile[analysis.FilePath] = analysis.Usings;

        foreach (var type in analysis.Types)
        {
            var qualifiedName = type.Namespace.Length > 0 ? $"{type.Namespace}.{type.Name}" : type.Name;
            var symbol = new TypeSymbol(qualifiedName, type.Name, type.Namespace, analysis.FilePath, type.Kind);

            if (_typesByQualifiedName.TryGetValue(qualifiedName, out var existing))
            {
                if (existing.RelativePath == symbol.RelativePath && existing.Kind == symbol.Kind)
                {
                    continue; // identical re-registration of one file: a no-op, not an ambiguity
                }

                // The same qualified name declared by two different files is itself a finding (DC2-C4).
                _ambiguousNames.Add(qualifiedName);
                continue;
            }

            _typesByQualifiedName[qualifiedName] = symbol;

            if (!_typesBySimpleName.TryGetValue(type.Name, out var bySimple))
            {
                bySimple = [];
                _typesBySimpleName[type.Name] = bySimple;
            }

            bySimple.Add(symbol);
            if (bySimple.Count > 1)
            {
                _ambiguousNames.Add(type.Name);
            }

            foreach (var member in type.Members)
            {
                if (member.Kind is not (MemberKind.Method or MemberKind.Constructor))
                {
                    continue; // only callable members take part in method resolution (ADR-008 D1)
                }

                var key = MemberKey(qualifiedName, member.Name, member.ParameterTypes.Count);
                if (!_membersByTypeKey.TryGetValue(qualifiedName, out var members))
                {
                    members = [];
                    _membersByTypeKey[qualifiedName] = members;
                }

                members.Add(key);
            }
        }
    }

    /// <summary>
    /// Resolves a written type name to a repository type key, namespace- then using- then simple-name aware,
    /// in that precedence order.
    /// </summary>
    /// <param name="simpleOrQualifiedName">Type name as written in source (generic arguments are stripped).</param>
    /// <param name="fromNamespace">Namespace of the referring declaration, empty for global.</param>
    /// <param name="usings">Using directives of the referring file, in source order.</param>
    public ResolveResult ResolveType(string simpleOrQualifiedName, string fromNamespace, IReadOnlyList<string> usings)
    {
        ArgumentNullException.ThrowIfNull(usings);

        var written = NormaliseWrittenName(simpleOrQualifiedName);
        if (written.Length == 0)
        {
            return ResolveResult.Unresolved("Empty type name.");
        }

        if (written.Contains('.'))
        {
            if (_typesByQualifiedName.TryGetValue(written, out var exact))
            {
                return Resolved(exact.QualifiedName);
            }

            var rooted = fromNamespace.Length > 0 ? $"{fromNamespace}.{written}" : written;
            if (_typesByQualifiedName.TryGetValue(rooted, out var relative))
            {
                return Resolved(relative.QualifiedName);
            }

            return ResolveResult.Unresolved($"No repository type named '{written}'.");
        }

        // 1. the referring declaration's own namespace wins outright
        if (fromNamespace.Length > 0 &&
            _typesByQualifiedName.TryGetValue($"{fromNamespace}.{written}", out var sameNamespace))
        {
            return Resolved(sameNamespace.QualifiedName);
        }

        // 2. using directives, in source order; more than one hit is ambiguity, not a coin toss
        List<string>? usingHits = null;
        foreach (var usingNamespace in usings)
        {
            if (usingNamespace.Length == 0)
            {
                continue;
            }

            if (_typesByQualifiedName.TryGetValue($"{usingNamespace}.{written}", out var imported))
            {
                usingHits ??= [];
                if (!usingHits.Contains(imported.QualifiedName, StringComparer.Ordinal))
                {
                    usingHits.Add(imported.QualifiedName);
                }
            }
        }

        if (usingHits is { Count: 1 })
        {
            return Resolved(usingHits[0]);
        }

        if (usingHits is { Count: > 1 })
        {
            return Ambiguous(usingHits, $"'{written}' is imported from more than one namespace.");
        }

        // 3. repository-wide simple-name index
        if (!_typesBySimpleName.TryGetValue(written, out var candidates) || candidates.Count == 0)
        {
            return ResolveResult.Unresolved($"No repository type named '{written}'.");
        }

        if (candidates.Count == 1)
        {
            return Resolved(candidates[0].QualifiedName);
        }

        return Ambiguous(
            candidates.Select(c => c.QualifiedName).OrderBy(id => id, StringComparer.Ordinal).ToList(),
            $"'{written}' is declared {candidates.Count} times in this repository.");
    }

    /// <summary>
    /// Resolves a call of <paramref name="methodName"/> on a known type key by name and arity.
    /// </summary>
    /// <param name="typeKey">A registered type key (qualified name).</param>
    /// <param name="methodName">Called member name.</param>
    /// <param name="arity">Declared parameter count, or -1 when unknown at syntax level.</param>
    public ResolveResult ResolveMethod(string typeKey, string methodName, int arity)
    {
        if (string.IsNullOrEmpty(typeKey) || string.IsNullOrEmpty(methodName))
        {
            return ResolveResult.Unresolved("Missing type key or member name.");
        }

        if (!_membersByTypeKey.TryGetValue(typeKey, out var members))
        {
            return ResolveResult.Unresolved($"No members registered for '{typeKey}'.");
        }

        var hits = members
            .Where(key => MatchesMember(key, methodName, arity))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        return hits.Count switch
        {
            0 => ResolveResult.Unresolved($"'{typeKey}' declares no member '{methodName}' with arity {arity}."),
            1 => Resolved(hits[0]),
            // Same name and arity but different parameter types is overload ambiguity at syntax level:
            // Tier 1 cannot pick, so it must report (DC2-C4, AC-60a).
            _ => Ambiguous(hits, $"'{typeKey}.{methodName}' has {hits.Count} overloads of arity {arity}."),
        };
    }

    /// <summary>True when <paramref name="key"/> denotes more than one equally plausible symbol.</summary>
    /// <param name="key">Type name, qualified type name, or member key.</param>
    public bool IsAmbiguous(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (_ambiguousNames.Contains(key))
        {
            return true;
        }

        return Candidates(key).Count > 1;
    }

    /// <summary>
    /// All candidate ids for <paramref name="key"/>, ordinal-sorted; the payload of an
    /// <c>UnresolvedSymbol</c> diagnostic (AC-59b).
    /// </summary>
    /// <param name="key">Type name, qualified type name, or member key.</param>
    public IReadOnlyList<string> Candidates(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return [];
        }

        if (key.Contains(MemberSeparator))
        {
            var (typeKey, memberName, arity) = SplitMemberKey(key);
            if (_membersByTypeKey.TryGetValue(typeKey, out var members))
            {
                return arity < 0
                    ? members.Where(m => MemberNameOf(m) == memberName).OrderBy(m => m, StringComparer.Ordinal).ToList()
                    : members.Where(m => MatchesMember(m, memberName, arity)).OrderBy(m => m, StringComparer.Ordinal).ToList();
            }

            return [];
        }

        if (_typesByQualifiedName.TryGetValue(key, out var exact))
        {
            return [exact.QualifiedName];
        }

        if (_typesBySimpleName.TryGetValue(key, out var overloads))
        {
            return overloads.Select(t => t.QualifiedName).OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        return [];
    }

    /// <summary>The registered symbol for a qualified type name, when present.</summary>
    /// <param name="qualifiedName">Namespace-qualified type name.</param>
    public bool TryGetType(string qualifiedName, out TypeSymbol? symbol)
        => _typesByQualifiedName.TryGetValue(qualifiedName, out symbol);

    /// <summary>Using directives recorded for a file, empty when the file was never added.</summary>
    /// <param name="relativePath">Repository-relative path as analyzed.</param>
    public IReadOnlyList<string> UsingsOf(string relativePath)
        => _usingsByFile.TryGetValue(relativePath, out var usings) ? usings : [];

    /// <summary>Member keys registered under a type key, ordinal-sorted.</summary>
    /// <param name="typeKey">Qualified type name.</param>
    public IReadOnlyList<string> MembersOf(string typeKey)
        => _membersByTypeKey.TryGetValue(typeKey, out var members)
            ? members.OrderBy(m => m, StringComparer.Ordinal).ToList()
            : [];

    private static ResolveResult Resolved(string id) => new(id, false, [id], string.Empty);

    private static ResolveResult Ambiguous(IReadOnlyList<string> candidates, string reason)
        => new(null, true, candidates, reason);

    /// <summary>Strips generic arguments, nullability, array ranks and global prefixes from a written name.</summary>
    private static string NormaliseWrittenName(string name)
    {
        var text = name.Trim();
        if (text.StartsWith("global::", StringComparison.Ordinal))
        {
            text = text["global::".Length..];
        }

        var angle = text.IndexOf('<');
        if (angle >= 0)
        {
            text = text[..angle];
        }

        var bracket = text.IndexOf('[');
        if (bracket >= 0)
        {
            text = text[..bracket];
        }

        return text.TrimEnd('?', ' ').Trim();
    }

    /// <summary>Builds the canonical member key <c>{qualifiedType}#{name}/{arity}</c>.</summary>
    /// <param name="typeKey">Qualified type name.</param>
    /// <param name="methodName">Member name.</param>
    /// <param name="arity">Declared parameter count.</param>
    public static string MemberKey(string typeKey, string methodName, int arity)
        => $"{typeKey}{MemberSeparator}{methodName}/{arity}";

    private static string MemberNameOf(string memberKey)
    {
        var hash = memberKey.IndexOf(MemberSeparator);
        var slash = memberKey.LastIndexOf('/');
        return hash < 0 || slash <= hash ? string.Empty : memberKey[(hash + 1)..slash];
    }

    private static bool MatchesMember(string memberKey, string methodName, int arity)
    {
        if (MemberNameOf(memberKey) != methodName)
        {
            return false;
        }

        if (arity < 0)
        {
            return true; // arity unknown at the call site: every overload is a candidate
        }

        var slash = memberKey.LastIndexOf('/');
        return slash >= 0 &&
               int.TryParse(memberKey[(slash + 1)..], out var declaredArity) &&
               declaredArity == arity;
    }

    private static (string TypeKey, string MemberName, int Arity) SplitMemberKey(string memberKey)
    {
        var hash = memberKey.IndexOf(MemberSeparator);
        if (hash < 0)
        {
            return (memberKey, string.Empty, -1);
        }

        var typeKey = memberKey[..hash];
        var rest = memberKey[(hash + 1)..];
        var slash = rest.LastIndexOf('/');
        if (slash < 0)
        {
            return (typeKey, rest, -1);
        }

        var name = rest[..slash];
        return int.TryParse(rest[(slash + 1)..], out var arity)
            ? (typeKey, name, arity)
            : (typeKey, name, -1);
    }
}
