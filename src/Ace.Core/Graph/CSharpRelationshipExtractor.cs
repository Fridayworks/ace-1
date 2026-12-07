using System;
using System.Collections.Generic;
using System.Linq;
using Ace.Core.Configuration;
using Ace.Core.Extraction;
using Ace.Core.Models;
using Ace.Core.Parsing;
using Ace.Core.Parsing.CSharp;

namespace Ace.Core.Graph;

/// <summary>
/// Stage 4 of the extraction pipeline: the C# relationship extractor (REQ-DC002-42..-46, -55, -56,
/// ADR-009 D1, ADR-008 D1/D3/D4, design §1.4 <c>Graph/CSharpRelationshipExtractor.cs</c> "NEW (moved
/// code)"). It carries the families that used to live as private builders inside
/// <see cref="GraphBuilder"/> (<c>AddInheritanceEdges</c>, <c>AddReferenceEdges</c>, <c>AddCallEdges</c>,
/// <c>AddProjectDependencyEdges</c>, <c>AddTestEdges</c>) plus the constructor-dependency facts of
/// REQ-DC002-55, and it resolves every endpoint through <see cref="IResolutionContext"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The heurisms are deleted, not tuned (DC2-C4).</b> The builder used to pick <c>pool[0]</c> for a call
/// target and <c>ids[0]</c> for a type name — an arbitrary winner that turned a guess into a confirmed
/// edge. Here a resolution has exactly three outcomes: one candidate (emit), more than one (report
/// ambiguity, emit nothing), or none (report the depth limit, emit nothing). No site is dropped without a
/// diagnostic, and no edge is emitted for a target the analysis could not single out (AC-60a, AC-76a).
/// </para>
/// <para>
/// <b>Confidence (ADR-001, ADR-008 D3).</b> An endpoint placed by scope — the referring declaration's own
/// namespace, an explicit <c>using</c>, or a written qualification — is <see cref="Confidence.Calculated"/>
/// (or <see cref="Confidence.Observed"/> for facts read straight out of a project file). An endpoint that
/// survives only on the repository-wide <i>simple-name</i> index is a name match and is therefore
/// downgraded to <see cref="Confidence.Inferred"/> at <see cref="NameIndexConfidenceScore"/>, and the
/// mechanism is named in <c>Evidence</c> ("<c>:name-match</c>"). Call and test edges stay
/// <see cref="Confidence.Inferred"/>: they are heuristics by construction.
/// </para>
/// <para>
/// <b>Diagnostic categories (ADR-012 D2, design §4.1).</b> A name that is not a repository symbol at all
/// (an external or BCL type, a member reached through one, a receiver Tier 1 cannot type) is
/// <see cref="ExtractionDiagnosticCategory.IncompleteSemanticAnalysis"/> — the category ADR-012 defines as
/// "resolution depth was below the ideal (external base types, missing reference packs)" and the one
/// AC-46 names for <c>CustomerController.cs:10 : ControllerBase</c>. A name that <i>is</i> a repository
/// symbol but not a unique one is <see cref="ExtractionDiagnosticCategory.UnresolvedSymbol"/> (AC-60a). A
/// project reference whose target was never discovered is
/// <see cref="ExtractionDiagnosticCategory.MissingProjectReference"/>.
/// </para>
/// <para>
/// <b>AC-59b accounting.</b> <c>CandidateSiteCount</c> counts every site where this extractor attempted an
/// endpoint resolution; each counted site contributes exactly one <c>Candidates</c> entry or exactly one
/// <c>Diagnostics</c> entry, so <c>candidates + diagnostics == sites</c> holds by construction and the
/// required <c>≥</c> is checkable rather than assumed. A site that cannot be a relationship at all — a
/// language primitive, a type parameter, a tuple type — is never attempted and never counted.
/// </para>
/// <para>
/// Deferred, and reported rather than worked around: a receiver held in a <c>local</c> variable (including
/// a deconstructed tuple) is not typed at Tier 1, so <c>service.CalculateDiscount(c)</c> following
/// <c>var service = CreateService();</c> yields a diagnostic and no edge. That is the honest consequence of
/// removing <c>pool[0]</c>; proving it needs the Tier-2 semantic model, which design §10 defers.
/// </para>
/// </remarks>
internal sealed class CSharpRelationshipExtractor : IRelationshipExtractor
{
    /// <summary>Base-list edge evidence (AC-45, AC-46).</summary>
    internal const string BaseListEvidence = "base-list";

    /// <summary>Field declaration type edge evidence (REQ-DC002-56).</summary>
    internal const string FieldTypeEvidence = "field-type";

    /// <summary>Property declaration type edge evidence (REQ-DC002-56).</summary>
    internal const string PropertyTypeEvidence = "property-type";

    /// <summary>Method parameter type edge evidence (REQ-DC002-56).</summary>
    internal const string ParameterTypeEvidence = "parameter-type";

    /// <summary>Constructor parameter type edge evidence (AC-55a, AC-55c).</summary>
    internal const string ConstructorParameterEvidence = "constructor-parameter";

    /// <summary>Field-assigned-from-parameter edge evidence (AC-55c).</summary>
    internal const string FieldAssignmentEvidence = "field-assignment";

    /// <summary>DI-registration edge evidence (AC-55b, AC-55c).</summary>
    internal const string DiRegistrationEvidence = "di-registration";

