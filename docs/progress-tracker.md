# LocalRag Development Progress Tracker

> **Purpose:** quick, persistent status for each development checkpoint. The detailed task definitions, acceptance criteria, dependencies and design remain in [development-plan.md](development-plan.md); this tracker summarizes them so the current position is easy to find. Update this file at the end of each work session and whenever a task changes status.
>
> **Terminology:** “Phase” means the original product roadmap. “Modernization Stage” means the separate platform-modernization track. For example, Modernization Stage 3 is not Phase 3.

**Last updated:** 2026-11-20

**Current position:** Security H.1-H.3 configuration is complete. H.4's optional Caddy TLS proxy and trusted forwarded-header handling are implemented and validated with a disposable self-signed certificate; actual deployment still needs an approved certificate. Scalability SC.1-SC.3 and SC.5-SC.6 are implemented and tested, including live Qdrant replacement/deletion and conditional URL revalidation. SC.8 coverage now includes the >2,100-change case; poison-document isolation remains tied to SC.4. SQL Server integration validation remains pending a fixture. SO.1 instrumentation/export baseline, SO.2 web readiness plus worker liveness probes, SO.3 resilience, and SO.4 one-shot Qdrant initialization are implemented. True TTFT, Semantic Kernel token-usage output and collector-backed trace correlation remain unverified/deferred; SQL retry behavior still needs SQL Server integration validation. The Qdrant container currently running in this workspace predates H.1-H.2 and still publishes ports 6333/6334 on all host interfaces; the Compose changes do not update an existing container.

**Recommended next work:** Continue with unblocked shared-state work (SS), beginning with EF migrations and PostgreSQL provider support. Return to SO.1 TTFT after streaming (SW.2), and validate OTLP trace correlation/token-usage metrics when a collector is available. SC.4 and the poison-document portion of SC.8 remain blocked on PostgreSQL/EF migrations (SS.1/AU.7); SQL Server integration validation and a controlled, approved Qdrant recreation remain separate operational follow-ups.

**Latest commits:** SO.2 health `4e9ea1a`; SO.1 telemetry `7cd5c93`; SC.8 test `4bffb8e`; Scalability SC.6 `e7c128f`; Scalability SC.5 `1971453`; Scalability SC.3 `7df161e`; Scalability SC.2 `42aa319`; Scalability SC.1 `7c580bf`; Security H.4 `bc0c7bb`; Security H.3 `1fb5409`; Security H.2 `c410b4e`; Security H.1 `74ac0e0`; Stage 4 `2a21677`; local tag `v0.1.0` (not pushed).

## Status key

- `[x]` Complete and verified.
- `[ ]` Pending/not started.
- `[ ] **BLOCKED**` Cannot proceed until the listed decision, dependency or external input is available.
- `[ ] **IN PROGRESS**` Work has started, but one or more acceptance criteria remain open.
- “Ready” means prerequisites are currently sufficient to start; it does not mean work has begun.

## Completed foundation and POC roadmap

| Status | Work | Notes |
|---|---|---|
| [x] | Phase 0 - Shared contracts | Complete. |
| [x] | Phase 1 - Vector store | Qdrant integration complete. |
| [x] | Phase 2 - Orchestration core | Semantic Kernel and local model integration complete. |
| [x] | Phase 3 - RAG plugin | Document retrieval path complete. This is the original product Phase 3, not Modernization Stage 3. |
| [x] | Phase 4 - Minimal web UI | Vertical slice complete. This is the original product Phase 4, not Modernization Stage 4. |
| [x] | Phase 5 - SQL plugin, POC scope | Bounded SQL plugin is verified with a fake repository. Real schema and data scoping are not complete; see M.5(c) and Stage SQ below. |
| [x] | Phase 6 - Document parsing and manual ingestion | Current supported formats and limitations are documented in the plan. Broader coverage is tracked under DF/RF. |
| [x] | Phase 7 - Scheduled ingestion worker | Complete. |
| [x] | Phase 8 - Admin UI and runtime configuration | Complete. |
| [ ] | Phase 9 - Pluggable LLM provider | Optional/future; remaining Anthropic provider, secure key handling, provider UI and independent embedding-provider work is described in the plan. |

## Platform Modernization

