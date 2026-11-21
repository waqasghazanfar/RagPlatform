# LocalRag Development Progress Tracker

> **Purpose:** quick, persistent status for each development checkpoint. The detailed task definitions, acceptance criteria, dependencies and design remain in [development-plan.md](development-plan.md); this tracker summarizes them so the current position is easy to find. Update this file at the end of each work session and whenever a task changes status.
>
> **Terminology:** “Phase” means the original product roadmap. “Modernization Stage” means the separate platform-modernization track. For example, Modernization Stage 3 is not Phase 3.

**Last updated:** 2026-11-21

**Current position:** Modernization Stages 0-4 and SO.1-SO.5 are implemented; approved TLS deployment, measured TTFT, collector-backed trace correlation/token-usage output and SQL Server integration remain unverified or externally dependent. SC.1-SC.8, SS.1-SS.6, and SW.1-SW.5 are implemented and locally verified; SS.7 still needs monthly partitioning and audit-table work. SI.1 is complete. SI.2-SI.4 are in progress: blob Detector and Processor roles are implemented, and URL due checks are enqueued via bounded keyset pages and handled by conditional-HTTP processing. Remaining queue gaps include URL mapping update/delete reconciliation, All-mode queue composition, typed extraction failure classification and SI.8 integration coverage. SI.5-SI.8 are pending. Cross-replica SW.6 validation remains operationally gated. G.1-G.3 are in progress: an isolated native Windows Vulkan run used the Intel GPU for chat and embeddings and a manual residency verifier was added; automatic enforcement and container GPU access are not implemented. The existing Qdrant container remains untouched.

**Recommended next work:** Implement and verify required GPU runtime selection and G.1-G.3 before running the app on GPU-equipped hosts; never silently fall back to CPU. Then add durable URL mapping identity and detect row value changes/deletes, safely compose `All` as detector plus processor, coordinate typed extraction errors with DF.1, and proceed to SI.5-SI.8 including Testcontainers crash/reclaim/idempotency coverage and detector/processor Compose split. Complete the cross-replica SW.6 check only in an isolated, approved environment. Role-mapping/AU, real SQL validation, approved-certificate deployment, collector validation, representative-data tests and Qdrant recreation remain gated by external inputs or operational approval.

**Latest commits:** SO.4 initialization `d122881`; SO.3 resilience `aa00892`; SO.2 health `4e9ea1a`; SO.1 telemetry `7cd5c93`; SC.8 test `4bffb8e`; Scalability SC.6 `e7c128f`; Scalability SC.5 `1971453`; Scalability SC.3 `7df161e`; Scalability SC.2 `42aa319`; Scalability SC.1 `7c580bf`; Security H.4 `bc0c7bb`; Security H.3 `1fb5409`; Security H.2 `c410b4e`; Security H.1 `74ac0e0`; Stage 4 `2a21677`; local tag `v0.1.0` (not pushed).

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
| [ ] **IN PROGRESS** | Required GPU execution (G.1-G.3) | Native Windows Ollama Vulkan chat and embeddings reported GPU residency; manual verification covers GPU/CPU residency. Automatic GPU detection and readiness enforcement, container access, vision OCR, and full acceptance remain pending. |

## Remaining development tracks

These are the remaining planned workstreams in the order and dependency context described in the [development plan](development-plan.md). A grouped row points to the authoritative step IDs; individual subtasks and gates are maintained there.

