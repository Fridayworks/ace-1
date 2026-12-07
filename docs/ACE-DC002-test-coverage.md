---
artifact:        test-coverage
featureId:       ACE-DC-002
title:           Requirement-to-Test Traceability — Repository Graph Extraction
traceability:    [REQ-DC002-84, AC-84a, AC-84b, AC-84c, AC-90e, REQ-DC002-80, REQ-DC002-81, REQ-DC002-82, REQ-DC002-83]
baseline:        .aisf/reports/requirements/ACE-DC-002-requirements.md
analog:          docs/ACE-DC001-test-coverage.md
verification:    every test name below was grep-confirmed to exist under tests/ at commit 46d9175 (0 fabricated names)
status:          shipped
---

# ACE-DC-002 — Requirement-to-Test Traceability

This is the single traceability table REQ-DC002-84 requires. **AC-84a**: every test name listed was
confirmed by grep to exist under `tests/` (0 fabricated). **AC-84b**: every Must-tier REQ id appears
in the left column. **AC-84c**: the BA can execute any five mapped tests by name. **AC-90e**: no
document claims a capability without a passing test here.

## Test-file legend (short name → path)

| Short | Path |
|---|---|
| CleanRepoCorpus | `tests/Ace.Core.Tests/Extraction/CleanRepoCorpusTests.cs` |
| CycleRepoCorpus | `tests/Ace.Core.Tests/Extraction/CycleRepoCorpusTests.cs` |
| ContractSurface | `tests/Ace.Core.Tests/Extraction/ExtractionContractSurfaceTests.cs` |
| GraphExtractorTests | `tests/Ace.Core.Tests/Extraction/GraphExtractorTests.cs` |
| FamilyMatrix | `tests/Ace.Core.Tests/Extraction/RelationshipFamilyMatrixTests.cs` |
| Hierarchy | `tests/Ace.Core.Tests/Graph/ExtractionHierarchyTests.cs` |
| SlnInfoTests | `tests/Ace.Core.Tests/Graph/SlnInfoTests.cs` |
| SymbolTable | `tests/Ace.Core.Tests/Parsing/RepositorySymbolTableTests.cs` |
| NodeTypeParity | `tests/Ace.Core.Tests/Graph/NodeTypeParityTests.cs` |
| Evidence | `tests/Ace.Core.Tests/Graph/RelationshipEvidenceTests.cs` |
| NoViz | `tests/Ace.Core.Tests/Graph/NoVisualizationDependencyTests.cs` |
| VizNeutrality | `tests/Ace.Core.Tests/Graph/VisualizationNeutralityTests.cs` |
| PersistenceMeta | `tests/Ace.Core.Tests/Graph/GraphPersistenceMetadataTests.cs` |
| Analyzer | `tests/Ace.Core.Tests/Parsing/CSharpAnalyzerTests.cs` |
| Benchmark | `tests/Ace.Core.Tests/Benchmarking/ExtractionBenchmarkTests.cs` |
| Facade | `tests/Ace.Core.Tests/Services/AceEngineFacadeTests.cs` |
| McpIntegration | `tests/Ace.Mcp.Integration.Tests/McpServerIntegrationTests.cs` |
| E2E | `tests/Ace.Mcp.Integration.Tests/EndToEndTests.cs` |

## Must-tier requirements (62)

