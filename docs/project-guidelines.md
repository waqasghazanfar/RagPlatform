# LocalRag � Project Guidelines & Conventions

> **Scope of this document**: Coding conventions, per-project responsibilities, and standards for the LocalRag solution. See [`solution-design.md`](./solution-design.md) for architecture and rationale.

---

## 1. Coding Conventions & Standards

- Target framework: **.NET 10** (LTS), set once in the root `Directory.Build.props` (Stage 1 of the Platform Modernization in [`development-plan.md`](./development-plan.md), delivered 2026-11-20). Package versions are pinned only in `Directory.Packages.props`; never put `Version=` on a `PackageReference`. Commit the regenerated `packages.lock.json` files with every package change.
- Use **nullable reference types** enabled across all projects.
- Use **dependency injection** for all services (Ollama client, Qdrant client, SQL repositories) � no static singletons except configuration options.
- SQL access: **parameterized queries only**, no string concatenation of user input. Read-only DB login for SQL Server 2012 connections.
- Prefer **async/await** end-to-end (`Async` suffix on I/O-bound methods).
- Each project should expose an `IServiceCollection` extension method (e.g., `AddRagPlugin(...)`) for clean DI registration from `LocalRag.Web`/`LocalRag.Ingestion.Worker`.
- Citations returned to the UI must include: source type (`SqlRow` / `Document` / `Url`), a human-readable label, and a resolvable reference (row id, doc chunk id, or URL).
- Keep secrets (connection strings, API keys) out of source � use `appsettings.Development.json` (gitignored) or environment variables / Docker secrets.
- **Access control is enforced in code before content reaches the LLM, never by prompt instructions** (see `solution-design.md` section 8):
  - Chat retrieval must use the user-scoped vector search (ACL filter; an empty group list returns nothing).
  - SQL plugin functions take the server-side `UserSecurityContext`, never a model-supplied user, role or scope argument.
  - Ingestion defaults to deny when a source's ACL cannot be resolved.
  - Admin operations check the `Admin` policy at the service boundary as well as on the page.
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

### LocalRag.Web
- Chat UI with PostgreSQL-backed conversations and citation rendering; admin page for system instructions (persisted, not hardcoded). Until AU authentication is implemented, conversation storage uses a shared placeholder user ID and provides no user isolation.
- **Planned (development-plan ML.7):** right-to-left support for Urdu and Arabic. Use `dir="auto"` plus a `lang` attribute on every element showing user or document text (messages, input, citations); use CSS logical properties (`margin-inline-start`, `text-align: start`) instead of left/right; bundle the Noto Nastaliq Urdu and Noto Naskh Arabic fonts under `wwwroot` (no CDN).
- Depends on: `LocalRag.Orchestration`, `LocalRag.Shared`.

### LocalRag.Orchestration
- Owns `Kernel` construction, chat connector registration, plugin registration, prompt/system-instruction injection and web query-embedding setup. Chat and embedding endpoint/model/API-key/timeout settings are independent under `Llm:Chat` and `Llm:Embedding`.
- Query embeddings use a local-only, size-limited `HybridCache`, separate from admin settings and ingestion. Treat embeddings and hashes as sensitive; shared-cache timing isolation is not yet validated.
- Depends on: `LocalRag.Shared`, `LocalRag.Plugins.Rag`, `LocalRag.Plugins.Sql`.

### LocalRag.Plugins.Rag
- `SearchKnowledgeBase`-style SK function; calls `LocalRag.Data.VectorStore`; builds `Citation` objects.
- Depends on: `LocalRag.Data.VectorStore`, `LocalRag.Shared`.

### LocalRag.Plugins.Sql
- Specific named functions (e.g., `GetOrderById`, `SearchInvoicesByDate`) � **never** free-form SQL generation.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Shared`.

### LocalRag.Ingestion.Worker
- Uses the shared `Llm:Embedding` OpenAI-compatible endpoint, model, API key and timeout through `Microsoft.Extensions.AI` `IEmbeddingGenerator`; do not add a Semantic Kernel dependency or a model-server-specific API. Keep the ingestion model identical to retrieval's model unless re-indexing is planned. Legacy `Ingestion:OllamaEndpoint` and `Ingestion:EmbeddingModel` are temporary configuration fallbacks.
- Supports partial queue roles for blob and URL mappings: the Detector enqueues blob changes and due URL rechecks; the Processor handles blob upserts/deletes and URL upserts. Queue processors serialize side effects per mapping/source key with a PostgreSQL session advisory lock, bound lock waits by the claim lease, and revalidate the claim after acquiring it. Use direct PostgreSQL access or session pooling, not transaction/statement pooling, and drain old unfenced processor binaries before rollout. A lost lock session during an in-flight external call is not atomically fenced at Qdrant and remains a failover risk. URL deletes are dead-lettered until previous URL identity can be associated with the row; changed URLs may leave stale points. Blob deletion and replacement use an unqualified row key, so equal keys across sources can delete unrelated vectors; multi-source isolation requires an identity migration/reindex. `All` uses the legacy inline pipeline. Do not run Detector alone as the full ingestion deployment. Detector writes must use the acquired advisory-lock session without reconnecting; do not mix old unfenced detector versions with the fenced version. The target path design resolves file paths against a configured base URL and fetches files from the legacy web app using an authorized worker identity. See `solution-design.md` for validation, access control, and change-detection requirements.
- **Planned (development-plan Stage RF, `solution-design.md` section 5.3):** the SQL record is the unit of indexing. Every chunk carries `source_key` (mapping plus row key), `part_key` and the mapped record fields. Files are fetched only by URL, through `FileLinkResolver` (normalize the link, apply the base URL, check the allowed host) and `FileDownloader` (manual redirects, size caps, login-page detection). Never mount network shares, and never put credentials in URLs, logs, payloads or citations.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Data.VectorStore`, `LocalRag.Documents.Parsing`, `LocalRag.SyncState`, `LocalRag.Shared`.

