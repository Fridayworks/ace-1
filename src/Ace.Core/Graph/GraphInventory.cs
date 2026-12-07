using Ace.Core.Configuration;
using Ace.Core.Models;
using Ace.Core.Parsing;

namespace Ace.Core.Graph;

/// <summary>
/// The single owner of graph node-identifier derivation and of the declared-symbol index built from the
/// extracted symbol set (ACE-DC-002 Phase B, design §2.2 stage 4/5, ADR-013 D2, ADR-010 D2/D7).
/// </summary>
/// <remarks>
/// <para>
/// Phase B moves relationship extraction into stage 4, which runs <i>before</i> the assembler emits nodes.
/// Both stages must agree on identifier spelling, and two copies of the <c>{projectId}:{namespace}.{type}</c>
/// / <c>{typeId}#{member}</c> rules would drift on the first edit. This class is built once per run from the
/// same triple <c>(files, projects, memberInclusion)</c> and consumed by the extractor and the assembler
/// alike — the derivation lives here and nowhere else.
/// </para>
/// <para>
/// Determinism is a hard requirement, not a nicety: the ordered allocation of collision-suffixed member ids
/// (<c>#name</c>, then <c>#name#2</c>) is an identity input to the edge and graph digests (ADR-003), so the
/// enumeration order below is fixed (file path ordinal, then declaration order within the file) and is the
/// order <see cref="GraphBuilder"/> already used. Building an inventory twice from equal inputs yields
/// byte-identical identifiers (AC-59a, NFR-01).
/// </para>
/// <para>
/// Equivalence note: the assembler previously deduplicated every node kind through one shared id set. Here
/// the "which declaration owns this node" decision is per kind (type, member), which is observably identical
/// for any repository whose project, namespace, type, package, solution and repository identifiers cannot
/// collide — the prefixes <c>repo:</c>, <c>sln:</c>, <c>package:</c>, <c>{project}:</c> and a bare project
/// name are disjoint in practice, and <see cref="GraphBuilder"/> keeps its own emission ledger for the
/// coarse-grained kinds.
/// </para>
/// <para>
/// Nothing here reads or writes <c>AnalysisCompleteness</c> or diagnostics: they are never identity inputs
/// (AC-75d).
/// </para>
/// </remarks>
internal sealed class GraphInventory
{
    /// <summary>Project bucket for source no <c>.csproj</c> owns (unchanged from DC-001).</summary>
    internal const string UnassignedProject = "_repo";

    /// <summary>Namespace label for types declared outside any namespace (unchanged from DC-001).</summary>
    internal const string GlobalNamespace = "<global>";

    private readonly Dictionary<string, string> _typeIdByDeclaration = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _typeIdsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _typeIdByQualifiedName = new(StringComparer.Ordinal);
    // The exact inverse of _typeIdByQualifiedName, populated in the same loop from the same owning
    // declaration. Stage 4 resolves a receiver through the symbol table (qualified-name keyed) but
    // compares and emits endpoints as node ids, so the two namespaces need a bidirectional bridge that
    // cannot drift: deriving one side from the other by parsing an id would couple callers to the
    // node-id formula (ADR-010 D2), which this feature must not do.
    private readonly Dictionary<string, string> _qualifiedNameByTypeId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeKind> _kindByTypeId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _namespaceByTypeId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _testTypeIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MemberEntry>> _membersByTypeId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _constructorIdByTypeId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _memberIdsByMethodName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _memberIdAlias = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeInfo>> _declarationsByTypeId = new(StringComparer.Ordinal);
    private readonly MemberInclusionMode _memberInclusion;

