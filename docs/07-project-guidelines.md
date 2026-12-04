# 07 - Project Guidelines

**Document 7 of 8** · Previous: [06 - Configuration Reference](./06-configuration-reference.md) · Next: [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md)

**Read this when:** you write, review or plan code for LocalRag. These rules
apply to every change. Architecture is described in
[02 - Solution Design](./02-solution-design.md); settings in
[06 - Configuration Reference](./06-configuration-reference.md).

---

## 1. Engineering rules

### 1.1 Platform and packages

- Target **.NET 10** (`net10.0`), set once in `Directory.Build.props` together
  with nullable reference types and implicit usings. CI builds with
  `CI=true`, which turns warnings into errors.
- Package versions live **only** in `Directory.Packages.props` (central package
  management) and are exact; never put `Version=` on a `PackageReference`. No
  prerelease packages.
- `Microsoft.Extensions.*`, EF Core and Data Protection stay on the 10.0.x patch
  line. `Microsoft.Data.SqlClient` stays on 5.2.x (SQL Server 2012 support).
  `Qdrant.Client`'s minor version matches the Qdrant server (1.20).
- Every project has a committed `packages.lock.json`; CI restores with
  `--locked-mode`. Regenerate lock files with the SDK pinned in `global.json`
  and commit them in the same change as the package change.

### 1.2 Code structure

- Every project exposes an `IServiceCollection` extension (`AddSqlRepository`,
  `AddVectorStore`, `AddSyncState`, `AddRagPlugin`, `AddSqlPlugin`,
  `AddOrchestration`, `AddIngestion`, ...). Hosts only call these.
- Use constructor injection. No static mutable state; options classes are
  bound with `IOptions<T>` and validated at startup.
- Keep project dependencies as in section 3. `LocalRag.Shared` depends on
  nothing; contracts used by several projects go there.
- Only comment code that needs clarification.

### 1.3 Asynchrony and limits

- I/O is `async` end to end, methods end in `Async`, and every call passes the
  `CancellationToken` (including Dapper through `CommandDefinition`).
- Everything is **bounded**: reads are paged (≤ 500 rows per page), batches
  have maximum sizes, prompts have a token budget, outbound calls have
  timeouts, response and file sizes are capped. Never load an unbounded result
  or all documents at once. Keep SQL `IN` lists far below 2,100 parameters.

### 1.4 SQL Server access

- Read-only logins only. **Parameterised queries only**; never concatenate
  values into SQL.
- Identifiers come from the live catalog or a strict validated pattern and are
  quoted with `SqlIdentifier`. Never accept SQL fragments (`WHERE`, joins,
  expressions) from configuration, the Admin page or the model.
- No free-form text-to-SQL. The model may only call named functions with typed
  parameters (`GetOrderById`, `SearchOrdersByCustomer`); user-facing searches
  return at most 20 rows.
- Resolve the connection string per connection through
  `ISqlConnectionStringProvider`; never read `Sql:ConnectionString` directly.
- Dapper maps positional records by column order: keep `SELECT` lists in
  constructor order.
- Format tool output with `CultureInfo.InvariantCulture`: dates as
  `yyyy-MM-dd`, amounts as plain numbers (`N2`). Never use a currency format;
  the database does not record the currency.

### 1.5 Models and orchestration

- Reach model servers only through the OpenAI-compatible `/v1` API configured
  under `Llm:Chat` and `Llm:Embedding`. No server-specific APIs.
- The web app and the worker must use the **same embedding model**; changing it
  requires `VectorStore:VectorSize`, `Rag:ScoreThreshold` re-calibration and an
  index reset.
- Retrieval results are injected into the prompt; only SQL functions are
  offered as tools; at most 3 automatic tool rounds.
- Set `ReasoningEffort` with the typed `ChatReasoningEffortLevel`, not a string.
- Log function names and argument names only, never argument values, rows,
  prompts or document text.

### 1.6 Ingestion

- Handlers are **idempotent**: deterministic point IDs plus replace semantics
  (stale chunks removed by version or replacement token). Processing the same
  work item twice must be safe.
- Respect the **index generation**: work runs inside the generation it
  captured (`IndexGenerationContext`); all ingestion state is generation-scoped.
- Classify failures: malformed or unsupported content, encrypted files, login
  pages and permanent HTTP errors are **permanent**; timeouts, network,
  model-server and database errors are **transient**. Map only library
  exceptions that mean malformed bytes to `Corrupt`.
- Detect formats from content; the content kind, file name and MIME type are
  hints. Never index empty extraction results; raise
  `DocumentExtractionException` with a reason.
