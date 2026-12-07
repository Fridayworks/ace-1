---
artifact:        documentation
featureId:       ACE-DC-002
title:           Supported C# Constructs Matrix
traceability:    [REQ-DC002-30..-37, REQ-DC002-56a, ADR-010, ADR-013]
status:          shipped-with-T7
---

# ACE-DC002 — Supported Constructs

Three-way classification per ADR-010: **extracted** (becomes nodes and/or edge sources/targets),
**metadata-only** (captured on a parent node, no node of its own), **not handled** (named, with
the seam or diagnostic that keeps it visible). Nothing is silently mislabelled.

## 1. Type declarations

| Construct | Classification | Node type | Notes |
|---|---|---|---|
| `class` | extracted | `Class` | unchanged from DC-001 |
| `interface` | extracted | `Interface` | unchanged |
| `record` | extracted | `Record` | unchanged |
| `struct` | extracted (**new in DC-002**) | `Struct` | ADR-010 D1; existing type-id formula unchanged |
| `enum` | extracted (**new in DC-002**) | `Enum` | ADR-010 D1; **enum members are metadata, never nodes** — `Metadata["enumMembers"]` string list (NFR-05 graph-size bound) |
| `delegate` | **not handled as its own kind** | mapped to `Class` **plus** a `deferred-kind` diagnostic | ADR-010 D1: visible, not silently misrepresented; `NodeType.Delegate` intentionally not appended in DC-002 |

## 2. Members (under a type node)

| Construct | Classification | Node type / id | Notes |
|---|---|---|---|
| method | extracted | `Method`, `{typeId}#{name}[#n]` | overload suffix `#n` unchanged |
| constructor | extracted (**new in DC-002**) | `Constructor`, `{typeId}#ctor[#n]` | `ctor` is a reserved member name (ADR-010 D2); previously constructors were labelled methods |
| property | extracted (**producer new in DC-002**) | `Property` | enum member existed since DC-001; ADR-010 D7 adds the producer |
| field | **metadata/reference-site only** | no node | `Field` enum member exists but has **no producer in DC-002** (deferred, design §10.1); field *declarations still seed* REFERENCES candidates (type-reference sites) |
| event | not handled | — | deferred with the other member kinds; no silent node |
| enum member | metadata-only | — | see §1 |

## 3. Bodies and expressions (relationship sites)

| Construct | Extracted signal |
|---|---|
| base list (`: Base`, `, IFace`) | INHERITS / IMPLEMENTS candidates |
| field / property / parameter declared types | REFERENCES candidates |
| `new X()` object creation | REFERENCES/CALLS candidate site (creation evidence) |
| `receiver.Method(...)` invocations | CALLS candidates — static/qualified receivers resolve; **local/chained receivers are reported, not guessed** (AC-44b) |
| constructor parameter types | REFERENCES candidates (constructor-dependency family) |
| DI registrations (`AddSingleton<Impl, Contract>()` etc.) | REFERENCES candidates with `DiRegistrationEvidence` |
| test classes (`XxxTests`/`XxxTest` naming + test attributes) | TESTS candidates (name heuristic, `Inferred` 0.8) |
| `.csproj` `ProjectReference` / `PackageReference` | DEPENDS_ON edges (`Observed`) |
| `.sln` project entries | CONTAINS hierarchy evidence (`sln: → Project`), discovery remains authoritative (ADR-013 D3) |
| generics | qualified names preserve generic arity in resolution keys (ADR-011 D3); display name may simplify |
| `using` directives | resolution context (using-aware Tier-1 lookup), not nodes |
| attributes | visibility for the test family; no generic attribute-edge family in DC-002 |

## 4. Files not parsed

Non-`.cs` files never reach the symbol extractor; `.fsproj`/`.vbproj` produce project nodes and
DEPENDS_ON but no symbols (defined behaviour, ADR-009 D8). Unreadable files count as
`filesSkipped` (never `failures`) and mark the analysis incomplete (ADR-012) — the graph reports
its own gaps instead of hiding them.
