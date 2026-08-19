# LocalRag � Project Guidelines & Conventions

> **Scope of this document**: Coding conventions, per-project responsibilities, and standards for the LocalRag solution. See [`solution-design.md`](./solution-design.md) for architecture and rationale.

---

## 1. Coding Conventions & Standards

- Target framework: **.NET 8** (LTS) unless stated otherwise.
- Use **nullable reference types** enabled across all projects.
- Use **dependency injection** for all services (Ollama client, Qdrant client, SQL repositories) � no static singletons except configuration options.
- SQL access: **parameterized queries only**, no string concatenation of user input. Read-only DB login for SQL Server 2012 connections.
- Prefer **async/await** end-to-end (`Async` suffix on I/O-bound methods).
- Each project should expose an `IServiceCollection` extension method (e.g., `AddRagPlugin(...)`) for clean DI registration from `LocalRag.Web`/`LocalRag.Ingestion.Worker`.
- Citations returned to the UI must include: source type (`SqlRow` / `Document` / `Url`), a human-readable label, and a resolvable reference (row id, doc chunk id, or URL).
- Keep secrets (connection strings, API keys) out of source � use `appsettings.Development.json` (gitignored) or environment variables / Docker secrets.

---

## 2. Project Responsibilities

### LocalRag.Web
- Chat UI, citation rendering, admin page for system instructions (persisted, not hardcoded).
- Depends on: `LocalRag.Orchestration`, `LocalRag.Shared`.

### LocalRag.Orchestration
- Owns `Kernel` construction, Ollama connector registration, plugin registration, prompt/system-instruction injection.
- Depends on: `LocalRag.Shared`, `LocalRag.Plugins.Rag`, `LocalRag.Plugins.Sql`.

### LocalRag.Plugins.Rag
- `SearchKnowledgeBase`-style SK function; calls `LocalRag.Data.VectorStore`; builds `Citation` objects.
- Depends on: `LocalRag.Data.VectorStore`, `LocalRag.Shared`.

### LocalRag.Plugins.Sql
- Specific named functions (e.g., `GetOrderById`, `SearchInvoicesByDate`) � **never** free-form SQL generation.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Shared`.

### LocalRag.Ingestion.Worker
- Polls SQL Change Tracking + URL sources, extracts/parses/chunks/embeds, upserts to Qdrant, tracks state in SQLite.
- Depends on: `LocalRag.Data.Sql`, `LocalRag.Data.VectorStore`, `LocalRag.Documents.Parsing`, `LocalRag.SyncState`, `LocalRag.Shared`.

### LocalRag.Data.Sql
- Repository layer; Change Tracking queries (`CHANGETABLE(CHANGES ...)`); VARBINARY BLOB extraction.
- Depends on: `LocalRag.Shared`.

### LocalRag.Data.VectorStore
- Qdrant collection management, upsert, filtered similarity search.
- Depends on: `LocalRag.Shared`.

### LocalRag.Documents.Parsing
- PdfPig (PDF, with Tesseract OCR fallback for scanned/image-only pages), DocumentFormat.OpenXml (Word), HtmlAgilityPack (URL/HTML), ClosedXML (Excel), CsvHelper (CSV), PDFtoImage (PDF page rasterization for OCR), token-aware chunker. Excel/CSV are rendered as Markdown tables for retrieval quality.
- Depends on: `LocalRag.Shared`.

### LocalRag.SyncState
- EF Core Sqlite or Dapper + `Microsoft.Data.Sqlite` for sync bookkeeping.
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
```

---

## 4. Key NuGet Packages by Project

| Project | Packages |
|---|---|
| `LocalRag.Orchestration` | `Microsoft.SemanticKernel`, `Microsoft.SemanticKernel.Connectors.Ollama` |
| `LocalRag.Data.VectorStore` | `Qdrant.Client` |
| `LocalRag.Documents.Parsing` | `PdfPig`, `DocumentFormat.OpenXml`, `HtmlAgilityPack`, `Tesseract`, `Tesseract.Data.English`, `ClosedXML`, `CsvHelper`, `PDFtoImage` |
| `LocalRag.Data.Sql` | `Dapper`, `Microsoft.Data.SqlClient` |
| `LocalRag.SyncState` | `Microsoft.EntityFrameworkCore.Sqlite` (or `Microsoft.Data.Sqlite` + Dapper) |
| `LocalRag.Ingestion.Worker` | `Microsoft.Extensions.Hosting` |
| `LocalRag.Web` | Blazor Server built-in (`Microsoft.AspNetCore.Components.Web`) |

**Note on package versions**: When adding a `PackageReference` that is also a transitive dependency of another package (e.g., `Microsoft.Extensions.DependencyInjection.Abstractions` via `Microsoft.SemanticKernel`), avoid pinning a version lower than what the transitive dependency requires � this causes `NU1605` package downgrade errors. Prefer omitting the explicit reference unless a specific version override is required.

- **Ollama connector is alpha-only**: `Microsoft.SemanticKernel.Connectors.Ollama` ships only `*-alpha` versions; it is pinned to `1.79.0-alpha` to match the resolved `Microsoft.SemanticKernel` `1.79.0`.
- **Microsoft.Extensions version skew**: `Microsoft.SemanticKernel` 1.79.0 pulls `Microsoft.Extensions.*` **10.x** (not 8.x). The `LocalRag.Orchestration` project therefore uses `10.*` for any explicit `Microsoft.Extensions` reference (e.g. `Microsoft.Extensions.Options.ConfigurationExtensions`). Other projects (e.g. `LocalRag.Data.VectorStore`) use `8.*` independently; NuGet unifies upward when both are referenced by a consumer (Phase 4+).
