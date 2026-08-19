# LocalRag � Solution Design

> **Scope of this document**: Full architecture, design rationale, project structure, and technology decisions for the LocalRag on-premises RAG platform. This is the primary design reference; `.github/copilot-instructions.md` links here and to the other docs in this folder.

---

## 1. Project Purpose

An **on-premises Retrieval-Augmented Generation (RAG)** system that lets users ask natural-language questions over:

1. A legacy **SQL Server 2012** database (~10GB, growing).
2. **PDF/Word files stored as VARBINARY BLOBs** in SQL tables.
3. **Files referenced by URL** in separate SQL tables (external file locations).

The system must respond via a web chat interface **with citations** back to source (SQL row, document, or URL), and must support **configurable system instructions** via an admin UI.

---

## 2. Hardware & Cost Constraints

- Must run **entirely on-premises**, no paid cloud APIs.
- Target hardware: **Intel Core Ultra 9** CPU, **Intel Arc GPU**, **32GB RAM**.
- LLM must be a **quantized (4-bit) local model** (e.g., Llama-3-8B-Instruct, Mistral-7B) served via **Ollama** (Intel GPU support via SYCL/oneAPI).
- Prefer **disk-backed** vector storage over pure in-memory to conserve RAM (SQL Server + LLM + OS already consume significant memory).
- Solution must be built from **free, open-source components** wherever possible.

---

## 3. Chosen Architecture

```mermaid
graph TB
    subgraph Client
        UI["Blazor Server Web UI<br/>(Chat + Citations + Admin: system instructions)"]
    end

    subgraph AppLayer["ASP.NET Core Host (rag-web container)"]
        SK["Semantic Kernel Orchestrator"]
        RAGPlugin["RAG Plugin<br/>vector search + citation builder"]
        SQLPlugin["Bounded SQL Tool Functions<br/>read-only, parameterized"]
    end

    subgraph IngestionSvc["Ingestion Worker (rag-ingestion container)"]
        CTReader["Change Tracking Reader"]
        UrlChecker["URL ETag/Hash Checker"]
        Parse["PdfPig / OpenXml / ClosedXML / CsvHelper Parsers<br/>+ Tesseract OCR fallback"]
        Chunk["Chunker + Embedder"]
        StateDb["SQLite Sync State<br/>(volume-mounted)"]
    end

    subgraph Infra["Docker Compose"]
        Ollama["Ollama container<br/>(chat + embedding models)"]
        Qdrant["Qdrant container<br/>(volume-mounted storage)"]
    end

    SQLServer["SQL Server 2012<br/>(existing, external, read-only login)"]

    UI --> SK
    SK --> RAGPlugin
    SK --> SQLPlugin
    RAGPlugin --> Qdrant
    RAGPlugin --> Ollama
    SQLPlugin --> SQLServer
    SQLPlugin --> Ollama

    CTReader --> SQLServer
    CTReader --> StateDb
    UrlChecker --> StateDb
    CTReader --> Parse --> Chunk --> Qdrant
    Chunk --> Ollama
```

### 3.1 Key Design Decisions & Rationale

| Decision | Rationale |
|---|---|
| **Semantic Kernel** for orchestration | Native .NET, first-class Ollama connector support, plugin model maps cleanly to RAG + SQL tools. |
| **Qdrant** over Milvus Lite / ChromaDB | Mature official **.NET client** (`Qdrant.Client`), disk-backed storage (RAM-friendly), Docker-friendly, supports metadata filtering + HNSW. Milvus Lite is Python-first; ChromaDB is RAM-heavy and caps ~1M vectors. |
| **Bounded/parameterized SQL functions**, not free-form Text-to-SQL | SQL Server 2012 has limited security surface; letting an LLM generate arbitrary SQL against production data is an unacceptable risk. Expose specific, reviewed, parameterized query functions as SK plugin functions instead. |
| **SQLite for ingestion sync state** | Lightweight, file-based, zero extra infrastructure � fits "cheapest possible" constraint. |
| **Separate Ingestion Worker container** | Keeps heavy parsing/embedding workload isolated from the web app's request/response cycle; avoids blocking chat latency. |
| **Blazor Server** for UI | .NET-native, real-time streaming of chat responses, no separate frontend framework/build pipeline needed. |
| **Ollama** for local model serving | Simplest path to Intel Arc GPU acceleration (SYCL/oneAPI) without paid APIs; exposes local REST API SK can consume. |

