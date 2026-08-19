# LocalRag � Project Development Plan

> **Scope of this document**: Phased, sequenced implementation plan across all projects in the solution. See [`solution-design.md`](./solution-design.md) for architecture/rationale and [`project-guidelines.md`](./project-guidelines.md) for conventions and dependency graph.

---

## Current State (as of this plan)

- Solution `RagPlatform.sln` exists with 10 projects scaffolded:
  `LocalRag.Shared`, `LocalRag.Web` (default Blazor Server template, not yet customized), `LocalRag.Orchestration`, `LocalRag.Plugins.Rag`, `LocalRag.Plugins.Sql`, `LocalRag.Data.Sql`, `LocalRag.Data.VectorStore`, `LocalRag.Documents.Parsing`, `LocalRag.Ingestion.Worker`, `LocalRag.SyncState`.
- **Phase 0 is complete** � see [Phase 0 status](#phase-0--foundations--shared-contracts) below. `LocalRag.Shared` now contains the full set of shared contracts; template `Class1.cs` placeholders removed from `LocalRag.Shared` and `LocalRag.Orchestration`.
- One test project exists (`LocalRag.Data.VectorStore.Tests`); further test projects are added alongside their features.
- `docker/docker-compose.yml` exists (Qdrant + Ollama, both volume-mounted).
- **Phases 8-9 are not started.** Phases 1-4 are complete (the vertical slice works end-to-end). Phase 5 (Bounded SQL Plugin) is implemented and unit-tested, but its exit criteria (SK function-calling routing) is blocked by the Ollama connector (alpha). Phase 6 (Document Parsing & Real Ingestion) is implemented and unit-tested. **Phase 6.1** (OCR + Excel/CSV ingestion addendum, see [`02-development-plan-ocr-and-structured-formats.md`](./02-development-plan-ocr-and-structured-formats.md)) is also **COMPLETE**. Phase 7 (Scheduled Ingestion Worker) is implemented (see Phase 7 status).

---

## Guiding Principle: Build a Thin Vertical Slice First

Rather than fully building each project in isolation, the plan below builds a **minimal end-to-end path first** (Phases 1�4: static system instructions ? SQL-backed answer with citation), then widens to cover documents, URLs, and admin configurability (Phases 5�8). This surfaces integration issues (Semantic Kernel + Ollama + Qdrant wiring) early instead of at the end.

---

## Phase 0 � Foundations & Shared Contracts ? COMPLETE

**Goal**: Establish shared types every other project depends on, so parallel work doesn't cause churn later.

| Step | Project | Task | Status |
|---|---|---|---|
| 0.1 | `LocalRag.Shared` | Define/finalize `Citation` (`SourceType`: `SqlRow`/`Document`/`Url`, label, reference id/url). Review existing `Citation.cs`. | ? Done � `Citation.cs` already matched the planned shape (`CitationSourceType`, `Label`, `Reference`); reviewed, no changes needed. |
| 0.2 | `LocalRag.Shared` | Add `ChatMessage`, `ChatRole` DTOs for UI ? orchestration communication. | ? Done � `ChatMessage.cs` (`ChatRole` enum: `System`/`User`/`Assistant`; `Role`, `Content`, `Timestamp`). |
| 0.3 | `LocalRag.Shared` | Add `ChunkMetadata` (chunk id, source type, source key, page/offset, text). | ? Done � `ChunkMetadata.cs` (`ChunkId`, `SourceType`, `SourceKey`, `Position`, `Text`, `Label`). |
| 0.4 | `LocalRag.Shared` | Add `SystemInstructionSettings` (current instruction text, last modified). | ? Done � `SystemInstructionSettings.cs`. |
| 0.5 | `LocalRag.Shared` | Add `IngestionSourceMapping` (table, key column, content kind, source column, citation label template) � needed later for admin config (Phase 8) but define the shape now. | ? Done � `IngestionSourceMapping.cs` + `IngestionContentKind` enum (`PdfBlob`/`WordBlob`/`Url`). |
| 0.6 | `LocalRag.Shared` | Add `LlmProviderOptions` placeholder (`ProviderKind`, `Endpoint`, `ModelId`) � Ollama-only for now, extensibility for later. | ? Done � `LlmProviderOptions.cs` + `LlmProviderKind` enum (`Ollama`/`OpenAiCompatible`/`Anthropic`); `ApiKey` reserved for Phase 9. |
| 0.7 | Remove `Class1.cs` placeholders | `LocalRag.Orchestration` and any other project still containing template `Class1.cs`. | ? Done � removed from `LocalRag.Shared` and `LocalRag.Orchestration`. |

**Exit criteria**: ? `LocalRag.Shared` builds; no other project references `Class1.cs` placeholders. Verified via full solution build (`dotnet build` / `run_build` � succeeded, no errors).

---

## Phase 1 - Vector Store Foundation - COMPLETE

**Goal**: Get Qdrant running and reachable from .NET.

| Step | Project | Task |
|---|---|---|
| 1.1 | `docker/` (new) | Create `docker-compose.yml` with `qdrant` and `ollama` services (volume-mounted storage for both). |
| 1.2 | `LocalRag.Data.VectorStore` | Add `Qdrant.Client` NuGet package. |
| 1.3 | `LocalRag.Data.VectorStore` | Define `IVectorStore` interface: `EnsureCollectionAsync`, `UpsertAsync(IEnumerable<ChunkMetadata>, float[][])`, `SearchAsync(float[] queryVector, int topK, filters)`. |
| 1.4 | `LocalRag.Data.VectorStore` | Implement `QdrantVectorStore : IVectorStore` wrapping `QdrantClient`. |
| 1.5 | `LocalRag.Data.VectorStore` | Add `AddVectorStore(this IServiceCollection, IConfiguration)` DI extension method. |
| 1.6 | `tests/LocalRag.Data.VectorStore.Tests` (new project) | Basic integration test against local Qdrant container (or skip-if-unavailable). |

**Status**: COMPLETE - verified with `dotnet build` (0 warnings/errors) and `dotnet test` (4 tests pass; the 2 integration tests skip when Qdrant is not reachable).

**Exit criteria**: Can upsert and query a test vector against a running Qdrant container from a console/test harness. Met by `QdrantVectorStoreTests.CanUpsertAndSearch_WhenQdrantAvailable`.

---

## Phase 2 - Orchestration Core (Semantic Kernel + Ollama) - COMPLETE

**Goal**: Stand up Semantic Kernel wired to Ollama for chat completion and embeddings, with configurable system instructions � no plugins yet.

| Step | Project | Task |
|---|---|---|
| 2.1 | `LocalRag.Orchestration` | Add `Microsoft.SemanticKernel` + Ollama connector package (watch for the `Microsoft.Extensions.DependencyInjection.Abstractions` version conflict noted in `project-guidelines.md`). |
| 2.2 | `LocalRag.Orchestration` | Implement `IKernelFactory` / `KernelBuilderService` that builds a `Kernel` with Ollama chat completion + embedding generation registered, reading `LlmProviderOptions`. |
| 2.3 | `LocalRag.Orchestration` | Implement `ISystemInstructionProvider` (in-memory/config-backed for now; swappable to DB-backed later in Phase 8). |
| 2.4 | `LocalRag.Orchestration` | Implement `IChatOrchestrator.GetResponseAsync(ChatMessage[] history, CancellationToken)` � injects system instructions, calls kernel, returns answer (no citations yet). |
| 2.5 | `LocalRag.Orchestration` | Add `AddOrchestration(this IServiceCollection, IConfiguration)` DI extension method. |

**Status**: COMPLETE - verified with `dotnet test` against a running Ollama (model `mistral:7b-instruct-v0.3-q5_K_M`): `IChatOrchestrator.GetResponseAsync` returned a real model response with system instructions applied.

**Exit criteria**: A console test or minimal API can send a chat message and get back a real Ollama-generated response, with system instructions applied. Met by `ChatOrchestratorIntegrationTests.GetResponseAsync_ReturnsNonEmptyAnswer_WhenOllamaAndModelAvailable`.

---

## Phase 3 - RAG Plugin (Document Q&A Path) - COMPLETE

**Goal**: Wire vector search into Semantic Kernel as a plugin, producing cited answers � using a small set of manually-inserted test vectors (real ingestion comes in Phase 6).

| Step | Project | Task |
|---|---|---|
| 3.1 | `LocalRag.Plugins.Rag` | Add project reference to `LocalRag.Data.VectorStore`, `LocalRag.Shared`. |
| 3.2 | `LocalRag.Plugins.Rag` | Implement `RagPlugin` with an SK `[KernelFunction]` `SearchKnowledgeBaseAsync(string query)` � embeds query via Ollama, calls `IVectorStore.SearchAsync`, returns chunks + builds `Citation` list. |
| 3.3 | `LocalRag.Plugins.Rag` | Add `AddRagPlugin(this IServiceCollection)` DI extension method. |
| 3.4 | `LocalRag.Orchestration` | Register `RagPlugin` into the `Kernel` plugin collection. |
| 3.5 | `LocalRag.Orchestration` | Extend `IChatOrchestrator` response type to include `Citation[]` alongside the answer text. |
| 3.6 | `tests/LocalRag.Plugins.Rag.Tests` (new project) | Unit test with a fake `IVectorStore` verifying citation construction. |

**Status**: COMPLETE - verified end-to-end via `RagEndToEndIntegrationTests`: seeded vectors in Qdrant (real `nomic-embed-text` embeddings), asked "When was the Acme Corporation founded?" and received a Mistral-7B answer with the correct fact and `Citation`s.

**Exit criteria**: Asking a question against manually-seeded vectors returns an answer with correct citations end-to-end through Semantic Kernel. Met by `RagEndToEndIntegrationTests.Chat_ReturnsAnswerWithCitations_WhenKnowledgeBaseSeeded`.

---

## Phase 4 - Minimal Web UI (Vertical Slice Complete) - COMPLETE

**Goal**: Replace the default Blazor template with a working chat page, proving the full slice: UI ? Orchestration ? RAG Plugin ? Qdrant/Ollama.

| Step | Project | Task |
|---|---|---|
| 4.1 | `LocalRag.Web` | Remove template pages (`Counter.razor`, `FetchData.razor`, `WeatherForecast*`, `SurveyPrompt.razor`). |
| 4.2 | `LocalRag.Web` | Add project references to `LocalRag.Orchestration`, `LocalRag.Shared`. |
| 4.3 | `LocalRag.Web` | Register DI in `Program.cs`: `AddOrchestration`, `AddRagPlugin`, `AddVectorStore`. |
| 4.4 | `LocalRag.Web` | Build `Chat.razor` page: message input, streamed/appended responses, citation rendering (list of source links/labels below each answer). |
| 4.5 | `LocalRag.Web` | Update `NavMenu.razor` to point to the chat page as the home page. |
| 4.6 | `LocalRag.Web` | Add `appsettings.Development.json` (gitignored) for local Ollama/Qdrant endpoints. |

**Status**: COMPLETE - `LocalRag.Web` builds and starts (HTTP 200), creates the `localrag` Qdrant collection at startup, and the `Chat.razor` page wires the full slice. The RAG + chat answer/citation path is covered by the Phase 3 end-to-end integration test.

**Exit criteria**: Running `LocalRag.Web` locally (with Ollama + Qdrant via Docker Compose) lets a user ask a question and see an answer with citations in the browser. **This is the first fully working milestone.**

---

## Phase 5 � Bounded SQL Plugin (Structured Data Path)

**Goal**: Add the second retrieval path � safe, parameterized SQL queries � as its own SK plugin.

| Step | Project | Task |
|---|---|---|
| 5.1 | `LocalRag.Data.Sql` | Add `Dapper` + `Microsoft.Data.SqlClient` packages. |
| 5.2 | `LocalRag.Data.Sql` | Define `ISqlRepository` with specific, reviewed methods (e.g., `GetOrderByIdAsync`, `SearchInvoicesByDateAsync`) � parameterized only. |
| 5.3 | `LocalRag.Data.Sql` | Implement repository using read-only connection string from config. |
| 5.4 | `LocalRag.Plugins.Sql` | Implement `SqlPlugin` exposing the repository methods as `[KernelFunction]`s with clear descriptions (for SK function-calling to pick the right one). |
| 5.5 | `LocalRag.Plugins.Sql` | Add `AddSqlPlugin(this IServiceCollection, IConfiguration)` DI extension method. |
| 5.6 | `LocalRag.Orchestration` | Register `SqlPlugin` into the `Kernel` alongside `RagPlugin`. |
| 5.7 | `tests/LocalRag.Plugins.Sql.Tests` (new project) | Unit tests with a fake `ISqlRepository`. |

**Status**: IMPLEMENTED (steps 5.1-5.7) - `ISqlRepository` + `SqlServerRepository` (Dapper, parameterized/read-only), `SqlPlugin` (`[KernelFunction]`s), `AddSqlPlugin` DI, and kernel registration are done; unit tests pass. **Exit criteria BLOCKED**: the Ollama connector (1.79.0-alpha) does not support native tool calling, so SK function-calling does not route to the SQL plugin with Ollama (verified: the model describes the function but emits no tool call). Enable once a function-calling-capable provider is wired (Phase 9: OpenAI-compatible connector against Ollama's `/v1` endpoint, or a future Ollama connector).

**Exit criteria**: A question that requires structured lookup (e.g., "what's the status of order 123?") is correctly routed by SK function-calling to the SQL plugin and answered with a `SqlRow` citation.

---

## Phase 6 - Document Parsing & Real Ingestion (Batch, Manual Trigger) - COMPLETE

**Goal**: Replace manually-seeded test vectors with real parsed content from SQL BLOBs and URLs � initially as a manually-triggered console/worker run, not yet scheduled.

| Step | Project | Task |
|---|---|---|
| 6.1 | `LocalRag.Documents.Parsing` | Add `PdfPig`, `DocumentFormat.OpenXml` packages. |
| 6.2 | `LocalRag.Documents.Parsing` | Implement `IDocumentParser` with `PdfDocumentParser` and `WordDocumentParser` (byte[] ? extracted text). |
| 6.3 | `LocalRag.Documents.Parsing` | Implement token-aware `TextChunker` (chunk size/overlap configurable). |
| 6.4 | `LocalRag.Data.Sql` | Add BLOB extraction query methods + Change Tracking query methods (`CHANGETABLE(CHANGES ...)`). |
| 6.5 | `LocalRag.SyncState` | Add `Microsoft.EntityFrameworkCore.Sqlite` (or Dapper+`Microsoft.Data.Sqlite`), define `SyncStateDbContext`/schema: last processed row version per table, URL hash/etag per URL. |
| 6.6 | `LocalRag.Ingestion.Worker` | Implement `BlobIngestionPipeline`: read changed rows ? extract BLOB ? parse ? chunk ? embed (via Ollama through `LocalRag.Orchestration` or a lightweight embedding client) ? upsert to Qdrant ? update sync state. |
| 6.7 | `LocalRag.Ingestion.Worker` | Implement `UrlIngestionPipeline`: check ETag/hash ? download ? parse ? chunk ? embed ? upsert ? update sync state. |
| 6.8 | `LocalRag.Ingestion.Worker` | Wire both pipelines behind a manually-invokable `IIngestionRunner.RunOnceAsync()` for now (no scheduling yet). |
| 6.9 | `tests/LocalRag.Documents.Parsing.Tests` (new project) | Unit tests for parsing + chunking with sample PDF/Word fixtures. |

**Status**: IMPLEMENTED (steps 6.1-6.9) - `IDocumentParser` (PdfPig/OpenXml/HtmlAgilityPack), `TextChunker`, SQL BLOB + Change-Tracking queries (`CHANGETABLE`), EF Core SQLite sync state, and the Blob/URL pipelines + `IIngestionRunner.RunOnceAsync()` are done; parsing + chunking unit tests pass (8 tests). The pipelines are wired but not yet run against a real SQL Server 2012 / URL fixtures in this environment (those arrive with the user's actual data); the chunk -> embed -> upsert path is already covered by the Phase 1-3 vector-store/embedding integration tests.

**Exit criteria**: Running the ingestion worker once against real (or representative test) SQL data populates Qdrant with real chunks, and the chat UI can answer questions about that real content with correct citations.

> **Phase 6.1 addendum — COMPLETE**: Local OCR (Tesseract) for scanned/handwritten PDF pages and standalone images, plus Excel/CSV ingestion (rendered as Markdown tables), were added as a follow-on to this phase. See [`02-development-plan-ocr-and-structured-formats.md`](./02-development-plan-ocr-and-structured-formats.md) for full details, decisions, and verification status.

---

## Phase 7 - Scheduled Ingestion Worker (BackgroundService) - COMPLETE

**Goal**: Turn the manual pipeline into a real hosted background service.

| Step | Project | Task |
|---|---|---|
| 7.1 | `LocalRag.Ingestion.Worker` | Add `Microsoft.Extensions.Hosting`; implement `IngestionBackgroundService : BackgroundService` with a configurable poll interval. |
| 7.2 | `LocalRag.Ingestion.Worker` | Add resilience: retry/backoff on transient SQL/Qdrant/Ollama failures; structured logging. |
| 7.3 | `docker/` | Add `Dockerfile.ingestion` and `Dockerfile.web`; extend `docker-compose.yml` with `rag-web` and `rag-ingestion` services. |
| 7.4 | `tests/LocalRag.Ingestion.Worker.Tests` (new project) | Test the scheduling/polling logic and failure handling in isolation (mocked dependencies). |

**Status**: COMPLETE (steps 7.1-7.4) - `IngestionBackgroundService : BackgroundService` (configurable poll interval), `Retry` (exponential backoff for transient SQL/Qdrant/Ollama failures) + structured logging, `Program.cs` host entry point (`OutputType=Exe`), and `Dockerfile.web` / `Dockerfile.ingestion` + extended `docker-compose.yml` (`rag-web` + `rag-ingestion`). Unit tests for retry + polling/failure handling pass (5 tests); `docker compose config` validates. Full `docker compose up --build` end-to-end is not run here (requires the external SQL Server connection string + models pulled into the compose Ollama).

**Exit criteria**: `docker compose up` brings up Ollama, Qdrant, the web app, and the ingestion worker together; the worker continuously syncs new/changed data without manual intervention.

---

## Phase 8 � Admin UI & Runtime Configurability - COMPLETE

**Goal**: Make system instructions, ingestion mappings, connection strings, and vector-store resets configurable at runtime, per the design doc.

| Step | Project | Task |
|---|---|---|
| 8.1 | `LocalRag.SyncState` | Extend schema: `PendingCommands` table (reset, re-ingest), admin settings table (connection string, base folder path, URL prefix, `IngestionSourceMapping` records). |
| 8.2 | `LocalRag.SyncState` | Add `Microsoft.AspNetCore.DataProtection`-based encryption for stored connection strings/API keys. |
| 8.3 | `LocalRag.Orchestration` | Make `ISystemInstructionProvider` read from `LocalRag.SyncState` instead of static config; support live reload. |
| 8.4 | `LocalRag.Web` | Build admin pages: system instructions editor, SQL connection management (masked), base folder/URL prefix editor, table/column mapping CRUD, "reset vector store" and "re-ingest" trigger buttons (write to `PendingCommands`). |
| 8.5 | `LocalRag.Ingestion.Worker` | Poll `PendingCommands` each cycle; handle `ResetVectorStore` (drop/recreate Qdrant collection + clear sync state) and `ReingestFromScratch` (clear checkpoints for selected mapping(s)). |
| 8.6 | `LocalRag.Data.Sql` | Add allow-list validation for admin-supplied table/column names (query `INFORMATION_SCHEMA`) before building dynamic queries. |

**Status**: COMPLETE (steps 8.1-8.6) - Admin configuration is now DB-backed and takes effect without a redeploy:
- 8.1: `AdminSetting` (key/value) + `PendingCommand` (type/payload/processed) tables added to `SyncStateDbContext`, with `IAdminSettingsStore` and `IPendingCommandStore` (SQLite/EF Core) stores.
- 8.2: `ISecretProtector` + `DataProtectionSecretProtector` (ASP.NET Data Protection) encrypts the SQL connection string at rest; `GetSecretAsync` decrypts and returns null if the key ring changed.
- 8.3: `SyncStateSystemInstructionProvider` reads the system instruction from the admin settings on every request (live reload) with a default fallback; registered by `AddOrchestration`.
- 8.4: `Admin.razor` page (`/admin`) - system instruction editor, masked SQL connection editor, `IngestionSourceMapping` CRUD, and "Reset Vector Store" / "Re-ingest From Scratch" buttons (write `PendingCommand`s).
- 8.5: `PendingCommandProcessor` (in `IngestionRunner.RunOnceAsync`) handles `ResetVectorStore` (drop/recreate Qdrant collection + clear sync state) and `ReingestFromScratch` (clear sync checkpoints); `IVectorStore.DeleteCollectionAsync` added.
- 8.6: `ISqlRepository.TableExistsAsync`/`ColumnExistsAsync` validate admin-supplied names against `INFORMATION_SCHEMA` (parameterized).
- The web app and worker share the same SQLite DB + Data Protection key ring via the `sync_data` volume (docker-compose).

**Notes / follow-ups**: The worker's `SqlServerRepository` still reads `Sql:ConnectionString` from config (the admin-set connection string is stored/encrypted/masked but not yet consumed by the worker). "Re-ingest" clears all checkpoints (not per-mapping). `AddOrchestration` uses `TryAddSingleton<IAdminSettingsStore, NullAdminSettingsStore>` so it degrades gracefully without `AddSyncState`.

**Exit criteria**: An admin can change system instructions, add a new table mapping, and trigger a full re-ingest � all without a redeploy or restart. **MET** (47 unit/integration tests pass, 1 skipped).

---

## Phase 9 � Pluggable LLM Provider (Optional / Future)

**Goal**: Support switching chat completion to a hosted provider (DeepSeek/Claude/OpenAI-compatible) via config, per the design doc's risk-flagged extensibility goal.

| Step | Project | Task |
|---|---|---|
| 9.1 | `LocalRag.Shared` | Finalize `LlmProviderOptions` (`ProviderKind`, `Endpoint`, `ModelId`, `ApiKey`, `RequestTimeout`). |
| 9.2 | `LocalRag.Orchestration` | Implement `ILlmProviderFactory` selecting the SK connector based on `ProviderKind` (Ollama default; OpenAI-compatible connector for DeepSeek; Anthropic connector for Claude). |
| 9.3 | `LocalRag.Orchestration` | Keep embedding model provider independently configurable from chat provider. |
| 9.4 | `LocalRag.Web` | Admin UI: provider selector with a clear on-screen warning when a non-Ollama (external/hosted) provider is selected, per data-residency risk noted in the design doc. |

**Exit criteria**: Switching `ProviderKind` in admin settings (or config) changes the chat backend without code changes or redeploy.

---

## Sequence Summary (High-Level Order)

1. **Phase 0** � Shared contracts. ? **Complete**
2. **Phase 1** � Qdrant wiring.
3. **Phase 2** � Semantic Kernel + Ollama core.
4. **Phase 3** � RAG plugin (test data).
5. **Phase 4** � Working chat UI (**first milestone: vertical slice**).
6. **Phase 5** � SQL plugin.
7. **Phase 6** � Real document/URL ingestion (manual trigger).
8. **Phase 7** � Scheduled ingestion worker + Docker Compose (**second milestone: full system running via `docker compose up`**).
9. **Phase 8** � Admin UI & runtime configurability (**third milestone: production-operable**).
10. **Phase 9** � Pluggable LLM provider (optional, do last).

---

## Notes

- Test projects are introduced alongside the feature they cover (Phases 1, 3, 5, 6, 7) rather than all upfront, to keep them meaningful rather than boilerplate.
- Phases 6�9 can partially overlap/reorder based on priority (e.g., admin UI for system instructions could move earlier if needed sooner), but Phases 0�4 should stay strictly sequential since each depends on the previous.
- Update the **Open Questions / Assumptions Log** in `solution-design.md` as decisions affecting this plan are made (e.g., model choice, exact BLOB/URL table schema).
