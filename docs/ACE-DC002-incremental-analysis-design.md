---
artifact:        documentation
featureId:       ACE-DC-002
title:           Incremental Analysis — Design Document (DESIGN ONLY, not implemented)
traceability:    [REQ-DC002-70, REQ-DC002-71, REQ-DC002-72, NFR-15, ADR-017, gap G-13]
status:          shipped-with-T7
cross_links:     [docs/ACE-DC002-known-limitations.md]
---

# ACE-DC002 — Incremental Analysis Design

> **Incremental analysis is designed but not implemented; any change triggers a full rebuild**
> (`AceEngineFacade.cs:744-749`, the DC-001-era `AceEngineFacade.cs:592-596`). This is the
> design record REQ-DC002-70/-71 demanded; REQ-DC002-72 forbids shipping an unproven partial
> update, so gap **G-13 remains open after DC-002 by design** — see the same-wording statement in
> `docs/ACE-DC002-known-limitations.md` §1 (AC-72b, AC-90b).

## 1. Why the obvious scheme is unsound

The tempting rule — "re-extract the changed files, replace their nodes, keep everything else" — is
**incorrect** under Tier 1, because relationship resolution runs against a *repository-wide*
symbol table (ADR-008 D1). A change in file A (rename, new overload, a duplicate simple name in
another namespace) can change which target an **unchanged** file B resolves to. Content-hash
invalidation detects A; it does not detect B. A partial update built only on `IndexDiff` would
differ silently from a full rebuild — the R4 defect family (a lossy artefact presented as
authoritative), self-inflicted. The substrate already knows what changed
(`IndexUpdater`/`IndexDiff{Added, Modified, Deleted, ChangedCount}` over SHA-256 per-file hashes);
only the graph ignores the answer.

## 2. Correctness oracle (non-negotiable for any future implementation)

For any change set `C` applied to repository `R`:

```
Incremental(R, previousGraph, C)  ≡  FullRebuild(R after C)   (modulo metadata.builtAtUtc)
```

Equality = identical node-id set, identical `(sourceId, EdgeType, targetId)` edge set, identical
`GraphId`, identical `Metadata` except `builtAtUtc`. Because ids are content-derived (ADR-003) and
`GraphId` hashes sorted node ids ⊕ sorted relationship ids, this assertion is **cheap** — no golden
files. Per ADR-017's amendment, completeness counts must be **reported, not asserted equal**: they
are legitimately host-dependent under ADR-008 D4, and an over-strict assertion recreates the R1
flake class. Any implementation ships a differential test: each fixture × each mutation, both
paths, compare `GraphId`. A design that cannot state this oracle is not ready to build.

## 3. Invalidation levels (cheap → expensive)

| Level | Trigger | Invalidation scope | Sound? |
|---|---|---|---|
| **L0 No-op** | `ChangedCount == 0` **and** revision unchanged **and** `Completeness.IsComplete` | nothing | implemented — the completeness term is exactly what DC-002 adds (ADR-012 D5) |
| **L1 Parse-scoped** | file content hash changed | re-parse changed files → replace their `FileAnalysis` → **global** relationship recompute + re-normalise | yes (option I3) |
| **L2 Project-scoped** | `.csproj`/`.sln` changed or appears/disappears | the project subtree + `OwningProject` reassignment + the `_repo` orphan bucket | yes, **if** the orphan bucket is recomputed globally |
| **L3 Resolution-impact closure** | a symbol name/arity/namespace/visibility changed anywhere | L1 set ∪ every file that had the changed symbol as a *candidate* | yes, **iff** the §5 candidate index exists |
| **L4 Global** | analyzer version, schema, `SemanticDepth` change, missing→present reference packs | full rebuild | already the behaviour via `GraphLoadPolicy` |

L1 is the main win (parse dominates cost); L3 is where the complexity lives; **L4 is the safety
valve and must never be removed**.

## 4. Reconciliation algorithm (target, per level)

1. `dirty = Added ∪ Modified ∪ Deleted` from `IndexDiff`.
2. For `Deleted`: remove their nodes, then **prune every edge incident to a removed node *before*
   normalisation** — `RelationshipGraph.Create`'s referential-integrity gate throws on dangling
   edges, and an incremental pass must never be able to trigger it. Pruning is a precondition, not
   an error path.
3. For `Added ∪ Modified`: re-parse (L1) or re-scope (L2/L3), replacing `FileAnalysis` entries in
   the retained symbol set.
4. Merge retained + fresh symbols, recompute the global symbol table, recompute relationships
   **globally for L1/L2**, over the closure for L3.
5. Rebuild the `ICodeGraph` and call `RelationshipGraph.Create(graph, GraphBuildRequest)`
   **unchanged** — normalisation is never incremental (its job is ordering, dedup and id
   computation over the whole set). Use the `GraphBuildRequest` overload; the metadata overload is
   a trap that bypasses provenance and ADR-006 self-validation.
6. Assert the §2 oracle in tests; persist via the existing single-artefact temp+replace save path.

## 5. Prerequisite artefact for L3: the resolution-candidate index

A separate persisted structure (proposed `.ace/resolution-index.json`, deliberately **not** inside
`graph.json` — ADR-004 rule 6, single artefact) recording per file the symbol keys it considered
as resolution candidates (simple name + namespace context + arity + call-site id). L3's
invalidation query is then the inverse index: "which files listed key `K` as a candidate?"
Keyed by `RepositoryRevision` (ADR-006) with `GraphId` as a pairing check. **Open, unmeasured
choice** (ADR-017 D4, unknown U6): ADR-012's sample caps cannot apply — L3 needs the *full*
candidate set — so either an exact index (larger) or a compressed/Bloom-style filter (smaller,
probabilistically lossy, forcing periodic full rebuilds). Neither is measured; the decision belongs
to the implementation ADR.

## 6. Interaction with completeness (must be designed together)

An incremental pass must never treat an incomplete previous artefact as a trustworthy base:
`!previous.Completeness.IsComplete` ⇒ fall back to **L1-or-greater for the whole repository,
never L0** (ADR-017 D5). Otherwise the update "repairs" a lossy graph while inheriting its loss —
R4 through the back door.

## 7. Why this is tractable at all

Identity is content-addressed, not positional (ADR-003): a `rel_` id depends only on
`(sourceId, (int)EdgeType, targetId)`, so an unaffected edge keeps its id across any update, and
the set difference between two `GraphId`s is a meaningful change record. Corollary and hazard: any
change to id derivation (`EdgeType` reordering, formula edits) silently breaks incremental
reconciliation — which is why ADR-016 D1(d) treats it as schema-incompatible.

## 8. What DC-002 actually ships on this axis (and what it does not)

Ships: the completeness term in the rebuild predicate (ADR-012 D5) and `IndexDiff` surfaced into
`ExtractionRunResult.ChangeSummary` — the "clean seam" NFR-15 asks for. Does **not** ship: any
partial re-parse, partial persist, or `DirtySet` plumbed into `GraphBuilder`.

Recommended future sequence (ADR-017 D8, not a commitment): **L1 (I3) first** — sound, no new
artefact, captures most of the win because parse dominates; then L2 (mostly matters for the
ADR-013 hierarchy); then *measure* whether L3's index cost is justified — "I3 + ADR-014 budgets,
never L3" is a legitimate product conclusion the design leaves reachable. Every step gated by the
§2 differential oracle.