---

## 4. Request Flow (Chat Query)

```mermaid
sequenceDiagram
    participant User
    participant UI as Blazor UI
    participant SK as Semantic Kernel
    participant RAG as RAG Plugin
    participant SQL as SQL Plugin
    participant Qdrant
    participant Ollama

    User->>UI: Ask question
    UI->>SK: Invoke chat (system instructions + history)
    SK->>RAG: SearchKnowledgeBase(query)
    RAG->>Ollama: Generate embedding
    RAG->>Qdrant: Similarity search
    Qdrant-->>RAG: Top-k chunks + metadata
    SK->>SQL: (if needed) bounded query function
    SQL-->>SK: Structured result rows
    SK->>Ollama: Chat completion (context + citations)
    Ollama-->>SK: Answer
    SK-->>UI: Answer + Citation list
    UI-->>User: Rendered answer with citations
```

---

## 5. Ingestion Flow

```mermaid
sequenceDiagram
    participant Worker as Ingestion Worker
    participant SQLServer
    participant StateDb as SQLite Sync State
    participant Resolver as DocumentParserResolver
    participant Parser as PdfPig/OpenXml/ClosedXML/CsvHelper
    participant OCR as Tesseract OCR Engine
    participant Ollama
    participant Qdrant

    loop Poll interval
        Worker->>SQLServer: CHANGETABLE(CHANGES ...)
        SQLServer-->>Worker: Changed rows (BLOBs, URLs)
        Worker->>StateDb: Check last processed version/hash
        alt New/changed content
            Worker->>Resolver: Resolve parser by IngestionContentKind
            Resolver-->>Worker: Parser (Pdf/Word/Url/Excel/Csv/Image)
            Worker->>Parser: Extract text
            alt PDF page has no native text (scanned/image-only)
                Parser->>OCR: Rasterize page + OCR (English)
                OCR-->>Parser: OCR text + confidence
            end
            alt Standalone image (IngestionContentKind.Image)
                Parser->>OCR: OCR image bytes directly
                OCR-->>Parser: OCR text + confidence
            end
            Parser-->>Worker: Raw text (Excel/CSV rendered as Markdown tables)
            Worker->>Worker: Chunk text
            Worker->>Ollama: Generate embeddings
            Ollama-->>Worker: Vectors
            Worker->>Qdrant: Upsert vectors + metadata
            Worker->>StateDb: Update sync state
        end
    end
```

> **Note**: OCR (Tesseract, English-only) and Excel/CSV ingestion were added in Phase 6.1 (see `docs/02-development-plan-ocr-and-structured-formats.md`). Ingestion remains single-threaded/sequential; the OCR engine is registered as a singleton. Everything runs locally with no cloud OCR/document-intelligence dependency.

---

## 6. Solution / Project Structure

```
LocalRag.sln
??? src/
?   ??? LocalRag.Web                 (Blazor Server - Chat UI, Admin, Citations)
?   ??? LocalRag.Orchestration       (Semantic Kernel setup, plugin registration, system-instruction management)
?   ??? LocalRag.Plugins.Rag         (RAG plugin: vector search + citation builder)
?   ??? LocalRag.Plugins.Sql         (Bounded/read-only SQL tool functions)
?   ??? LocalRag.Ingestion.Worker    (BackgroundService: CT reader, URL checker, parser, chunker, embedder)
?   ??? LocalRag.Data.Sql            (SQL Server 2012 access - Dapper/ADO.NET, Change Tracking queries, BLOB extraction)
?   ??? LocalRag.Data.VectorStore    (Qdrant client abstraction: upsert, search, filtering)
?   ??? LocalRag.Documents.Parsing   (PdfPig / OpenXml / ClosedXML / CsvHelper parsers, Tesseract OCR engine, chunking logic)
?   ??? LocalRag.Shared              (DTOs, interfaces, options/config classes shared across projects)
?   ??? LocalRag.SyncState           (SQLite state tracking for ingestion sync � last row version, URL hash, timestamps)
??? tests/
?   ??? LocalRag.Plugins.Rag.Tests
?   ??? LocalRag.Plugins.Sql.Tests
?   ??? LocalRag.Documents.Parsing.Tests
?   ??? LocalRag.Ingestion.Worker.Tests
??? docker/
    ??? docker-compose.yml            (Ollama, Qdrant, rag-web, rag-ingestion)
    ??? Dockerfile.web
    ??? Dockerfile.ingestion
```