- Files are fetched **by URL only** through `FileLinkResolver` and
  `FileDownloader`: never mount shares, never follow redirects automatically,
  never send credentials over plain HTTP, never put credentials in URLs, logs,
  payloads or citations. A login page or denied access is a failure, never
  content.
- Schema and collection creation happen only in `--init` or an index reset,
  never in the web app.
- Never log extracted document text; log formats, counts, durations and
  failure reasons.

### 1.7 State and secrets

- Nothing that must survive a restart, reconnect or a second instance is kept
  in process memory or on local disk: use PostgreSQL or Qdrant.
- Secrets never go into tracked files. Use `*PasswordFile` settings,
  environment variables, the git-ignored `.env`, Docker secrets or (for Admin
  input) Data Protection-encrypted settings.
- PostgreSQL advisory locks need stable sessions: use direct connections or
  session pooling.

### 1.8 User interface and languages

- Every element that shows user or document text uses `dir="auto"` and a
  `lang` from `ScriptLanguageDetector` (`en`, `ur`, `ar`).
- Use CSS logical properties (`margin-inline-start`, `text-align: start`).
- Fonts are bundled under `wwwroot/fonts`; no CDN.
- Language detection is a display hint and never an access decision.

### 1.9 Security scope

- Sign-in, roles, permissions and per-document access control are out of
  scope. Do not build features that assume them, and do not describe the
  application as access-controlled.
- Keep services private by default (loopback or Compose network) and keep the
  trusted-network warning in user-facing documentation.

---

## 2. Project responsibilities

| Project | Responsibility | Key types | Must not |
|---|---|---|---|
| `LocalRag.Web` | Blazor Server host: Chat (`/`, `/c/{id}`), Admin (`/admin`), uploaded-document download (`/documents/{id}`), health endpoints, telemetry, forwarded headers. | `Program`, `Chat.razor`, `Admin.razor`, `DownloadModel`, `LocalRagHealthChecks` | Migrate databases, create collections, call SQL Server except through registered services. |
| `LocalRag.Orchestration` | Chat flow: system prompt, retrieval call, history budget, SQL tool choice, streaming, citations; Semantic Kernel setup; chat admission; query-embedding cache; system instruction provider. | `ChatOrchestrator`, `KernelFactory`, `ChatAdmission`, `CachedQueryEmbeddingProvider`, `SyncStateSystemInstructionProvider` | Run retrieval as a model tool; log prompt or tool values. |
| `LocalRag.Plugins.Rag` | Embed the question, search Qdrant, build context and citations. | `RagPlugin`, `RagPluginOptions` | Access SQL Server. |
| `LocalRag.Plugins.Sql` | Kernel functions for order lookups; SQL citation collection. | `SqlPlugin`, `SqlCitationCollector` | Generate SQL; return unbounded results. |
| `LocalRag.Ingestion.Worker` | Worker host and roles; admin commands; detector; queue processor; pipelines (blob/text, URL, file link, SQL record, uploads); chunk embedding; file link resolution and download. | `IngestionBackgroundService`, `QueuedAllIngestionRunner`, `PendingCommandProcessor`, `IngestionDetectorRunner`, `IngestionQueueProcessor`, `*IngestionPipeline`, `ChunkEmbedder`, `FileLinkResolver`, `FileDownloader`, `InitializationCommand` | Use Semantic Kernel; mount file shares. |
| `LocalRag.Documents.Parsing` | Format detection, parsers, OCR, text chunking, extraction failures. | `DocumentFormatDetector`, `DocumentParserResolver`, `*DocumentParser`, `TesseractOcrEngine`, `TextChunker` | Access the network or databases. |
| `LocalRag.Data.Sql` | SQL Server repositories: change tracking, snapshots, rows, record reader, composite keys, schema catalog, order queries. | `SqlServerRepository`, `SqlSchemaCatalog`, `SqlRecordReader`, `SqlCompositeKeyRepository`, `SqlIdentifier` | Write to SQL Server. |
| `LocalRag.Data.VectorStore` | Qdrant collections per generation, upsert, search, delete. | `QdrantVectorStore`, `IVectorStore`, `VectorStoreOptions` | Decide what to index. |
| `LocalRag.SyncState` | PostgreSQL schema and migrations; stores for settings, commands, queue, sync state, uploads, conversations; advisory locks; Data Protection; legacy SQLite import. | `SyncStateDbContext`, `EfIngestionQueue`, `Ef*Store`, `Ef*Lock`, `DbIngestionSourceProvider`, `DbSqlConnectionStringProvider` | Reference Qdrant or SQL Server. |
| `LocalRag.Shared` | Cross-project contracts and options: chat messages, citations, chunk metadata, source mappings, LLM options, script detection, telemetry names. | `IngestionSourceMapping`, `ChunkMetadata`, `Citation`, `LlmProviderOptions`, `ScriptLanguageDetector`, `LocalRagTelemetry` | Depend on any other project. |

