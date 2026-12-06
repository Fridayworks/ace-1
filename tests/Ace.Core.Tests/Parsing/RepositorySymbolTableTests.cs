using Ace.Core.Extraction;
using Ace.Core.Parsing;
using Ace.Core.Parsing.CSharp;

namespace Ace.Core.Tests.Parsing;

/// <summary>
/// Unit tests for the repository-wide Tier-1 symbol registry (ACE-DC-002 task item 5, ADR-008 D1
/// Option A, design §1.3 stage 3.5).
/// </summary>
/// <remarks>
/// The behaviour under test is the replacement for the arbitrary-winner heurisms
/// (<c>GraphBuilder.cs</c> <c>pool[0]</c> / <c>ids[0]</c>): a scope-aware answer where <b>ambiguity is
/// reported, never guessed past</b> (DC2-C4), with ordinal-stable candidate order (ADR-003).
/// </remarks>
public sealed class RepositorySymbolTableTests
{
    private const string NamespaceA = "App.Core";
    private const string NamespaceB = "App.Legacy";

    private static FileAnalysis File(
        string path,
        IEnumerable<string> usings,
        params TypeInfo[] types)
        => new()
        {
            FilePath = path,
            Language = "C#",
            Usings = usings.ToList(),
            Types = types.ToList(),
        };

    private static TypeInfo Type(
        string name,
        string ns,
        params MemberInfo[] members)
        => new()
        {
            Name = name,
            Namespace = ns,
            Kind = TypeKind.Class,
            Members = members.ToList(),
        };

    /// <summary>Same as <see cref="Type"/> but with an explicit syntactic kind (struct/enum/...). ADR-010 D1.</summary>
    private static TypeInfo TypeOf(
        string name,
        string ns,
        TypeKind kind,
        params MemberInfo[] members)
        => new()
        {
            Name = name,
            Namespace = ns,
            Kind = kind,
            Members = members.ToList(),
        };

    private static MemberInfo Member(string name, MemberKind kind = MemberKind.Method, int arity = 0)
        => new()
        {
            Name = name,
            Kind = kind,
            ParameterTypes = Enumerable.Repeat("int", arity).ToList(),
            IsPublic = true,
        };

    [Fact]
    public void Add_RegistersDistinctQualifiedNames()
    {
        var table = new RepositorySymbolTable();

        table.Add(File("a.cs", [], Type("Widget", NamespaceA), Type("Gadget", NamespaceA)));
        table.Add(File("b.cs", [], Type("Widget", NamespaceB)));

        Assert.Equal(3, table.TypeCount);
        Assert.True(table.TryGetType("App.Core.Widget", out var symbol));
        Assert.Equal(TypeKind.Class, symbol!.Kind);
        Assert.Equal("a.cs", symbol.RelativePath);
    }