    /// <summary>Invocation edge evidence (AC-44).</summary>
    internal const string InvocationEvidence = "invocation";

    /// <summary>Object-creation edge evidence (AC-55a: "Calls for a creation").</summary>
    internal const string ObjectCreationEvidence = "object-creation";

    /// <summary>Test naming-convention edge evidence (AC-47).</summary>
    internal const string NamingConventionEvidence = "naming-convention";

    /// <summary>Project reference edge evidence (AC-43).</summary>
    internal const string ProjectReferenceEvidence = "project-reference";

    /// <summary>Package reference edge evidence (AC-43).</summary>
    internal const string PackageReferenceEvidence = "package-reference";

    /// <summary>Suffix written on evidence for an endpoint placed only by the simple-name index.</summary>
    internal const string NameMatchSuffix = ":name-match";

    /// <summary>
    /// Confidence score for an endpoint that survived only on the repository-wide simple-name index — a
    /// name match, therefore below 1.0 (ADR-001 rule 2, ADR-008 D3).
    /// </summary>
    internal const double NameIndexConfidenceScore = 0.9;

    /// <summary>Stage label written on diagnostics (ADR-012 D1).</summary>
    internal const string StageLabel = "relationships";

    /// <summary>
    /// C# predefined type keywords. Such a name can never denote a repository type, so a site naming one
    /// is not a candidate relationship site: it is neither attempted nor reported (AC-76a forbids a
    /// finding about a fact the analysis never needed to resolve).
    /// </summary>
    private static readonly HashSet<string> PredefinedTypeNames = new(StringComparer.Ordinal)
    {
        "bool", "byte", "char", "decimal", "double", "float", "int", "long",
        "nint", "nuint", "object", "sbyte", "short", "string", "uint", "ulong", "ushort", "void",
    };

    private readonly MemberInclusionMode _memberInclusion;
    private readonly List<RelationshipCandidate> _candidates = [];
    private readonly List<ExtractionDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, TypeEntry> _entryByDeclaration = new(StringComparer.Ordinal);

    private GraphInventory _inventory = null!;
    private IResolutionContext _resolution = null!;
    private int _candidateSiteCount;

    /// <summary>Creates the extractor.</summary>
    /// <param name="memberInclusion">
    /// ADR-010 D7 member gate. It must match the assembler's, because member node ids are allocated under
    /// it: a mismatch would resolve an endpoint to a node the assembler never emits.
    /// </param>
    internal CSharpRelationshipExtractor(MemberInclusionMode memberInclusion = MemberInclusionMode.Public)
        => _memberInclusion = memberInclusion;

    /// <inheritdoc/>
    public string Language => CSharpAnalyzer.LanguageName;

    /// <summary>
    /// The identifier inventory this run derived, available after <see cref="Extract"/> so stage 5 reuses
    /// it instead of re-deriving node ids (design §2.2 stage 4→5 hand-off). Null before extraction.
    /// </summary>
    internal GraphInventory? Inventory => _inventory;

    /// <inheritdoc/>
    public RelationshipExtractResult Extract(
        IReadOnlyList<AnalyzedFile> files,
        IReadOnlyList<CsprojInfo> projects,
        IResolutionContext resolution,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(resolution);
        ct.ThrowIfCancellationRequested();

        _candidates.Clear();
        _diagnostics.Clear();
        _entryByDeclaration.Clear();
        _candidateSiteCount = 0;
        _resolution = resolution;
        _inventory = GraphInventory.Build(files, projects, _memberInclusion);

        foreach (var entry in _inventory.Types)
        {
            _entryByDeclaration.TryAdd($"{entry.RelativePath}|{entry.SimpleName}", entry);
        }

        ExtractBaseListRelationships();
        ExtractTypeReferences();
        ExtractConstructorDependencies(files);
        ExtractDiRegistrations(files);
        ExtractCallRelationships(files);
        ExtractTestRelationships();
        ExtractProjectDependencies();

        return new RelationshipExtractResult(_candidates, _diagnostics, _candidateSiteCount);
    }

    // ------------------------------------------------------------- INHERITS / IMPLEMENTS

    /// <summary>
    /// Emits <see cref="EdgeType.Inherits"/> and <see cref="EdgeType.Implements"/> from written base lists
    /// (AC-45, AC-46). The kind follows the resolved target's declared kind — an interface is implemented,
    /// anything else is inherited — which is a fact the symbol set reports, not a name guess.
    /// </summary>
    private void ExtractBaseListRelationships()
    {
        foreach (var entry in _inventory.Types)
        {
            foreach (var baseName in entry.Type.BaseTypes)
            {
                if (IsNeverRepositorySymbol(baseName, entry.Type, ownerMember: null))
                {
                    continue;
                }

                _candidateSiteCount++;
                var outcome = ResolveType(baseName, entry);
                if (outcome.Kind != ResolveKind.Resolved)
                {
                    Report(outcome, "base type", entry.RelativePath, entry.Type.StartLine, column: 0);
                    continue;
                }

                if (outcome.TypeId == entry.TypeId)
                {
                    Report(selfReference: $"type '{entry.SimpleName}' declares itself as its base",
                        entry.RelativePath, entry.Type.StartLine, column: 0, entry.SimpleName);
                    continue;
                }

                var edgeType = _inventory.KindOf(outcome.TypeId) == TypeKind.Interface
                    ? EdgeType.Implements
                    : EdgeType.Inherits;
                var confidence = ConfidenceFor(outcome.Tier);

                _candidates.Add(new RelationshipCandidate(
                    entry.TypeId,
                    outcome.TypeId,
                    edgeType,
                    confidence,
                    // ADR-008 D1 / design §4.1: a name-index fallback is Inferred at the name-index score
                    // (0.9), exactly like the other type-reference families — not the CALLS heuristic (0.6).
                    ScoreFor(confidence, NameIndexConfidenceScore),
                    EvidenceFor(BaseListEvidence, outcome.Tier),
                    GraphSites.Create(entry.RelativePath, entry.Type.StartLine),
                    UnresolvedReason: null));
            }
        }
    }

