using Ace.Core.Configuration;
using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Parsing;

namespace Ace.Core.Graph;

/// <summary>
/// Builds the ACE code graph from analyzer output plus csproj metadata (FR-004/FR-005).
/// Observed facts (CONTAINS, DEPENDS_ON) carry <see cref="Confidence.Observed"/>;
/// deterministic derivations (INHERITS, IMPLEMENTS, REFERENCES) carry
/// <see cref="Confidence.Calculated"/>; name-heuristic edges (CALLS, TESTS) carry
/// <see cref="Confidence.Inferred"/> with a score below 1.0 and file:line evidence (§4.3).
/// </summary>
/// <remarks>
/// ACE-DC-002 Phase A (design §1.4 <c>Graph/GraphBuilder.cs</c> “EXTENDED / reduced”): the builder is now
/// the stage-5 <see cref="IGraphAssembler"/>. It stops discarding what the parser already knows
/// (<c>Struct</c>/<c>Enum</c>/<c>Constructor</c>/<c>Property</c>), emits the Repository and Solution
/// CONTAINS levels (ADR-013), and finally sets <c>Analyzer</c>/<c>CreatedAt</c>/<c>Site</c> on edges
/// (ADR-011). The five relationship families (<see cref="AddInheritanceEdges"/> …
/// <see cref="AddTestEdges"/>) stay here and keep their existing heurisms: extracting them into
/// <c>IRelationshipExtractor</c> is Phase B.
/// </remarks>
public sealed class GraphBuilder : IGraphAssembler
{
    /// <summary>Analyzer label recorded on edges produced from C# syntax analysis.</summary>
    public const string AnalyzerId = "csharp-roslyn/1.0";

    /// <summary>Reserved constructor member suffix (ADR-010 D2: id <c>{typeId}#ctor</c>).</summary>
    public const string ConstructorSuffix = "ctor";

    /// <summary>Confidence score for name-heuristic CALLS edges (§4.3).</summary>
    public const double CallConfidenceScore = 0.6;

    /// <summary>Confidence score for TESTS edges derived from the naming convention.</summary>
    public const double TestNamingConfidenceScore = 0.8;

    private const string UnassignedProject = "_repo";
    private const string GlobalNamespace = "<global>";

    private readonly InMemoryCodeGraph _graph = new();
    private readonly HashSet<string> _nodeIds = new(StringComparer.Ordinal);
    private readonly HashSet<(string Source, string Target, EdgeType Type)> _edgeKeys = new();

    // project name → node id
    private readonly Dictionary<string, string> _projectIds = new(StringComparer.OrdinalIgnoreCase);
    // project relative path → node id, so solution entries can be reconciled against discovered projects
    private readonly Dictionary<string, string> _projectIdsByPath = new(StringComparer.OrdinalIgnoreCase);
    // simple type name → type node ids (deterministic insertion order)
    private readonly Dictionary<string, List<string>> _typesByName = new(StringComparer.Ordinal);
    // "Namespace.Type" → type node id
    private readonly Dictionary<string, string> _typesByQualifiedName = new(StringComparer.Ordinal);
    // type node id → TypeKind
    private readonly Dictionary<string, TypeKind> _typeKinds = new(StringComparer.Ordinal);
    // type node id → declaring namespace
    private readonly Dictionary<string, string> _typeNamespaces = new(StringComparer.Ordinal);
    // "file|typeName" → type node id
    private readonly Dictionary<string, string> _typesByFile = new(StringComparer.Ordinal);
    // method name → method node ids
    private readonly Dictionary<string, List<string>> _methodsByName = new(StringComparer.Ordinal);
    // member node ids (methods + ctors + public properties)
    private readonly HashSet<string> _memberIds = new(StringComparer.Ordinal);
    // "typeId#TypeName" → "typeId#ctor": call sites inside a constructor body name the type, not #ctor
    private readonly Dictionary<string, string> _memberIdAliases = new(StringComparer.Ordinal);
    // test type node ids
    private readonly List<string> _testTypeIds = [];

    private List<CsprojInfo> _projects = [];
    private IReadOnlyList<SlnInfo> _solutions = [];
    private RepositoryIdentity? _identity;