| REQ | Covering test(s) | Note |
|---|---|---|
| REQ-DC002-01 | — (process) | Evidence: Phase-0 tables §0.1–0.4a + `.aisf/reports/architecture/` |
| REQ-DC002-02 | — (process) | Evidence: reconciled `approvals.json` + `project-state.json` (BLK-01 mirrored) |
| REQ-DC002-03 | Benchmark.Determinism_S0BuiltTwice_YieldsSameGraphId | §0.5 executed-vs-recorded disclosure; AC re-closed by re-execution |
| REQ-DC002-10 | GraphExtractorTests.StageOrder_IsTheSixDeclaredLabelsInDataDependencyOrder; ContractSurface.Stage1_RepositoryScanner_IsTheDeclaredShape … ContractSurface.Stage7_GraphRepository_IsTheDeclaredShapeAndCarriesDefaults | seven stage contracts + order |
| REQ-DC002-11 | ContractSurface.ApprovedImplementations_BindToTheContracts; GraphExtractorTests.RunAsync_CallsEachStageOnceAndReportsItsOwnCount | single responsibility + testable interface |
| REQ-DC002-12 | ContractSurface.RepositoryScanner_IsCarvedAroundTheExistingDiscoverySeam; Facade.FirstCallIndexesAndPersistsArtifacts | additive to facade seam |
| REQ-DC002-13 | GraphExtractorTests.ParseErrorBecomesUnsupportedSyntaxCarryingLineAndColumn; GraphExtractorTests.DiagnosticsAreCappedPerCategoryWhileCountsStayExact | stage outputs observable |
| REQ-DC002-14 | NoViz.GraphSourceFiles_ContainNoBannedVisualizationTokens; NoViz.AceCoreCsproj_ContainsNoVisualizationPackage; VizNeutrality.GraphEdgeView_HasExpectedProperties | no visualization coupling |
| REQ-DC002-20 | Hierarchy.Assemble_EmitsRepositoryThenSolutionThenProjectNamespaceTypeMember; Hierarchy.Assemble_NeverWritesTheMachineRootPathIntoANode | Repository anchors hierarchy |
| REQ-DC002-21 | SlnInfoTests.TryParse_RealSampleRepoFixture_YieldsAllFourProjectsWithoutDiagnostics; Hierarchy.Assemble_RepositoryToSolutionEdgeIsObservedFromTheSolutionFile | Solution parsed from `.sln` |
| REQ-DC002-22 | FamilyMatrix.DependsOn_ProjectAndPackageReferences_EmitObservedEdges; CycleRepoCorpus.CycleRepo_MissingProjectReferences_DiagnoseWithoutInventingNodes | project nodes + references |
| REQ-DC002-30 | CleanRepoCorpus.CleanRepo_NodeKinds_AreDerivedFromSyntax | Namespace symbols |
| REQ-DC002-31 | CleanRepoCorpus.CleanRepo_NodeKinds_AreDerivedFromSyntax | Class symbols |
| REQ-DC002-32 | CleanRepoCorpus.CleanRepo_NodeKinds_AreDerivedFromSyntax | Interface symbols |
| REQ-DC002-33 | CleanRepoCorpus.CleanRepo_NodeKinds_AreDerivedFromSyntax; NodeTypeParity.StructNode_PropagatesImpactToItsConsumer_ExactlyLikeTheClassFixture | Struct (appended ordinal) |
| REQ-DC002-34 | CleanRepoCorpus.CleanRepo_NodeKinds_AreDerivedFromSyntax; Hierarchy.Assemble_EnumValuesAreMetadataNotNodes | Enum symbols |
| REQ-DC002-35 | Hierarchy.Assemble_MemberEdgeCarriesTheFullDeclarationRegion; SymbolTable.ResolveMethod_MatchesByDeclaredArity | Method symbols |
| REQ-DC002-36 | Hierarchy.Assemble_ConstructorNodeUsesTheReservedCtorIdAndKeepsCallEdgesAnchored; NodeTypeParity.MapChangedFilesToNodes_ConstructorNodeSeedsAndPropagatesImpact | Constructor symbols |
| REQ-DC002-37 | NodeTypeParity.PropertyNodes_SeedImpactAndBecomeComponents; FamilyMatrix.MemberTypeReferences_FieldAndPropertyBothReported | Property symbols |
| REQ-DC002-38 | ContractSurface.AceCore_AddsNoNuGetPackageForDc002; Analyzer.Analyze_CustomerService_ExtractsTypeMembersAndCalls | Roslyn APIs used (syntax tree) |
| REQ-DC002-39 | SymbolTable.ResolveType_PrefersTheReferringDeclarationsOwnNamespace; SymbolTable.ResolveType_TwoUsingHits_ReportsAmbiguityInsteadOfGuessing | resolution depth (Tier-1, BLK-01) |
| REQ-DC002-40 | CleanRepoCorpus.CleanRepo_ConfidenceFollowsResolutionTier | syntax primary, not regex-only |
| REQ-DC002-41 | Hierarchy.Assemble_EmitsRepositoryThenSolutionThenProjectNamespaceTypeMember; Hierarchy.LegacyBuild_StillEmitsEveryContainsEdgeItDidBefore | CONTAINS at every level |
| REQ-DC002-42 | FamilyMatrix.References_DeclarationTypes_EmitCalculatedEdges_IncludingGenericArguments | REFERENCES |
| REQ-DC002-43 | FamilyMatrix.DependsOn_ProjectAndPackageReferences_EmitObservedEdges; CycleRepoCorpus.CycleRepo_TypeCycleIsBidirectional_AndTraversalTerminates | DEPENDS_ON |
| REQ-DC002-44 | FamilyMatrix.Calls_Invocations_EmitEdgesThroughFieldReceiversAndImplicitThis | CALLS |
| REQ-DC002-45 | FamilyMatrix.Implements_ResolvedInterfaceList_EmitsEdgePerFixture | IMPLEMENTS |
| REQ-DC002-46 | FamilyMatrix.Inherits_ResolvedBaseList_EmitsEdgePerFixture | INHERITS |
| REQ-DC002-50 | FamilyMatrix.Inherits_ResolvedBaseList_EmitsEdgePerFixture | inheritance discovery |
| REQ-DC002-51 | FamilyMatrix.Implements_ResolvedInterfaceList_EmitsEdgePerFixture | interface-impl discovery |
| REQ-DC002-52 | FamilyMatrix.DependsOn_UndiscoveredProjectReference_EmitsDiagnosticAndNoEdge | project-dependency discovery |
| REQ-DC002-53 | FamilyMatrix.References_AmbiguousFieldType_EmitsDiagnosticAndNoEdge | class-reference discovery |
| REQ-DC002-54 | FamilyMatrix.Calls_AmbiguousOverload_EmitsDiagnosticAndNoEdge | invocation discovery |
| REQ-DC002-55 | FamilyMatrix.ConstructorDependencies_InjectionAndDiRegistration_EmitEdges | constructor-dependency discovery |
| REQ-DC002-57 | CleanRepoCorpus.CleanRepo_PersistedRelationshipEdges_CarrySitesWithDerivedLocations; Evidence.ToEvidence_ProjectsEdgeFieldsAndEndpointIds | per-relationship evidence (ADR-011 D6 deviation recorded) |
| REQ-DC002-59 | GraphExtractorTests.RelationshipCandidatesAndTheirDiagnosticsAreHonoured; CycleRepoCorpus.CycleRepo_ExternalBaseType_IsDepthLimitNotEdge; PartialRepoCorpusTests.PartialRepo_CrossFilePartialAndNestedSites_AreNotSilentlyDropped | confirmed-edges-only / unresolved→diagnostic. **F-4 / DEF-003 closed** (partial + nested cross-file sites proven non-droppable, locked by the `PartialRepo` corpus). Scoped: out-of-type (top-level-statement) sites → **DEF-004**; renderer-regex **F-5** tracked separately |
| REQ-DC002-60 | FamilyMatrix.Inherits_AmbiguousBase_EmitsDiagnosticAndNoEdge; CycleRepoCorpus.CycleRepo_DuplicateSymbols_ProduceDiagnosticsAndNoEdges | ambiguity handling |
| REQ-DC002-61 | GraphExtractorTests.RunAsync_HandsStageFourTheStageThreeFiveResolverAndStageThreeOutput; McpIntegration.ListTools_ReturnsTheExpectedAceToolSet | integration with DC-001 builder |
| REQ-DC002-62 | Hierarchy.Assemble_NodeIdsAreStableAcrossThreeRebuilds; CleanRepoCorpus.CleanRepo_GraphIdentity_IsIndependentOfTheDiagnosticsSurface | stable identifiers |
| REQ-DC002-63 | CleanRepoCorpus.CleanRepo_RelationshipEdges_AreExactlyTheAuthoredSet | duplicate prevention (exact set) |
| REQ-DC002-64 | CycleRepoCorpus.CycleRepo_MissingProjectReferences_DiagnoseWithoutInventingNodes; PersistenceMeta.Load_RejectsAnArtefactNamingAnUnknownNodeKind | referential integrity |
| REQ-DC002-65 | McpIntegration.GraphGetNodeTypeFilter_DescriptionMatchesTheNodeTypeEnum; ContractSurface.EdgeType_IsUnchangedByDc002 | consistent relationship types |
| REQ-DC002-66 | CleanRepoCorpus.CleanRepo_PersistedRelationshipEdges_CarrySitesWithDerivedLocations; PersistenceMeta.Save_WithMetadata_RoundTripsCorrectly | source evidence preservation |
| REQ-DC002-67 | Facade.LoadSession_RevisionMismatch_MarksStaleAndRebuilds; Facade.Status_ExposesGraphIdRevisionAndSchemaVersion | repository revision tracking |
| REQ-DC002-68 | Benchmark.Determinism_S0BuiltTwice_YieldsSameGraphId; GraphExtractorTests.TwoIdenticalRuns_ProduceTheSameGraphIdAndNodeIds | deterministic generation |
| REQ-DC002-69 | Facade.EndToEnd_BuildPersistReloadQuery_ExercisesFullPipeline; E2E.ImpactAnalyze_EndToEnd_ReturnsComponentsTestsEvidenceAndRisk | persisted + queryable via DC-001 |
| REQ-DC002-70 | — (design-only) | Evidence: `docs/ACE-DC002-incremental-analysis-design.md` (L0–L4) |
| REQ-DC002-71 | — (design-only) | Evidence: design §2 correctness oracle + §4 reconciliation + §6 completeness |
| REQ-DC002-72 | Facade.LoadSession_IncompletePersistedSnapshot_IsNeverReusedAsAuthoritative | no unreliable partial update shipped (full-rebuild predicate) |
| REQ-DC002-73 | GraphExtractorTests.ParseErrorBecomesUnsupportedSyntaxCarryingLineAndColumn; GraphExtractorTests.WarningsAreNotReportedAsUnsupportedSyntax | six diagnostic categories |
| REQ-DC002-74 | CycleRepoCorpus.CycleRepo_IsReportedDegradedWithExactCounts_NotSilentlyHealthy; McpIntegration.GraphDiagnostics_AfterBuild_ReportsCompletenessAndSamples | diagnostics retained with graph |
| REQ-DC002-75 | CycleRepoCorpus.CycleRepo_IsReportedDegradedWithExactCounts_NotSilentlyHealthy; Hierarchy.GraphId_IsNotMovedByCompletenessOrDiagnostics | graph indicates incomplete analysis |
| REQ-DC002-76 | CleanRepoCorpus.CleanRepo_ComparisonFailsOnAFabricatedExpectation | no fabricated results (negative control) |
| REQ-DC002-80 | see Scenario table below | eleven named scenarios |
| REQ-DC002-81 | CleanRepoCorpus.CleanRepo_RelationshipEdges_AreExactlyTheAuthoredSet; CycleRepoCorpus.CycleRepo_RelationshipEdges_AreExactlyTheAuthoredSet | correctness vs hand-authored sets |
| REQ-DC002-82 | CycleRepoCorpus.CycleRepo_MalformedSolutionAndProject_DoNotAbortTheRun; GraphExtractorTests.NoStageThrowEscapes_WhateverTheStage; GraphExtractorTests.RunAsync_WithNoAnalyzableFiles_YieldsAnEmptyButWellFormedRun | robustness / negative |
| REQ-DC002-83 | (full suite) 563/563 unit + 15/15 integration, 0W/0E | green, no regression |
| REQ-DC002-84 | this document | requirement-to-test traceability |
| REQ-DC002-90 | ContractSurface.EveryNewTypeCitesItsApprovedSource; docs/ACE-DC002-*.md | seven-document set delivered |
| REQ-DC002-95 | — (process) | Evidence: feature branch + independent review + BA + this matrix |
| REQ-DC002-96 | — (process) | Evidence: `approvals.json` + `project-state.json` DC-002 records (merge pending human) |
| REQ-DC002-97 | CycleRepoCorpus.CycleRepo_IsReportedDegradedWithExactCounts_NotSilentlyHealthy; all spot-checked claims reproduced in review + BA | no capability claims without a passing test |