    // ------------------------------------------------------------- REFERENCES

    /// <summary>
    /// Emits <see cref="EdgeType.References"/> from declared field, property and method-parameter types
    /// (REQ-DC002-42, REQ-DC002-56). Constructor parameters are handled by
    /// <see cref="ExtractConstructorDependencies"/> so they carry the AC-55c mechanism string, and a
    /// method's <i>return</i> type is deliberately not an edge: DC-001 never claimed it and Phase B adds
    /// no unrequested family (task boundaries, no scope expansion).
    /// </summary>
    private void ExtractTypeReferences()
    {
        foreach (var entry in _inventory.Types)
        {
            foreach (var member in entry.Type.Members)
            {
                switch (member.Kind)
                {
                    case MemberKind.Field:
                        AddTypeReference(entry, member, member.ReturnType, FieldTypeEvidence);
                        break;
                    case MemberKind.Property:
                        AddTypeReference(entry, member, member.ReturnType, PropertyTypeEvidence);
                        break;
                    case MemberKind.Method:
                        foreach (var parameterType in member.ParameterTypes)
                        {
                            AddTypeReference(entry, member, parameterType, ParameterTypeEvidence);
                        }

                        break;
                }
            }
        }
    }

    private void AddTypeReference(TypeEntry entry, MemberInfo member, string? typeText, string evidence)
    {
        var written = NormaliseTypeText(typeText);
        if (written.Length == 0 || IsNeverRepositorySymbol(written, entry.Type, member))
        {
            return;
        }

        _candidateSiteCount++;
        var outcome = ResolveType(written, entry);
        if (outcome.Kind != ResolveKind.Resolved)
        {
            Report(outcome, evidence, entry.RelativePath, member.StartLine, member.StartColumn);
            return;
        }

        if (outcome.TypeId == entry.TypeId)
        {
            Report(selfReference: $"'{member.Name}' refers to its own declaring type", entry.RelativePath,
                member.StartLine, member.StartColumn, written);
            return;
        }

        var confidence = ConfidenceFor(outcome.Tier);
        _candidates.Add(new RelationshipCandidate(
            entry.TypeId,
            outcome.TypeId,
            EdgeType.References,
            confidence,
            ScoreFor(confidence, NameIndexConfidenceScore),
            EvidenceFor(evidence, outcome.Tier),
            GraphSites.Create(entry.RelativePath, member.StartLine, member.StartColumn),
            UnresolvedReason: null));
    }

    // ------------------------------------------------------------- constructor dependencies

    /// <summary>
    /// Emits the REQ-DC002-55 constructor-dependency facts: every constructor parameter whose declared
    /// type is a repository type (AC-55a, evidence <see cref="ConstructorParameterEvidence"/>) and every
    /// <c>_field = parameter</c> assignment inside a constructor body, sourced on the constructor node so
    /// the two mechanisms stay distinguishable in the graph
    /// (<see cref="FieldAssignmentEvidence"/>, AC-55c).
    /// </summary>
    private void ExtractConstructorDependencies(IReadOnlyList<AnalyzedFile> files)
    {
        foreach (var entry in _inventory.Types)
        {
            foreach (var member in entry.Type.Members.Where(m => m.Kind == MemberKind.Constructor))
            {
                foreach (var parameterType in member.ParameterTypes)
                {
                    AddTypeReference(entry, member, parameterType, ConstructorParameterEvidence);
                }
            }
        }

        foreach (var file in files)
        {
            foreach (var assignment in file.Analysis.Assignments)
            {
                AddFieldAssignmentReference(file, assignment);
            }
        }
    }

    private void AddFieldAssignmentReference(AnalyzedFile file, AssignmentSite assignment)
    {
        if (!TryDeclarationEntry(file.RelativePath, assignment.ContainingType, out var entry))
        {
            return;
        }

        var field = entry.Type.Members.FirstOrDefault(m =>
            m.Kind == MemberKind.Field && m.Name == assignment.Target);
        var written = NormaliseTypeText(field?.ReturnType);
        if (written.Length == 0 || IsNeverRepositorySymbol(written, entry.Type, field))
        {
            return;
        }

        _candidateSiteCount++;
        var outcome = ResolveType(written, entry);
        if (outcome.Kind != ResolveKind.Resolved)
        {
            Report(outcome, FieldAssignmentEvidence, file.RelativePath, assignment.Line, assignment.Column);
            return;
        }

        var sourceId = _inventory.TryGetMemberId(entry.TypeId, assignment.ContainingMember, out var memberId)
            ? memberId
            : entry.TypeId;
        if (sourceId == outcome.TypeId)
        {
            Report($"field '{assignment.Target}' is typed by its own declaring type", file.RelativePath,
                assignment.Line, assignment.Column, written);
            return;
        }

        var confidence = ConfidenceFor(outcome.Tier);
        _candidates.Add(new RelationshipCandidate(
            sourceId,
            outcome.TypeId,
            EdgeType.References,
            confidence,
            ScoreFor(confidence, NameIndexConfidenceScore),
            EvidenceFor(FieldAssignmentEvidence, outcome.Tier),
            GraphSites.Create(file.RelativePath, assignment.Line, assignment.Column),
            UnresolvedReason: null));
    }

