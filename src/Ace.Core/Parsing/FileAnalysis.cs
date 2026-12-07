namespace Ace.Core.Parsing;

/// <summary>Syntactic kind of a declared type.</summary>
public enum TypeKind
{
    Class,
    Interface,
    Record,
    Struct,
    Enum,
    Delegate,
}

/// <summary>A declared type (class/interface/record/struct/enum) extracted from a source file.</summary>
public sealed record TypeInfo
{
    public required string Name { get; init; }

    public required TypeKind Kind { get; init; }

    /// <summary>Declaring namespace, empty for the global namespace.</summary>
    public string Namespace { get; init; } = string.Empty;

    /// <summary>Names from the base list (base classes and interfaces, unresolved).</summary>
    public IReadOnlyList<string> BaseTypes { get; init; } = [];

    /// <summary>Attribute names applied to the type (e.g. "ApiController", "Fact").</summary>
    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>
    /// Declared generic parameter names of the type (e.g. ["T", "TKey"]). Appended additively for
    /// ACE-DC-002 Phase B so stage 4 can tell a type parameter apart from a repository type name and
    /// avoid reporting `T` as an unresolved symbol (ADR-008 D1, AC-73d). Not an identity input.
    /// </summary>
    public IReadOnlyList<string> GenericParameterNames { get; init; } = [];

    /// <summary>1-based start line of the declaration.</summary>
    public int StartLine { get; init; }

    /// <summary>1-based end line of the declaration.</summary>
    public int EndLine { get; init; }

    public bool IsPublic { get; init; }

    public IReadOnlyList<MemberInfo> Members { get; init; } = [];
}

/// <summary>Syntactic kind of a declared member.</summary>
public enum MemberKind
{
    Method,
    Property,
    Field,
    Constructor,
    Event,
    Delegate,
    // ACE-DC-002 (ADR-010 D1): appended at the end, never reordered. Enum members are graph
    // metadata, not nodes; the kind exists so the parser can carry them to the builder without
    // lying about them being fields. MemberKind is not an input to any id formula.
    /// <summary>A declaration inside an <c>enum</c> body (metadata on the Enum node, never a node).</summary>
    EnumMember,
}

/// <summary>A declared member (method/property/field/constructor) extracted from a type.</summary>
public sealed record MemberInfo
{
    public required string Name { get; init; }

    public required MemberKind Kind { get; init; }

    /// <summary>Declared signature text, e.g. "decimal CalculateDiscount(Customer customer)".</summary>
    public string Signature { get; init; } = string.Empty;

    /// <summary>Declared return type text for methods, declared type text for fields/properties.</summary>
    public string? ReturnType { get; init; }

    /// <summary>Declared type names of parameters (for methods/constructors).</summary>
    public IReadOnlyList<string> ParameterTypes { get; init; } = [];

    /// <summary>
    /// Declared parameter names, index-aligned with <see cref="ParameterTypes"/> (empty when the member
    /// declares none). Added in ACE-DC-002 Phase B because AC-44a requires `customer.Validate()` inside
    /// `CalculateDiscount(Customer customer)` to resolve through the <i>parameter</i>'s declared type;
    /// arity alone cannot answer that (ADR-008 D1). Not an identity input.
    /// </summary>
    public IReadOnlyList<string> ParameterNames { get; init; } = [];

    /// <summary>
    /// Declared generic parameter names of the member (e.g. ["TResult"]). Appended additively in
    /// ACE-DC-002 Phase B for the same reason as <see cref="TypeInfo.GenericParameterNames"/>: a type
    /// parameter is not a repository symbol, and reporting it as unresolved would state something the
    /// analysis did not observe (AC-76a, ADR-008 D1). Not an identity input.
    /// </summary>
    public IReadOnlyList<string> GenericParameterNames { get; init; } = [];

    /// <summary>Attribute names applied to the member (e.g. "Fact", "HttpGet").</summary>
    public IReadOnlyList<string> Attributes { get; init; } = [];

    /// <summary>1-based start line of the declaration.</summary>
    public int StartLine { get; init; }

    /// <summary>1-based start column of the declaration; 0 when unknown (ADR-011 D1, design §2.7 correction 3).</summary>
    public int StartColumn { get; init; }

    /// <summary>1-based end line of the declaration; 0 when unknown.</summary>
    public int EndLine { get; init; }

    /// <summary>1-based end column of the declaration; 0 when unknown.</summary>
    public int EndColumn { get; init; }

    public bool IsPublic { get; init; }
}

/// <summary>An unresolved method-call site.</summary>
public sealed record InvocationSite
{
    /// <summary>Callee identifier (right-most name of the invocation expression).</summary>
    public required string CalleeName { get; init; }

    /// <summary>Name of the type containing the call site.</summary>
    public string ContainingType { get; init; } = string.Empty;

    /// <summary>Name of the member containing the call site, empty when at type level.</summary>
    public string ContainingMember { get; init; } = string.Empty;

    /// <summary>
    /// Left-most identifier of the receiver expression ("_repository" for <c>_repository.GetById(x)</c>,
    /// "Customer" for a static call, empty for an implicit <c>this</c> or a chained/nested receiver).
    /// Added in Phase B: retiring <c>GraphBuilder</c>'s <c>pool[0]</c> heurism requires the receiver
    /// identifier so stage 4 can type it from a field/property/parameter declaration (AC-44a, AC-44b).
    /// </summary>
    public string ReceiverName { get; init; } = string.Empty;

