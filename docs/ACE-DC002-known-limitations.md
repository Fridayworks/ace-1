---
artifact:        documentation
featureId:       ACE-DC-002
title:           Known Limitations
traceability:    [REQ-DC002-72, AC-72b, AC-73c, REQ-DC002-76, ADR-008, ADR-012 D8, ADR-014 D8, ADR-017 D7, design §10.1]
status:          shipped-with-T7
cross_links:     [docs/ACE-DC002-incremental-analysis-design.md]
---

# ACE-DC002 — Known Limitations

Everything DC-002 deliberately does **not** do, stated in the open. Each entry names the decision
that accepted it and the seam that keeps it recoverable. Nothing here is a silent gap: the graph
reports its own incompleteness (`ace_graph_diagnostics` / `ace graph <path> diagnostics`).

## 1. Incremental analysis is designed but not implemented

**Incremental analysis is designed but not implemented; any change triggers a full rebuild** —
the rebuild predicate is `AceEngineFacade.cs:744-749` (the DC-001-era
`AceEngineFacade.cs:592-596`, AC-72b). The soundness argument for why the cheap scheme would be
wrong, the correctness oracle and the L0–L4 invalidation levels are in
`docs/ACE-DC002-incremental-analysis-design.md` (ADR-017). Gap **G-13 stays open by design**
(REQ-DC002-72 forbids shipping an unproven partial update). DC-002 ships only the two seams ADR-017
D7 names: the completeness term in the rebuild predicate (ADR-012 D5) and `IndexDiff` surfaced via
`ExtractionRunResult.ChangeSummary`. No report, doc or tool may claim incremental capability.

## 2. Syntax-only depth: `compilation-error` is structurally empty under Tier 1

Tier 1 parses syntax and never builds a `CSharpCompilation` (ADR-008, BLK-01 human decision:
"Tier1 always + Tier2 opt-in default-off"). Semantic errors — type mismatches, missing usings,
unresolvable package types — are **invisible to a syntax-only analyzer**, so the
`compilation-error` diagnostic category is *producible only under Tier 2* and is **structurally
empty under Tier 1** (AC-73c, ADR-012 D8). This is an explained-empty category, not a missing
producer: the enum value exists, is documented, and activates with `SemanticDepth=Compilation`.
Consequences of Tier-1 depth beyond this category: overload and generic-inference matches are
name+arity heuristics (`Inferred`), BCL/NuGet targets are reported as `incomplete-semantic-analysis`
*info* rather than resolved, and `SemanticDepth` is persisted with every graph so consumers know
which depth produced what they are reading. If Tier 2 ever becomes the default, this section must
be rewritten in the same slice (ADR-012 Revisit-3).

## 3. Node kinds deliberately not emitted

`Field`, `Delegate` and `Event` have **no nodes** in DC-002 (design §10.1): `Field` remains
metadata/reference-site only, `delegate` declarations map to `Class` **plus** a `deferred-kind`
diagnostic so they are visible rather than silently mislabelled. Enum members are metadata
(`Metadata["enumMembers"]`), never nodes (NFR-05 graph-size bound). `Property` gained a producer;
the inclusion rule keeps DC-001's visibility filter. Seam and revisit conditions: ADR-010,
`docs/ACE-DC002-supported-constructs.md`.

## 4. Relationship families with consumers but no producer

`Uses`, `Exposes`, `Configures`, `Reads`, `Writes` are filtered by query code
(`GraphQueryService`, `ContextEngine`) but **no DC-002 extractor emits them** — REQ-DC002-41..-46
name only seven families. Recorded so nobody expands scope mid-flight
(design §10.1; `docs/ACE-DC002-relationship-discovery-rules.md` §1).

## 5. Heuristic families are fallible by construction

`Tests` edges come from a naming convention (`XxxTests`/`XxxTest` + test attributes, `Inferred`
0.8): differently-named tests produce no edge, and an ambiguous subject name produces an
`unresolved-symbol` warning instead of a guess. `Calls` on local/chained receivers is reported,
not guessed (AC-44b). All heuristic output is labelled `Inferred` with its score — consumers can
filter heuristics out entirely.

## 6. Non-C# asymmetry and `.sln` simplifications

`.fsproj`/`.vbproj` yield project nodes and `DependsOn` but **no symbols** (ADR-009 D8);
non-`.cs` files never reach the symbol extractor. The `.sln` reader is tolerant by design:
configuration-platform sections, solution folders, multi-`.sln` setups and `.slnx` are ignored
(ADR-013 D4/D5, design §10.1) — discovery remains the authority on what exists.

## 7. Diagnostics are capped samples

Counts in `AnalysisCompleteness` are exact; the **samples** are capped per category by
`options.MaxDiagnosticsPersisted` (default 200) with `DiagnosticsTruncated` set when anything was
dropped (ADR-012 D6). Query a truncated graph's full diagnostic set by raising the cap and rebuilding —
truncation never silently hides a *category*, only repeated instances of it.

## 8. Evidence granularity: one site per edge

An edge carries the **first** observed site for its `(source, target, type)` triple; corroborating
sites collapse (deterministic, but lossy as multiplicity evidence), and the DC-001 read DTOs
(`GraphEvidence`, `GraphEdgeView`) were kept unchanged, so column structure is surfaced through
persisted `graph.json` (`edges[].site`) rather than every query projection. Both points are
recorded in `docs/ACE-DC002-evidence-model.md` §5, §7 (ADR-011 D6 deviation, Revisit-2).

## 9. Performance envelope: measured on one machine, budgets provisional

The ADR-014 D6 harness **records**; suite-green never means "budget met" (assertion is opt-in via
`ACE_PERF_ASSERT=1`). The capacity statement below uses **recorded numbers only** (ADR-014 D8),
machine `CARSO-LIVING`, 2026-12-07, .NET 10 release build, evidence
`.aisf/evidence/bench/extraction-benchmark-S{0..3}-20261207-1423xx.json`:

| Scale | Corpus | files / LOC | durationMs (budget) | nodes / edges | peakWorkingSet |
|---|---|---|---|---|---|
| S0 | SampleRepo fixture | 14 / 442 | 47 (150) | 69 / 125 | ~121 MB |
| S1 | 10× generated | 140 / 4,420 | 201 (1,200) | 611 / 1,060 | ~122 MB |
| S2 | ACE's own `src/` copy | 69 / 12,905 | 915 (2,500) | 708 / 1,181 | ~121 MB |
| S3 | 10× S2 generated | 690 / 129,050 | 4,049 (25,000) | 6,971 / 11,690 | ~286 MB |

All four scales were within the provisional budgets on that machine; the curve is sub-linear to
~130k LOC; artefact ≈ 1.8–2.0 KB/node, ≈ 1.1 KB/edge. These are **not** portability claims —
other hardware, larger real-world repositories and Tier 2 depth are unmeasured (`U`), and the S2
corpus grows with the codebase (63 → 69 files since the ADR snapshot), so re-run the harness
before citing fresh numbers.

## 10. Schema and compatibility posture

`GraphSchema.CurrentVersion` stays **1**: DC-002 changes are additive keys only (`site`,
populated `analyzer`/`createdAt`, `completeness`, `diagnostics`) — *compatible-different*, not
format-different (ADR-016 D2). Legacy graphs load (defaults null); a DC-001-era artefact whose
completeness block is **unknown** is deliberately treated as not-complete and rebuilt once
(ADR-012 D5, RCA R4). No migration tooling exists because no triggering change exists (design
§10.1); the first clause-(a)/(b)/(d)/(e) schema change must create it.