### LocalRag.Data.Sql
- Repository layer; Change Tracking queries (`CHANGETABLE(CHANGES ...)`); VARBINARY BLOB extraction and mapped SQL file-path retrieval. **Planned (DF.19):** text/HTML column reads (`nvarchar`, `varchar`, `ntext`, `text`) with `CommandBehavior.SequentialAccess` and `GetTextReader`; per PA16 the database holds text, and files are reached through paths. **Planned (RF.2, any table or column):** table, view and column names come from the live catalog (`ISchemaCatalog`). They are validated to exist, schema-qualified and quoted with `SqlIdentifier.Quote` before use. Never accept SQL fragments (`WHERE`, joins) from configuration or the admin UI; use a DBA-created view instead. Values are always parameters.
- Depends on: `LocalRag.Shared`.

### LocalRag.Data.VectorStore
- Qdrant collection management, upsert, filtered similarity search.
- Depends on: `LocalRag.Shared`.

### LocalRag.Documents.Parsing
- PdfPig (PDF), DocumentFormat.OpenXml (Word), HtmlAgilityPack (HTML), token-aware chunker.
- **Planned (development-plan DF, `solution-design.md` section 5.1):** content-based format detection; extractors for scanned/mixed PDF (OCR), full Word, Excel, CSV/TSV, text and images; a typed HTTP client for the Apache Tika sidecar (OCR and legacy formats).
- Conventions (apply from DF onward):
  - Detect the format from the content (magic bytes, ZIP/OLE2 parts); `ContentKind`, file name and MIME type are hints only.
  - Extractors return a structured `ExtractedDocument` (sections with page, sheet, row and heading locators; method; warnings). Never return an empty or near-empty result as success; throw `DocumentExtractionException` with an `ExtractionFailureReason` marked permanent or transient.
  - Enforce the `Extraction:*` limits (size, pages, rows, cells, timeouts, zip-bomb guard) **before** parsing. Read-only parsing: never evaluate formulas, run macros or follow external links.
  - No native libraries in the worker process; OCR and legacy formats go to Tika over HTTP, and handwriting OCR goes to the vision model through the OpenAI-compatible endpoint (DF.18). Label vision-OCR output as such in citations.
  - **Languages (English, Urdu, Arabic; development-plan ML):** normalize text with the shared `TextNormalizer` (NFKC, tatweel and zero-width removal, keep ZWNJ) at ingestion and query time. Never fold letters or digits in stored chunk text; folding is for keyword matching only. Size chunks in estimated tokens, not words. The `lang` payload tag is never an authorization filter.
  - Never log extracted document text; log the format, method, counts and failure reason.
  - Test fixtures are self-made; never commit customer documents.
- Depends on: `LocalRag.Shared`.

### LocalRag.SyncState
- PostgreSQL shared state via Npgsql EF Core and migrations; SQLite is retained only for one-time legacy imports. Conversation persistence and the SI.1 queue schema/API are implemented. The SI.3 detector uses PostgreSQL advisory-lock leadership and transactionally persists blob work batches with the final watermark; it also queues due URL rechecks. SI.4 processors consume blob and URL items. URL deletion reconciliation and full SI.8 integration coverage remain tracked in `development-plan.md`.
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
    DocumentsParsing -.->|HTTP, planned DF| Tika["Apache Tika sidecar<br/>(container, not a project)"]