### 6.1 Project Responsibilities Quick Reference

- **LocalRag.Web** � Chat UI, citation rendering, admin page for system instructions (persisted, not hardcoded).
- **LocalRag.Orchestration** � Owns `Kernel` construction, Ollama connector registration, plugin registration, prompt/system-instruction injection.
- **LocalRag.Plugins.Rag** � `SearchKnowledgeBase`-style SK function; calls `LocalRag.Data.VectorStore`; builds `Citation` objects.
- **LocalRag.Plugins.Sql** � Specific named functions (e.g., `GetOrderById`, `SearchInvoicesByDate`) � **never** free-form SQL generation.
- **LocalRag.Ingestion.Worker** � Polls SQL Change Tracking + URL sources, extracts/parses/chunks/embeds, upserts to Qdrant, tracks state in SQLite.
- **LocalRag.Data.Sql** � Repository layer; Change Tracking queries (`CHANGETABLE(CHANGES ...)`); VARBINARY BLOB extraction.
- **LocalRag.Data.VectorStore** � Qdrant collection management, upsert, filtered similarity search.
- **LocalRag.Documents.Parsing** � PdfPig (PDF), DocumentFormat.OpenXml (Word), token-aware chunker.
- **LocalRag.SyncState** � EF Core Sqlite or Dapper + Microsoft.Data.Sqlite for sync bookkeeping.
- **LocalRag.Shared** � `ChatMessage`, `Citation`, `ChunkMetadata`, `SystemInstructionSettings`, `IOptions<T>` config classes.

Per-project conventions and detailed responsibilities are also tracked in [`project-guidelines.md`](./project-guidelines.md).

---

## 7. Key NuGet Packages

| Project | Packages |
|---|---|
| `LocalRag.Orchestration` | `Microsoft.SemanticKernel`, Ollama connector (official or community) |
| `LocalRag.Data.VectorStore` | `Qdrant.Client` |
| `LocalRag.Documents.Parsing` | `PdfPig`, `DocumentFormat.OpenXml`, `HtmlAgilityPack`, `Tesseract`, `Tesseract.Data.English`, `ClosedXML`, `CsvHelper`, `PDFtoImage` |
| `LocalRag.Data.Sql` | `Dapper`, `Microsoft.Data.SqlClient` |
| `LocalRag.SyncState` | `Microsoft.EntityFrameworkCore.Sqlite` (or `Microsoft.Data.Sqlite` + Dapper) |
| `LocalRag.Ingestion.Worker` | `Microsoft.Extensions.Hosting` |
| `LocalRag.Web` | Blazor Server built-in (`Microsoft.AspNetCore.Components.Web`) |

---

## 8. Open Questions / Assumptions Log

> Update this section as decisions are made or requirements change.

- [ ] Which quantized model to standardize on (Llama-3-8B-Instruct vs Mistral-7B) � **pending decision**.
- [ ] SK function-calling (SQL plugin routing, Phase 5) does not work with the Ollama connector (1.79.0-alpha) because it lacks native tool calling. To enable it, wire a function-calling-capable provider (e.g., SK's OpenAI-compatible connector against Ollama's `/v1` endpoint) � or wait for the Ollama connector to add tool support.
- [ ] Embedding model choice (must match Ollama-supported embedding models).
- [ ] Exact list of SQL tables/columns holding BLOB files and URL references � **needed for `LocalRag.Data.Sql` schema mapping**.
- [ ] Change Tracking must be enabled on relevant SQL Server 2012 tables � confirm DBA access to enable this.
- [ ] Authentication/authorization model for the Blazor Web UI � not yet defined (assume single-tenant/internal-only for now).