Test projects mirror the source projects (`tests/LocalRag.*.Tests`).

---

## 3. Project dependency graph

```mermaid
graph LR
    Web[LocalRag.Web] --> Orchestration[LocalRag.Orchestration]
    Web --> VectorStore[LocalRag.Data.VectorStore]
    Web --> SyncState[LocalRag.SyncState]
    Web --> Shared[LocalRag.Shared]

    Orchestration --> PluginsRag[LocalRag.Plugins.Rag]
    Orchestration --> PluginsSql[LocalRag.Plugins.Sql]
    Orchestration --> SyncState
    Orchestration --> Shared

    PluginsRag --> VectorStore
    PluginsRag --> Shared
    PluginsSql --> DataSql[LocalRag.Data.Sql]
    PluginsSql --> Shared

    Worker[LocalRag.Ingestion.Worker] --> DataSql
    Worker --> VectorStore
    Worker --> Parsing[LocalRag.Documents.Parsing]
    Worker --> SyncState
    Worker --> Shared

    DataSql --> Shared
    VectorStore --> Shared
    Parsing --> Shared
    SyncState --> Shared
```

Do not add references that create cycles or make `LocalRag.Shared` depend on
another project.

---

## 4. Packages by project

Versions are in `Directory.Packages.props`.

| Project | Packages |
|---|---|
| `LocalRag.Web` | OpenTelemetry (hosting, OTLP exporter, ASP.NET Core, HTTP, SqlClient instrumentation) |
| `LocalRag.Orchestration` | Microsoft.SemanticKernel 1.82 + Connectors.OpenAI, Microsoft.Extensions.Http(.Resilience), Microsoft.Extensions.Caching.Hybrid |
| `LocalRag.Plugins.Rag`, `LocalRag.Plugins.Sql` | Microsoft.SemanticKernel |
| `LocalRag.Ingestion.Worker` | ASP.NET Core framework (health endpoint), OpenTelemetry, Microsoft.Extensions.AI.OpenAI + OpenAI (embeddings), Microsoft.Extensions.Http.Resilience, Tesseract.Data.English |
| `LocalRag.Documents.Parsing` | PdfPig, DocumentFormat.OpenXml, ClosedXML, CsvHelper, HtmlAgilityPack, PDFtoImage + SkiaSharp, Tesseract |
| `LocalRag.Data.Sql` | Dapper, Microsoft.Data.SqlClient 5.2 |
| `LocalRag.Data.VectorStore` | Qdrant.Client 1.20 |
| `LocalRag.SyncState` | Npgsql.EntityFrameworkCore.PostgreSQL, Microsoft.EntityFrameworkCore.Design, Microsoft.AspNetCore.DataProtection(.EntityFrameworkCore), Microsoft.Extensions.Caching.Hybrid, Microsoft.EntityFrameworkCore.Sqlite (legacy import only) |
| Tests | xunit, xunit.runner.visualstudio, Xunit.SkippableFact, Microsoft.NET.Test.Sdk, Testcontainers.PostgreSql |

When adding a package that is also a transitive dependency, do not pin a lower
version than the transitive one (`NU1605`).

---

## 5. Testing conventions

- Framework: xUnit with `Xunit.SkippableFact`. One test project per source
  project.
- New behaviour gets unit tests. Use fakes for SQL Server, Qdrant and models in
  unit tests.
- **Integration tests** carry `[Trait("Category", "Integration")]` and must never
  pass silently: when a service is missing they **skip** (through
  `IntegrationGuard` or an equivalent check), or **fail** when
  `LOCALRAG_REQUIRE_INTEGRATION=1`.
- Manual quality evaluations carry `[Trait("Category", "ManualEvaluation")]` and
  run only when their `LOCALRAG_RUN_*` variable is set.
- PostgreSQL tests use Testcontainers (`postgres:17.6-alpine`); Docker is
  required even for the unit-test run of `LocalRag.SyncState.Tests`.
- Tests that create Qdrant collections delete them in `finally`.
- The scripts in `scripts/` have Pester tests in `scripts/tests/` (Pester 3/4
  syntax; run `Invoke-Pester -Script .\scripts\tests`). They run without Docker
  or Ollama; the `*.Integration.Tests.ps1` files skip unless their environment
  variables are set.