```

---

## 4. Key NuGet Packages by Project

| Project | Packages |
|---|---|
| `LocalRag.Orchestration` | `Microsoft.SemanticKernel`, `Microsoft.SemanticKernel.Connectors.OpenAI` (against Ollama `/v1`), `Microsoft.Extensions.Http`. |
| `LocalRag.Data.VectorStore` | `Qdrant.Client` |
| `LocalRag.Documents.Parsing` | `PdfPig`, `DocumentFormat.OpenXml`, `HtmlAgilityPack`. After DF: `ExcelDataReader` (3.9.0, MIT), `CsvHelper` (34.1.0, MS-PL / Apache-2.0) and `Microsoft.Extensions.Http` for the Tika client. `CodePagesEncodingProvider` (needed by `.xls`) is in-box; no package. Tika is a container (`apache/tika:<3.x>-full`, pinned in `docker-compose.yml`), not a NuGet package. |
| `LocalRag.Data.Sql` | `Dapper`, `Microsoft.Data.SqlClient` |
| `LocalRag.SyncState` | `Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.EntityFrameworkCore.Design` (migrations), `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore`, and `Microsoft.EntityFrameworkCore.Sqlite` for legacy import only. |
| `LocalRag.Ingestion.Worker` | `Microsoft.Extensions.Hosting` |
| `LocalRag.Web` | Blazor Server built-in (`Microsoft.AspNetCore.Components.Web`) |

**Note on package versions**: When adding a `PackageReference` that is also a transitive dependency of another package (e.g., `Microsoft.Extensions.DependencyInjection.Abstractions` via `Microsoft.SemanticKernel`), avoid pinning a version lower than what the transitive dependency requires � this causes `NU1605` package downgrade errors. Prefer omitting the explicit reference unless a specific version override is required.

- **Target package policy (Platform Modernization Stage 1)**: Central Package Management (`Directory.Packages.props`) with **exact** versions, no floating `x.*` ranges, and committed `packages.lock.json` restored with `--locked-mode`. `Microsoft.Extensions.*`, EF Core and Data Protection follow the **10.0.x** patch train (not 11.x). No prerelease packages. The pinned versions are listed in [`development-plan.md`](./development-plan.md#platform-modernization-approved-2026-11-20).
- **LLM call conventions (Stages 2/3)**:
  - Set `ReasoningEffort` with the `OpenAI.Chat.ChatReasoningEffortLevel` struct; the string `"none"` throws in SK 1.82.
  - Use the `IHttpClientFactory` client `Llm`, whose timeout comes from `Llm:RequestTimeout`.
  - Offer only `Sql.*` functions as tools; RAG retrieval is injected into the prompt, not exposed as a tool. Require a SQL function for recognized order-data questions; other requests use automatic tool selection.
  - Limit automatic invocation to 3 rounds. Log function names and argument names only, never argument values or rows.
  - Keep the system prompt and latest user message, then trim older history to the estimated `8192 - MaxOutputTokens - 512` prompt budget. Bind `Rag:TopK` so retrieved context can be tuned.
  - SQL repository commands use Dapper `CommandDefinition`, a 15-second timeout and caller cancellation; bound user-facing searches to 20 rows.
- **Current platform state:** Modernization Stages 0-4 are complete for the POC; M.5(c) awaits the real SQL schema. The app uses the GA OpenAI connector against Ollama `/v1` with `qwen3:8b`, reasoning disabled and bounded SQL function calling enabled. No prerelease connector package remains.

---

## 5. Definition of Done (every change set)

Applies from Platform Modernization Stage 0 onward (`development-plan.md`, POC Delivery).

- **Scope:** one plan stage, or a coherent group of its steps, per branch and pull request. The PR description lists the step ids (for example `U.1-U.4`) and any deviation from the plan.
- **Build:** 0 errors and no new warnings compared with the recorded baseline.
- **Tests:** new behaviour has unit tests. Integration tests carry `[Trait("Category", "Integration")]` and must never pass silently: a missing service is a skip, or a failure when `LOCALRAG_REQUIRE_INTEGRATION=1`. Stage gates run the integration tests against real Qdrant and Ollama.
- **CI:** the build workflow is green (from U.10 onward).
- **Commits:** commit locally at the end of every stage or phase, after its verification gate passes (agreed 2026-11-20). The message names the stage and step ids. Pushing to the remote happens only on request.
- **Progress checkpoint:** update [`progress-tracker.md`](./progress-tracker.md) at the end of each work session with completed, pending and blocked work plus the next step, so work can resume without reconstructing chat history.
- **Packages:** versions only in `Directory.Packages.props`, lock files regenerated in the same PR, no prerelease packages.
- **Configuration and secrets:** new settings have defaults in `appsettings.json`, matching entries in `docker-compose.yml`, and options validation; secrets come only from environment variables, `.env` files that are not committed, or Docker secrets.
- **Documentation:** in the same PR, mark the steps done in `development-plan.md` with a short status note, update the progress tracker, and update `solution-design.md` or this file when a design decision or convention changed.
