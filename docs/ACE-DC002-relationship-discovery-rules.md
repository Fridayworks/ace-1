---
artifact:        documentation
featureId:       ACE-DC-002
title:           Relationship Discovery Rules and Confidence
traceability:    [REQ-DC002-41..-47, REQ-DC002-57..-60, ADR-008 D3, ADR-012, ADR-013 D2/D5, design §4.1/§4.2]
status:          shipped-with-T7
---

# ACE-DC002 — Relationship Discovery Rules

Implemented by `src/Ace.Core/Graph/CSharpRelationshipExtractor.cs` (seven families) plus
`GraphBuilder` (structural CONTAINS). **Only confirmed edges are emitted**; every site that could
not be confirmed becomes a diagnostic — never a guess and never a silent drop (REQ-DC002-60).

## 1. The seven extracted families

| Family (method) | Edge type | Source → Target | Confidence | Score | Evidence |
|---|---|---|---|---|---|
| `ExtractBaseListRelationships` | `Inherits` / `Implements` | type → written base (interface interface ⇒ `Implements`, else `Inherits`) | scoped resolution: `Calculated`; name-index: `Inferred` | 1.0 / 0.9 | base-list text at site |
| `ExtractTypeReferences` | `References` | declaring type/field/property/parameter owner → referenced type | `Calculated` when scoped, else `Inferred` | 1.0 / 0.9 | declaration site |
| `ExtractConstructorDependencies` | `References` | type → constructor parameter types | same rule | 1.0 / 0.9 | constructor signature site |
| `ExtractDiRegistrations` | `References` | registration owner (or file's project scope) → service/implementation type | heuristic family: `Inferred` | 0.9 | `DiRegistrationEvidence` mechanism string |
| `ExtractCallRelationships` | `Calls` | calling member → called method (static/qualified receivers; `new` creation sites) | `Inferred` (name+arity Tier-1 match) | 0.9 | invocation/creation site |
| `ExtractTestRelationships` | `Tests` | test type → subject type (`XxxTests`/`XxxTest` strip + attribute) | `Inferred`, naming convention | `GraphBuilder.TestNamingConfidenceScore` = 0.8 | `NamingConventionEvidence` |
| `ExtractProjectDependencies` | `DependsOn` | project → project / project → package | **`Observed`** (read straight from the project file) | 1.0 | `.csproj` element |

Structural `Contains` edges (repository→solution→project→namespace→type→member, ADR-013 D2) are
all `Observed` — read directly from markup/filesystem (ADR-013 D5). `repo:` is a path-free anchor
so `GraphId` cannot become machine-dependent.

`Uses`, `Exposes`, `Configures`, `Reads`, `Writes` have **query-side consumers but no DC-002
producer** — deliberately out of scope (design §10.1); do not expand the families without a
requirement.

## 2. Resolution rules (DC2-C4: no arbitrary winners)

- Resolution keys are **qualified names with generic arity**, informed by the declaring file's
  `using`s and namespace, via `GraphInventory` / the repository symbol table. The former
  `ids[0]`/`pool[0]` picks were **deleted**, not tuned.
- `ResolveTier.Scoped` success ⇒ `Calculated` (score 1.0); a unique name-index fallback ⇒
  `Inferred` at 0.9. Heuristic families (Tests, DI) are `Inferred` by construction.
- **Ambiguous repository symbol** (declared more than once) ⇒ `unresolved-symbol` *warning*, no
  edge (e.g. a test subject matching several types).
- **Not a repository symbol** (BCL/NuGet/local receiver) ⇒ `incomplete-semantic-analysis` *info*,
  no edge — this does not gate completeness (ADR-012 D2 classification).
- Missing project reference target ⇒ `missing-project-reference` *warning*.

## 3. Invariants

- **AC-59b accounting:** every candidate site either becomes an edge or is covered by a
  diagnostic; emitted edges ≤ candidate sites, at every tier (ADR-008 D3 "confirm, never invent").
- Bidirectional corpus proof: `tests/Ace.Core.Tests/Extraction/CleanRepoCorpusTests.cs` asserts
  the **exact edge set** of a zero-diagnostic corpus (no unexpected edges may exist), and
  `RelationshipFamilyMatrixTests` pins per-family behaviour.
- Completeness derivation, caps and the R3/R4 fixes are in ADR-012; user-facing surface:
  `ace_graph_diagnostics` (MCP) and `ace graph <path> diagnostics` (CLI).