    /// <summary>Number of call arguments at the site; feeds arity-aware member resolution (ADR-008 D1).</summary>
    public int ArgCount { get; init; }

    public required string File { get; init; }

    /// <summary>1-based line of the call site.</summary>
    public int Line { get; init; }

    /// <summary>1-based column of the call site; 0 when unknown (ADR-011 Amendment 2).</summary>
    public int Column { get; init; }
}

/// <summary>An object-creation site (<c>new X(...)</c>).</summary>
public sealed record CreationSite
{
    /// <summary>Simple name of the type being created (generic arguments stripped).</summary>
    public required string TypeName { get; init; }

    public string ContainingType { get; init; } = string.Empty;

    public string ContainingMember { get; init; } = string.Empty;

    /// <summary>Number of constructor arguments; Phase B records it with the creation fact (AC-55a).</summary>
    public int ArgCount { get; init; }

    public required string File { get; init; }

    public int Line { get; init; }

    /// <summary>1-based column of the creation site; 0 when unknown (ADR-011 Amendment 2).</summary>
    public int Column { get; init; }
}

/// <summary>
/// A field assignment <c>_repository = repository</c> written inside a member of the owning type
/// (ACE-DC-002 Phase B, REQ-DC002-55 AC-55c). Only the syntactic shape <i>identifier = identifier</i>
/// where the target names a field of the containing type is captured, so the extractor never invents a
/// data-flow fact it cannot read off the tree.
/// </summary>
public sealed record AssignmentSite
{
    /// <summary>Assigned field name, e.g. "_repository".</summary>
    public required string Target { get; init; }

    /// <summary>Right-hand identifier being assigned, typically a constructor parameter name.</summary>
    public required string Value { get; init; }

    public string ContainingType { get; init; } = string.Empty;

    public string ContainingMember { get; init; } = string.Empty;

    public required string File { get; init; }

    public int Line { get; init; }

    /// <summary>1-based column of the assignment; 0 when unknown (ADR-011 Amendment 2).</summary>
    public int Column { get; init; }
}

/// <summary>A detected dependency-injection registration (AddSingleton/AddScoped/AddTransient).</summary>
public sealed record DiRegistration
{
    /// <summary>Registration method name, e.g. "AddScoped".</summary>
    public required string MethodName { get; init; }

    /// <summary>Simple names of generic type arguments, e.g. ["ICustomerRepository", "InMemoryCustomerRepository"].</summary>
    public IReadOnlyList<string> TypeArguments { get; init; } = [];

    public string ContainingType { get; init; } = string.Empty;

    public string ContainingMember { get; init; } = string.Empty;

    public required string File { get; init; }

    public int Line { get; init; }

    /// <summary>1-based column of the registration; 0 when unknown (ADR-011 Amendment 2).</summary>
    public int Column { get; init; }
}

/// <summary>A parse diagnostic (error or warning) recovered from the syntax tree.</summary>
/// <param name="Id">Diagnostic identifier, e.g. "CS1002".</param>
/// <param name="Message">Human-readable message.</param>
/// <param name="Line">1-based line where the diagnostic was reported.</param>
/// <param name="Severity">"error" or "warning".</param>
/// <param name="Column">1-based column; 0 when unknown. Appended last as an optional parameter
/// (design §2.7 correction 3) so every existing 4-argument construction keeps compiling.</param>
public sealed record ParseDiagnostic(string Id, string Message, int Line, string Severity, int Column = 0);

/// <summary>
/// Everything a language analyzer extracted from a single source file (FR-003).
/// Syntax-only: no semantic resolution, names are as written in source.
/// </summary>
public sealed record FileAnalysis
{
    /// <summary>Repository-relative path of the analyzed file (forward slashes).</summary>
    public required string FilePath { get; init; }

    /// <summary>Language that produced this analysis (e.g. "C#").</summary>
    public required string Language { get; init; }

    /// <summary>All namespaces declared in the file (file-scoped or block).</summary>
    public IReadOnlyList<string> Namespaces { get; init; } = [];

    public IReadOnlyList<TypeInfo> Types { get; init; } = [];

    /// <summary>Using directives, e.g. "Customer.Domain".</summary>
    public IReadOnlyList<string> Usings { get; init; } = [];

    public IReadOnlyList<InvocationSite> Invocations { get; init; } = [];

    public IReadOnlyList<CreationSite> Creations { get; init; } = [];

    public IReadOnlyList<DiRegistration> DiRegistrations { get; init; } = [];

    /// <summary>Field-assignment sites used by the constructor-dependency family (REQ-DC002-55, Phase B).</summary>
    public IReadOnlyList<AssignmentSite> Assignments { get; init; } = [];

    /// <summary>Parse diagnostics; non-empty means the file was malformed but partially analyzed (SRS §17).</summary>
    public IReadOnlyList<ParseDiagnostic> Diagnostics { get; init; } = [];

    public bool HasDiagnostics => Diagnostics.Count > 0;
}

/// <summary>Analysis input + result pair handed to the graph builder.</summary>
/// <param name="RelativePath">Repository-relative path (forward slashes).</param>
/// <param name="Analysis">Analyzer output for that file.</param>
public sealed record AnalyzedFile(string RelativePath, FileAnalysis Analysis);