    /// <summary>
    /// Timestamp written to <c>GraphEdge.CreatedAt</c>. Supplied from <see cref="GraphBuildRequest.BuiltAtUtc"/>
    /// by <see cref="BuildSnapshot"/> so a rebuild of unchanged content stays byte-stable for a fixed request;
    /// null on the legacy <see cref="Build"/> path (the member is omitted by the serializer).
    /// </summary>
    private DateTime? _edgeCreatedAt;

    private readonly RepositorySymbolTable _symbols = new();

    private readonly MemberInclusionMode _memberInclusion;

    /// <summary>
    /// Creates a builder. <paramref name="memberInclusion"/> controls declared-member depth
    /// (ADR-010 D7); the default reproduces the shipped method/constructor set plus public properties.
    /// </summary>
    /// <param name="memberInclusion">Which members become nodes. <see cref="MemberInclusionMode.Public"/> is the default.</param>
    public GraphBuilder(MemberInclusionMode memberInclusion = MemberInclusionMode.Public)
        => _memberInclusion = memberInclusion;

    /// <summary>
    /// The repository-wide Tier-1 symbol registry (ADR-008 D1, design §1.3 stage 3.5) filled during this
    /// build. Phase A exposes it from the node/hierarchy pass; the relationship families still use their
    /// existing in-builder heurisms and migrate to it in Phase B.
    /// </summary>
    public RepositorySymbolTable SymbolTable => _symbols;

    /// <summary>Builds the graph for a repository's analyzed files and project files.</summary>
    /// <remarks>
    /// Signature frozen (design §2.5 stage 5 — called at <c>AceEngineFacade.cs:692-694</c>): the legacy
    /// entry point yields no Repository/Solution level because it carries no <see cref="RepositoryIdentity"/>.
    /// </remarks>
    public ICodeGraph Build(IReadOnlyCollection<AnalyzedFile> analyzedFiles, IReadOnlyCollection<CsprojInfo> projectFiles)
        => BuildCore(analyzedFiles, projectFiles, [], null);

    /// <summary>
    /// Stage 5 (design §2.2): assembles the full CONTAINS hierarchy
    /// <c>repo: → sln: → Project → Namespace → Type → Member</c> (ADR-013 D2) from the extracted symbol
    /// set, the project files, the solution files and the repository identity.
    /// </summary>
    /// <param name="files">Analyzer output, one entry per source file.</param>
    /// <param name="projects">Parsed project files.</param>
    /// <param name="solutions">Parsed solution files (may be empty).</param>
    /// <param name="identity">Repository identity supplying the path-free <c>repo:</c> anchor (ADR-013 D1).</param>
    /// <param name="ct">Cancellation token.</param>
    public ICodeGraph Assemble(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(solutions);
        ArgumentNullException.ThrowIfNull(identity);

        return BuildCore(files, projects, solutions, identity);
    }

    private ICodeGraph BuildCore(
        IReadOnlyCollection<AnalyzedFile> analyzedFiles,
        IReadOnlyCollection<CsprojInfo> projectFiles,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity? identity)
    {
        ArgumentNullException.ThrowIfNull(analyzedFiles);
        ArgumentNullException.ThrowIfNull(projectFiles);

        _identity = identity;
        _solutions = solutions;

        _projects = projectFiles
            .OrderByDescending(p => p.RelativeDirectory.Length)
            .ThenBy(p => p.RelativePath, StringComparer.Ordinal)
            .ToList();

        AddRepositoryNode();
        AddSolutionNodes();

        foreach (var project in _projects)
        {
            AddProjectNode(project.ProjectName, project.RelativePath);
        }

        foreach (var file in analyzedFiles.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            _symbols.Add(file.Analysis);
        }

        foreach (var file in analyzedFiles.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            AddTypesForFile(file);
        }

        AddMemberNodes(analyzedFiles);
        AddInheritanceEdges(analyzedFiles);
        AddReferenceEdges(analyzedFiles);
        AddCallEdges(analyzedFiles);
        AddProjectDependencyEdges();
        AddTestEdges(analyzedFiles);

        return _graph;
    }