    /// <summary>
    /// Emits an edge per registered DI type argument (AC-55b: "represented as an edge of a documented
    /// kind"). The fact is that the composition-root member mentions those types, so the kind is
    /// <see cref="EdgeType.References"/> and the evidence is <see cref="DiRegistrationEvidence"/>, which
    /// lets a consumer tell a registration apart from a declaration-typed reference (AC-55c).
    /// </summary>
    private void ExtractDiRegistrations(IReadOnlyList<AnalyzedFile> files)
    {
        foreach (var file in files)
        {
            foreach (var registration in file.Analysis.DiRegistrations)
            {
                if (!TryDeclarationEntry(file.RelativePath, registration.ContainingType, out var entry))
                {
                    continue;
                }

                var sourceId = _inventory.TryGetMemberId(entry.TypeId, registration.ContainingMember, out var memberId)
                    ? memberId
                    : entry.TypeId;

                foreach (var typeArgument in registration.TypeArguments)
                {
                    if (IsNeverRepositorySymbol(typeArgument, entry.Type, ownerMember: null))
                    {
                        continue;
                    }

                    _candidateSiteCount++;
                    var outcome = ResolveType(typeArgument, entry);
                    if (outcome.Kind != ResolveKind.Resolved)
                    {
                        Report(outcome, DiRegistrationEvidence, file.RelativePath,
                            registration.Line, registration.Column);
                        continue;
                    }

                    if (outcome.TypeId == sourceId || outcome.TypeId == entry.TypeId)
                    {
                        Report($"DI registration of '{typeArgument}' inside its own type", file.RelativePath,
                            registration.Line, registration.Column, typeArgument);
                        continue;
                    }

                    var confidence = ConfidenceFor(outcome.Tier);
                    _candidates.Add(new RelationshipCandidate(
                        sourceId,
                        outcome.TypeId,
                        EdgeType.References,
                        confidence,
                        ScoreFor(confidence, NameIndexConfidenceScore),
                        EvidenceFor(DiRegistrationEvidence, confidence == Confidence.Inferred
                            ? ResolveTier.NameIndex
                            : ResolveTier.Scoped),
                        GraphSites.Create(file.RelativePath, registration.Line, registration.Column),
                        UnresolvedReason: null));
                }
            }
        }
    }

    // ------------------------------------------------------------- CALLS

    /// <summary>
    /// Emits <see cref="EdgeType.Calls"/> from invocation and object-creation sites (AC-44, AC-44a,
    /// AC-44b). The target is chosen by typing the <i>receiver</i> from a declared parameter, field or
    /// property of the containing type and then asking the resolution context for the member by name and
    /// arity — the mechanism that replaces <c>pool[0]</c>. A receiver Tier 1 cannot type produces a
    /// diagnostic, never a candidate.
    /// </summary>
    private void ExtractCallRelationships(IReadOnlyList<AnalyzedFile> files)
    {
        foreach (var file in files)
        {
            foreach (var invocation in file.Analysis.Invocations)
            {
                AddInvocationCall(file, invocation);
            }

            foreach (var creation in file.Analysis.Creations)
            {
                AddCreationCall(file, creation);
            }
        }
    }

    private void AddInvocationCall(AnalyzedFile file, InvocationSite invocation)
    {
        if (!TryDeclarationEntry(file.RelativePath, invocation.ContainingType, out var entry))
        {
            return;
        }

        var ownerMember = entry.Type.Members.FirstOrDefault(m => m.Name == invocation.ContainingMember);
        var sourceId = ResolveSourceNode(entry, invocation.ContainingMember);
        var symbol = invocation.ReceiverName.Length > 0
            ? $"{invocation.ReceiverName}.{invocation.CalleeName}"
            : invocation.CalleeName;

        // Step 1: type the receiver. Each branch either yields a type id, declines the site entirely
        // (a primitive / type-parameter receiver), or has already recorded the finding.
        string? receiverTypeId;
        if (invocation.ReceiverName.Length == 0)
        {
            receiverTypeId = entry.TypeId; // implicit `this`
        }
        else if (IsNeverRepositorySymbol(invocation.ReceiverName, entry.Type, ownerMember))
        {
            return;
        }
        else if (!TryTypeReceiver(entry, ownerMember, invocation, out receiverTypeId, out var declined))
        {
            if (declined)
            {
                return;
            }

            _candidateSiteCount++;
            Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", file.RelativePath,
                invocation.Line, invocation.Column,
                $"The receiver '{invocation.ReceiverName}' of '{invocation.CalleeName}' is a local, a " +
                "deconstructed or a chained expression; Tier 1 does not track local types, so no call " +
                "edge is emitted (AC-44b).", symbol);
            return;
        }