    private GraphInventory(
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyDictionary<string, string> projectIds,
        IReadOnlyDictionary<string, string> projectIdsByPath,
        IReadOnlyList<TypeEntry> types,
        IReadOnlyList<MemberEntry> members,
        IReadOnlyList<PackageEntry> packages,
        Dictionary<string, string> typeIdByDeclaration,
        Dictionary<string, List<string>> typeIdsByName,
        Dictionary<string, string> typeIdByQualifiedName,
        Dictionary<string, string> qualifiedNameByTypeId,
        Dictionary<string, TypeKind> kindByTypeId,
        Dictionary<string, string> namespaceByTypeId,
        HashSet<string> testTypeIds,
        Dictionary<string, List<MemberEntry>> membersByTypeId,
        Dictionary<string, string> constructorIdByTypeId,
        Dictionary<string, List<string>> memberIdsByMethodName,
        Dictionary<string, string> memberIdAlias,
        Dictionary<string, List<TypeInfo>> declarationsByTypeId,
        MemberInclusionMode memberInclusion)
    {
        Projects = projects;
        ProjectIds = projectIds;
        ProjectIdsByPath = projectIdsByPath;
        Types = types;
        Members = members;
        Packages = packages;
        _typeIdByDeclaration = typeIdByDeclaration;
        _typeIdsByName = typeIdsByName;
        _typeIdByQualifiedName = typeIdByQualifiedName;
        _qualifiedNameByTypeId = qualifiedNameByTypeId;
        _kindByTypeId = kindByTypeId;
        _namespaceByTypeId = namespaceByTypeId;
        _testTypeIds = testTypeIds;
        _membersByTypeId = membersByTypeId;
        _constructorIdByTypeId = constructorIdByTypeId;
        _memberIdsByMethodName = memberIdsByMethodName;
        _memberIdAlias = memberIdAlias;
        _declarationsByTypeId = declarationsByTypeId;
        _memberInclusion = memberInclusion;
    }

    /// <summary>Projects, deepest directory first then ordinal path (the DC-001 owning-project order).</summary>
    internal IReadOnlyList<CsprojInfo> Projects { get; }

    /// <summary>Project name → project node id.</summary>
    internal IReadOnlyDictionary<string, string> ProjectIds { get; }

    /// <summary>Declared types in deterministic order, one entry per declaration site.</summary>
    internal IReadOnlyList<TypeEntry> Types { get; }

    /// <summary>Node-bearing members in deterministic order, one entry per declaration site.</summary>
    internal IReadOnlyList<MemberEntry> Members { get; }

    /// <summary>Distinct package references in deterministic project order.</summary>
    internal IReadOnlyList<PackageEntry> Packages { get; }

    /// <summary>Project file relative path → project node id, for solution-entry reconciliation (ADR-013 D3).</summary>
    internal IReadOnlyDictionary<string, string> ProjectIdsByPath { get; }

    /// <summary>
    /// Derives the namespace node id for a project + namespace pair (design §3.1); the only place that
    /// spelling exists.
    /// </summary>
    /// <param name="projectId">Project node id.</param>
    /// <param name="namespaceName">Namespace, or <see cref="GlobalNamespace"/> for the global one.</param>
    /// <returns>The namespace node id.</returns>
    internal static string NamespaceNodeId(string projectId, string namespaceName)
        => $"{projectId}:{namespaceName}";

    /// <summary>
    /// Derives the type node id <c>{projectId}:{namespace}.{Type}</c> (design §3.1), with the empty
    /// namespace written as <see cref="GlobalNamespace"/>. A type declared twice in the repository shares
    /// one id: that is the duplicate-symbol case ADR-008 D1 resolves by reporting ambiguity, never by
    /// inventing a second id form.
    /// </summary>
    /// <param name="projectId">Project node id.</param>
    /// <param name="namespaceName">Declaring namespace (empty for global).</param>
    /// <param name="typeName">Simple type name as written.</param>
    /// <returns>The type node id.</returns>
    internal static string TypeNodeId(string projectId, string namespaceName, string typeName)
        => $"{projectId}:{(namespaceName.Length > 0 ? namespaceName + "." : string.Empty)}{typeName}";

    /// <summary>
    /// Derives a member node id from a type node id and the declared member name (ADR-010 D2). The
    /// collision suffix (<c>#Name#2</c>) is allocated by <see cref="Build"/>, never here, so callers can
    /// predict the base form.
    /// </summary>
    /// <param name="typeId">Owning type node id.</param>
    /// <param name="memberName">Declared member name.</param>
    /// <returns>The member node id.</returns>
    internal static string MemberNodeId(string typeId, string memberName) => $"{typeId}#{memberName}";

    /// <summary>Derives the reserved constructor node id <c>{typeId}#ctor</c> (ADR-010 D2).</summary>
    /// <param name="typeId">Owning type node id.</param>
    /// <returns>The constructor node id.</returns>
    internal static string ConstructorNodeId(string typeId) => $"{typeId}#{GraphBuilder.ConstructorSuffix}";

    /// <summary>Derives a package node id from a <c>PackageReference</c> include (unchanged from DC-001).</summary>
    /// <param name="include">The declared package name.</param>
    /// <returns>The package node id.</returns>
    internal static string PackageNodeId(string include) => $"package:{include}";

