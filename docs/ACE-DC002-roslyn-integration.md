---
artifact:        documentation
featureId:       ACE-DC-002
title:           Roslyn Integration and Semantic Depth Tiering
traceability:    [BLK-01, REQ-DC002-38, REQ-DC002-39, REQ-DC002-40, ADR-008, design §1.4]
status:          shipped-with-T7
---

# ACE-DC002 — Roslyn Integration

## 1. The BLK-01 amendment (quoted human decision)

DC-002 supersedes the in-repo *contract statement* of the SRS §22/§25 syntax-only prohibition
(`CSharpAnalyzer`/`IAnalyzer`/`FileAnalysis` comments now cite ADR-008 as the authority). The
governing SRS is not in-repo (gap G-15), so ADR-008 plus this document are the durable record.

Human architecture gate, 2026-12-06 (Project Owner, decision Q1 / BLK-01):

> **Tier1 always + Tier2 opt-in default-off**

Consequently the shipped default path is **deterministic, machine-independent, syntax-only
(Tier 1)**, and any semantic capability is opt-in and never default-on.

## 2. What is actually used of Roslyn

- Package: `Microsoft.CodeAnalysis.CSharp` **5.9.0**, already pinned in
  `Directory.Packages.props` — DC-002 adds **no new NuGet dependency**.
- Used: `CSharpSyntaxTree.ParseText` (in `CSharpAnalyzer`) and full syntax-node traversal for
  declarations, base lists, type references, invocations, object creations, DI registrations and
  test attributes.
- **Not used: `CSharpCompilation`, `SemanticModel`, Workspaces, MSBuild.** Verified by grep at the
  implementation commit: zero references in `src/`. This is Tier 1 as approved, not an omission.

## 3. Tier model (ADR-008)

| Tier | Depth | Status in DC-002 |
|---|---|---|
| Tier 1 | Syntax only + repository-wide symbol table (qualified names, `using`-aware, arity-aware) | **Always on.** Replaced the former `ids[0]`/`pool[0]` arbitrary-winner resolution; heuristics were **deleted, not tuned** (constraint DC2-C4). |
| Tier 2 (`InRepo`/`Compilation`) | Shared `CSharpCompilation`, `SemanticModel` confirmation, probed reference assemblies | **Deferred with seams in place**: `SemanticDepth` persists as `"SyntaxOnly"` on every build, `IResolutionContext`/`ResolveTier` abstraction is sized for it, and ADR-008 D3's rule — *semantic analysis may confirm, never invent* — is enforced structurally by the candidate-first pipeline. Revisit per design §10.1: after the S2/S3 benchmark numbers (see `docs/ACE-DC002-known-limitations.md` §5). |
| Tier 3 | MSBuild/`AdhocWorkspace` project loading | Explicitly **rejected for DC-002** (ADR-008 D7): contradicts the local-first, side-effect-free invariant (NFR-04) and the project reader's MSBuild-free design. |

## 4. Resolution behaviour under Tier 1

- Names resolvable in the repository (same file, `using`, qualification, project scope) produce
  **confirmed candidates** with confidence per `docs/ACE-DC002-relationship-discovery-rules.md`.
- Names that are **not repository symbols** (BCL, NuGet, local-variable receivers) produce **no
  edge** and an `incomplete-semantic-analysis` *info* diagnostic — honest reporting instead of
  guessing (REQ-DC002-40 forbids text-matching-only resolution; nothing resolves by text match alone).
- **Ambiguous repository names** (a type declared twice) produce an `unresolved-symbol` *warning*
  and no edge; ambiguity is reported, never picked (DC2-C4).
- Every extraction therefore satisfies AC-59b: emitted edges ≤ candidate sites, and
  candidates + diagnostics account for every site.

## 5. Options seam

Configuration reaches extraction only through `AceOptionsFactory.Load(path, environmentOverlay)`
(deterministic seam, design constraint DC2-C1) — never through ambient process environment.
`SemanticDepth`, `MemberInclusion` and `MaxParallelism` flow through the `ExtractionOptions`
projection; Tier 2 memory ceilings (`Tier2MaxFiles`, `Tier2MaxSourceBytes`, degrade-not-fail) are
specified in ADR-014 D3 for the future enablement.