    [Fact]
    public void Add_CarriesTheDeclaredTypeKindForEveryDeclaration()
    {
        // ADR-010 D1: the table is the inventory the node/hierarchy path reads, so a struct or enum must
        // be recorded as what it is rather than collapsed to "class".
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [],
            Type("Widget", NamespaceA),
            TypeOf("Point", NamespaceA, TypeKind.Struct),
            TypeOf("Tier", NamespaceA, TypeKind.Enum),
            TypeOf("IBox", NamespaceA, TypeKind.Interface)));

        Assert.Equal(4, table.TypeCount);
        Assert.Equal(TypeKind.Class, table.TryGetType("App.Core.Widget", out var cls) ? cls!.Kind : default);
        Assert.Equal(TypeKind.Struct, table.TryGetType("App.Core.Point", out var str) ? str!.Kind : default);
        Assert.Equal(TypeKind.Enum, table.TryGetType("App.Core.Tier", out var enm) ? enm!.Kind : default);
        Assert.Equal(TypeKind.Interface, table.TryGetType("App.Core.IBox", out var iface) ? iface!.Kind : default);
        Assert.False(table.TryGetType("App.Core.Nope", out _));
    }

    [Fact]
    public void ResolveType_PrefersTheReferringDeclarationsOwnNamespace()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [NamespaceB], Type("Widget", NamespaceA)));
        table.Add(File("b.cs", [], Type("Widget", NamespaceB)));

        var result = table.ResolveType("Widget", NamespaceA, [NamespaceB]);

        Assert.True(result.IsResolved);
        Assert.Equal("App.Core.Widget", result.Id);
    }

    [Fact]
    public void ResolveType_FallsBackToUsingDirectivesInSourceOrder()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("b.cs", [], Type("Widget", NamespaceB)));
        table.Add(File("referrer.cs", [NamespaceA, NamespaceB], Type("Consumer", "App.Client")));

        var result = table.ResolveType("Widget", "App.Client", [NamespaceA, NamespaceB]);

        // Only App.Legacy declares Widget, so the using scan answers decisively.
        Assert.Equal("App.Legacy.Widget", result.Id);
    }

    [Fact]
    public void ResolveType_TwoUsingHits_ReportsAmbiguityInsteadOfGuessing()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));
        table.Add(File("b.cs", [], Type("Widget", NamespaceB)));

        var result = table.ResolveType("Widget", string.Empty, [NamespaceA, NamespaceB]);

        // DC2-C4: two equally plausible imports must never collapse into an arbitrary winner.
        Assert.True(result.Ambiguous);
        Assert.Null(result.Id);
        Assert.False(result.IsResolved);
        Assert.Equal(["App.Core.Widget", "App.Legacy.Widget"], result.CandidateIds);
        Assert.Contains("more than one namespace", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveType_QualifiedNameMatchesExactly()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));

        Assert.Equal("App.Core.Widget", table.ResolveType("App.Core.Widget", "Elsewhere", []).Id);
    }

    [Fact]
    public void ResolveType_QualifiedNameIsResolvedRelativeToReferringNamespace()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));

        Assert.Equal("App.Core.Widget", table.ResolveType("Core.Widget", "App", []).Id);
    }

    [Theory]
    [InlineData("Widget<int>")]
    [InlineData("Widget[]")]
    [InlineData("Widget?")]
    [InlineData("global::Widget")]
    [InlineData(" Widget ")]
    public void ResolveType_StripsSyntaxNoiseFromWrittenNames(string written)
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));

        Assert.Equal("App.Core.Widget", table.ResolveType(written, NamespaceA, []).Id);
    }

    [Fact]
    public void ResolveType_UnknownName_IsUnresolvedNotGuessed()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));

        var result = table.ResolveType("Missing", NamespaceA, []);

        Assert.Null(result.Id);
        Assert.False(result.Ambiguous);
        Assert.Empty(result.CandidateIds);
        Assert.Contains("App.Core", table.ResolveType("Widget", NamespaceA, []).Id);
    }

    [Fact]
    public void ResolveType_EmptyName_IsUnresolved()
    {
        var table = new RepositorySymbolTable();

        Assert.False(table.ResolveType(string.Empty, NamespaceA, []).IsResolved);
        Assert.False(table.ResolveType("<>[]", NamespaceA, []).IsResolved);
    }

    [Fact]
    public void ResolveType_TwoDeclarationsSameSimpleName_IsAmbiguousWithSortedCandidates()
    {
        var table = new RepositorySymbolTable();
        // Inserted "reverse-alphabetical" on purpose: the answer must not depend on insertion order.
        table.Add(File("z.cs", [], Type("Widget", "Zed")));
        table.Add(File("a.cs", [], Type("Widget", "Abe")));

        var result = table.ResolveType("Widget", "Nowhere", []);

        Assert.True(result.Ambiguous);
        Assert.Equal(["Abe.Widget", "Zed.Widget"], result.CandidateIds);
        Assert.Contains("declared 2 times", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveType_IsIndependentOfInsertionOrder()
    {
        var forward = new RepositorySymbolTable();
        forward.Add(File("a.cs", [], Type("Widget", "Abe")));
        forward.Add(File("z.cs", [], Type("Widget", "Zed")));

        var reverse = new RepositorySymbolTable();
        reverse.Add(File("z.cs", [], Type("Widget", "Zed")));
        reverse.Add(File("a.cs", [], Type("Widget", "Abe")));

        Assert.Equal(
            forward.ResolveType("Widget", "Nowhere", []).CandidateIds,
            reverse.ResolveType("Widget", "Nowhere", []).CandidateIds);
    }

    [Fact]
    public void ResolveMethod_MatchesByDeclaredArity()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA, Member("Spin", arity: 1), Member("Stop"))));

        Assert.Equal("App.Core.Widget#Spin/1", table.ResolveMethod("App.Core.Widget", "Spin", 1).Id);
        Assert.Equal("App.Core.Widget#Stop/0", table.ResolveMethod("App.Core.Widget", "Stop", 0).Id);
    }

    [Fact]
    public void ResolveMethod_TwoOverloadsSameArity_ReportsAmbiguity()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA,
            Member("Spin", arity: 1),
            new() { Name = "Spin", Kind = MemberKind.Method, ParameterTypes = ["string"], IsPublic = true })));

        var result = table.ResolveMethod("App.Core.Widget", "Spin", 1);

        // Tier 1 cannot choose between (int) and (string): it reports, and the caller emits a diagnostic.
        Assert.True(result.Ambiguous);
        Assert.Null(result.Id);
        Assert.Equal(["App.Core.Widget#Spin/1", "App.Core.Widget#Spin/1"], result.CandidateIds);
    }

    [Fact]
    public void ResolveMethod_UnknownArityListsEveryOverloadAsAmbiguous()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA, Member("Spin"), Member("Spin", arity: 1))));

        var result = table.ResolveMethod("App.Core.Widget", "Spin", -1);

        Assert.True(result.Ambiguous);
        Assert.Equal(2, result.CandidateIds.Count);
    }

    [Fact]
    public void ResolveMethod_UnregisteredTypeOrName_IsUnresolved()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA, Member("Spin"))));

        Assert.False(table.ResolveMethod("App.Core.Nope", "Spin", 0).IsResolved);
        Assert.False(table.ResolveMethod("App.Core.Widget", "Absent", 0).IsResolved);
        Assert.False(table.ResolveMethod(string.Empty, "Spin", 0).IsResolved);
        Assert.False(table.ResolveMethod("App.Core.Widget", string.Empty, 0).IsResolved);
    }

    [Fact]
    public void Add_RegistersOnlyCallableMembers()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA,
            Member("Spin"),
            Member("Value", MemberKind.Property),
            Member("_hidden", MemberKind.Field),
            Member("Raised", MemberKind.Event),
            Member("On", MemberKind.EnumMember))));

        Assert.Equal(["App.Core.Widget#Spin/0"], table.MembersOf("App.Core.Widget"));
    }

    [Fact]
    public void MembersOf_IsOrdinalSortedAndEmptyForUnknownTypes()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA,
            Member("zeta"), Member("Alpha"), Member("beta"))));

        Assert.Equal(
            ["App.Core.Widget#Alpha/0", "App.Core.Widget#beta/0", "App.Core.Widget#zeta/0"],
            table.MembersOf("App.Core.Widget"));
        Assert.Empty(table.MembersOf("App.Core.Nope"));
    }

    [Fact]
    public void UsingsOf_ReturnsDeclaredUsingsAndEmptyForUnknownFiles()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [NamespaceA, "System"], Type("Widget", NamespaceA)));

        Assert.Equal([NamespaceA, "System"], table.UsingsOf("a.cs"));
        Assert.Empty(table.UsingsOf("missing.cs"));
    }

    [Fact]
    public void IsAmbiguous_FlagsDuplicateSimpleNameAndDuplicateQualifiedName()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA)));
        table.Add(File("b.cs", [], Type("Widget", NamespaceB)));

        Assert.True(table.IsAmbiguous("Widget"));
        Assert.False(table.IsAmbiguous("App.Core.Widget"));
        Assert.False(table.IsAmbiguous("Nothing"));
        Assert.False(table.IsAmbiguous(string.Empty));
    }

    [Fact]
    public void IsAmbiguous_FlagsTheSameQualifiedNameDeclaredTwice()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA, Member("Spin"))));
        table.Add(File("b.cs", [], Type("Widget", NamespaceA, Member("Spin", arity: 1))));

        // The second declaration of the same qualified name is itself a finding (DC2-C4).
        Assert.True(table.IsAmbiguous("App.Core.Widget"));
        Assert.Equal(1, table.TypeCount);
    }

    [Fact]
    public void Candidates_ForwardsTypeAndMemberCandidates()
    {
        var table = new RepositorySymbolTable();
        table.Add(File("a.cs", [], Type("Widget", NamespaceA, Member("Spin"), Member("Spin", arity: 1))));

        Assert.Equal(["App.Core.Widget"], table.Candidates("App.Core.Widget"));
        Assert.Equal(2, table.Candidates("App.Core.Widget#Spin/-1").Count);
        Assert.Equal(["App.Core.Widget#Spin/1"], table.Candidates("App.Core.Widget#Spin/1"));
        Assert.Empty(table.Candidates("App.Core.Nope#Spin/1"));
        Assert.Empty(table.Candidates(string.Empty));
    }

    [Fact]
    public void MemberKey_BuildsTheCanonicalForm()
        => Assert.Equal("App.Core.Widget#Spin/2", RepositorySymbolTable.MemberKey("App.Core.Widget", "Spin", 2));

    [Fact]
    public void Table_SatisfiesTheStageThreeFiveResolutionContract()
    {
        // GraphBuilder hands this to stage 4; the interface is what Phase B will consume.
        IResolutionContext context = new RepositorySymbolTable();

        context.Add(File("a.cs", [], Type("Widget", NamespaceA)));

        Assert.True(context.ResolveType("Widget", NamespaceA, []).IsResolved);
        Assert.IsAssignableFrom<IResolutionContext>(new RepositorySymbolTable());
    }

    [Fact]
    public void Add_IsIdempotentForRepeatedIdenticalContent()
    {
        var table = new RepositorySymbolTable();
        var analysis = File("a.cs", [NamespaceB], Type("Widget", NamespaceA, Member("Spin")));

        table.Add(analysis);
        table.Add(analysis);

        Assert.Equal(1, table.TypeCount);
        Assert.False(table.IsAmbiguous("App.Core.Widget"));
        Assert.False(table.IsAmbiguous("Widget"));
        Assert.Equal(["App.Core.Widget#Spin/0"], table.MembersOf("App.Core.Widget"));
    }

    [Fact]
    public void Add_NullAnalysis_Throws()
        => Assert.Throws<ArgumentNullException>(() => new RepositorySymbolTable().Add(null!));

    [Fact]
    public async Task ResolveType_WorksOverARealAnalyzerOutput()
    {
        var analyzer = new CSharpAnalyzer();
        var analysis = await analyzer.AnalyzeAsync(
            "Demo/Widget.cs",
            """
            namespace Demo;

            public class Widget
            {
                public void Spin(int count) { }
            }
            """);

        var table = new RepositorySymbolTable();
        table.Add(analysis);

        Assert.Equal("Demo.Widget", table.ResolveType("Widget", "Demo", []).Id);
        Assert.Equal("Demo.Widget#Spin/1", table.ResolveMethod("Demo.Widget", "Spin", 1).Id);
        Assert.True(table.IsAmbiguous("Demo.Widget") == false);
    }
}