    /// <summary>The qualified name metadata form of a declaration: <c>Namespace.Type</c> or bare <c>Type</c>.</summary>
    /// <param name="namespaceName">Declaring namespace (empty for global).</param>
    /// <param name="typeName">Simple type name.</param>
    /// <returns>The qualified name.</returns>
    internal static string QualifiedName(string namespaceName, string typeName)
        => namespaceName.Length > 0 ? $"{namespaceName}.{typeName}" : typeName;

    /// <summary>
    /// Builds the inventory for one run. Pure with respect to the repository: it reads the symbol set and
    /// the project set and allocates identifiers; it never opens a file.
    /// </summary>
    /// <param name="files">Analyzer output, one entry per source file.</param>
    /// <param name="projects">Parsed project files, any order.</param>
    /// <param name="memberInclusion">ADR-010 D7 member gate.</param>
    /// <returns>The built inventory.</returns>
    internal static GraphInventory Build(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        MemberInclusionMode memberInclusion)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(projects);

        var orderedProjects = projects
            .OrderByDescending(p => p.RelativeDirectory.Length)
            .ThenBy(p => p.RelativePath, StringComparer.Ordinal)
            .ToList();

        var projectIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var projectIdsByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in orderedProjects)
        {
            // The project node id is the bare name (frozen DC-001 formula). A same-named project in two
            // directories shares one node; the first path in the ordering owns it.
            projectIds.TryAdd(project.ProjectName, project.ProjectName);
            projectIdsByPath.TryAdd(project.RelativePath, project.ProjectName);
        }

        var typeIdByDeclaration = new Dictionary<string, string>(StringComparer.Ordinal);
        var typeIdsByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var typeIdByQualifiedName = new Dictionary<string, string>(StringComparer.Ordinal);
        var qualifiedNameByTypeId = new Dictionary<string, string>(StringComparer.Ordinal);
        var kindByTypeId = new Dictionary<string, TypeKind>(StringComparer.Ordinal);
        var namespaceByTypeId = new Dictionary<string, string>(StringComparer.Ordinal);
        var testTypeIds = new HashSet<string>(StringComparer.Ordinal);
        var declarationsByTypeId = new Dictionary<string, List<TypeInfo>>(StringComparer.Ordinal);
        var types = new List<TypeEntry>();
        var ownedTypeIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in files.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            var projectName = OwningProjectOf(orderedProjects, file.RelativePath);
            var projectId = projectIds.TryGetValue(projectName, out var declared) ? declared : UnassignedProject;

            foreach (var type in file.Analysis.Types)
            {
                var namespaceName = type.Namespace.Length > 0 ? type.Namespace : GlobalNamespace;
                var typeId = TypeNodeId(projectId, type.Namespace, type.Name);
                var isFirst = ownedTypeIds.Add(typeId);

                types.Add(new TypeEntry(
                    types.Count,
                    typeId,
                    NamespaceNodeId(projectId, namespaceName),
                    projectId,
                    projectName,
                    namespaceName,
                    type.Name,
                    type.Kind,
                    IsTestType(type),
                    isFirst,
                    file.RelativePath,
                    file,
                    type));

                typeIdByDeclaration.TryAdd($"{file.RelativePath}|{type.Name}", typeId);

                if (!declarationsByTypeId.TryGetValue(typeId, out var declarations))
                {
                    declarations = [];
                    declarationsByTypeId[typeId] = declarations;
                }

                declarations.Add(type);

                if (!isFirst)
                {
                    continue;
                }

                // Only the owning declaration feeds the resolution indexes, exactly as the in-builder
                // version did inside its `if (_nodeIds.Add(typeId))` guard (design §9.3: adding the
                // duplicates here would re-order existing candidate pools).
                if (!typeIdsByName.TryGetValue(type.Name, out var byName))
                {
                    byName = [];
                    typeIdsByName[type.Name] = byName;
                }

                byName.Add(typeId);
                typeIdByQualifiedName.TryAdd(QualifiedName(type.Namespace, type.Name), typeId);
                qualifiedNameByTypeId[typeId] = QualifiedName(type.Namespace, type.Name);
                kindByTypeId[typeId] = type.Kind;
                namespaceByTypeId[typeId] = type.Namespace;
                if (IsTestType(type))
                {
                    testTypeIds.Add(typeId);
                }
            }
        }

        var membersByTypeId = new Dictionary<string, List<MemberEntry>>(StringComparer.Ordinal);
        var memberIdsByMethodName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var constructorIdByTypeId = new Dictionary<string, string>(StringComparer.Ordinal);
        var memberIdAlias = new Dictionary<string, string>(StringComparer.Ordinal);
        var members = new List<MemberEntry>();
        var allocatedMemberIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in types)
        {
            // Every declaration contributes its members, as before: a duplicate declaration shares its type
            // node (the first one owns it) but its own members still take distinct suffixed ids. Skipping
            // them would silently shrink the graph relative to DC-001.
            foreach (var member in entry.Type.Members)
            {
                var nodeType = MapMemberNodeType(member.Kind);
                if (nodeType is null || !IncludesMember(member, memberInclusion))
                {
                    continue;
                }

                // ADR-010 D2: a constructor node id is "{typeId}#ctor"; an overload of any member takes a
                // numeric suffix so same-named declarations keep distinct endpoints.
                var baseId = nodeType == NodeType.Constructor
                    ? ConstructorNodeId(entry.TypeId)
                    : MemberNodeId(entry.TypeId, member.Name);
                var memberId = baseId;
                var suffix = 2;
                while (!allocatedMemberIds.Add(memberId))
                {
                    memberId = $"{baseId}#{suffix++}";
                }

                if (nodeType == NodeType.Constructor && memberId == baseId)
                {
                    constructorIdByTypeId[entry.TypeId] = memberId;
                    // Call sites written inside a constructor body name the type, not "#ctor".
                    memberIdAlias[MemberNodeId(entry.TypeId, member.Name)] = memberId;
                }

                var memberEntry = new MemberEntry(
                    memberId,
                    entry.TypeId,
                    member.Name,
                    member.Kind,
                    nodeType.Value,
                    entry.RelativePath,
                    entry.ProjectName,
                    entry.NamespaceName,
                    member);
                members.Add(memberEntry);

                if (!membersByTypeId.TryGetValue(entry.TypeId, out var perType))
                {
                    perType = [];
                    membersByTypeId[entry.TypeId] = perType;
                }

                perType.Add(memberEntry);

                // Only callable kinds feed call-target resolution; adding property nodes to this index
                // would silently re-order the existing candidate pools (design §9.3).
                if (nodeType is NodeType.Method or NodeType.Constructor)
                {
                    if (!memberIdsByMethodName.TryGetValue(member.Name, out var byName))
                    {
                        byName = [];
                        memberIdsByMethodName[member.Name] = byName;
                    }

                    byName.Add(memberId);
                }
            }
        }

        var packages = new List<PackageEntry>();
        var seenPackages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in orderedProjects)
        {
            foreach (var packageReference in project.PackageReferences)
            {
                if (!seenPackages.Add(packageReference.Include))
                {
                    continue;
                }

                packages.Add(new PackageEntry(
                    packageReference.Include,
                    PackageNodeId(packageReference.Include),
                    packageReference.Version));
            }
        }

        return new GraphInventory(
            orderedProjects,
            projectIds,
            projectIdsByPath,
            types,
            members,
            packages,
            typeIdByDeclaration,
            typeIdsByName,
            typeIdByQualifiedName,
            qualifiedNameByTypeId,
            kindByTypeId,
            namespaceByTypeId,
            testTypeIds,
            membersByTypeId,
            constructorIdByTypeId,
            memberIdsByMethodName,
            memberIdAlias,
            declarationsByTypeId,
            memberInclusion);
    }

    /// <summary>
    /// Resolves the node id of the type a fact in <paramref name="relativePath"/> is declared inside —
    /// the declaration-keyed lookup, not a name search.
    /// </summary>
    /// <param name="relativePath">Repository-relative path of the declaring file.</param>
    /// <param name="typeName">Type name as written in source.</param>
    /// <param name="typeId">Receives the type node id when found.</param>
    /// <returns>True when the declaration is known.</returns>
    internal bool TryGetTypeIdForDeclaration(string relativePath, string typeName, out string typeId)
    {
        typeId = string.Empty;
        return typeName.Length > 0 &&
               _typeIdByDeclaration.TryGetValue($"{relativePath}|{typeName}", out typeId!);
    }

    /// <summary>
    /// Type node ids owning a simple name, in deterministic order. Empty means "no repository type of
    /// that name"; more than one means the name is ambiguous and must not be guessed (ADR-008 D1).
    /// </summary>
    /// <param name="simpleName">Simple type name.</param>
    /// <returns>The candidate type node ids.</returns>
    internal IReadOnlyList<string> TypeIdsNamed(string simpleName)
        => _typeIdsByName.TryGetValue(simpleName, out var ids) ? ids : [];

    /// <summary>Looks a type node up by its namespace-qualified name.</summary>
    /// <param name="qualifiedName">Namespace-qualified name as written.</param>
    /// <param name="typeId">Receives the type node id when found.</param>
    /// <returns>True when found.</returns>
    internal bool TryGetTypeIdByQualifiedName(string qualifiedName, out string typeId)
        => _typeIdByQualifiedName.TryGetValue(qualifiedName, out typeId!);

    /// <summary>
    /// The symbol-table key (namespace-qualified type name) a type node id was created from. This is the
    /// inverse of <see cref="TryGetTypeIdByQualifiedName"/> for the owning declaration of each node, so
    /// <c>TryGetTypeIdByQualifiedName(TryGetQualifiedNameByTypeId(id)) == id</c> holds for every node this
    /// inventory allocated.
    /// </summary>
    /// <param name="typeId">Type node id.</param>
    /// <param name="qualifiedName">Receives the qualified name the node was allocated from.</param>
    /// <returns>True when the id belongs to a modelled type; false for unknown ids.</returns>
    internal bool TryGetQualifiedNameByTypeId(string typeId, out string qualifiedName)
        => _qualifiedNameByTypeId.TryGetValue(typeId, out qualifiedName!);

    /// <summary>The syntactic kind recorded for a type node id, or null when it is not a known type.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>The kind, when known.</returns>
    internal TypeKind? KindOf(string typeId)
        => _kindByTypeId.TryGetValue(typeId, out var kind) ? kind : null;

    /// <summary>The declaring namespace recorded for a type node id (empty for the global namespace).</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>The namespace, or empty.</returns>
    internal string NamespaceOf(string typeId)
        => _namespaceByTypeId.TryGetValue(typeId, out var ns) ? ns : string.Empty;

    /// <summary>Whether a type node id was classified as a test type.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>True for a test type.</returns>
    internal bool IsTestTypeId(string typeId) => _testTypeIds.Contains(typeId);

    /// <summary>How many source declarations map onto a type node id; &gt;1 is a duplicate symbol.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>The declaration count.</returns>
    internal int DeclarationCountOf(string typeId)
        => _declarationsByTypeId.TryGetValue(typeId, out var list) ? list.Count : 0;

    /// <summary>The source declarations mapping onto a type node id, in deterministic order.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>The declared symbols (empty when unknown).</returns>
    internal IReadOnlyList<TypeInfo> DeclarationsOf(string typeId)
        => _declarationsByTypeId.TryGetValue(typeId, out var list) ? list : [];

    /// <summary>Node-bearing members of a type node id, in deterministic order.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <returns>The member entries (empty when the type has none).</returns>
    internal IReadOnlyList<MemberEntry> MembersOf(string typeId)
        => _membersByTypeId.TryGetValue(typeId, out var list) ? list : [];

    /// <summary>Member node ids declaring a method/constructor of that name, in deterministic order.</summary>
    /// <param name="methodName">Member name as written.</param>
    /// <returns>The candidate member node ids.</returns>
    internal IReadOnlyList<string> MemberIdsNamed(string methodName)
        => _memberIdsByMethodName.TryGetValue(methodName, out var ids) ? ids : [];

    /// <summary>The reserved constructor node id of a type, when it declares one.</summary>
    /// <param name="typeId">Type node id.</param>
    /// <param name="memberId">Receives the constructor node id.</param>
    /// <returns>True when the type declares a constructor that became a node.</returns>
    internal bool TryGetConstructorId(string typeId, out string memberId)
        => _constructorIdByTypeId.TryGetValue(typeId, out memberId!);

    /// <summary>
    /// Resolves a member name written against a type onto its node id, following the constructor alias
    /// (ADR-010 D2: a fact inside a constructor body names the type, not <c>#ctor</c>).
    /// </summary>
    /// <param name="typeId">Owning type node id.</param>
    /// <param name="memberName">Declared member name.</param>
    /// <param name="memberId">Receives the member node id.</param>
    /// <returns>True when the member became a node.</returns>
    internal bool TryGetMemberId(string typeId, string memberName, out string memberId)
    {
        if (memberName.Length == 0)
        {
            memberId = string.Empty;
            return false;
        }

        var direct = MemberNodeId(typeId, memberName);
        if (_membersByTypeId.TryGetValue(typeId, out var members) &&
            members.Any(m => m.MemberId == direct))
        {
            memberId = direct;
            return true;
        }

        return _memberIdAlias.TryGetValue(direct, out memberId!);
    }

    /// <summary>
    /// Maps a resolved symbol-table member key (<c>{qualifiedType}#{name}/{arity}</c>, the id space of
    /// <see cref="RepositorySymbolTable"/>) onto a graph node id (the id space this inventory allocates).
    /// </summary>
    /// <para>
    /// Design §2.2 keeps the two id spaces separate: the symbol table keys a member by declared arity so it
    /// can detect overload ambiguity, while a graph node id is name-based with a numeric suffix for
    /// collisions. This is the only bridge between them, and it is deliberately fail-closed: a key with no
    /// node (excluded by <paramref name="memberInclusion"/>, ADR-010 D7) or a key matching more than one
    /// node (two declarations of the same type sharing one type node) yields <c>false</c> rather than an
    /// arbitrary winner — picking one would reintroduce the <c>pool[0]</c> guess this task removes (DC2-C4).
    /// </para>
    /// <param name="memberKey">A key returned by <see cref="IResolutionContext.ResolveMethod"/>.</param>
    /// <param name="memberId">Receives the unique member node id when the mapping is unambiguous.</param>
    /// <returns>True when exactly one modelled node carries that key.</returns>
    internal bool TryMapMemberKeyToNodeId(string memberKey, out string memberId)
    {
        memberId = string.Empty;
        if (string.IsNullOrEmpty(memberKey))
        {
            return false;
        }

        var hash = memberKey.IndexOf(RepositorySymbolTable.MemberSeparator);
        if (hash < 0)
        {
            return false; // not a member key at all
        }

        var qualifiedType = memberKey[..hash];
        var rest = memberKey[(hash + 1)..];

        var name = rest;
        var arity = -1;
        var slash = rest.LastIndexOf('/');
        if (slash >= 0)
        {
            name = rest[..slash];
            if (!int.TryParse(rest[(slash + 1)..], out arity))
            {
                arity = -1;
            }
        }

        if (!TryGetTypeIdByQualifiedName(qualifiedType, out var typeId) || name.Length == 0)
        {
            return false;
        }

        var matches = MembersOf(typeId)
            .Where(m => m.Name == name && (arity < 0 || m.Member.ParameterTypes.Count == arity))
            .Select(m => m.MemberId)
            .ToList();

        if (matches.Count != 1)
        {
            return false;
        }

        memberId = matches[0];
        return true;
    }

    private static bool IncludesMember(MemberInfo member, MemberInclusionMode mode)
        => mode == MemberInclusionMode.All || member.IsPublic;

    /// <summary>
    /// Maps a syntactic type kind onto a graph node type. ADR-010 D3's "no default arm" mechanism is not
    /// available for a C# switch expression over an enum (CS8524 under TreatWarningsAsErrors), so every
    /// declared <see cref="TypeKind"/> has an explicit arm and exhaustiveness is enforced by
    /// <c>Ace.Core.Tests/Graph/NodeTypeParityTests.cs</c>.
    /// </summary>
    /// <param name="kind">Syntactic type kind.</param>
    /// <returns>The node type the declaration is emitted as.</returns>
    internal static NodeType MapNodeType(TypeKind kind) => kind switch
    {
        TypeKind.Interface => NodeType.Interface,
        TypeKind.Record => NodeType.Record,
        // ADR-010 D1/D2: the parser distinguished these all along; the builder used to fold them into Class.
        TypeKind.Struct => NodeType.Struct,
        TypeKind.Enum => NodeType.Enum,
        TypeKind.Class => NodeType.Class,
        // ADR-010 D1: no Delegate NodeType is appended in this slice, so delegates keep Class typing.
        TypeKind.Delegate => NodeType.Class,
        _ => NodeType.Class,
    };

    /// <summary>
    /// Maps a declared member kind onto the node type it produces, or <c>null</c> when the member stays
    /// metadata on its owning type node. Same exhaustiveness note as <see cref="MapNodeType"/>.
    /// </summary>
    /// <param name="kind">Declared member kind.</param>
    /// <returns>The node type, or null when the member is not a node.</returns>
    internal static NodeType? MapMemberNodeType(MemberKind kind) => kind switch
    {
        MemberKind.Method => NodeType.Method,
        MemberKind.Constructor => NodeType.Constructor,
        MemberKind.Property => NodeType.Property,
        // ADR-010 D1: fields, events, delegate members and enum values are not nodes (Field is deferred).
        MemberKind.Field => null,
        MemberKind.Event => null,
        MemberKind.Delegate => null,
        MemberKind.EnumMember => null,
        _ => null,
    };

    internal static bool IsTestType(TypeInfo type)
    {
        if (type.Kind != TypeKind.Class)
        {
            return false;
        }

        if (StripTestSuffix(type.Name) is not null)
        {
            return true;
        }

        return type.Attributes.Any(a =>
            a is "Fact" or "Theory" or "TestMethod" or "Test" or "TestClass" or "TestFixture");
    }

    internal static string? StripTestSuffix(string typeName)
    {
        if (typeName.EndsWith("Tests", StringComparison.Ordinal) && typeName.Length > "Tests".Length)
        {
            return typeName[..^"Tests".Length];
        }

        if (typeName.EndsWith("Test", StringComparison.Ordinal) && typeName.Length > "Test".Length)
        {
            return typeName[..^"Test".Length];
        }

        return null;
    }

    private static string OwningProjectOf(IReadOnlyList<CsprojInfo> projects, string relativePath)
    {
        foreach (var project in projects)
        {
            if (project.RelativeDirectory.Length > 0 &&
                relativePath.StartsWith(project.RelativeDirectory + "/", StringComparison.OrdinalIgnoreCase))
            {
                return project.ProjectName;
            }
        }

        return UnassignedProject;
    }
}