    /// <summary>
    /// Produces an immutable RelationshipGraph snapshot from an already-built ICodeGraph
    /// with metadata, relationship IDs and referential-integrity validation (T3, REQ-DC001-20/21).
    /// </summary>
    public RelationshipGraph BuildSnapshot(
        IReadOnlyCollection<AnalyzedFile> analyzedFiles,
        IReadOnlyCollection<CsprojInfo> projectFiles,
        GraphBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Edge CreatedAt rides on the request timestamp rather than a wall clock, so two builds of the
        // same content with the same request stay byte-equal (NFR-01) and CreatedAt never enters an
        // identity formula (ADR-003, ADR-016 D4).
        _edgeCreatedAt = request.BuiltAtUtc;
        var graph = Build(analyzedFiles, projectFiles);
        return RelationshipGraph.Create(graph, request);
    }

    /// <summary>
    /// Stage-5 snapshot entry point: assembles the hierarchy-aware graph and normalises it
    /// (design §2.2 stage 5/6 wiring, ADR-009 D6 ordering).
    /// </summary>
    /// <param name="files">Analyzer output.</param>
    /// <param name="projects">Parsed project files.</param>
    /// <param name="solutions">Parsed solution files.</param>
    /// <param name="identity">Repository identity.</param>
    /// <param name="request">Snapshot build request (revision, analyzer version, timestamp, completeness).</param>
    /// <param name="ct">Cancellation token.</param>
    public RelationshipGraph BuildSnapshot(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IReadOnlyList<SlnInfo> solutions,
        RepositoryIdentity identity,
        GraphBuildRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _edgeCreatedAt = request.BuiltAtUtc;
        var graph = Assemble(files, projects, solutions, identity, ct);
        return RelationshipGraph.Create(graph, request);
    }

    // ---------------------------------------------------------------- nodes

    /// <summary>
    /// Emits the path-free <c>repo:</c> root node (ADR-013 D1) — only when an identity was supplied, so the
    /// legacy <see cref="Build"/> entry point keeps its DC-001 shape. No machine path is written into the
    /// node: identity is a constant, which is what keeps the id stable across machines.
    /// </summary>
    private void AddRepositoryNode()
    {
        if (_identity is null || !_nodeIds.Add(RepositoryIdentity.NodeId))
        {
            return;
        }

        _graph.AddNode(new GraphNode
        {
            Id = RepositoryIdentity.NodeId,
            Type = NodeType.Repository,
            Name = _identity.Name,
        });
    }

    /// <summary>
    /// Emits one <c>sln:{fileName}</c> node per parsed solution plus the <c>repo: → sln:</c> CONTAINS edge
    /// (ADR-013 D1/D2, design §3.3).
    /// </summary>
    private void AddSolutionNodes()
    {
        if (_identity is null)
        {
            return;
        }

        foreach (var solution in _solutions
                     .OrderBy(s => s.RelativePath, StringComparer.Ordinal)
                     .Where(s => _nodeIds.Add(s.NodeId)))
        {
            _graph.AddNode(new GraphNode
            {
                Id = solution.NodeId,
                Type = NodeType.Solution,
                Name = solution.SolutionName,
                FilePath = solution.RelativePath,
            });

            AddEdge(
                RepositoryIdentity.NodeId,
                solution.NodeId,
                EdgeType.Contains,
                Confidence.Observed,
                "solution-declaration",
                solution.RelativePath,
                site: new SourceLocation { RelativePath = solution.RelativePath });
        }
    }

    private void AddProjectNode(string projectName, string? filePath = null)
    {
        var id = projectName;
        if (!_nodeIds.Add(id))
        {
            return;
        }

        _projectIds[projectName] = id;
        if (!string.IsNullOrEmpty(filePath))
        {
            _projectIdsByPath[filePath] = id;
        }

        _graph.AddNode(new GraphNode
        {
            Id = id,
            Type = NodeType.Project,
            Name = projectName,
            FilePath = filePath,
            Project = projectName,
        });

        if (_identity is null)
        {
            return;
        }

        // Discovery is authoritative (ADR-013 D3): every project the scanner found hangs off the repository.
        AddEdge(
            RepositoryIdentity.NodeId,
            id,
            EdgeType.Contains,
            Confidence.Observed,
            "project-discovery",
            filePath);

        // Membership additionally links a solution to the projects it lists; entries that name a project
        // discovery never returned degrade quietly (no invented node).
        foreach (var solution in _solutions.OrderBy(s => s.RelativePath, StringComparer.Ordinal))
        {
            foreach (var entry in solution.Projects)
            {
                if (_projectIdsByPath.TryGetValue(solution.ResolveEntryPath(entry), out var listedProjectId) &&
                    listedProjectId == id)
                {
                    AddEdge(
                        solution.NodeId,
                        id,
                        EdgeType.Contains,
                        Confidence.Calculated,
                        "solution-entry",
                        solution.RelativePath,
                        site: new SourceLocation { RelativePath = solution.RelativePath });
                }
            }
        }
    }