- Test data is self-made. Never commit customer documents or data.
- CI (`.github/workflows/build.yml`) runs a locked restore, a Release build
  with warnings as errors and `dotnet test --filter "Category!=Integration"`;
  Qdrant integration tests run only on manual dispatch.

---

## 6. Definition of done

A change is done when:

1. It builds with **0 errors and 0 warnings** in Release with `CI=true`, and
   the locked restore succeeds.
2. Unit tests pass; relevant integration tests were run (or the reason they
   could not run is recorded in document 08).
3. New settings have defaults in `appsettings.json`, Compose entries where the
   containers need them, validation, and a row in
   [06 - Configuration Reference](./06-configuration-reference.md).
4. Secrets stay out of tracked files.
5. Documentation is updated in the same change (section 8), including the task
   status in
   [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md).
6. Commits are local unless a push is requested; messages name the task ids
   they complete.

---

## 7. How-to recipes

### 7.1 Add a configuration setting

1. Add the property with a safe default to the options class (for example
   `IngestionOptions`), and validation (`IValidateOptions` or the constructor).
2. Add the key to `appsettings.json` of each host that reads it.
3. Add the environment variable to `docker/docker-compose.yml` if containers
   need a different value.
4. Document it in [06 - Configuration Reference](./06-configuration-reference.md).

### 7.2 Add a PostgreSQL migration

1. Change the entity and `SyncStateDbContext`. Add `IndexGeneration` to any new
   ingestion-state table and include it in the key.
2. Create the migration with the `dotnet-ef` tool 10.0.x (the design-time
   factory reads `LOCALRAG_STATE_DESIGN_CONNECTION`; no database is needed to
   add a migration):

   ```powershell
   dotnet ef migrations add <Name> --project .\src\LocalRag.SyncState
   ```

3. Apply it locally with the worker's `--init`.
4. If the table holds ingestion state, clear it in
   `EfSyncStateStore.ClearAllAsync`.
5. Add a PostgreSQL test and update [05 - Data Model](./05-data-model.md).

### 7.3 Support a new document format

1. Add the signature to `DocumentFormatDetector` and a value to
   `DocumentFormat`.
2. Implement `IDocumentParser`: `ExtractTextAsync` is required; also implement
   `ExtractSectionsAsync` when the format has pages or sheets (the default
   returns one section). Register it in
   `LocalRag.Documents.Parsing.ServiceCollectionExtensions`.
3. Route it in `DocumentParserResolver` (kind map and compatible formats) and
   map malformed-input exceptions to `Corrupt`.