| Status | Workstream and steps | Current state / dependency |
|---|---|---|
| [ ] | Security - platform hardening (H.1-H.4) | H.1-H.3 config complete. H.4 Caddy/TLS validated with a disposable test certificate; approved-certificate deployment remains pending. Existing Qdrant container still has its prior all-interface port bindings until safely recreated. |
| [ ] **BLOCKED** | Security - authentication, roles and audit (AU.1-AU.9) | PostgreSQL schema foundation (AU.7/SS.1-SS.3) is delivered; implementation still depends on the identity-provider/groups decision. |
| [ ] **BLOCKED** | Security - document ACLs and retrieval trimming (AC.1-AC.9) | Depends on authentication and the legacy permission model. Default-deny behavior is required before protected content is indexed. |
| [ ] **BLOCKED** | Security - user-scoped SQL (SQ.1-SQ.4) | Depends on the real SQL schema, user-scoping attributes and authentication. |
| [x] | Scalability - baseline (ST.1) | Complete. |
| [ ] **BLOCKED** | Scalability - serving capacity and document/OCR measurements (ST.2-ST.3) | Requires GPU serving hardware and a representative sample of about 1,000 documents. |
| [x] | Scalability - scale-blocking defects (SC) | SC.1-SC.8 are implemented and worker-tested, including poison-document isolation, retries/dead-lettering, ordered paging, bounded batches, URL revalidation, and watermark recovery. SQL Server integration validation still needs a fixture; SC.9 needs a replica/read-only login. |
| [ ] **IN PROGRESS** | Scalability - observability, health and resilience (SO) | SO.1 instrumentation/export baseline, SO.2 health probes, SO.3 bounded HTTP resilience plus worker-only SQL transient retries, SO.4 one-shot Qdrant initialization, and SO.5 package baselines are implemented. Build, worker tests and Compose validation passed; SQL Server integration validation remains pending a fixture. True TTFT waits for SW.2 streaming; OTLP collector correlation and Semantic Kernel token-usage output remain unverified. |
| [ ] **IN PROGRESS** | Scalability - PostgreSQL shared state (SS) | SS.1-SS.3 and SS.5-SS.6 implemented and integration-tested. SS.4 caches current system/source settings (30 s); role-mapping cache follows AU identity mapping. SS.7 still needs monthly partitioning and audit-table retention after AU.8. |
| [ ] **IN PROGRESS** | Scalability - web scale-out (SW) | SW.1-SW.5 implemented: durable conversations, streaming, Stop/circuit cancellation, bounded admission and sticky-session proxy config. SW.6 multi-replica end-to-end validation remains pending. |
| [ ] **IN PROGRESS** | Scalability - PostgreSQL ingestion work queue (SI) | SI.1 queue API and PostgreSQL tests are complete. SI.2 exposes Detector and Processor roles; `All` still uses the inline pipeline. SI.3 blob snapshot/change detection and bounded due-URL enqueueing are implemented; URL-row scanning is not paged and mapping deletes are not reconciled. SI.4 processes blob and URL upserts/deletes with fenced claims, retry/dead-letter handling and conditional URL requests. Typed extraction classification and SI.5-SI.8 remain pending. |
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
| 2026-11-20 | SC.4, SW.1-SW.5 and SI.1 | SC.4 status persistence, bounded retries/dead-lettering, failure UI and poison-document isolation verified (26 worker tests; 17 SyncState tests at that point). SW.1 adds PostgreSQL conversations, route loading, citations, 90-day cleanup; SW.2-SW.3 add streamed responses, throttled rendering and Stop/circuit cancellation; SW.4 adds 10 turns/minute per user, 2 concurrent turns and 8 queued per replica; SW.5 adds Caddy DNS discovery/sticky sessions, bounded circuit retention and scale Compose override. SI.1 adds the PostgreSQL queue with pending coalescing, fenced leases, SKIP LOCKED claims, retries and dead-lettering. Latest verification: Web build passed; SyncState 23/23, Orchestration 30 passed/1 manual evaluation skipped, Worker 26/26; scaled/TLS Compose config and Caddy adaptation validated. A failed one-off Caddy validation revealed Qdrant already occupies 172.30.0.2; default Caddy IP was changed to .3. Existing Qdrant container/volume was not recreated. | Connect the queue to detector/processor roles (SI.2-SI.4); multi-replica SW.6 remains unverified. |
| 2026-11-20 | SI.2-SI.3 blob detector | Added typed worker-role dispatch, PostgreSQL advisory-lock leadership, paged blob snapshot/change detection, replay-safe queue batching, final batch + watermark transaction, and a configurable snapshot rate cap. URL mappings fail explicitly in Detector mode; Processor role and All-mode queue execution remain pending SI.4. Solution build passed; SyncState tests passed 25/25, including lock exclusivity/release and queue-watermark persistence; worker tests passed 31/31; Compose configuration validated for Detector role. | Implement SI.3 URL detection and SI.4 queue processors; make `All` run both queue roles. |
| 2026-11-21 | SI.3-SI.4 URL queue path | Detector now enqueues due URL rows within the per-mapping check cap, hashing the URL into a bounded source version. Processor routes URL upserts to conditional GET/ETag/Last-Modified handling, hashes downloaded content, skips stale URL versions and enforces response caps. URL deletes/missing rows are explicitly dead-lettered because the old URL source key cannot yet be resolved from its row key. Added keyed SQL lookup and direct detector/URL processor tests. URL row scans remain unpaged and SQL mapping updates/deletes are not yet tracked, so changing a row's URL can leave old URL-indexed points; `All` remains legacy inline. Validation: full solution build passed (two existing warnings), worker tests 41/41, SyncState/PostgreSQL tests 25/25, Compose base/scale validation and `git diff --check` passed. | Page URL reads and reconcile mapping updates/deletes; then compose `All` safely and continue SI.5-SI.8. |
| 2026-11-21 | SI.3 bounded URL scan | Added parameterized, keyset-paged SQL URL reads bounded by the existing `Ingestion:ChangePageSize`; the detector traverses only as many pages as needed to find its due-check cap. The repository contract requires page implementations rather than silently falling back to materializing every URL. Added pagination/cursor and page-limit tests. Validation: full solution build passed, Worker 42/42, SyncState/PostgreSQL 25/25, base/scale Compose validation and `git diff --check` passed. | Persist mapping-row-to-URL identity and detect URL row changes/deletes; then compose `All` safely. |
| 2026-11-21 | GPU execution requirement clarified | Reclassified G.1-G.3 from optional optimization to mandatory runtime behavior: supported inference workloads must use an available GPU; CPU-only is permitted only when no GPU exists, and a detected-but-unusable GPU must not silently fall back. Updated the plan, solution design and project guidelines. Documentation-only change; no runtime behavior implemented yet. | Implement and verify G.1-G.3; continue SI work from the preceding checkpoint. |
| 2026-11-21 | G.1/G.3 native GPU investigation | Isolated Ollama 0.40.16 with Vulkan and integrated-GPU discovery enabled ran chat and embeddings on Intel Arc 140T; both reported GPU-resident memory. Added an on-demand verifier, 11 passing Pester tests and real GPU/CPU positive and negative checks. Current services were not changed. WSL exposed `/dev/dxg`, not `/dev/dri`; container passthrough remains unverified. | Implement automatic device discovery and fail-closed runtime/readiness enforcement, validate deployment-specific GPU passthrough and vision OCR, then complete G.1-G.3 acceptance. |

## How to maintain this tracker

1. At the start of work, use the **Current position** and **Next** entry in the latest checkpoint row.
2. During a task, leave its box unchecked until implementation and its verification are complete. Mark blockers explicitly rather than treating them as done.
3. When stopping, update the date, current position, recommended next work and checkpoint row; check off only verified work. Keep detailed acceptance criteria and dependencies in `development-plan.md` and link to it instead of duplicating long task descriptions.
4. Commit the tracker update with the work it records so the next session starts from a durable checkpoint.