| Status | Work | Notes |
|---|---|---|
| [x] | Stage 0 - Preparation (P.1-P.5) | Complete. |
| [x] | Stage 1 - .NET 10 upgrade (U.1-U.11) | Complete. |
| [x] | Stage 2 - OpenAI-compatible `/v1` connector (C.1-C.10) | Complete; Gate 2 passed. |
| [x] | Stage 3 - Qwen and bounded SQL function calling (M.1-M.11, except M.5(c)) | Gate 3 passed. The 18-question CPU evaluation passed with 100% SQL routing, valid citation references, no out-of-scope SQL calls, and 11.1 s median latency using production defaults. M.5(c) is blocked on the actual SQL schema. |
| [x] | Stage 4 - Documentation and POC release (R.1-R.5) | Complete. README and plan updated; local tag `v0.1.0` is not pushed. |
| [ ] **BLOCKED** | M.5(c) - Replace placeholder `Orders` SQL model with reviewed real-schema functions | Requires the actual SQL schema, access rules and data-scoping requirements. Do not connect the placeholder queries to production. |
| [ ] | Optional GPU acceleration (G.1-G.3) | Not required for the passed POC gate; evaluate only if latency/load needs it. |

## Remaining development tracks

These are the remaining planned workstreams in the order and dependency context described in the [development plan](development-plan.md). A grouped row points to the authoritative step IDs; individual subtasks and gates are maintained there.

| Status | Workstream and steps | Current state / dependency |
|---|---|---|
| [ ] | Security - platform hardening (H.1-H.4) | H.1-H.3 config complete. H.4 Caddy/TLS validated with a disposable test certificate; approved-certificate deployment remains pending. Existing Qdrant container still has its prior all-interface port bindings until safely recreated. |
| [ ] **BLOCKED** | Security - authentication, roles and audit (AU.1-AU.9) | Depends on the identity-provider/groups decision and shared-state PostgreSQL/migrations work (SS.1-SS.3). |
| [ ] **BLOCKED** | Security - document ACLs and retrieval trimming (AC.1-AC.9) | Depends on authentication and the legacy permission model. Default-deny behavior is required before protected content is indexed. |
| [ ] **BLOCKED** | Security - user-scoped SQL (SQ.1-SQ.4) | Depends on the real SQL schema, user-scoping attributes and authentication. |
| [x] | Scalability - baseline (ST.1) | Complete. |
| [ ] **BLOCKED** | Scalability - serving capacity and document/OCR measurements (ST.2-ST.3) | Requires GPU serving hardware and a representative sample of about 1,000 documents. |
| [ ] | Scalability - scale-blocking defects (SC) | SC.1-SC.3 and SC.5-SC.6 complete: ordered change pages, bounded BLOB/embedding/URL checks and downloads, watermark recovery, versioned replacement and delete tombstones. Worker unit tests and Qdrant integration tests pass; SQL Server integration fixture still needed. SC.8 covers >2,100 changes, deletes, snapshots, 304s, embedding batches and cancellation; poison-document isolation waits for SC.4. SC.4 depends on PostgreSQL/EF migrations; SC.9 needs a replica/read-only login. |
| [ ] **IN PROGRESS** | Scalability - observability, health and resilience (SO) | SO.1 instrumentation/export baseline, SO.2 health probes, SO.3 bounded HTTP resilience plus worker-only SQL transient retries, SO.4 one-shot Qdrant initialization, and SO.5 package baselines are implemented. Build, worker tests and Compose validation passed; SQL Server integration validation remains pending a fixture. True TTFT waits for SW.2 streaming; OTLP collector correlation and Semantic Kernel token-usage output remain unverified. |
| [ ] | Scalability - PostgreSQL shared state (SS) | Ready after Modernization Stage 1; prerequisite for authentication and scale-out. |
| [ ] | Scalability - web scale-out (SW) | Depends on SS; SW.2 also depends on the inference gateway. |
| [ ] | Scalability - PostgreSQL ingestion work queue (SI) | Depends on SS and SC. |
| [ ] | Scalability - retrieval quality and scale (SR) | SR.1-SR.3 and SR.5 are ready; SR.4 depends on Kubernetes deployment (SD), SR.6 is optional, and SR.7 needs real-document evaluation data. |
| [ ] | Scalability - inference tier (SL) | SL.1, SL.4 and SL.5 are ready; SL.2 assumes LiteLLM; SL.3 and SL.7 need GPU hardware. Phase 9 overlaps this work. |
| [ ] **BLOCKED** | Scalability - Docker scale-out (SX) | Depends on SW, SI, SO and SL.2; GPU-host steps remain blocked on hardware. |
| [ ] **BLOCKED** | Scalability - load test and capacity sign-off (SV) | Depends on SX and GPU serving. |
| [ ] **BLOCKED** | Scalability - Kubernetes deployment/autoscaling (SD) | Phase 2; follows SV phase 1 and requires an on-premises Kubernetes cluster. |
| [ ] | Document format coverage (DF.0-DF.19) | Planned, not implemented. DF.0 spike is ready. Some persistence/payload work depends on SC/SS; OCR capacity measurements need ST.3; handwriting OCR needs real samples and GPU capacity for production volume. |
| [ ] | Multilingual retrieval and UI (ML.0-ML.8) | Planned, not implemented. ML.0 evaluation is ready; select the multilingual embedding model before indexing real content. |
| [ ] | Source records and web files (RF.0-RF.11) | Planned, not implemented. RF.0 discovery is ready with DBA/web-owner access and a sample URL. Mapping/indexing depends on DF and SC; RF.9 depends on AC. Production rollout needs the real base URL and authentication mechanism. |