## Should-tier requirements (4)

| REQ | Covering test(s) | Note |
|---|---|---|
| REQ-DC002-15 | ContractSurface.Stage3_SymbolExtractor_IsDerivedFromTheShippedAnalyzerAndAddsNothing; ContractSurface.Stage3_AnalyzerMemberSet_IsUnchanged | language extensibility preserved |
| REQ-DC002-23 | FamilyMatrix.DependsOn_ProjectAndPackageReferences_EmitObservedEdges | package references represented |
| REQ-DC002-56 | FamilyMatrix.MemberTypeReferences_FieldAndPropertyBothReported; FamilyMatrix.MemberTypeReferences_AmbiguousMemberType_EmitsDiagnosticPerSiteAndNoEdge | property/type reference discovery |
| REQ-DC002-58 | Hierarchy.Assemble_TypeDeclarationEdgeCarriesSourceSiteWithLine; Hierarchy.Assemble_TypeNodesCarryLineRangeMetadata | column capture |

## REQ-DC002-80 — eleven named scenarios → tests

| # | Scenario | Covering test |
|---|---|---|
| 1 | Multiple projects | `SampleRepo` fixture (4 projects) via SlnInfoTests.TryParse_RealSampleRepoFixture…; CleanRepoCorpus (2 projects) |
| 2 | Cross-project references | CleanRepoCorpus.CleanRepo_RelationshipEdges_AreExactlyTheAuthoredSet |
| 3 | Class inheritance | FamilyMatrix.Inherits_ResolvedBaseList_EmitsEdgePerFixture |
| 4 | Interface implementation | FamilyMatrix.Implements_ResolvedInterfaceList_EmitsEdgePerFixture |
| 5 | Method calls | FamilyMatrix.Calls_Invocations_EmitEdgesThroughFieldReceiversAndImplicitThis |
| 6 | Overloaded methods | CycleRepoCorpus.CycleRepo_OverloadAmbiguity_IsReportedRatherThanFirstMatched |
| 7 | Generic classes | FamilyMatrix.References_DeclarationTypes_EmitCalculatedEdges_IncludingGenericArguments |
| 8 | Dependency cycles | CycleRepoCorpus.CycleRepo_TypeCycleIsBidirectional_AndTraversalTerminates |
| 9 | Missing project references | CycleRepoCorpus.CycleRepo_MissingProjectReferences_DiagnoseWithoutInventingNodes |
| 10 | Invalid source / malformed files | CycleRepoCorpus.CycleRepo_MalformedSolutionAndProject_DoNotAbortTheRun |
| 11 | Duplicate symbols | CycleRepoCorpus.CycleRepo_DuplicateSymbols_ProduceDiagnosticsAndNoEdges |

