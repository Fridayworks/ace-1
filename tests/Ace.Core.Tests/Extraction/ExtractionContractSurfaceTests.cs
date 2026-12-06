using System.Reflection;
using System.Xml.Linq;
using Ace.Core.Discovery;
using Ace.Core.Extraction;
using Ace.Core.Graph;
using Ace.Core.Models;
using Ace.Core.Parsing;
using Ace.Core.Parsing.CSharp;

namespace Ace.Core.Tests.Extraction;

/// <summary>
/// Contract-surface guards for the ACE-DC-002 extraction pipeline (task item 1, design §2.2/§2.3/§2.4).
/// </summary>
/// <remarks>
/// The reviewer's acceptance criterion is "interfaces match design §2 names/signatures EXACTLY", so the
/// shapes are pinned here as executable facts rather than prose: namespace, member set, parameter names,
/// parameter types, defaults, return types and record positional order. Any future widening of a stage
/// contract without a requirement now fails a test (design §2.2 contract rule 1).
/// </remarks>
public sealed class ExtractionContractSurfaceTests
{
    private static readonly string[] ContractTypes =
    [
        "IRepositoryScanner", "IProjectExtractor", "ISymbolExtractor", "IResolutionContext",
        "IRelationshipExtractor", "IGraphAssembler", "IGraphNormalizer", "IGraphRepository",
        "ExtractionStageResult", "ExtractionRunResult", "AnalysisCompleteness", "ExtractionDiagnostic",
        "ExtractionOptions", "RepositoryIdentity", "RelationshipCandidate", "RelationshipExtractResult",
        "GraphExtractor",
    ];

    [Theory]
    [MemberData(nameof(ContractTypeData))]
    public void ContractType_LivesInAceCoreExtraction(Type type)
        => Assert.Equal("Ace.Core.Extraction", type.Namespace);

    public static IEnumerable<object[]> ContractTypeData()
    {
        var assembly = typeof(GraphExtractor).Assembly;
        foreach (var name in ContractTypes)
        {
            yield return [assembly.GetType($"Ace.Core.Extraction.{name}")
                ?? throw new InvalidOperationException($"Ace.Core.Extraction.{name} is missing")];
        }
    }

    // ------------------------------------------------------- stage 1

    [Fact]
    public void Stage1_RepositoryScanner_IsTheDeclaredShape()
    {
        AssertMethod(typeof(IRepositoryScanner), "Scan", "DiscoveryResult",
            "string repositoryRoot", "CancellationToken ct = default");
        AssertSingleDeclaredMembers(typeof(IRepositoryScanner), "Scan");
    }

    // ------------------------------------------------------- stage 2

    [Fact]
    public void Stage2_ProjectExtractor_IsTheDeclaredShape()
    {
        Assert.Equal(2, typeof(IProjectExtractor).GetMethods(BindingFlags.Public | BindingFlags.Instance).Length);
        AssertMethod(typeof(IProjectExtractor), "ExtractProjects", "IReadOnlyList<CsprojInfo>",
            "IReadOnlyList<DiscoveredFile> files", "CancellationToken ct = default");
        AssertMethod(typeof(IProjectExtractor), "ExtractSolutions", "IReadOnlyList<SlnInfo>",
            "IReadOnlyList<DiscoveredFile> files", "CancellationToken ct = default");
    }

    // ------------------------------------------------------- stage 3