    private string OwningProject(string relativePath)
    {
        foreach (var project in _projects)
        {
            if (project.RelativeDirectory.Length > 0 &&
                relativePath.StartsWith(project.RelativeDirectory + "/", StringComparison.OrdinalIgnoreCase))
            {
                return project.ProjectName;
            }
        }

        return UnassignedProject;
    }

    private void AddTypesForFile(AnalyzedFile file)
    {
        var project = OwningProject(file.RelativePath);
        AddProjectNode(project, null);
        var projectId = _projectIds[project];

        foreach (var type in file.Analysis.Types)
        {
            var namespaceName = type.Namespace.Length > 0 ? type.Namespace : GlobalNamespace;
            var namespaceId = $"{projectId}:{namespaceName}";
            if (_nodeIds.Add(namespaceId))
            {
                _graph.AddNode(new GraphNode
                {
                    Id = namespaceId,
                    Type = NodeType.Namespace,
                    Name = type.Namespace.Length > 0 ? type.Namespace : GlobalNamespace,
                    Project = project,
                    FilePath = file.RelativePath,
                });

                AddEdge(projectId, namespaceId, EdgeType.Contains, Confidence.Observed, "namespace-declaration", file.RelativePath);
            }

            var typeId = $"{projectId}:{(type.Namespace.Length > 0 ? type.Namespace + "." : string.Empty)}{type.Name}";
            var isTestType = IsTestType(type);
            var nodeType = isTestType ? NodeType.Test : MapNodeType(type.Kind);

            if (_nodeIds.Add(typeId))
            {
                var qualifiedName = type.Namespace.Length > 0 ? $"{type.Namespace}.{type.Name}" : type.Name;
                var metadata = new Dictionary<string, object?>
                {
                    ["kind"] = type.Kind.ToString(),
                    ["isPublic"] = type.IsPublic,
                    ["attributes"] = type.Attributes,
                    ["startLine"] = type.StartLine,
                    ["endLine"] = type.EndLine,
                    // design §3.2: the namespace-qualified name is a metadata key, never a second id form.
                    ["qualifiedName"] = qualifiedName,
                };

                if (type.Kind == TypeKind.Enum)
                {
                    // ADR-010 D1: enum values are data on the Enum node, never graph nodes of their own.
                    metadata["enumMembers"] = type.Members
                        .Where(m => m.Kind == MemberKind.EnumMember)
                        .Select(m => m.Name)
                        .ToList();
                }

                _graph.AddNode(new GraphNode
                {
                    Id = typeId,
                    Type = nodeType,
                    Name = type.Name,
                    FilePath = file.RelativePath,
                    Project = project,
                    Namespace = type.Namespace,
                    Metadata = metadata,
                });

                if (!_typesByName.TryGetValue(type.Name, out var namesList))
                {
                    namesList = [];
                    _typesByName[type.Name] = namesList;
                }

                namesList.Add(typeId);
                _typesByQualifiedName.TryAdd($"{(type.Namespace.Length > 0 ? type.Namespace + "." : string.Empty)}{type.Name}", typeId);
                _typeKinds[typeId] = type.Kind;
                _typeNamespaces[typeId] = type.Namespace;
                if (isTestType)
                {
                    _testTypeIds.Add(typeId);
                }
            }

            _typesByFile.TryAdd($"{file.RelativePath}|{type.Name}", typeId);
            AddEdge(
                namespaceId,
                typeId,
                EdgeType.Contains,
                Confidence.Observed,
                "type-declaration",
                $"{file.RelativePath}:{type.StartLine}",
                site: new SourceLocation { RelativePath = file.RelativePath, StartLine = type.StartLine });
        }
    }