4. If uploads should accept it, add the extension in `EfUploadedDocumentStore`.
5. Add tests with self-made fixtures and update
   [04 - Ingestion Design](./04-ingestion-design.md#6-extraction-chunking-and-embedding).

### 7.4 Add a content kind or ingestion pipeline

1. Add the value to `IngestionContentKind` (append; never renumber).
2. Add detection in `IngestionDetectorRunner` and processing in a pipeline;
   route it in `RoutedIngestionWorkItemProcessor`.
3. Use `ChunkEmbedder` with the mapping scope, a stable source key and a
   version; record status through `IDocumentIngestionStatusStore`.
4. Validate mapping fields in `IngestionOptionsValidator` and, if the Admin page
   offers it, in `Admin.razor`.
5. Add unit tests (fakes) and an integration test; update the docs.

### 7.5 Add a SQL tool

1. Add a bounded, parameterised method to `ISqlRepository` /
   `SqlServerRepository` (respect `Sql:OrderLookupSchema` if schema-specific).
2. Add a `[KernelFunction]` with a precise `[Description]` to `SqlPlugin`; add
   a `SqlRow` citation per returned row through `SqlCitationCollector`.
3. If questions of that type must use the tool, extend the required-tool rule
   in `ChatOrchestrator` and the SQL routing text in the system prompt.
4. Add unit tests and cases to the chat evaluation.

### 7.6 Add an Admin setting

1. Add a key to `AdminSettingKeys`; use `SetSecretAsync`/`GetSecretAsync` for
   secrets.
2. Decide whether it may be cached (30 s) or must bypass the cache
   (`CachedAdminSettingsStore`).
3. Add the UI to `Admin.razor`; if the worker must act on it, add a
   `PendingCommandType` and handle it in `PendingCommandProcessor`.
4. Document it in [05 - Data Model](./05-data-model.md#13-admin-settings-keys).

### 7.7 Change the chat or embedding model

1. Pull the model and, if it should be pinned, add its digest to
   `scripts/003-pull-models.ps1` and `.sh`.
2. Chat model: set `Llm:Chat:ModelId` (web) and run the chat evaluation.
3. Embedding model: set `Llm:Embedding:ModelId` in **both** hosts and
   `VectorStore:VectorSize`; run the embedding evaluation to choose
   `Rag:ScoreThreshold`; reset the index.

### 7.8 Add or change a script

1. Put it in `scripts/` (flat; assets next to a script go in a subfolder such as
   `scripts/adventureworks/`). Resolve the repository root with
   `Split-Path $PSScriptRoot -Parent` and reach Compose files, Dockerfiles and
   the git-ignored `docker/secrets` and `docker/.cache` through it; call sibling
   scripts through `$PSScriptRoot`.
2. Start the file name with the next free three-digit number (`014-name.ps1`).
   The number identifies the work: the `.ps1` and `.sh` versions of one work
   share it, and a Pester test file carries the number and name of its script
   (`014-name.Tests.ps1`). The numbers run 001, 002, 003 and so on without
   gaps ([Scripts Reference](./scripts.md#numbering)). When you rename a script,
   change every reference to it in the same change.
3. Add or extend a Pester test in `scripts/tests/` and run
   `Invoke-Pester -Script .\scripts\tests`. `script-paths.Tests.ps1` fails when a
   path a script builds, or a path named in a document or code comment, does
   not exist; when a script name has no number, a number is used twice or
   skipped; or when a script is named without its number.
4. Describe the script step by step in [Scripts Reference](./scripts.md) in the
   same change.

---

## 8. Documentation rules

- The documentation is a **numbered reading sequence** in `docs/`: a new
  developer reads 01 to 08 in order, from "what is it" to "what do I work on".
  Each topic has one owner document; link to it instead of copying:

  | # | Document | Owns |
  |---|---|---|
  | 01 | [01 - LocalRag Overview](./01-localrag-overview.md) | Problem, users, requirements and their status, scope, quality targets, end-user guide. |
  | 02 | [02 - Solution Design](./02-solution-design.md) | Architecture, key concepts, chat flow, administration, security, observability, deployment, limitations. |
  | 03 | [03 - Getting Started](./03-getting-started.md) | Setup, running, tests, common tasks, troubleshooting. |
  | 04 | [04 - Ingestion Design](./04-ingestion-design.md) | Worker roles, queue, pipelines, parsing, OCR, resets, failure handling. |
  | 05 | [05 - Data Model](./05-data-model.md) | PostgreSQL tables, admin settings, locks, migrations, Qdrant points, SQL Server queries. |
  | 06 | [06 - Configuration Reference](./06-configuration-reference.md) | Every setting, default, range and environment variable. |
  | 07 | [07 - Project Guidelines](./07-project-guidelines.md) | Engineering rules, responsibilities, testing, definition of done, recipes, workflow. |
  | 08 | [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md) | Current state, remaining tasks in order, blockers. |
- Describe the system as it **is**. Do not keep decision history, dates of
  decisions or superseded designs in the documents; git history keeps them.
  Dates are only used for status evidence in document 08.
- Diagrams use Mermaid.
- Prefer extending an existing document. Add a new one only when no existing
  document can own the topic; give it the number that fits the reading order,
  renumber the documents after it, and update every
  `Document N of 8 · Previous · Next` line, the list in the root `README.md`
  and `.github/copilot-instructions.md`.
- Update the documentation in the same change as the code.
- [Scripts Reference](./scripts.md) sits outside the numbered sequence: it owns
  what each script in `scripts/` does, step by step, and how to run it. Keep every
  script and every Pester test file named in it; `script-paths.Tests.ps1` checks
  this.

---

## 9. Workflow for a change

The same steps apply to developers and AI coding agents:

1. **Pick the task** from "Do next" in
   [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md).
2. **Read** [02 - Solution Design](./02-solution-design.md), this document, and
   the document that owns the area you change (04, 05 or 06).
3. **Implement** following section 1, inside the project that owns the
   behaviour (section 2), with tests (section 5).
4. **Verify** with the commands in
   [03 - Getting Started, section 7](./03-getting-started.md#7-run-the-tests) and
   the definition of done (section 6).
5. **Document** the change in the owning document and update the task status in
   document 08, in the same change.

Never add behaviour that depends on sign-in or roles, free-form SQL, secrets in
tracked files, or customer data in tests.

---

**Next:** [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md) - the current state and what to work on next.