## External inputs and production gates

- [ ] **BLOCKED** - Actual SQL schema, permitted queries and per-user SQL scope; required for M.5(c), Stage SQ and production SQL use.
- [ ] **BLOCKED** - Legacy document permission model and directory group mapping; required for AC and RF.9.
- [ ] **BLOCKED** - Identity-provider and production group decision; required for AU.
- [ ] **BLOCKED** - Representative real document/sample set and evaluation questions; required for sizing, OCR, multilingual and retrieval quality acceptance.
- [ ] **BLOCKED** - GPU serving hardware and on-premises Kubernetes cluster; required for the dependent capacity and deployment gates.
- [ ] **BLOCKED** - Legacy web application's file base URL, access method and service account; required for RF production rollout.

**Production readiness:** not achieved. The POC has no authentication/authorization, does not enforce per-user document access, and uses placeholder SQL functions. Keep it on a trusted development network and do not load protected or production data until the applicable security, schema, ingestion and operational gates pass. The local `localrag-qdrant` container observed during this checkpoint still publishes 6333/6334 on all host interfaces and predates the required API-key configuration. Existing containers are not changed by editing Compose files; secure runtime status requires a controlled recreation after confirming data and downtime.

## Checkpoint log

| Date | Stopped after | Completed in checkpoint | Next |
|---|---|---|---|
| 2026-11-20 | Security H.4 configuration | Added optional digest-pinned Caddy TLS deployment and ASP.NET forwarded-header trust limited to the configured proxy IP. Compose and Caddy configuration validated with a disposable test certificate; actual deployment needs an approved certificate. | Start SC.1 bounded SQL change reads; separately plan safe recreation of the existing Qdrant container with the required key and internal-only ports. |
| 2026-11-20 | Scalability SC.1 | Paged CHANGETABLE reads by version/key cursor and captured high-water mark; included operation, bounded BLOB batches, configurable command timeout, and tested cancellation and 501-row paging. Full suite: 62 passed, 1 manual evaluation skipped. No SQL Server integration fixture is available yet. | Implement SC.2 change-tracking validity checks and initial snapshot recovery. |
| 2026-11-20 | Scalability SC.2 | Added explicit missing-watermark state, minimum-valid version checks, paged initial/stale snapshots, warning logs and captured-version persistence. Full suite: 65 passed, 1 manual evaluation skipped. SQL Server integration fixture remains pending. | Implement SC.3 source-version replacement and delete behavior. |
| 2026-11-20 | Scalability SC.3 | Added Qdrant source-version payloads and indexes, replacement cleanup, URL content-hash versions, SQL change-version stamping, and `D` tombstone deletion. Qdrant integration tests verified retention of the current version and cleanup of older/legacy points. Full suite: 69 passed, 1 manual evaluation skipped. SQL Server integration fixture remains pending. | Implement ready SC.5 bounded embedding batches; SC.4 remains blocked on PostgreSQL/EF migrations. |
| 2026-11-20 | Scalability SC.5 | Added configurable `Ingestion:EmbeddingBatchSize` (default 32, maximum 256) and chunk-level batched embedding/upsert, wired through worker DI and Compose. Worker tests verify batch boundaries, stable chunk positions and deletion only after all batches. Full suite: 71 passed, 1 manual evaluation skipped; Compose config validated. | Implement SC.6 conditional URL revalidation, due-item caps and response-size limits; SC.4 remains blocked on PostgreSQL/EF migrations. |
| 2026-11-20 | Scalability SC.6 / SC.8 tests | Added ETag/Last-Modified conditional requests, `304` handling, persisted check timestamps with an additive SQLite upgrade, due/cycle limits, and bounded streaming downloads (20 MiB default, 100 MiB maximum). Full suite after SC.6: 77 passed, 1 manual evaluation skipped. Worker tests now also verify 2,101 changes are paged in batches no larger than 500. Poison-document isolation remains pending SC.4. | Start ready SO.1 OpenTelemetry; SC.4 and its dependent poison-document test remain blocked on SS.1/AU.7 migrations. |
| 2026-11-20 | SO.1 OpenTelemetry baseline | Added ASP.NET Core, HTTP, SQL, Semantic Kernel and gRPC activity/meter subscriptions in both hosts, conditional OTLP export, redacted HTTP URL tags, custom chat/retrieval/tool/ingestion metrics and tests. Full build passed; orchestration 22 passed/1 manual evaluation skipped; worker 22 passed. Locked restore and Compose validation passed. True TTFT, actual collector correlation and Semantic Kernel token-usage output remain open; the running chat API is non-streaming. | Implement SO.2 health checks and worker heartbeat; revisit SO.1 TTFT with SW.2 streaming and validate telemetry with a collector. |
| 2026-11-20 | SO.2 health checks | Added web live/readiness probes for sync-state, Qdrant, LLM, and configured SQL, plus an internal worker liveness endpoint on port 8081. Responses expose only aggregate status; worker image/Compose wiring updated. Full build passed; orchestration 27 passed/1 manual evaluation skipped; worker 22 passed; Rag plugin 4 passed. Locked restore and Compose config passed. | Continue SO.3 resilience policies; return to SO.1 TTFT with SW.2 streaming and validate OTLP/token usage with a collector. |
| 2026-11-20 | SO.3 resilience | Added standard resilience pipelines for web chat/embedding and worker source-file/embedding HTTP clients, with unsafe-method retry suppression and timeout-aligned circuit breakers. Worker SQL retries only SqlClient-classified transient errors (three total attempts); web SQL remains retry-free. Full build and locked restore passed; orchestration 27 passed/1 manual evaluation skipped; worker 23 passed including resilience-registration coverage. Compose validation passed with a nonsecret Qdrant API-key placeholder. SQL Server retry integration remains unverified without a fixture. | Continue SO.4 startup schema work; revisit SO.1 TTFT with SW.2 streaming and validate OTLP/token usage with a collector. |
| 2026-11-20 | SO.4 startup initialization | Removed Qdrant collection creation from web startup. Added worker `--init` mode and a Compose `rag-init` one-shot prerequisite that creates/verifies the collection and payload indexes before web/ingestion start. EF migrations are reserved for the shared-state PostgreSQL stage. Full solution build passed; worker tests 24/24 passed; Compose validation passed. Live deployment was not run to avoid changing existing containers/data. | Start unblocked SS.1/SS.2 shared-state implementation; keep database integration tests marked pending until PostgreSQL tooling/runtime is available. |

## How to maintain this tracker

1. At the start of work, use the **Current position** and **Next** entry in the latest checkpoint row.
2. During a task, leave its box unchecked until implementation and its verification are complete. Mark blockers explicitly rather than treating them as done.
3. When stopping, update the date, current position, recommended next work and checkpoint row; check off only verified work. Keep detailed acceptance criteria and dependencies in `development-plan.md` and link to it instead of duplicating long task descriptions.
4. Commit the tracker update with the work it records so the next session starts from a durable checkpoint.
