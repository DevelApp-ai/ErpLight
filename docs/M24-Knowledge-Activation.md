# M24 Knowledge Activation (Legaldesk GraphRAG substrate, AI Act transparency)

Milestone: M24 (#70), TDS v3.0 sections 6.9, 9.1 to 9.3 and 10.4. This
document is the milestone summary of the Knowledge Activation module:
the Legaldesk GraphRAG substrate productized inside the ErpLight
PostgreSQL, contracts-first with clause-level citations, plus the host
assistant surface: the synthesis overlay, the knowledge answer
workflow on Elsa, the tiered AI tool surface and the AI Act
transparency pack.

The substrate is a knowledge module, not an industry module: it does
not follow the M19 industry module template, it carries the RAG
substrate design of TDS v3.0 section 9 instead, and the industry
modules consume it. The host assistant surface is strictly opt-in
behind the `Knowledge:Enabled` flag (org decision #111: temporary
feature flags for incomplete functionality, production default off).

## What M24 ships

Part 1 (ErpLight-Plugin PR #28, `ERP.Plugin.KnowledgeActivation`
1.0.0, module id `KnowledgeActivation`, schema `knowledgeactivation`):
the data layer. `KnowledgeSource` (unique SourceKey, Kind, logical
ExternalRef to the host's LegalContract register of milestone M16,
never an FK across schemas, SHA-256 ContentHash, Version, status), the
structure-aware `KnowledgeChunk` (embedding vector, heading path,
clause position), the clause-level `ChunkLink` (typed by
`ChunkLinkKind`, the graph context of the one-hop traversal) and the
`IngestRun` traceability row. PostgreSQL schema `knowledgeactivation`
(org-standard DB, M8 pattern), created at host startup for plugins
implementing `IDataModule`. `KnowledgeActivationSchemaProvider` serves
the draft 2020-12 JSON Schema generated from the EF Core model, so
forms and the layered validation chain (M15) see the database shapes.

Part 2 (ErpLight-Plugin PR #29): versioned ingestion.
`KnowledgeIngestService` over the structure-aware
`KnowledgeDocumentChunker` (MarkdownStructureChunker, org decision
#70) and an `IEmbeddingProvider`: a re-ingest supersedes the previous
version's chunks, the deletion sync marks removed sources
`KnowledgeSourceStatus.Deleted` so retrieval never cites a dead
document, and every run records an `IngestRun` row.

Part 3 (ErpLight-Plugin PR #30): retrieval, citations and the
read-only surface. `KnowledgeRetrievalService` (cosine over the
current corpus with the one-hop chunk link traversal, graph-joined
outline neighbours after the cosine hits), `CitationAssembler`
(numbered, deduplicated by label, clause-level: a citation names the
clause, for example "Supply Agreement ACME, 3. Termination", never the
bare document), `KnowledgeAnswerService` with the
`IAnswerSynthesisProvider` seam and the 9.3.4 answer-integrity rule:
no grounded sources means no citations and no synthesized answer.
Read-only endpoints under `/api/knowledgeactivation` behind the
`Plugin-KnowledgeActivation` policy; no write endpoints, and the
LLM-synthesized answers deliberately have no plugin endpoint.

Part 4 (ErpLight PR #120, squash `2b3c614e`): the host assistant
surface. The synthesis overlay (`IHostAnswerSynthesis`, the
`KnowledgeSynthesisProxy` DispatchProxy bridge, the
`OpenAiCompatibleSynthesisProvider` with the Mistral EU preset and
the local OpenAI-compatible preset, `KnowledgeOptions`), the knowledge
answer workflow on Elsa 3.11 (`KnowledgeWorkflowBuilder`, one
`AnswerKnowledgeQuestionActivity`, the `KnowledgeAnswerStore` ledger),
the AI tool surface (`AiToolRegistry`, `AiToolPermissionService`,
`AiToolExecutionService`: permission, strict draft 2020-12 input
re-validation, the HITL risk tier gate, dispatch through the workflow,
structural outcome re-validation, fail-closed everywhere), the
drift-gated tool surface profile artifact, and
`KnowledgeAiRegisterBootstrap` for the AI register entry.

Part 5 (this PR): wiring and the exit demos.
`PluginSettings:AllowedModules` gains `KnowledgeActivation`
(seventeen modules), the `Knowledge` section arrives in
`appsettings.json` (`Enabled` false by default per #111, `Provider`
mistral, `GroundingThreshold` 0, `MaxChunks` 5, the Mistral and local
OpenAI-compatible presets, the synthesis tuning), the Configuration
Matrix gains the module and flag rows, the plugin carries its
per-plugin docs page and the contract question demo (ErpLight-Plugin
PR #32), and this page documents the milestone as the AI Act
transparency artifact.

## The contract question demo

The exit criterion: a contract question is answered with clause
citations.

The plugin-side demo (`ContractQuestionDemoTests`, ErpLight-Plugin
PR #32) runs the real pipeline with no test shortcuts: the supply
agreement is ingested through the real structure-aware chunker and the
versioned ingest service, the question retrieves through the real
cosine search with the one-hop chunk link traversal, and the real
citation assembler numbers the hits. The deterministic synthesis
provider (the standalone default, no LLM, so CI stays deterministic)
returns the top retrieved clause verbatim: the notice-period question
is answered grounded, from the termination clause, with the citation
"Supply Agreement ACME, 3. Termination", never the bare document.

The host-side demo (`KnowledgeActivationExitDemoTests`, this PR)
carries the same question through the real AI tool pipeline end to
end: the tier 1 `knowledge-answer` tool is invoked through the
`AiToolExecutionService`, dispatches through the knowledge answer
workflow on a non hosted Elsa service provider, and the stored,
serialized outcome carries the answer with its clause citations and the
workflow instance id that ties the request, the evidence pack and the
execution journal into one trace.

## The tiered assistant pilot

The tool surface ships the HITL risk tier posture of TDS 9.2 (GDPR
Art. 22): tier 1 (read-only decision support) executes; tiers 2 and 3
stay fail-closed behind a registered human-approval workflow, and no
generic write tools exist (the input schemas are strict,
`additionalProperties` false). The host-side demo asserts the tier gate
directly: a tier 2 tool behind the same contract surface is refused
with the tier and the human-approval requirement named, and nothing
reaches the answer flow. Nothing money-adjacent or regulatory runs
without a human.

## The AI Act transparency pack

The M18 AI register entry of the knowledge assistant
(`KnowledgeAiRegisterBootstrap`, capability
`knowledge-activation.answer-assistant`) records the capability at the
transparency tier with this page as the transparency artifact
(`docs/M24-Knowledge-Activation.md`), and the evaluation record carries
the posture: GDPR Art. 22 (the outputs are decision support for a
human, no automated decision-making), the tier 1 read-only execution
with tiers 2 and 3 fail-closed, the grounding rule (answers synthesize
only from cited retrieval over the tenant knowledge corpus) and the
artifact reference. The bootstrap is idempotent: a capability already
on the register is left alone, so restarts do not trip the duplicate
guard. The host-side demo asserts the composed pack end to end.

## Design notes

- The substrate is contracts-first: a contract source anchors to the
  host's LegalContract register (M16) through a logical Guid reference,
  never an FK across schemas, so the host stays the source of truth
  toward the legal register, exactly like the other cross-schema
  references.
- The host owns the LLM: the plugin's standalone default is the
  deterministic synthesis provider, and the wired host replaces it
  through the synthesis overlay with the host-owned Mistral (EU-hosted
  service, EU data residency) or local OpenAI-compatible preset, so
  the plugin never carries an API key.
- The answer ledger is in memory next to Elsa's in-memory stores, like
  the approval ticket store and the obligation watch store; a
  database-backed ledger is a rollout item.
- The knowledge surface is strictly opt-in: `Knowledge:Enabled` is
  false by default (org decision #111), so CI, test hosts and
  production keep the pre-M24 shape until a deployment turns the
  surface on.
- The plugin API surface keeps the read-only GET-only design (TDS v2.0
  §4.1/R3, milestone M9); the write services land with the persistence
  hardening pass.

## Exit criteria

- Tiered assistant pilot: the AI tool surface with the permission
  gate, the strict input re-validation and the HITL risk tier gate
  (`AiToolExecutionServiceTests`, part 4; the tier gate demo in
  `KnowledgeActivationExitDemoTests`, part 5).
- Contract question with clause citations: the
  `ContractQuestion_Demo_AnswersWithClauseCitations` test
  (ErpLight-Plugin PR #32) on the plugin side, the
  `ContractQuestion_PilotDemo_AnswersWithClauseCitationsThroughTheWorkflow`
  test in `KnowledgeActivationExitDemoTests` (this PR) on the host
  side.
- AI Act transparency evidence pack: the
  `AiRegister_PilotDemo_ComposesTheTransparencyPack` test
  (`KnowledgeActivationExitDemoTests`, this PR) over
  `KnowledgeAiRegisterBootstrap`, with this page as the transparency
  artifact.