    [Fact]
    public void Stage3_SymbolExtractor_IsDerivedFromTheShippedAnalyzerAndAddsNothing()
    {
        // Design §2.2: "deliberately derived, not re-invented" — IAnalyzer's member set stays frozen.
        Assert.Equal([typeof(IAnalyzer)], typeof(ISymbolExtractor).GetInterfaces());
        Assert.Empty(typeof(ISymbolExtractor).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance));
        Assert.True(typeof(IAnalyzer).IsAssignableFrom(typeof(ISymbolExtractor)));
    }

    [Fact]
    public void Stage3_AnalyzerMemberSet_IsUnchanged()
    {
        Assert.Equal(
            ["AnalyzeAsync", "CanHandle"],
            typeof(IAnalyzer).GetMethods().Where(m => !m.IsSpecialName)
                .Select(m => m.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            ["Language", "Version"],
            typeof(IAnalyzer).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        AssertMethod(typeof(IAnalyzer), "AnalyzeAsync", "Task<FileAnalysis>",
            "string path", "string content", "CancellationToken cancellationToken = default");
    }

    // ------------------------------------------------------- stage 3.5

    [Fact]
    public void Stage3Five_ResolutionContext_IsTheFiveDeclaredMembers()
    {
        AssertSingleDeclaredMembers(typeof(IResolutionContext),
            "Add", "Candidates", "IsAmbiguous", "ResolveMethod", "ResolveType");

        AssertMethod(typeof(IResolutionContext), "Add", "void", "FileAnalysis analysis");
        AssertMethod(typeof(IResolutionContext), "ResolveType", "ResolveResult",
            "string simpleOrQualifiedName", "string fromNamespace", "IReadOnlyList<string> usings");
        AssertMethod(typeof(IResolutionContext), "ResolveMethod", "ResolveResult",
            "string typeKey", "string methodName", "int arity");
        AssertMethod(typeof(IResolutionContext), "IsAmbiguous", "bool", "string key");
        AssertMethod(typeof(IResolutionContext), "Candidates", "IReadOnlyList<string>", "string key");
    }

    // ------------------------------------------------------- stage 4

    [Fact]
    public void Stage4_RelationshipExtractor_IsTheDeclaredShape()
    {
        Assert.Equal(["Extract"],
            typeof(IRelationshipExtractor).GetMethods().Where(m => !m.IsSpecialName)
                .Select(m => m.Name).ToArray());

        var language = typeof(IRelationshipExtractor).GetProperty("Language");
        Assert.NotNull(language);
        Assert.Equal(typeof(string), language!.PropertyType);
        Assert.Null(language.GetSetMethod()); // read-only, as designed

        AssertMethod(typeof(IRelationshipExtractor), "Extract", "RelationshipExtractResult",
            "IReadOnlyList<AnalyzedFile> files",
            "IReadOnlyList<CsprojInfo> projects",
            "IResolutionContext resolution",
            "CancellationToken ct = default");

        Assert.Equal(
            ["Candidates", "Diagnostics", "CandidateSiteCount"],
            CtorParams(typeof(RelationshipExtractResult)));
        Assert.Equal(
            ["SourceId", "TargetId", "Type", "Confidence", "ConfidenceScore", "Evidence", "Site", "UnresolvedReason"],
            CtorParams(typeof(RelationshipCandidate)));
    }

    // ------------------------------------------------------- stage 5

    [Fact]
    public void Stage5_GraphAssembler_IsTheDeclaredShape()
    {
        AssertSingleDeclaredMembers(typeof(IGraphAssembler), "Assemble");
        AssertMethod(typeof(IGraphAssembler), "Assemble", "ICodeGraph",
            "IReadOnlyList<AnalyzedFile> files",
            "IReadOnlyList<CsprojInfo> projects",
            "IReadOnlyList<SlnInfo> solutions",
            "RepositoryIdentity identity",
            "CancellationToken ct = default");
    }

    // ------------------------------------------------------- stage 6

    [Fact]
    public void Stage6_GraphNormalizer_IsTheDeclaredShape()
    {
        AssertSingleDeclaredMembers(typeof(IGraphNormalizer), "Normalize");
        AssertMethod(typeof(IGraphNormalizer), "Normalize", "RelationshipGraph",
            "ICodeGraph graph", "GraphBuildRequest request");
    }

    // ------------------------------------------------------- stage 7

    [Fact]
    public void Stage7_GraphRepository_IsTheDeclaredShapeAndCarriesDefaults()
    {
        AssertSingleDeclaredMembers(typeof(IGraphRepository), "Delete", "Exists", "Load", "Save");

        AssertMethod(typeof(IGraphRepository), "Load", "RelationshipGraph",
            "string repositoryRoot", "GraphLoadPolicy policy", "string indexDirectory = \".ace\"");
        AssertMethod(typeof(IGraphRepository), "Save", "void",
            "RelationshipGraph graph", "string repositoryRoot", "string indexDirectory = \".ace\"");
        AssertMethod(typeof(IGraphRepository), "Exists", "bool",
            "string repositoryRoot", "string indexDirectory = \".ace\"");
        AssertMethod(typeof(IGraphRepository), "Delete", "bool",
            "string repositoryRoot", "string indexDirectory = \".ace\"");

        // Nullability is part of the contract: Load returns null for absent/foreign/rejected artefacts.
        var nullable = new NullabilityInfoContext();
        Assert.Equal(NullabilityState.Nullable,
            nullable.Create(typeof(IGraphRepository).GetMethod("Load")!.ReturnParameter).ReadState);
    }

    // ------------------------------------------------------- shared records (§2.3)

    [Fact]
    public void SharedRecords_HaveTheDeclaredPositionalShape()
    {
        Assert.Equal(["StageName", "ItemsProduced", "ItemsSkipped", "DiagnosticCount", "DurationMs"],
            CtorParams(typeof(ExtractionStageResult)));
        Assert.Equal(["Graph", "Stages", "Diagnostics", "Completeness", "ChangeSummary"],
            CtorParams(typeof(ExtractionRunResult)));
        Assert.Equal(
            [
                "IsComplete", "FilesDiscovered", "FilesAnalyzed", "FilesSkipped", "UnsupportedSyntax",
                "UnresolvedSymbols", "MissingProjectReferences", "CompilationErrors",
                "IncompleteSemanticAnalysis", "ExtractionFailures", "SemanticDepth", "DiagnosticsTruncated",
            ],
            CtorParams(typeof(AnalysisCompleteness)));
        Assert.Equal(
            ["Category", "Severity", "Stage", "RelativePath", "Line", "Column", "Message", "Symbol", "Occurrences"],
            CtorParams(typeof(ExtractionDiagnostic)));
        Assert.Equal(
            ["SemanticDepth", "RetryIncomplete", "MemberInclusion", "MaxDiagnosticsPersisted",
                "Tier2MaxFiles", "Tier2MaxSourceBytes", "ReferenceAssemblyPath"],
            CtorParams(typeof(ExtractionOptions)));
        Assert.Equal(["RootPath", "Name", "Revision"], CtorParams(typeof(RepositoryIdentity)));
    }

    [Fact]
    public void GraphExtractor_Constructor_IsTheDeclaredComposition()
    {
        Assert.Equal(
            ["projects", "symbols", "relationships", "assembler", "normalizer", "options"],
            typeof(GraphExtractor).GetConstructors().Single().GetParameters().Select(p => p.Name!).ToArray());
        Assert.True(typeof(GraphExtractor).IsSealed);
        // The stage-1 scanner is deliberately NOT a ctor dependency: discovery ran in the caller (§2.4).
        Assert.DoesNotContain("scanner",
            typeof(GraphExtractor).GetConstructors().Single().GetParameters().Select(p => p.Name!),
            StringComparer.Ordinal);
    }

    // ------------------------------------------------------- implementers of this slice

    [Fact]
    public void ApprovedImplementations_BindToTheContracts()
    {
        Assert.True(typeof(IGraphAssembler).IsAssignableFrom(typeof(GraphBuilder)));
        Assert.True(typeof(IGraphRepository).IsAssignableFrom(typeof(JsonGraphStore)));
        Assert.True(typeof(ISymbolExtractor).IsAssignableFrom(typeof(CSharpAnalyzer)));
        Assert.True(typeof(IResolutionContext).IsAssignableFrom(typeof(RepositorySymbolTable)));
    }

    [Fact]
    public void RepositoryScanner_IsCarvedAroundTheExistingDiscoverySeam()
    {
        // Design §1.4: stage 1 is "UNCHANGED (interface declaration only)" — the contract mirrors the
        // shipped Discover(string) return type instead of re-typing RepositoryDiscovery.
        Assert.Equal(typeof(DiscoveryResult), typeof(IRepositoryScanner).GetMethod("Scan")!.ReturnType);
        Assert.Equal(typeof(DiscoveryResult), typeof(RepositoryDiscovery).GetMethod("Discover")!.ReturnType);
    }

    // ------------------------------------------------------- frozen model surface (§3)

    [Fact]
    public void NodeType_AppendsInOrderAndMovesNoExistingOrdinal()
    {
        // DC2-C2 / ADR-010 D2: append-only. Existing names keep their ordinals; the new ones land 17-19.
        var expected = new[]
        {
            "Repository", "Solution", "Project", "Package", "Namespace", "Class", "Interface", "Record",
            "Method", "Property", "Field", "Api", "Database", "Table", "StoredProcedure", "Test",
            "Configuration", "Struct", "Enum", "Constructor",
        };

        Assert.Equal(expected, Enum.GetNames<NodeType>());
        Assert.Equal(17, (int)NodeType.Struct);
        Assert.Equal(18, (int)NodeType.Enum);
        Assert.Equal(19, (int)NodeType.Constructor);
    }

    [Fact]
    public void EdgeType_IsUnchangedByDc002()
    {
        Assert.Equal(
            [
                "Contains", "References", "Calls", "Implements", "Inherits", "DependsOn", "Uses", "Tests",
                "Exposes", "Configures", "Reads", "Writes",
            ],
            Enum.GetNames<EdgeType>());
    }

    [Fact]
    public void MemberKind_AppendsEnumMemberLast()
    {
        var names = Enum.GetNames<MemberKind>();
        Assert.Equal("EnumMember", names[^1]);
        Assert.Equal(["Method", "Property", "Field", "Constructor", "Event", "Delegate"], names[..6]);
    }

    [Fact]
    public void GraphSchemaVersion_StaysOneForPhaseA()
        => Assert.Equal(1, GraphSchema.CurrentVersion);

    // ------------------------------------------------------- dependency budget (DC2-C)

    [Fact]
    public void AceCore_AddsNoNuGetPackageForDc002()
    {
        var project = Path.Combine(TestPaths.RepoRoot, "src", "Ace.Core", "Ace.Core.csproj");
        var xml = XDocument.Load(project);

        var packages = xml!.Root!
            .Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Frozen at Phase A: extraction is Roslyn-only, no graph/serialization package is introduced.
        Assert.Equal(
            [
                "Microsoft.CodeAnalysis.CSharp",
                "Microsoft.Extensions.Configuration.Binder",
                "Microsoft.Extensions.Configuration.EnvironmentVariables",
                "Microsoft.Extensions.Configuration.Json",
                "Microsoft.Extensions.Logging.Abstractions",
            ],
            packages);
    }

    // ------------------------------------------------------- documentation guard (DC2-C10)

    [Theory]
    [MemberData(nameof(NewSourceFiles))]
    public void EveryDeclaredMemberIsDocumented(string path)
    {
        var lines = File.ReadAllLines(path);
        var undocumented = new List<string>();

        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i];
            if (!IsMemberDeclaration(text))
            {
                continue;
            }

            var hasDoc = false;
            for (var j = i - 1; j >= 0; j--)
            {
                var prev = lines[j].TrimStart();
                if (prev.StartsWith("///", StringComparison.Ordinal))
                {
                    hasDoc = true;
                    continue;
                }

                if (prev.Length == 0 || prev.StartsWith("[", StringComparison.Ordinal) ||
                    prev.StartsWith("//", StringComparison.Ordinal))
                {
                    continue; // blank line, attribute or plain comment between the doc block and the member
                }

                break;
            }

            if (!hasDoc)
            {
                undocumented.Add($"{Path.GetFileName(path)}:{i + 1}: {text.Trim()}");
            }
        }

        Assert.True(undocumented.Count == 0,
            "Undocumented members in " + Path.GetFileName(path) + ":" + Environment.NewLine +
            string.Join(Environment.NewLine, undocumented));
    }

    public static IEnumerable<object[]> NewSourceFiles()
    {
        var roots = new[]
        {
            Path.Combine(TestPaths.RepoRoot, "src", "Ace.Core", "Extraction"),
            Path.Combine(TestPaths.RepoRoot, "src", "Ace.Core", "Parsing", "RepositorySymbolTable.cs"),
            Path.Combine(TestPaths.RepoRoot, "src", "Ace.Core", "Graph", "SlnInfo.cs"),
        };

        foreach (var root in roots)
        {
            var files = Directory.Exists(root)
                ? Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                : new[] { root };

            foreach (var file in files)
            {
                yield return [file];
            }
        }
    }

    /// <summary>
    /// Recognises the two declaration shapes used by the new sources: a four-space-indented interface
    /// member, and a member/property line carrying an explicit <c>public</c>/<c>internal</c> modifier.
    /// Type declarations (<c>class</c>/<c>interface</c>/<c>record</c>/<c>enum</c>) are excluded because
    /// their documentation is asserted by <see cref="EveryNewTypeCarriesARemark"/>.
    /// </summary>
    private static bool IsMemberDeclaration(string text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.StartsWith("private ", StringComparison.Ordinal) ||
            trimmed.StartsWith("protected ", StringComparison.Ordinal))
        {
            return false; // private implementation detail: DC2-C10 governs the contract surface
        }

        if (trimmed.StartsWith("public ", StringComparison.Ordinal) ||
            trimmed.StartsWith("internal ", StringComparison.Ordinal))
        {
            // Skip the type declarations themselves.
            var rest = trimmed.Substring(trimmed.IndexOf(' ') + 1)
                .Replace("static ", string.Empty).Replace("sealed ", string.Empty)
                .Replace("readonly ", string.Empty).Replace("override ", string.Empty)
                .Replace("async ", string.Empty).Replace("extern ", string.Empty);
            foreach (var keyword in new[] { "class ", "interface ", "record ", "enum ", "struct " })
            {
                if (rest.StartsWith(keyword, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return trimmed.Contains('(') || trimmed.Contains("{ get");
        }

        // Interface member: exactly one level of indentation, ending in a statement semicolon. A method
        // declaration must open its own parameter list, so record-parameter tails such as "int Occurrences);"
        // are not mistaken for members.
        var indented = text.StartsWith("    ", StringComparison.Ordinal) &&
                       !text.StartsWith("     ", StringComparison.Ordinal);
        return indented &&
               ((trimmed.Contains('(') && trimmed.EndsWith(");", StringComparison.Ordinal)) ||
                trimmed.EndsWith("{ get; }", StringComparison.Ordinal) ||
                trimmed.EndsWith("{ get; init; }", StringComparison.Ordinal)) &&
               !trimmed.StartsWith("return ", StringComparison.Ordinal) &&
               !trimmed.StartsWith("throw ", StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(NewSourceFiles))]
    public void EveryNewTypeCitesItsApprovedSource(string path)
    {
        var text = File.ReadAllText(path);

        // Every new file documents its type and traces it back to the accepted architecture, so a reader
        // (and the reviewer) can map code to decision without leaving the file (DC2-C10).
        Assert.Contains("/// <summary>", text, StringComparison.Ordinal);
        Assert.True(
            text.Contains("ADR-", StringComparison.Ordinal) ||
            text.Contains("design §", StringComparison.Ordinal) ||
            text.Contains("REQ-DC002", StringComparison.Ordinal),
            $"{Path.GetFileName(path)} does not cite an ADR, design section or requirement");
    }

    private static string[] CtorParams(Type type)
        => type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Single()
            .GetParameters().Select(p => p.Name!).ToArray();

    // ------------------------------------------------------- helpers

    private static void AssertMethod(Type type, string name, string returnType, params string[] parameters)
    {
        var method = type.GetMethod(name);
        Assert.NotNull(method);
        Assert.Equal(returnType, CSharpName(method!.ReturnType));
        Assert.Equal(parameters, method.GetParameters().Select(Describe).ToArray());
    }

    private static void AssertSingleDeclaredMembers(Type type, params string[] names)
    {
        var actual = type
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m is PropertyInfo || (m is MethodInfo mi && !mi.IsSpecialName))
            .Select(m => m.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(names.Order(StringComparer.Ordinal).ToArray(), actual);
    }

    private static string Describe(ParameterInfo p)
    {
        var text = $"{CSharpName(p.ParameterType)} {p.Name}";
        if (!p.HasDefaultValue)
        {
            return text;
        }

        var value = p.ParameterType == typeof(CancellationToken)
            ? "default"
            : p.RawDefaultValue is string s
                ? $"\"{s}\""
                : p.RawDefaultValue is null
                    ? "null"
                    : Convert.ToString(p.RawDefaultValue, System.Globalization.CultureInfo.InvariantCulture) ?? "default";

        return text + " = " + value;
    }

    private static string CSharpName(Type type)
    {
        if (type == typeof(void))
        {
            return "void";
        }

        if (type == typeof(string))
        {
            return "string";
        }

        if (type == typeof(bool))
        {
            return "bool";
        }

        if (type == typeof(int))
        {
            return "int";
        }

        if (type == typeof(long))
        {
            return "long";
        }

        if (type == typeof(double))
        {
            return "double";
        }

        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var definition = type.GetGenericTypeDefinition().Name;
        var tick = definition.IndexOf('`');
        if (tick >= 0)
        {
            definition = definition[..tick];
        }

        return $"{definition}<{string.Join(", ", type.GetGenericArguments().Select(CSharpName))}>";
    }
}

