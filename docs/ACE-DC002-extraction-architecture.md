---
artifact:        documentation
featureId:       ACE-DC-002
title:           Repository Graph Extraction Architecture
traceability:    [REQ-DC002-10, REQ-DC002-11, REQ-DC002-12, REQ-DC002-13, REQ-DC002-14, REQ-DC002-15, ADR-009, design §1.3/§2]
status:          shipped-with-T7
---

# ACE-DC002 — Extraction Architecture

Normative reference for **how a repository becomes a `RelationshipGraph`**. Derived from the
implementation in `src/Ace.Core/Extraction/`, `src/Ace.Core/Graph/` and
`src/Ace.Core/Services/AceEngineFacade.cs`; decisions are `ADR-009` (stages) with `ADR-008`
(tiering) and `ADR-013` (hierarchy).

## 1. The seven stages, as built

The design's stage list (REQ-DC002-10) maps onto **existing types wherever possible** — ADR-009
explicitly rejected a parallel `Extraction` object model. `src/Ace.Core/Extraction/` contains
interfaces and result records only; implementations live beside what they adapt.

| # | Stage (design name) | Interface | Implementation | Notes |
|---|---|---|---|---|
| 1 | RepositoryScanner | `IRepositoryScanner` | `Discovery/RepositoryDiscovery` | Runs in the **caller** (facade), not inside `GraphExtractor`; its `DiscoveryResult` is the pipeline input. |
| 2 | ProjectExtractor | `IProjectExtractor` | `Graph/ProjectFileExtractor` | `.csproj` via `CsprojInfo.TryParse`; `.sln` via the tolerant line-oriented `SlnInfo` reader (ADR-013 D4). Never throws on malformed markup. |
| 3 | SymbolExtractor | `ISymbolExtractor` (= `IAnalyzer`) | `Parsing/CSharp/CSharpAnalyzer` | Roslyn **syntax-only** parse per file (Tier 1, ADR-008); never-throws wrapper. |
| 4 | RelationshipExtractor | `IRelationshipExtractor` (language-keyed) | `Graph/CSharpRelationshipExtractor` | Produces *candidates* for seven families (§2); each former silent drop is now a diagnostic (ADR-012 D2). |
| 4b | Resolution (internal label) | — | `Graph/GraphInventory` + `RepositorySymbolTable` semantics | Qualified-name, using- and arity-aware resolution feeding stage 4; measured separately in `StageOrder`. |
| 5 | GraphBuilder (assembler) | `IGraphAssembler` + `IRelationshipAwareAssembler` | `Graph/GraphBuilder` | Node/edge materialisation + the CONTAINS hierarchy (ADR-013). The relationship-aware seam keeps the run **single-pass**: stage 4 candidates are applied inside assembly, never re-derived. |
| 6 | GraphNormalizer | `IGraphNormalizer` | `Graph/DefaultGraphNormalizer` → `RelationshipGraph.Create` | Referential-integrity gate, `rel_` dedup, ordering, `GraphId` stamping — all DC-001 semantics unchanged (ADR-002/003). |
| 7 | GraphRepository | `IGraphRepository` | `Graph/JsonGraphStore` (sealed, implements the interface directly — no wrapper, ADR-009 amendment) | Atomic temp+replace write of `.ace/graph.json`; `Delete` supports the integrity-rejection path (ADR-012 D4). |

`GraphExtractor.StageOrder` (the labels recorded in stage accounting) is
`["projects", "symbols", "resolution", "relationships", "assemble", "normalize"]` — stage 1 is
the caller's scan and stage 7 is the store, so the six labels are exactly the orchestrator's own work.

## 2. Composition

- `AceEngineFacade.BuildAndPersistGraph` constructs the pipeline per repository
  (`ProjectFileExtractor` + `CSharpAnalyzer` + `CSharpRelationshipExtractor` + `GraphBuilder` +
  `DefaultGraphNormalizer`) — one composition site, no DI container.
- **Ordering is enforced by data dependency, not a registry** (ADR-009 D6): each stage's input type
  is the previous stage's output type, so an out-of-order composition cannot compile.
- `IRelationshipAwareAssembler` is **optional**: an assembler that does not implement it still
  receives inline extraction, preserving the frozen DC-001 `IGraphAssembler` contract.

## 3. Failure containment and observability

- A throw escaping any stage 2–6 step is contained as an `extraction-failure` diagnostic
  (`ExtractionRunResult` still produced; the run is marked incomplete — ADR-012). Only
  cancellation propagates.
- Every stage returns `ExtractionStageResult { Stage, ItemsProduced, Skipped, Diagnostics, DurationMs }`
  (REQ-DC002-13); `GraphBuildInfo.StageDurations` surfaces them in execution order. `DurationMs` is
  recorded, never asserted as a threshold outside the benchmark opt-in (ADR-014 D6).
- `ExtractionRunResult.ChangeSummary` carries the already-computed `IndexDiff` for the future
  incremental design (ADR-017 D7) — surfaced, not acted on.

## 4. Boundaries kept

- **No second node/edge model** — extraction reuses `GraphNode`/`GraphEdge`/`RelationshipGraph`
  (ADR-009 "reuse, don't duplicate"; no drift between "extraction graph" and "engine graph").
- **Renderer neutrality** — `src/Ace.Core/Extraction` was added to the visualization-dependency
  guard's scan set in the same slice (gap G-20, ADR-005).
- **Language extensibility** — `IRelationshipExtractor` is keyed by `Language` (REQ-DC002-15);
  non-C# project files keep the defined asymmetry (project nodes and DEPENDS_ON, no symbol nodes,
  `partial-coverage` visible via diagnostics).
- **Identity is untouched** — no id formula changed; `GraphSchema.CurrentVersion` stays 1
  (ADR-016); see `docs/ACE-DC002-evidence-model.md` §4.