        // Step 2: resolve the member on that receiver by name and arity (ADR-008 D1).
        // The resolution context is keyed by qualified type name while endpoint comparison and emission use
        // node ids; GraphInventory owns both, so the translation is exact rather than a re-derivation. A
        // receiver type id with no recorded qualified name is not a modelled repository type, so it is
        // reported and dropped — never sent to the resolver as a best guess.
        _candidateSiteCount++;
        if (!_inventory.TryGetQualifiedNameByTypeId(receiverTypeId, out var receiverTypeKey))
        {
            Report(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", file.RelativePath,
                invocation.Line, invocation.Column,
                $"The receiver type of '{invocation.CalleeName}' resolved to '{receiverTypeId}', which is " +
                "not a modelled repository type, so no call edge is emitted.", symbol);
            return;
        }

        var memberResult = _resolution.ResolveMethod(receiverTypeKey, invocation.CalleeName, invocation.ArgCount);
        if (memberResult.Ambiguous)
        {
            Report(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", file.RelativePath,
                invocation.Line, invocation.Column,
                $"'{symbol}' could not be resolved to one repository member: {memberResult.Reason}", symbol);
            return;
        }

        if (memberResult.Id is null)
        {
            Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", file.RelativePath,
                invocation.Line, invocation.Column,
                $"'{symbol}' is not declared by the repository type resolved for this receiver, and " +
                $"members reached through external bases are invisible at Tier 1 ({memberResult.Reason}).",
                symbol);
            return;
        }

        // Step 3: map the resolved symbol key onto a graph node id.
        if (!_inventory.TryMapMemberKeyToNodeId(memberResult.Id, out var targetMemberId))
        {
            Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", file.RelativePath,
                invocation.Line, invocation.Column,
                $"'{memberResult.Id}' does not map onto exactly one modelled member node (it is either " +
                "excluded by the configured member inclusion, ADR-010 D7, or declared more than once " +
                "under a shared type node), so no call edge is emitted.", memberResult.Id);
            return;
        }

        if (targetMemberId == sourceId)
        {
            Report($"'{symbol}' resolves to its own declaring member", file.RelativePath,
                invocation.Line, invocation.Column, memberResult.Id);
            return;
        }

        _candidates.Add(new RelationshipCandidate(
            sourceId,
            targetMemberId,
            EdgeType.Calls,
            Confidence.Inferred,
            GraphBuilder.CallConfidenceScore,
            InvocationEvidence,
            GraphSites.Create(file.RelativePath, invocation.Line, invocation.Column),
            UnresolvedReason: null));
    }

    /// <summary>
    /// Types an invocation receiver from the declarations that are actually visible: a parameter of the
    /// containing member (AC-44a), then a field or property of the containing type, then a static type
    /// name. Nothing else is tried — "some type that happens to declare a member of that name" was
    /// <c>pool[0]</c>.
    /// </summary>
    /// <returns>True when the receiver was typed; <paramref name="declined"/> is true when the site is
    /// not a repository call at all (primitive or type-parameter receiver) and must not be counted.</returns>
    private bool TryTypeReceiver(
        TypeEntry entry,
        MemberInfo? ownerMember,
        InvocationSite invocation,
        out string receiverTypeId,
        out bool declined)
    {
        receiverTypeId = string.Empty;
        declined = false;
        var receiver = invocation.ReceiverName;

        string? declaredTypeText = null;
        if (ownerMember is not null)
        {
            var index = OrdinalIndexOf(ownerMember.ParameterNames, receiver);
            if (index >= 0 && index < ownerMember.ParameterTypes.Count)
            {
                declaredTypeText = ownerMember.ParameterTypes[index];
            }
        }

        // A C# type cannot declare two members under one name, so this lookup is a singleton by construction.
        // It is still written as an explicit "exactly one" projection rather than a first-match read: under
        // DC2-C4 the relationship path must not contain an arbitrary-winner lookup even in principle, so a
        // malformed source that ever yielded two declarations of one name leaves the receiver untyped (and
        // therefore reported) instead of silently binding to whichever came first.
        var declaredTypes = entry.Type.Members
            .Where(m => m.Kind is MemberKind.Field or MemberKind.Property && m.Name == receiver)
            .Select(m => m.ReturnType)
            .ToList();
        declaredTypeText ??= declaredTypes.Count == 1 ? declaredTypes[0] : null;

        if (declaredTypeText is not null)
        {
            var written = NormaliseTypeText(declaredTypeText);
            if (written.Length == 0 || IsNeverRepositorySymbol(written, entry.Type, ownerMember))
            {
                declined = true; // e.g. `Email.Contains('@')` where Email is a string property
                return false;
            }

            var outcome = ResolveType(written, entry);
            if (outcome.Kind == ResolveKind.Resolved)
            {
                receiverTypeId = outcome.TypeId;
                return true;
            }

            // The receiver's declared type is not a repository type: report the depth limit once, here,
            // and decline to look for a member on it.
            _candidateSiteCount++;
            Report(outcome, $"receiver '{receiver}'", entry.RelativePath, invocation.Line, invocation.Column);
            declined = true;
            return false;
        }

        // A receiver that names no declaration may still be a type name (a static call). A miss is not a
        // finding about the type — it is the "receiver could not be typed" case the caller reports.
        var staticOutcome = ResolveType(receiver, entry);
        if (staticOutcome.Kind == ResolveKind.Resolved && staticOutcome.TypeId != entry.TypeId)
        {
            receiverTypeId = staticOutcome.TypeId;
            return true;
        }

        return false;
    }

    private void AddCreationCall(AnalyzedFile file, CreationSite creation)
    {
        if (!TryDeclarationEntry(file.RelativePath, creation.ContainingType, out var entry))
        {
            return;
        }

        if (IsNeverRepositorySymbol(creation.TypeName, entry.Type, ownerMember: null))
        {
            return;
        }

        var sourceId = ResolveSourceNode(entry, creation.ContainingMember);
        _candidateSiteCount++;
        var outcome = ResolveType(creation.TypeName, entry);
        if (outcome.Kind != ResolveKind.Resolved)
        {
            Report(outcome, ObjectCreationEvidence, file.RelativePath, creation.Line, creation.Column);
            return;
        }

        if (outcome.TypeId == sourceId || outcome.TypeId == entry.TypeId)
        {
            Report($"'{creation.TypeName}' is created inside itself", file.RelativePath,
                creation.Line, creation.Column, creation.TypeName);
            return;
        }

        _candidates.Add(new RelationshipCandidate(
            sourceId,
            outcome.TypeId,
            EdgeType.Calls,
            Confidence.Inferred,
            GraphBuilder.CallConfidenceScore,
            ObjectCreationEvidence,
            GraphSites.Create(file.RelativePath, creation.Line, creation.Column),
            UnresolvedReason: null));
    }

    // ------------------------------------------------------------- TESTS

    /// <summary>
    /// Emits <see cref="EdgeType.Tests"/> from the <c>XxxTests</c>/<c>XxxTest</c> naming convention and the
    /// test attributes (AC-47). It is a name heuristic by design, so it stays
    /// <see cref="Confidence.Inferred"/> at <see cref="GraphBuilder.TestNamingConfidenceScore"/>, and a
    /// subject name that matches more than one production type is reported instead of picked (DC2-C4).
    /// </summary>
    private void ExtractTestRelationships()
    {
        foreach (var entry in _inventory.Types)
        {
            if (!entry.IsTest)
            {
                continue;
            }

            var subject = GraphInventory.StripTestSuffix(entry.SimpleName);
            if (subject is null)
            {
                _candidateSiteCount++;
                Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", entry.RelativePath,
                    entry.Type.StartLine, column: 0,
                    $"'{entry.SimpleName}' is a test type by attribute but names no subject type, so no " +
                    "test relationship is emitted.", entry.SimpleName);
                continue;
            }

            _candidateSiteCount++;
            var all = _inventory.TypeIdsNamed(subject);
            var candidates = all.Where(id => id != entry.TypeId && !_inventory.IsTestTypeId(id)).ToList();
            if (candidates.Count > 1)
            {
                Report(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", entry.RelativePath,
                    entry.Type.StartLine, column: 0,
                    $"'{subject}' is declared {candidates.Count} times, so the subject of " +
                    $"'{entry.SimpleName}' is ambiguous and no test edge is emitted.", subject);
                continue;
            }

            if (candidates.Count == 0)
            {
                Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", entry.RelativePath,
                    entry.Type.StartLine, column: 0,
                    all.Count == 0
                        ? $"The test type '{entry.SimpleName}' names '{subject}', which is not a repository type."
                        : $"'{subject}' names no non-test type, so no test relationship is emitted.",
                    subject);
                continue;
            }

            _candidates.Add(new RelationshipCandidate(
                entry.TypeId,
                candidates[0],
                EdgeType.Tests,
                Confidence.Inferred,
                GraphBuilder.TestNamingConfidenceScore,
                NamingConventionEvidence,
                GraphSites.Create(entry.RelativePath, entry.Type.StartLine),
                UnresolvedReason: null));
        }
    }

    // ------------------------------------------------------------- DEPENDS_ON

    /// <summary>
    /// Emits <see cref="EdgeType.DependsOn"/> for project and package references (AC-43). These facts are
    /// read straight out of the project file, so they are <see cref="Confidence.Observed"/>. A project
    /// reference whose target discovery never returned is a
    /// <see cref="ExtractionDiagnosticCategory.MissingProjectReference"/> finding and no node is invented
    /// (ADR-013 D3: discovery is authoritative).
    /// </summary>
    private void ExtractProjectDependencies()
    {
        foreach (var project in _inventory.Projects)
        {
            if (!_inventory.ProjectIds.TryGetValue(project.ProjectName, out var projectId))
            {
                continue;
            }

            foreach (var projectReference in project.ProjectReferences)
            {
                _candidateSiteCount++;
                if (_inventory.ProjectIds.TryGetValue(projectReference.ProjectName, out var targetProjectId))
                {
                    _candidates.Add(new RelationshipCandidate(
                        projectId,
                        targetProjectId,
                        EdgeType.DependsOn,
                        Confidence.Observed,
                        1.0,
                        ProjectReferenceEvidence,
                        GraphSites.Create(project.RelativePath),
                        UnresolvedReason: null));
                    continue;
                }

                Report(ExtractionDiagnosticCategory.MissingProjectReference, "warning", project.RelativePath,
                    line: 0, column: 0,
                    $"'{project.ProjectName}' references project '{projectReference.NormalizedInclude}', " +
                    $"which discovery did not find as '{projectReference.ProjectName}'.",
                    projectReference.ProjectName);
            }

            foreach (var packageReference in project.PackageReferences)
            {
                _candidateSiteCount++;
                _candidates.Add(new RelationshipCandidate(
                    projectId,
                    GraphInventory.PackageNodeId(packageReference.Include),
                    EdgeType.DependsOn,
                    Confidence.Observed,
                    1.0,
                    PackageReferenceEvidence,
                    GraphSites.Create(project.RelativePath),
                    UnresolvedReason: null));
            }
        }
    }

    // ------------------------------------------------------------- resolution core

    /// <summary>Why an endpoint was not emitted (ADR-012 D2 category driver).</summary>
    private enum ResolveKind
    {
        /// <summary>A unique repository symbol, mapped onto a node id.</summary>
        Resolved,

        /// <summary>More than one repository symbol matched: report, never pick (AC-60a).</summary>
        Ambiguous,

        /// <summary>No repository symbol matched: an external name Tier 1 cannot see (AC-46).</summary>
        NotFound,

        /// <summary>Resolved in the symbol set but absent from this graph's inventory.</summary>
        NotInGraph,
    }

    /// <summary>How a written name was placed by the resolution context (ADR-008 D3 confidence driver).</summary>
    private enum ResolveTier
    {
        /// <summary>Placed by the referring namespace, an explicit using or a written qualification.</summary>
        Scoped,

        /// <summary>Placed only by the repository-wide simple-name index — a name match.</summary>
        NameIndex,
    }

    /// <summary>The outcome of one endpoint resolution attempt.</summary>
    /// <param name="Kind">Why the attempt succeeded or failed.</param>
    /// <param name="TypeId">Node id when resolved, otherwise empty.</param>
    /// <param name="Tier">Placement strength when resolved.</param>
    /// <param name="Written">Name as written in source.</param>
    /// <param name="Reason">Context reason text, when the context supplied one.</param>
    private readonly record struct Resolution(ResolveKind Kind, string TypeId, ResolveTier Tier, string Written, string Reason)
    {
        internal static readonly Resolution Empty = new(ResolveKind.NotFound, string.Empty, ResolveTier.Scoped, string.Empty, string.Empty);
    }

    private Resolution ResolveType(string written, TypeEntry from)
        => ResolveType(written, from.NamespaceName, from.File.Analysis.Usings);

    private Resolution ResolveType(string written, string fromNamespace, IReadOnlyList<string> usings)
    {
        if (written.Length == 0)
        {
            return new Resolution(ResolveKind.NotFound, string.Empty, ResolveTier.Scoped, written, "Empty type name.");
        }

        var result = _resolution.ResolveType(written, fromNamespace, usings);
        if (result.Ambiguous)
        {
            return new Resolution(ResolveKind.Ambiguous, string.Empty, ResolveTier.Scoped, written,
                result.Reason.Length > 0 ? result.Reason : $"'{written}' matches more than one repository symbol.");
        }

        if (result.Id is null)
        {
            return new Resolution(ResolveKind.NotFound, string.Empty, ResolveTier.Scoped, written, result.Reason);
        }

        if (_resolution.IsAmbiguous(result.Id))
        {
            return new Resolution(ResolveKind.Ambiguous, string.Empty, ResolveTier.Scoped, written,
                $"'{result.Id}' is declared by more than one file.");
        }

        if (!_inventory.TryGetTypeIdByQualifiedName(result.Id, out var mapped))
        {
            return new Resolution(ResolveKind.NotInGraph, string.Empty, ResolveTier.Scoped, written,
                $"'{result.Id}' resolved outside the symbol set this graph was built from.");
        }

        // Was the placement justified by scope, or only by a repository-wide name index hit?
        var resolvedNamespace = NamespacePart(result.Id);
        var tier = written.Contains('.', StringComparison.Ordinal)
                   || resolvedNamespace == fromNamespace
                   || usings.Contains(resolvedNamespace, StringComparer.Ordinal)
            ? ResolveTier.Scoped
            : ResolveTier.NameIndex;
        return new Resolution(ResolveKind.Resolved, mapped, tier, written, string.Empty);
    }

    private void Report(Resolution outcome, string mechanism, string relativePath, int line, int column)
    {
        switch (outcome.Kind)
        {
            case ResolveKind.Ambiguous:
                Report(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", relativePath, line, column,
                    $"'{outcome.Written}' ({mechanism}) could not be resolved to one repository symbol: " +
                    outcome.Reason, outcome.Written);
                break;
            case ResolveKind.NotInGraph:
                Report(ExtractionDiagnosticCategory.UnresolvedSymbol, "warning", relativePath, line, column,
                    $"'{outcome.Written}' ({mechanism}): {outcome.Reason}", outcome.Written);
                break;
            default:
                Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", relativePath, line, column,
                    $"'{outcome.Written}' ({mechanism}) is not a repository symbol; Tier 1 resolves in-repo " +
                    "names only, so no edge is emitted (AC-46).", outcome.Written);
                break;
        }
    }

    private void Report(string selfReference, string relativePath, int line, int column, string symbol)
        => Report(ExtractionDiagnosticCategory.IncompleteSemanticAnalysis, "info", relativePath, line, column,
            $"{selfReference}: a self-relationship is not emitted.", symbol);

    private void Report(
        ExtractionDiagnosticCategory category,
        string severity,
        string? relativePath,
        int line,
        int column,
        string message,
        string? symbol)
        => _diagnostics.Add(new ExtractionDiagnostic(
            category, severity, StageLabel, relativePath, line, column, message, symbol, Occurrences: 1));

    private static Confidence ConfidenceFor(ResolveTier tier)
        => tier == ResolveTier.Scoped ? Confidence.Calculated : Confidence.Inferred;

    private static double ScoreFor(Confidence confidence, double heuristicScore)
        => confidence == Confidence.Inferred ? heuristicScore : 1.0;

    /// <summary>
    /// The evidence string. A name-index match says so explicitly: ADR-001 rule 2 and AC-40 require a
    /// surviving name match to be identifiable from the edge alone, not from a comment.
    /// </summary>
    private static string EvidenceFor(string evidence, ResolveTier tier)
        => tier == ResolveTier.NameIndex ? evidence + NameMatchSuffix : evidence;

    /// <summary>
    /// The source node of a fact: the declaring member node when it is modelled, otherwise the owning type
    /// node (ADR-010 D2/D7 — a member excluded by the inclusion gate is metadata, so its facts hang on the
    /// type rather than vanishing).
    /// </summary>
    private string ResolveSourceNode(TypeEntry entry, string containingMember)
        => containingMember.Length > 0 && _inventory.TryGetMemberId(entry.TypeId, containingMember, out var memberId)
            ? memberId
            : entry.TypeId;

    /// <summary>
    /// The declaring type entry for a relationship site, keyed by the file the site is in plus the type
    /// name the walker recorded (<c>{relativePath}|{simpleName}</c>).
    /// </summary>
    /// <remarks>
    /// DEF-003 / F-4. A miss returns false and the caller declines the site; the concern was that a
    /// partial or nested cross-file declaration would fall through and be dropped without a candidate or
    /// diagnostic. It cannot, <i>for those shapes</i>: the walker registers every type it enters, in the
    /// file that declares it (<c>VisitTypeDeclaration</c>), and each <c>partial</c> file declares the type
    /// in its own file, so the site's containing type is always present under <c>relativePath</c>. The
    /// <c>PartialRepo</c> corpus (tests/Ace.Core.Tests/Extraction/PartialRepoCorpusTests.cs) locks that
    /// invariant, so the miss is unreachable for partial/nested sites and the branch is a defensive guard
    /// there. It is NOT unreachable in general: a site outside any type (a top-level statement) carries an
    /// empty containing name and returns false via the <c>typeName.Length == 0</c> branch before the
    /// candidate is counted. That names no repository type, so it is not a DEF-003 case, but it is a real
    /// silent-decline tracked separately as DEF-004 (see .aisf/state/project-state.json followUps). This
    /// guard's behaviour is deliberately unchanged — charging a diagnostic for the partial/nested case
    /// would perturb the tested AC-59b ledger to cover a state the analyzer cannot produce.
    /// </remarks>
    private bool TryDeclarationEntry(string relativePath, string typeName, out TypeEntry entry)
    {
        if (typeName.Length > 0)
        {
            return _entryByDeclaration.TryGetValue($"{relativePath}|{typeName}", out entry!);
        }

        entry = null!;
        return false;
    }

    /// <summary>
    /// True when a written name can never denote a repository type: empty, a C# predefined keyword, or a
    /// generic parameter declared by the surrounding type or member. Such a site is not a candidate
    /// relationship at all, so it is neither resolved nor reported (AC-76a).
    /// </summary>
    private static bool IsNeverRepositorySymbol(string written, TypeInfo? owner, MemberInfo? ownerMember)
        => written.Length == 0
            || PredefinedTypeNames.Contains(written)
            || (owner is not null && owner.GenericParameterNames.Contains(written, StringComparer.Ordinal))
            || (ownerMember is not null && ownerMember.GenericParameterNames.Contains(written, StringComparer.Ordinal));

    /// <summary>
    /// Ordinal index of <paramref name="value"/> in a read-only list, or -1. Parameter names arrive as
    /// <see cref="IReadOnlyList{T}"/>, which has no <c>IndexOf</c> (only <c>List&lt;T&gt;</c> and spans do);
    /// the scan is ordinal so it cannot be reordered by culture (ADR-003).
    /// </summary>
    /// <param name="values">The list to scan.</param>
    /// <param name="value">The value to find.</param>
    /// <returns>The first ordinal index, or -1.</returns>
    private static int OrdinalIndexOf(IReadOnlyList<string> values, string value)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (string.Equals(values[i], value, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Reduces a declared type text to the name form the resolution context expects: generic arguments,
    /// array ranks, nullability and pointer markers are cut, and anything that is not a single (possibly
    /// dotted) name — a tuple, a multi-token declaration — yields empty so it is never attempted.
    /// </summary>
    /// <param name="typeText">Declared type text as written, or null.</param>
    /// <returns>A name to resolve, or empty when the text names no single type.</returns>
    internal static string NormaliseTypeText(string? typeText)
    {
        if (string.IsNullOrWhiteSpace(typeText))
        {
            return string.Empty;
        }

        var text = typeText.Trim();
        var cut = text.IndexOfAny(['<', '[', '?', '*']);
        if (cut >= 0)
        {
            text = text[..cut];
        }

        text = text.Trim();
        if (text.Length == 0 || text.Contains('(', StringComparison.Ordinal)
            || text.Contains(' ', StringComparison.Ordinal) || text.StartsWith('.'))
        {
            return string.Empty;
        }

        return text;
    }

    /// <summary>The namespace half of a qualified type name (empty for the global namespace).</summary>
    private static string NamespacePart(string qualifiedName)
    {
        var dot = qualifiedName.LastIndexOf('.');
        return dot < 0 ? string.Empty : qualifiedName[..dot];
    }
}
