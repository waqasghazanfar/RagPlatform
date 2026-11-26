# LocalRag � Project Guidelines & Conventions

> **Scope of this document**: Coding conventions, per-project responsibilities, and standards for the LocalRag solution. See [`solution-design.md`](./solution-design.md) for architecture and rationale.

---

## 1. Coding Conventions & Standards

- Target framework: **.NET 10** (LTS), set once in the root `Directory.Build.props` (Stage 1 of the Platform Modernization in [`01-development-plan.md`](./01-development-plan.md), delivered 2026-11-20). Package versions are pinned only in `Directory.Packages.props`; never put `Version=` on a `PackageReference`. Commit the regenerated `packages.lock.json` files with every package change.
- Use **nullable reference types** enabled across all projects.
- Use **dependency injection** for all services (Ollama client, Qdrant client, SQL repositories) � no static singletons except configuration options.
- SQL access: **parameterized queries only**, no string concatenation of user input. Read-only DB login for SQL Server 2012 connections.
- Prefer **async/await** end-to-end (`Async` suffix on I/O-bound methods).
- Each project should expose an `IServiceCollection` extension method (e.g., `AddRagPlugin(...)`) for clean DI registration from `LocalRag.Web`/`LocalRag.Ingestion.Worker`.
- Citations returned to the UI must include: source type (`SqlRow` / `Document` / `Url`), a human-readable label, and a resolvable reference (row id, doc chunk id, or URL).
- Keep secrets (connection strings, API keys) out of source � use `appsettings.Development.json` (gitignored) or environment variables / Docker secrets.
- **Current scope (2026-11-25):** user roles, permissions, per-user SQL filtering and document ACL enforcement are not project requirements. The application is unauthenticated; keep it on a trusted network and do not load protected or production data. Continue to use bounded parameterized SQL, protect credentials and validate external URLs.
- **Scale-out rules** (see `solution-design.md` section 9):
  - No state that must survive a request, reconnect or node loss in process memory or on a node-local disk. Use the state database, Qdrant or the queue.
  - Every read, batch, prompt, prefetch and outbound call is bounded in size, concurrency and time. Never load an unbounded result set or all BLOBs at once, and keep `IN` lists well below SQL Server's 2,100-parameter limit.
  - Pass the `CancellationToken` through every I/O call, including Dapper (`CommandDefinition`).
  - Ingestion handlers are idempotent: deterministic point IDs plus replace-by-`source_key` semantics. Reprocessing a message must be safe.
  - No schema or collection creation in request-serving hosts; that belongs to the init command.
  - Model servers are reached only through OpenAI-compatible endpoints from configuration; no model-server-specific APIs.
  - GPU-capable inference workloads must use an available GPU. Permit CPU execution only on hosts without a GPU, and surface a detected-but-unusable GPU as a clear startup/readiness failure rather than silently falling back to CPU.

---

## 2. Project Responsibilities

