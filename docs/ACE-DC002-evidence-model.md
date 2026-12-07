---
artifact:        documentation
featureId:       ACE-DC-002
title:           Evidence Model — Source Location, Symbol Information, Provenance
traceability:    [REQ-DC002-57, REQ-DC002-58, REQ-DC002-59, REQ-DC002-66, REQ-DC002-13, ADR-011, ADR-001 C-3/C-4, ADR-003, ADR-004, ADR-016]
status:          shipped-with-T7
---

# ACE-DC002 — Evidence Model

Normative reference for **what evidence an edge carries and how it is kept from drifting**.
Decisions: `ADR-011` (structured site, symbol info, provenance) on top of the `ADR-001` alias
vocabulary; constraints: `ADR-003` (identity inputs frozen), `ADR-004` (additive schema only),
`ADR-016` (no `schemaVersion` bump for this change). Implementation:
`src/Ace.Core/Models/GraphModel.cs`, `src/Ace.Core/Graph/GraphSites.cs`,
`src/Ace.Core/Graph/GraphBuilder.cs`, `src/Ace.Core/Graph/RelationshipVocabulary.cs`.

## 1. The structured site (`SourceLocation`)

`GraphEdge.Site` (`SourceLocation?`, ADR-011 D2) is the authoritative record of **where a graph
fact was observed**:

| Member | Meaning | Sentinel |
|---|---|---|
| `RelativePath` | repository-relative, `/` separator — the same values as `DiscoveredFile.RelativePath`; no second path convention | required |
| `StartLine` / `StartColumn` | **1-based** position of the fact | `0` = unknown / file-level, **never** "first line/column" |
| `EndLine` / `EndColumn` | end of the observed span (free from `GetLineSpan(node.Span)`) | `0` = not captured |

The 1-based rule matches the pre-existing line convention (`CSharpAnalyzer`'s `Line()` helper,
`+ 1`); a 0/1-based mismatch is a silent defect, so it is stated here and asserted in tests.
Naming: the field is `Site`, never `Position` — `position` is a banned token under the
renderer-neutrality guard (ADR-005, DC2-C8), and the guard's scan set covers `Models/` and
`src/Ace.Core/Extraction` (gap G-20).

## 2. One writer, one source of truth

`GraphEdge.Location` (string) is **retained but derived**, never hand-built again:

- `GraphSites` is the only type that produces sites (`Create`) or the legacy string
  (`LocationOf`: `"{RelativePath}:{StartLine}"` when a line is known, bare path for a file-level
  fact, empty when there is no site).
- `GraphBuilder.AddEdge` (the single edge-construction funnel) sets `Site`, `Location`,
  `Analyzer` and `CreatedAt` on every edge — the seven pre-DC-002 concatenation sites are gone,
  and the string can no longer disagree with the structure (ADR-011 D2).
- `Analyzer` is populated from `GraphBuilder.AnalyzerId` (`"csharp-roslyn/1.0"`), closing gap G-7
  (the constant was previously dead code).
- `CreatedAt` rides on `GraphBuildRequest.BuiltAtUtc` rather than a wall clock, so two builds of
  unchanged content stay byte-equal (NFR-01) and timestamps never reach an identity formula.

## 3. Symbol information lives in `Metadata` (ADR-011 D3)

No `SourceSymbol`/`TargetSymbol` fields were added to `GraphEdge`. Type/member nodes carry
`Metadata` keys — `kind`, `isPublic`, `attributes`, `startLine`, `endLine` (DC-001) **plus**
`qualifiedName` (namespace-qualified, **generic arity preserved**) and `signature` (members).
`qualifiedName` is the resolution key carrier: `GraphInventory` and `RepositorySymbolTable`
index by it, which is the precondition for Tier-1 scoped resolution (ADR-008 D1) and the actual
fix for the namespace-loss/generic-truncation defect G-8. Simplified names remain **display**
names only, never identity inputs.

## 4. Identity is untouched (ADR-003, ADR-016)

`ComputeRelationshipId` hashes only `(sourceId, (int)EdgeType, targetId)`; `ComputeGraphId` hashes
sorted node ids ⊕ sorted relationship ids. Neither reads `Site`, `Analyzer`, `CreatedAt`,
`Evidence` or `Metadata` — enriching evidence cannot move an id (AC-68d/AC-75d class tests assert
this, not assume it). Because ids are content-addressed, a renamed node breaks its id (expected);
a rebuilt unchanged repository does not.

## 5. Vocabulary aliases (ADR-001, requirements C-3/C-4)

The wire/domain aliases are unchanged by DC-002: **`Relationship` ⇄ `EdgeType`** and
**`DiscoveryMethod` ⇄ `Confidence`** (C-3). `GraphEvidence` remains the single evidence read-model
(C-4) — its nine fields keep names, order and meaning, with `Analyzer` now actually populated.

**Recorded deviation from ADR-011 D6:** the ADR anticipated extending `GraphEvidence` with
`SourceLocation? Site`. The implementation keeps the DC-001 DTO byte-for-byte stable instead
(SC-2 / REQ-DC002-69: no DC-001 contract change), so **column-level structure is surfaced through
the persisted `graph.json` (`edges[].site`), while query DTOs carry the derived `location`
string**. No MCP tool or CLI command was added solely to expose a column (ADR-011 D6's own rule).
Reviewers should judge DTO-vs-ADR alignment; changing the projection now is an additive DTO
change, not a schema change.

## 6. Serialization and compatibility (ADR-011 D7, ADR-016 D2)

`Site` is written only when non-null; `Analyzer`/`CreatedAt` are newly populated on edges built by
DC-002. The consequence is stated plainly: a DC-002 `graph.json` **is** byte-different from a
DC-001 build — *compatible-different* (additive keys only), not format-different, hence **no
`schemaVersion` bump**. A pre-DC-002 file still loads (`Site`/`Analyzer` absent ⇒ null defaults);
no migration code exists or is needed.

## 7. One site per edge (current limit)

Builder-level dedup keys edges by `(source, target, type)`; the **first** observed site wins and
later corroborating sites collapse into the same `rel_` id (they never add a second edge). So an
edge answers "where was this relationship **first** observed", not "everywhere it occurs" —
deterministic, but lossy as evidence of multiplicity. ADR-011 Revisit-2: if consumers need all
sites, `Site` becomes a list, which is a schema shape change requiring a new ADR.
