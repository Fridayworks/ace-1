---
artifact:        documentation
featureId:       ACE-DC-002
title:           Node and Edge Conventions — Corrective Reference (closes gap G-21)
traceability:    [REQ-DC002-90, ADR-013 D8, gap G-21, docs/ACE-DC001-node-edge-conventions.md]
status:          shipped-with-T7
---

# ACE-DC002 — Node/Edge Conventions (corrective)

**Why this document exists.** Gap G-21 (ADR-013 D8): parts of
`docs/ACE-DC001-node-edge-conventions.md` described emitters and vocabulary that the code never
produced. DC-001 is accepted and delivered, so its document is **not** silently rewritten — it
carries a pointer note to this file. Where the two disagree **about current code, this document
governs**; the DC-001 doc remains the record of what DC-001 itself delivered.

## 1. Node-id grammar (corrected §1 of the DC-001 doc)

```
{Project}:{Namespace.Type}[#Member][#n]
```

| Component | Actual rule | DC-001 doc claim that was wrong |
|---|---|---|
| `Project` | Owning csproj `ProjectName`, or the synthetic orphan bucket **`_repo`** for files no project covers (`GraphBuilder.UnassignedProject`) | claimed `unassigned` — no such id is produced |
| `Namespace` | The C# namespace, or **`<global>`** when none is declared | (matches) |
| `#Member` | Member name as authored; constructors use the reserved name **`ctor`**: `{typeId}#ctor[#n]` (ADR-010 D2) | DC-001 era folded constructors into method names |
| `#n` | Overload/collision suffix starting at `2`; first occurrence unsuffixed | (matches) |

Hierarchy anchors added by DC-002 (ADR-013 D2/D3) — deliberately **outside** the
`{Project}:{...}` grammar because they have no owning project:

```
repo:                    # Repository node — path-free anchor, so GraphId cannot be machine-dependent
sln:{SolutionName}       # Solution node — the .sln file name with the extension stripped, e.g.
                         # SampleRepo.sln -> sln:SampleRepo (SlnInfo.SolutionName). Grouping metadata.
                         # Traversal rule: walk `repo:` CONTAINS for the true tree; `sln:` edges are
                         # secondary membership (a project has both a repo: and possibly a sln: parent).
```

## 2. Node-type vocabulary (corrected §2 of the DC-001 doc)

`NodeType` is declared in `src/Ace.Core/Models/GraphModel.cs`; DC-002 **appended** `Struct`,
`Enum`, `Constructor` at ordinals 17–19 (ADR-010 D2 — existing members never move) and a test pins
the documented list against `Enum.GetNames<NodeType>()` (AC-33b). **There are no `Type` and no
`File` values** — the DC-001 doc's table listed both; neither has ever existed or been emitted.

Values **actually emitted** by the current `GraphBuilder`/`GraphInventory`:

| Value | Produced from | Since |
|---|---|---|
| `Repository` | the `repo:` anchor | DC-002 (ADR-013 D2) |
| `Solution` | `.sln` file via `SlnInfo` | DC-002 (ADR-013) |
| `Project` | `CsprojInfo.ProjectName` (bare name as id) | DC-001 |
| `Package` | `.csproj` `PackageReference` entries (`GraphBuilder.AddPackageNodes`) | DC-002 |
| `Namespace` | analysed types' namespaces (`<global>` for none) | DC-001 |
| `Class` / `Interface` / `Record` | `TypeKind` map (`GraphInventory.MapNodeType`) | DC-001 |
| `Struct` / `Enum` | same map — **new producers in DC-002** (ADR-010 D1); enum members stay metadata | DC-002 |
| `Method` | methods only — constructors are **no longer** labelled methods | DC-002 split |
| `Constructor` | constructor declarations, id `{typeId}#ctor` (ADR-010 D1/D2) | DC-002 |
| `Property` | public instance properties — the enum member existed since DC-001 but **had no producer until DC-002** (ADR-010 D7) | DC-002 |
| `Test` | types classified as tests (`IsTest`), replacing a `Class` label | DC-002 era producer |

Values with **no extraction producer** (query-side vocabulary only — do not assert them as
extraction output): `Field` (metadata/reference-site only, deferred per design §10.1),
`Api`, `Database`, `Table`, `StoredProcedure`, `Configuration`. The DC-001 doc claimed `Field` and
`Enum` were emitted and that `Method` meant "method or constructor"; both are corrected here.

## 3. Edge shape (corrected §3 of the DC-001 doc)

`GraphEdge` carries three fields the DC-001 doc did not list, all populated from DC-002 onward
(ADR-011, `docs/ACE-DC002-evidence-model.md`):

| Field | Meaning |
|---|---|
| `Site` (`SourceLocation?`) | structured observation point: repository-relative path + 1-based line/column (+end span); `null` on pre-DC-002 documents |
| `Analyzer` | producing analyzer, `csharp-roslyn/1.0` — previously declared but never set (gap G-7) |
| `CreatedAt` | build-request timestamp (not wall clock; keeps rebuilds byte-equal) |

`Location` (string) stays and is now **derived** from `Site` — its format is unchanged
(`"path:line"`, bare path for file-level facts). Edge dedup is by `(source, target, type)`; the
first observed site wins (§7 of the evidence-model doc).

## 4. What is unchanged from DC-001

The sections of the DC-001 doc that remain accurate: the `rel_` identity formula and its
determinism/reproducibility properties (§4), the twelve-value `EdgeType` vocabulary and the six
dependency-forming types (§5), dedup and referential-integrity mechanisms (§6), persisted-order
determinism (§7), and the no-visual-hints / no-`weight` boundaries (§8). DC-002 adds producers and
evidence; it changes no identity formula and no enum member order (ADR-003, ADR-016).