/// <summary>One declared type, with the identifiers the assembler and the extractor must agree on.</summary>
/// <param name="Index">Position in the deterministic order.</param>
/// <param name="TypeId">Type node id (design §3.1).</param>
/// <param name="NamespaceId">Owning namespace node id.</param>
/// <param name="ProjectId">Owning project node id.</param>
/// <param name="ProjectName">Owning project name.</param>
/// <param name="NamespaceName">Namespace label, <c>&lt;global&gt;</c> for the global namespace.</param>
/// <param name="SimpleName">Type name as written.</param>
/// <param name="Kind">Syntactic type kind.</param>
/// <param name="IsTest">Whether the convention classifies it as a test type.</param>
/// <param name="IsFirstDeclaration">True when this declaration owns the node for <paramref name="TypeId"/>.</param>
/// <param name="RelativePath">Repository-relative path of the declaring file.</param>
/// <param name="File">The analyzed file the declaration came from.</param>
/// <param name="Type">The declared symbol.</param>
internal sealed record TypeEntry(
    int Index,
    string TypeId,
    string NamespaceId,
    string ProjectId,
    string ProjectName,
    string NamespaceName,
    string SimpleName,
    TypeKind Kind,
    bool IsTest,
    bool IsFirstDeclaration,
    string RelativePath,
    AnalyzedFile File,
    TypeInfo Type);

/// <summary>One node-bearing declared member with its allocated identifier.</summary>
/// <param name="MemberId">Member node id, collision-suffixed when needed (ADR-010 D2).</param>
/// <param name="TypeId">Owning type node id.</param>
/// <param name="Name">Member name as written.</param>
/// <param name="Kind">Declared member kind.</param>
/// <param name="NodeType">Graph node type the member is emitted as.</param>
/// <param name="RelativePath">Repository-relative path of the declaring file.</param>
/// <param name="ProjectName">Owning project name.</param>
/// <param name="NamespaceName">Owning namespace label.</param>
/// <param name="Member">The declared member symbol.</param>
internal sealed record MemberEntry(
    string MemberId,
    string TypeId,
    string Name,
    MemberKind Kind,
    NodeType NodeType,
    string RelativePath,
    string ProjectName,
    string NamespaceName,
    MemberInfo Member);

/// <summary>A distinct package reference and the node that represents it.</summary>
/// <param name="PackageId">The <c>PackageReference</c> include.</param>
/// <param name="NodeId">Package node id.</param>
/// <param name="Version">Declared version, when present.</param>
internal sealed record PackageEntry(string PackageId, string NodeId, string? Version);