> **Status distinction:** The coding rules below describe required design constraints, including future security and scale-out requirements; they do not imply those controls are implemented. The current proof-of-concept gaps are summarized in [solution-design.md](./solution-design.md#30-implemented-baseline-source-reviewed-2026-11-25) and [progress-tracker.md](./progress-tracker.md).

### LocalRag.Web
- Chat UI with PostgreSQL-backed conversations and citation rendering; admin page for system instructions (persisted, not hardcoded). Until AU authentication is implemented, conversation storage uses a shared placeholder user ID and provides no user isolation.
- **Planned (development-plan ML.7):** right-to-left support for Urdu and Arabic. Use `dir="auto"` plus a `lang` attribute on every element showing user or document text (messages, input, citations); use CSS logical properties (`margin-inline-start`, `text-align: start`) instead of left/right; bundle the Noto Nastaliq Urdu and Noto Naskh Arabic fonts under `wwwroot` (no CDN).
- Depends on: `LocalRag.Orchestration`, `LocalRag.Shared`.

### LocalRag.Orchestration
- Owns `Kernel` construction, chat connector registration, plugin registration, prompt/system-instruction injection and web query-embedding setup. Chat and embedding endpoint/model/API-key/timeout settings are independent under `Llm:Chat` and `Llm:Embedding`.
- Query embeddings use a local-only, size-limited `HybridCache`, separate from admin settings and ingestion. Treat embeddings and hashes as sensitive; shared-cache timing isolation is not yet validated.
- Depends on: `LocalRag.Shared`, `LocalRag.Plugins.Rag`, `LocalRag.Plugins.Sql`.

### LocalRag.Plugins.Rag
- RAG search/retrieval implementation; calls `LocalRag.Data.VectorStore` and builds `Citation` objects. The chat orchestrator currently performs retrieval directly before model generation rather than relying on model tool selection for RAG.
- Depends on: `LocalRag.Data.VectorStore`, `LocalRag.Shared`.

### LocalRag.Plugins.Sql
- Specific named functions (e.g., `GetOrderById`, `SearchInvoicesByDate`) � **never** free-form SQL generation.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Shared`.

### LocalRag.Ingestion.Worker
- Uses the shared `Llm:Embedding` OpenAI-compatible endpoint, model, API key and timeout through `Microsoft.Extensions.AI` `IEmbeddingGenerator`; do not add a Semantic Kernel dependency or a model-server-specific API. Keep the ingestion model identical to retrieval's model unless re-indexing is planned. Legacy `Ingestion:OllamaEndpoint` and `Ingestion:EmbeddingModel` are temporary configuration fallbacks.
- Current behavior: the default `All` role runs admin commands, the detector and the queue processor each cycle (`QueuedAllIngestionRunner`). It ingests configured BLOB mappings and full URLs; URL content is treated as HTML. The SQL record's saved file path is not resolved against a base URL, and linked PDF/Word files are not fetched by that mechanism.
- Supports partial queue roles for blob and URL mappings: the Detector enqueues blob changes and due URL rechecks; the Processor handles blob upserts/deletes and URL upserts. Queue processors serialize side effects per mapping/source key with a PostgreSQL session advisory lock, bound lock waits by the claim lease, and revalidate the claim after acquiring it. Use direct PostgreSQL access or session pooling, not transaction/statement pooling, and drain old unfenced processor binaries before rollout. A lost lock session during an in-flight external call is not atomically fenced at Qdrant and remains a failover risk. The Processor also handles URL deletes and URL changes using per-row `UrlRowSyncState`; a URL's vectors are removed only when no other tracked row uses it. New blob writes and mapping-scoped deletes include a deterministic mapping scope, so equal row keys in different mappings no longer match each other's scoped vectors. Legacy unscoped points are not migrated; pre-release, delete the collection and rebuild it. `All` composes commands, Detector and Processor. Do not run Detector alone as the full ingestion deployment. Detector writes must use the acquired advisory-lock session without reconnecting; do not mix old unfenced detector versions with the fenced version. The target path design resolves file paths against a configured base URL and fetches files from the legacy web app using a service identity if required. See `solution-design.md` for validation, service connection, and change-detection requirements.
- Scoped point IDs include the mapping scope and chunk ID. Never mix point-ID schemes in one collection: before the first release, delete the development collection, reset sync state, and reindex; after the first release, any point-ID change needs a backup, reindex, and cutover plan.
- **Planned (development-plan Stage RF, `solution-design.md` section 5.3):** the SQL record is the unit of indexing. Every chunk carries `source_key` (mapping plus row key), `part_key` and the mapped record fields. Files are fetched only by URL, through `FileLinkResolver` (normalize the link, apply the base URL, check the allowed host) and `FileDownloader` (manual redirects, size caps, login-page detection). Never mount network shares, and never put credentials in URLs, logs, payloads or citations.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Data.VectorStore`, `LocalRag.Documents.Parsing`, `LocalRag.SyncState`, `LocalRag.Shared`.

### LocalRag.Data.Sql
- Repository layer for configured SQL sources, Change Tracking, and BLOB extraction. Current mappings do not provide the target "any table/column, SQL text, and file path" ingestion design; file-path/base-URL resolution and SQL text-column ingestion remain planned. Never accept SQL fragments (`WHERE`, joins) from configuration or the admin UI; use a DBA-created view instead. Values are always parameters.
- Depends on: `LocalRag.Shared`.

### LocalRag.Data.VectorStore
- Qdrant collection management, upsert, filtered similarity search.
- Depends on: `LocalRag.Shared`.

### LocalRag.Documents.Parsing
- Current parser registrations cover PDF (PdfPig with Tesseract OCR fallback for scanned pages), Word body paragraphs (OpenXml), HTML, Excel (ClosedXML), CSV (CsvHelper), and images (Tesseract). The parser is selected by configured `ContentKind`; this is not the proposed content-sniffing pipeline. OCR is local, English-only; it is not handwriting recognition.
- The target in `solution-design.md` section 5.1 remains proposed where it adds content-based detection, fuller Word structure, broad legacy-format support, multilingual OCR, a Tika sidecar, typed extraction outcomes, and vision-language OCR.
- Target conventions for future DF work:
  - Detect the format from the content (magic bytes, ZIP/OLE2 parts); `ContentKind`, file name and MIME type are hints only.
  - Extractors return a structured `ExtractedDocument` (sections with page, sheet, row and heading locators; method; warnings). Never return an empty or near-empty result as success; throw `DocumentExtractionException` with an `ExtractionFailureReason` marked permanent or transient.
  - Enforce the `Extraction:*` limits (size, pages, rows, cells, timeouts, zip-bomb guard) **before** parsing. Read-only parsing: never evaluate formulas, run macros or follow external links.
  - No native libraries in the worker process; OCR and legacy formats go to Tika over HTTP, and handwriting OCR goes to the vision model through the OpenAI-compatible endpoint (DF.18). Label vision-OCR output as such in citations.
  - **Languages (English, Urdu, Arabic; development-plan ML):** normalize text with the shared `TextNormalizer` (NFKC, tatweel and zero-width removal, keep ZWNJ) at ingestion and query time. Never fold letters or digits in stored chunk text; folding is for keyword matching only. Size chunks in estimated tokens, not words. The `lang` payload tag is never an authorization filter.
  - Never log extracted document text; log the format, method, counts and failure reason.
  - Test fixtures are self-made; never commit customer documents.
- Depends on: `LocalRag.Shared`.

### LocalRag.SyncState
- PostgreSQL shared state via Npgsql EF Core and migrations; SQLite is retained only for one-time legacy imports. Conversation persistence and the queue schema/API are implemented. Detector/Processor roles exist, but default `All` still uses the inline pipeline. URL deletion reconciliation and full queue integration coverage remain tracked in [01-development-plan.md](./01-development-plan.md).
- Depends on: `LocalRag.Shared`.

### LocalRag.Shared
- `ChatMessage`, `Citation`, `ChunkMetadata`, `SystemInstructionSettings`, `IOptions<T>` config classes.
- Depends on: nothing (leaf project).

---

## 3. Project Dependency Graph

```mermaid
graph LR
    Web[LocalRag.Web] --> Orchestration[LocalRag.Orchestration]
    Web --> Shared[LocalRag.Shared]
    Web --> SyncState[LocalRag.SyncState]

    Orchestration --> PluginsRag[LocalRag.Plugins.Rag]
    Orchestration --> PluginsSql[LocalRag.Plugins.Sql]
    Orchestration --> Shared
    Orchestration --> SyncState

    PluginsRag --> DataVectorStore[LocalRag.Data.VectorStore]
    PluginsRag --> Shared

    PluginsSql --> DataSql[LocalRag.Data.Sql]
    PluginsSql --> Shared

    IngestionWorker[LocalRag.Ingestion.Worker] --> DataSql
    IngestionWorker --> DataVectorStore
    IngestionWorker --> DocumentsParsing[LocalRag.Documents.Parsing]
    IngestionWorker --> SyncState[LocalRag.SyncState]
    IngestionWorker --> Shared

    DataSql --> Shared
    DataVectorStore --> Shared
    DocumentsParsing --> Shared
    SyncState --> Shared
    DocumentsParsing -.->|Future target only| Tika["Apache Tika sidecar<br/>(not deployed)"]
```

---

## 4. Key NuGet Packages by Project

| Project | Packages |
|---|---|
| `LocalRag.Orchestration` | `Microsoft.SemanticKernel`, `Microsoft.SemanticKernel.Connectors.OpenAI` (against Ollama `/v1`), `Microsoft.Extensions.Http`. |
| `LocalRag.Data.VectorStore` | `Qdrant.Client` |
| `LocalRag.Documents.Parsing` | Current: `PdfPig`, `DocumentFormat.OpenXml`, `HtmlAgilityPack`, `Tesseract`, `PDFtoImage`, `ClosedXML`, and `CsvHelper`. The current OCR fallback is in-process Tesseract (English-only); Tika is not deployed. |
| `LocalRag.Data.Sql` | `Dapper`, `Microsoft.Data.SqlClient` |
| `LocalRag.SyncState` | `Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.EntityFrameworkCore.Design` (migrations), `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`, and `Microsoft.EntityFrameworkCore.Sqlite` for legacy import only. |
| `LocalRag.Ingestion.Worker` | `Microsoft.Extensions.Hosting`, `Tesseract.Data.English` (runtime OCR data). |
| `LocalRag.Web` | Blazor Server built-in (`Microsoft.AspNetCore.Components.Web`) |

**Note on package versions**: When adding a `PackageReference` that is also a transitive dependency of another package (e.g., `Microsoft.Extensions.DependencyInjection.Abstractions` via `Microsoft.SemanticKernel`), avoid pinning a version lower than what the transitive dependency requires � this causes `NU1605` package downgrade errors. Prefer omitting the explicit reference unless a specific version override is required.

- **Target package policy (Platform Modernization Stage 1)**: Central Package Management (`Directory.Packages.props`) with **exact** versions, no floating `x.*` ranges, and committed `packages.lock.json` restored with `--locked-mode`. `Microsoft.Extensions.*`, EF Core and Data Protection follow the **10.0.x** patch train (not 11.x). No prerelease packages. The pinned versions are listed in [`01-development-plan.md`](./01-development-plan.md#platform-modernization-approved-2026-11-20).
- **LLM call conventions (Stages 2/3)**:
  - Set `ReasoningEffort` with the `OpenAI.Chat.ChatReasoningEffortLevel` struct; the string `"none"` throws in SK 1.82.
  - Use the configured OpenAI-compatible chat and embedding endpoints with their separate timeouts.
  - Offer only `Sql.*` functions as tools; RAG retrieval is injected into the prompt, not exposed as a tool. Require a SQL function for recognized order-data questions; other requests use automatic tool selection.
  - Limit automatic invocation to 3 rounds. Log function names and argument names only, never argument values or rows.
  - Keep the system prompt and latest user message, then trim older history to the estimated `8192 - MaxOutputTokens - 512` prompt budget. Bind `Rag:TopK` so retrieved context can be tuned.
  - SQL repository commands use Dapper `CommandDefinition`, a 15-second timeout and caller cancellation; bound user-facing searches to 20 rows.
- **Current platform state:** Modernization Stages 0-4 are complete for the POC; M.5(c) awaits the real SQL schema. The app uses the GA OpenAI connector against Ollama `/v1` with `qwen3:8b`, reasoning disabled and bounded SQL function calling enabled. No prerelease connector package remains.

---

## 5. Definition of Done (every change set)

Applies from Platform Modernization Stage 0 onward ([01-development-plan.md](./01-development-plan.md), POC Delivery).

- **Scope:** one plan stage, or a coherent group of its steps, per branch and pull request. The PR description lists the step ids (for example `U.1-U.4`) and any deviation from the plan.
- **Build:** 0 errors and no new warnings compared with the recorded baseline.
- **Tests:** new behaviour has unit tests. Integration tests carry `[Trait("Category", "Integration")]` and must never pass silently: a missing service is a skip, or a failure when `LOCALRAG_REQUIRE_INTEGRATION=1`. Stage gates run the integration tests against real Qdrant and Ollama.
- **CI:** the build workflow is green (from U.10 onward).
- **Commits:** commit locally at the end of every stage or phase, after its verification gate passes (agreed 2026-11-20). The message names the stage and step ids. Pushing to the remote happens only on request.
- **Progress checkpoint:** update [`progress-tracker.md`](./progress-tracker.md) at the end of each work session with completed, pending and blocked work plus the next step, so work can resume without reconstructing chat history.
- **Packages:** versions only in `Directory.Packages.props`, lock files regenerated in the same PR, no prerelease packages.
- **Configuration and secrets:** new settings have defaults in `appsettings.json`, matching entries in `docker-compose.yml`, and options validation; secrets come only from environment variables, `.env` files that are not committed, or Docker secrets.
- **Documentation:** in the same PR, mark steps done in `01-development-plan.md` with a short status note, update the progress tracker, and update `solution-design.md` or this file when a design decision or convention changed.