    private void AddMemberNodes(IReadOnlyCollection<AnalyzedFile> analyzedFiles)
    {
        foreach (var file in analyzedFiles.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
        {
            foreach (var type in file.Analysis.Types)
            {
                if (!_typesByFile.TryGetValue($"{file.RelativePath}|{type.Name}", out var typeId))
                {
                    continue;
                }

                foreach (var member in type.Members)
                {
                    var nodeKind = MapMemberNodeType(member.Kind);

                    // Graph keeps the public members of the node-bearing kinds; fields, events and enum
                    // values stay in node metadata to bound graph size (ADR-010 D1/D7, NFR-05).
                    if (nodeKind is null || !IncludesMember(member))
                    {
                        continue;
                    }

                    // ADR-010 D2: a constructor node id is "{typeId}#ctor". The declaration-name form the
                    // call-site resolver derives keeps resolving through _memberIdAliases, so no existing
                    // edge loses its endpoint.
                    var baseId = nodeKind == NodeType.Constructor
                        ? $"{typeId}#{ConstructorSuffix}"
                        : $"{typeId}#{member.Name}";
                    var memberId = baseId;
                    var suffix = 2;
                    while (!_memberIds.Add(memberId))
                    {
                        memberId = $"{baseId}#{suffix++}";
                    }

                    if (nodeKind == NodeType.Constructor && memberId == baseId)
                    {
                        _memberIdAliases[$"{typeId}#{member.Name}"] = memberId;
                    }

                    _graph.AddNode(new GraphNode
                    {
                        Id = memberId,
                        Type = nodeKind.Value,
                        Name = member.Name,
                        FilePath = file.RelativePath,
                        Project = _graph.GetNode(typeId).Project,
                        Namespace = type.Namespace,
                        Metadata = new Dictionary<string, object?>
                        {
                            ["signature"] = member.Signature,
                            ["memberKind"] = member.Kind.ToString(),
                            ["isPublic"] = member.IsPublic,
                            ["startLine"] = member.StartLine,
                            ["attributes"] = member.Attributes,
                            // design §3.2: the walker already extracted the whole region; the builder used
                            // to drop it, which is the depth loss this slice closes.
                            ["startColumn"] = member.StartColumn,
                            ["endLine"] = member.EndLine,
                            ["endColumn"] = member.EndColumn,
                        },
                    });

                    // Only the callable kinds feed call-target resolution; adding property nodes to this
                    // index would silently re-order the existing candidate pools (design §9.3).
                    if (nodeKind is NodeType.Method or NodeType.Constructor)
                    {
                        if (!_methodsByName.TryGetValue(member.Name, out var methodsList))
                        {
                            methodsList = [];
                            _methodsByName[member.Name] = methodsList;
                        }

                        methodsList.Add(memberId);
                    }

                    AddEdge(
                        typeId,
                        memberId,
                        EdgeType.Contains,
                        Confidence.Observed,
                        "member-declaration",
                        $"{file.RelativePath}:{member.StartLine}",
                        site: new SourceLocation
                        {
                            RelativePath = file.RelativePath,
                            StartLine = member.StartLine,
                            StartColumn = member.StartColumn,
                            EndLine = member.EndLine,
                            EndColumn = member.EndColumn,
                        });
                }
            }
        }
    }

    // ---------------------------------------------------------------- edges

    private void AddInheritanceEdges(IReadOnlyCollection<AnalyzedFile> analyzedFiles)
    {
        foreach (var file in analyzedFiles)
        {
            foreach (var type in file.Analysis.Types)
            {
                if (!_typesByFile.TryGetValue($"{file.RelativePath}|{type.Name}", out var typeId))
                {
                    continue;
                }

                foreach (var baseName in type.BaseTypes)
                {
                    var targetId = ResolveType(baseName, type.Namespace);
                    if (targetId is null || targetId == typeId)
                    {
                        continue;
                    }

                    var edgeType = _typeKinds.GetValueOrDefault(targetId) == TypeKind.Interface
                        ? EdgeType.Implements
                        : EdgeType.Inherits;

                    AddEdge(
                        typeId,
                        targetId,
                        edgeType,
                        Confidence.Calculated,
                        "base-list",
                        $"{file.RelativePath}:{type.StartLine}");
                }
            }
        }
    }

    private void AddReferenceEdges(IReadOnlyCollection<AnalyzedFile> analyzedFiles)
    {
        foreach (var file in analyzedFiles)
        {
            foreach (var type in file.Analysis.Types)
            {
                if (!_typesByFile.TryGetValue($"{file.RelativePath}|{type.Name}", out var typeId))
                {
                    continue;
                }

                foreach (var member in type.Members)
                {
                    var (typeText, evidence) = member.Kind switch
                    {
                        MemberKind.Field => (member.ReturnType, "field-type"),
                        MemberKind.Property => (member.ReturnType, "property-type"),
                        MemberKind.Method or MemberKind.Constructor => (null, null),
                        _ => (null, null),
                    };

                    if (typeText is not null)
                    {
                        AddReferenceEdge(typeId, typeText, type.Namespace, evidence!, $"{file.RelativePath}:{member.StartLine}");
                    }

                    if (member.Kind is MemberKind.Method or MemberKind.Constructor)
                    {
                        foreach (var parameterType in member.ParameterTypes)
                        {
                            AddReferenceEdge(typeId, parameterType, type.Namespace, "parameter-type", $"{file.RelativePath}:{member.StartLine}");
                        }
                    }
                }
            }
        }
    }

    private void AddReferenceEdge(string sourceTypeId, string typeText, string preferredNamespace, string evidence, string location)
    {
        var simpleName = SimplifyTypeName(typeText);
        if (simpleName.Length == 0)
        {
            return;
        }

        var targetId = ResolveType(simpleName, preferredNamespace);
        if (targetId is null || targetId == sourceTypeId)
        {
            return;
        }

        AddEdge(sourceTypeId, targetId, EdgeType.References, Confidence.Calculated, evidence, location);
    }

    private void AddCallEdges(IReadOnlyCollection<AnalyzedFile> analyzedFiles)
    {
        foreach (var file in analyzedFiles)
        {
            foreach (var invocation in file.Analysis.Invocations)
            {
                var sourceId = ResolveSourceNode(file.RelativePath, invocation.ContainingType, invocation.ContainingMember);
                if (sourceId is null)
                {
                    continue;
                }

                var sourceTypeId = TypeIdFor(file.RelativePath, invocation.ContainingType);
                var targetId = ResolveMethodTarget(invocation.CalleeName, sourceTypeId);
                targetId ??= ResolveType(invocation.CalleeName, NamespaceOfType(sourceTypeId));

                if (targetId is not null && targetId != sourceId)
                {
                    AddEdge(sourceId, targetId, EdgeType.Calls, Confidence.Inferred, "invocation", $"{file.RelativePath}:{invocation.Line}", CallConfidenceScore);
                }
            }

            foreach (var creation in file.Analysis.Creations)
            {
                var sourceId = ResolveSourceNode(file.RelativePath, creation.ContainingType, creation.ContainingMember);
                if (sourceId is null)
                {
                    continue;
                }

                var preferredNamespace = NamespaceOfType(TypeIdFor(file.RelativePath, creation.ContainingType));
                var targetId = ResolveType(creation.TypeName, preferredNamespace);
                if (targetId is not null && targetId != sourceId)
                {
                    AddEdge(sourceId, targetId, EdgeType.Calls, Confidence.Inferred, "object-creation", $"{file.RelativePath}:{creation.Line}", CallConfidenceScore);
                }
            }
        }
    }

    private void AddProjectDependencyEdges()
    {
        foreach (var project in _projects)
        {
            if (!_projectIds.TryGetValue(project.ProjectName, out var projectId))
            {
                continue;
            }

            foreach (var projectReference in project.ProjectReferences)
            {
                if (_projectIds.TryGetValue(projectReference.ProjectName, out var targetProjectId))
                {
                    AddEdge(projectId, targetProjectId, EdgeType.DependsOn, Confidence.Observed, "project-reference", project.RelativePath);
                }
            }

            foreach (var packageReference in project.PackageReferences)
            {
                var packageId = $"package:{packageReference.Include}";
                if (_nodeIds.Add(packageId))
                {
                    _graph.AddNode(new GraphNode
                    {
                        Id = packageId,
                        Type = NodeType.Package,
                        Name = packageReference.Include,
                        Metadata = new Dictionary<string, object?>
                        {
                            ["version"] = packageReference.Version,
                        },
                    });
                }

                AddEdge(projectId, packageId, EdgeType.DependsOn, Confidence.Observed, "package-reference", project.RelativePath);
            }
        }
    }

    private void AddTestEdges(IReadOnlyCollection<AnalyzedFile> analyzedFiles)
    {
        foreach (var file in analyzedFiles)
        {
            foreach (var type in file.Analysis.Types)
            {
                if (!IsTestType(type) ||
                    !_typesByFile.TryGetValue($"{file.RelativePath}|{type.Name}", out var testTypeId))
                {
                    continue;
                }

                var targetName = StripTestSuffix(type.Name);
                if (targetName is null || !_typesByName.TryGetValue(targetName, out var candidates))
                {
                    continue;
                }

                foreach (var candidateId in candidates)
                {
                    if (_testTypeIds.Contains(candidateId))
                    {
                        continue;
                    }

                    AddEdge(
                        testTypeId,
                        candidateId,
                        EdgeType.Tests,
                        Confidence.Inferred,
                        "naming-convention",
                        $"{file.RelativePath}:{type.StartLine}",
                        TestNamingConfidenceScore);
                }
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    private string? ResolveSourceNode(string file, string containingType, string containingMember)
    {
        var typeId = TypeIdFor(file, containingType);
        if (typeId is null)
        {
            return null;
        }

        if (containingMember.Length > 0)
        {
            var memberId = $"{typeId}#{containingMember}";
            if (_memberIds.Contains(memberId))
            {
                return memberId;
            }

            // ADR-010 D2: a fact written inside a constructor body names the type, not "#ctor", so the
            // declaration-name form is mapped onto the reserved constructor id.
            if (_memberIdAliases.TryGetValue(memberId, out var aliased) && _memberIds.Contains(aliased))
            {
                return aliased;
            }
        }

        return typeId;
    }

    private string? TypeIdFor(string file, string typeName)
        => typeName.Length > 0 && _typesByFile.TryGetValue($"{file}|{typeName}", out var id) ? id : null;

    private string NamespaceOfType(string? typeId)
        => typeId is not null && _typeNamespaces.TryGetValue(typeId, out var ns) ? ns : string.Empty;

    private string? ResolveMethodTarget(string calleeName, string? callerTypeId)
    {
        if (!_methodsByName.TryGetValue(calleeName, out var candidates) || candidates.Count == 0)
        {
            return null;
        }

        // Prefer methods declared on other types; a call site naming its own method is
        // usually a recursive/self call which is uninformative for impact analysis.
        var external = candidates.Where(c => !c.StartsWith($"{callerTypeId}#", StringComparison.Ordinal)).ToList();
        var pool = external.Count > 0 ? external : candidates;
        return pool[0];
    }

    private string? ResolveType(string simpleName, string preferredNamespace)
    {
        if (simpleName.Length == 0)
        {
            return null;
        }

        if (preferredNamespace.Length > 0 &&
            _typesByQualifiedName.TryGetValue($"{preferredNamespace}.{simpleName}", out var sameNamespace))
        {
            return sameNamespace;
        }

        return _typesByName.TryGetValue(simpleName, out var ids) && ids.Count > 0 ? ids[0] : null;
    }

    /// <summary>
    /// Emits an edge. <paramref name="confidenceScore"/> and <paramref name="site"/> are additive optional
    /// parameters: no existing call site changes meaning.
    /// </summary>
    /// <remarks>
    /// ADR-011 D3/D4: every edge now records the producing analyzer and, on the snapshot path, the build
    /// timestamp. None of the three new columns (Analyzer, CreatedAt, Site) is an input to any id formula
    /// (ADR-003, AC-75d), so populating them cannot move a relationship or graph identifier.
    /// TODO(ACE-DC-002 Phase B): the relationship families (references/calls/tests) still carry only the
    /// derived "path:line" string in <c>Location</c>. Their structured <c>Site</c> is filled by the
    /// <c>IRelationshipExtractor</c> move, which owns the invocation/creation regions needed for it
    /// (design §1.4, task contract item 3) — populating it here would duplicate the extractor.
    /// </remarks>
    private void AddEdge(
        string sourceId,
        string targetId,
        EdgeType type,
        Confidence confidence,
        string evidence,
        string? location,
        double? confidenceScore = null,
        SourceLocation? site = null)
    {
        if (sourceId == targetId || !_edgeKeys.Add((sourceId, targetId, type)))
        {
            return;
        }

        _graph.AddEdge(new GraphEdge
        {
            SourceId = sourceId,
            TargetId = targetId,
            Type = type,
            Confidence = confidence,
            ConfidenceScore = confidenceScore ?? (confidence == Confidence.Inferred ? CallConfidenceScore : 1.0),
            Evidence = evidence,
            Location = location,
            Analyzer = AnalyzerId,
            CreatedAt = _edgeCreatedAt,
            Site = site,
        });
    }

    private static bool IsTestType(TypeInfo type)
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

    private static string? StripTestSuffix(string typeName)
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

    /// <summary>
    /// Maps a syntactic type kind onto a graph node type.
    /// </summary>
    /// <remarks>
    /// ADR-010 D3 wanted "exhaustive switch, no default, so appending a kind fails the build". That mechanism
    /// is not available for a C# switch <i>expression</i> over an enum: the compiler requires a catch-all for
    /// unnamed enum values (CS8524) and this project builds with TreatWarningsAsErrors, so the arms below are
    /// explicit for every declared <see cref="TypeKind"/> and the enforcement moves to the ADR's fallback class
    /// — the parity tests in <c>Ace.Core.Tests/Graph/NodeTypeParityTests.cs</c> enumerate
    /// <c>Enum.GetValues&lt;NodeType&gt;()</c> and fail if a new member is left unclassified.
    /// </remarks>
    private static NodeType MapNodeType(TypeKind kind) => kind switch
    {
        TypeKind.Interface => NodeType.Interface,
        TypeKind.Record => NodeType.Record,
        // ADR-010 D1/D2: the parser distinguished these all along; the builder used to fold them into Class.
        TypeKind.Struct => NodeType.Struct,
        TypeKind.Enum => NodeType.Enum,
        TypeKind.Class => NodeType.Class,
        // ADR-010 D1: a Delegate NodeType is not appended in this slice, so delegates keep today's Class
        // typing. The decision is explicit here rather than hidden in the catch-all below.
        TypeKind.Delegate => NodeType.Class,
        _ => NodeType.Class,
    };

    /// <summary>
    /// Maps a declared member kind onto the node type it produces, or <c>null</c> when the member stays
    /// metadata on its owning type node. Same exhaustiveness note as <see cref="MapNodeType"/>.
    /// </summary>
    private static NodeType? MapMemberNodeType(MemberKind kind) => kind switch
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

    /// <summary>
    /// ADR-010 D7 member gate. With the shipped <see cref="MemberInclusionMode.Public"/> default a member
    /// becomes a node only when public, which reproduces today's method/constructor set exactly and adds
    /// public properties; <see cref="MemberInclusionMode.All"/> also admits non-public ones.
    /// </summary>
    private bool IncludesMember(MemberInfo member)
        => _memberInclusion == MemberInclusionMode.All || member.IsPublic;

    /// <summary>Reduces a declared type text to a simple type name ("Customer?[]" → "Customer").</summary>
    private static string SimplifyTypeName(string? typeText)
    {
        if (string.IsNullOrWhiteSpace(typeText))
        {
            return string.Empty;
        }

        var text = typeText.Trim();
        if (text.StartsWith('('))
        {
            // Tuple types are not graph nodes.
            return string.Empty;
        }

        var cut = text.IndexOfAny(['<', '[', '?', '*']);
        if (cut >= 0)
        {
            text = text[..cut];
        }

        var dot = text.LastIndexOf('.');
        if (dot >= 0)
        {
            text = text[(dot + 1)..];
        }

        return text.Trim();
    }
}