## Notes

- **Process / design-only / governance REQs** (REQ-01/-02/-03 partial, REQ-70/-71, REQ-95/-96/-97) are
  evidenced by artefacts, not unit tests; the "Covering test" cell marks them `— (process)` /
  `— (design-only)` and points to the artefact rather than fabricating a test name.
- **REQ-DC002-59 / DEF-003 is closed for the F-4 scope** (was PARTIAL): the counted discovery paths and
  the AC-59b ledger (`GraphExtractor.cs:208-217`) are covered by the tests above. The `TryDeclarationEntry`-false
  concern (a partial/nested cross-file site dropped without a candidate/diagnostic) was investigated on a
  dedicated branch and **shown non-reproducible for the shapes DEF-003 named**: `VisitTypeDeclaration`
  registers every type the walker enters in the file that declares it, and each `partial` file declares
  the type in its own file, so a site's containing type is always indexed under its `relativePath`. The
  committed `PartialRepo` corpus (`PartialRepoCorpusTests` — cross-file partial + nested creation sites,
  predicate- and exact-set-asserted, with a discriminative negative control) locks that invariant: a
  future regression that made the branch reachable for these shapes fails loudly. This closes the claimed
  scope, not a universal no-drop proof. Two items stay **open and tracked separately**: **DEF-004**
  (out-of-type / top-level-statement sites carry an empty containing name and are declined before the
  candidate count — a real silent-decline, but names no repository type) and **F-5** (add `\bweight\b`
  to the renderer-neutrality guard regex, a DC-001-boundary change). The guard's behaviour is unchanged
  per the code review's "no speculative fix" note. See `.aisf/reports/ba/ACE-DC002-ba.md`.
- **AC-82b** (empty / zero-C# repository) is exercised by GraphExtractorTests.RunAsync_WithNoAnalyzableFiles_YieldsAnEmptyButWellFormedRun
  at the pipeline level; a dedicated end-to-end empty-repo facade test remains an optional follow-up.
- Re-run any five rows with `dotnet test --filter "FullyQualifiedName~<TestName>"`.
