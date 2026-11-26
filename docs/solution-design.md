# LocalRag � Solution Design

> **Scope of this document**: Full architecture, design rationale, project structure, and technology decisions for the LocalRag on-premises RAG platform. For application usage, see the [user guide](./README.md). This is the primary design reference; `.github/copilot-instructions.md` links here and to the other docs in this folder.

> **Scope change (2026-11-25):** User roles, permissions, per-user SQL filtering and document ACL enforcement are no longer active requirements. Older role/ACL descriptions, dependency diagrams, and references below are historical and superseded, including section 8 and the ACL portions of section 5.3 and section 9. They are retained for context, not as implementation instructions. This does not change application behavior: the application is unauthenticated and unsuitable for protected or production data. Use the [progress tracker](./progress-tracker.md) for the current sequence. Connection authentication required by a legacy file server, parameterized SQL, credential handling and safe URL validation remain separate concerns.

---

## 1. Project Purpose

An **on-premises Retrieval-Augmented Generation (RAG)** system that lets users ask natural-language questions over:

1. A legacy **SQL Server 2012** database (~10GB, growing).
2. **PDF/Word files stored as VARBINARY BLOBs** in SQL tables.
3. **Files served by a legacy web application**, whose file paths are stored in SQL. A configured base URL is combined with each SQL path to retrieve the file over HTTP(S).
4. **Admin-uploaded important reference documents**, independent of SQL
   mappings. Admins can add multiple documents without a fixed limit on the
   total number. Examples include information-security and DPIA rules,
   government rules, company policies, regulations and constitutions.

The system must respond via a web chat interface **with citations** back to source (SQL row, document, or URL), and must support **configurable system instructions** via an admin UI.

Uploaded documents are stored in shared PostgreSQL state, independently of SQL
source mappings. The worker processes bounded batches, records failures for
retry, and re-indexes them after index resets or re-ingestion. Removal is
asynchronous and deletes the document's vectors and original; replacement is
performed by removal and a new upload. Citations identify the document and
available page/sheet, and link to the original. The important designation is
stored in chunk metadata and displayed in citation labels.

**Implementation status:** item 3 is partly delivered (2026-11-26). A `FileLink` mapping resolves the file path stored in a SQL column against a configured file source's base URL and downloads the file with `None`, `Basic` or header-token authentication. `SqlRecord` mappings combine selected scalar text columns, independently index selected file-link columns, store selected metadata fields, and render metadata-backed labels and embedding-only headers. Text columns still form one combined part; Windows/forms-login authentication and the shared extraction cache are not implemented yet. See the [implemented baseline](#30-implemented-baseline-source-reviewed-2026-11-25) and section 5.3.

---

## 2. Hardware & Cost Constraints

- Must run **entirely on-premises**, no paid cloud APIs.
- Target hardware: **Intel Core Ultra 9** CPU, **Intel Arc GPU**, **32GB RAM**.
- LLMs must be served by a local, GPU-capable model runtime. Standardized on **`qwen3:8b`** (Q4_K_M; see Open Questions and the Platform Modernization plan). All GPU-capable inference workloads (chat, embeddings and vision OCR) must use an available GPU; CPU execution is allowed only when no GPU is present. If a detected GPU cannot be initialized or exposed to the runtime, the app must report a startup/readiness failure rather than silently falling back to CPU.
- Prefer **disk-backed** vector storage over pure in-memory to conserve RAM (SQL Server + LLM + OS already consume significant memory).
- Solution must be built from **free, open-source components** wherever possible.
- **Scalability (2026-11-20):** the architecture must scale horizontally. Hardware and model capability are not constraints for the target design; the single-host setup above is the development and small-installation profile. See section 9.

---

## 3. Chosen Architecture

> **Status note (2026-11-25):** The diagram and decisions in section 3.1 describe the target design, not a fully implemented architecture. The implemented baseline and known gaps are recorded below. Treat requirements marked "PROPOSED" elsewhere in this document as roadmap items unless explicitly identified as implemented.

### 3.0 Implemented baseline (source-reviewed 2026-11-25)

The web chat obtains retrieved context directly through the chat orchestrator before model generation. It embeds the latest user query through the configured OpenAI-compatible embedding endpoint, searches Qdrant, and streams a response from the configured chat endpoint; optional bounded SQL functions are offered as model tools. PostgreSQL stores shared application state.

The worker's default `All` role runs admin commands, the detector and the queue processor each cycle through the PostgreSQL queue. It reads configured SQL BLOB mappings and full URLs, parses the supported content, chunks and embeds it, and writes points to Qdrant. URL ingestion is currently full-URL HTML handling, not path resolution or authenticated retrieval of linked PDFs/Word files. The implemented parser set includes PDF (native text with Tesseract OCR fallback), Word body paragraphs, HTML, Excel, CSV, and images. The Admin UI exposes only PDF BLOB, Word BLOB, and URL mapping choices.

Important current limitations: the SQL connection is configuration (`Sql:ConnectionString`, optional `Sql:PasswordFile`); an applied Admin connection overrides it after a reset. New scoped vector point IDs and deletion filters distinguish source mappings. Because nothing has been released, collections containing older point IDs are deleted and rebuilt rather than migrated. URL deletion and replacement are reconciled per row, but shared-URL edge cases remain (see the scale-out section). Authentication, authorization, and document-level ACL enforcement are absent. The SQL plugin's reviewed order functions default to AdventureWorks2022 and can explicitly target the AvelynPro play database; AvelynPro status-code meanings remain unknown. Generic ingestion is independent of these tools, and AvelynPro ingestion still needs its own isolated validation and index. Do not treat this proof of concept as safe for protected production content.

```mermaid
flowchart LR
    User --> Web["Blazor Server"]
    Web -->|"Upload important documents"| State["PostgreSQL shared state"]
    Web --> Orchestrator["Chat orchestrator"]
    Orchestrator --> Embed["OpenAI-compatible embedding endpoint"]
    Embed --> Qdrant["Qdrant vector search"]
    Qdrant --> Orchestrator
    Orchestrator --> Chat["OpenAI-compatible chat endpoint"]
    Chat --> Orchestrator
    Orchestrator -.->|"Optional bounded tool calls"| SqlPlugin["SQL plugin placeholders"]
    SqlPlugin --> SqlServer["SQL Server"]
    Worker["Ingestion worker, default All role"] --> SqlServer
    State -->|"Uploaded files"| Worker
    Worker --> Parser["PDF/Tesseract, Word, HTML, Excel, CSV, image parsers"]
    Parser --> Embed
    Worker --> Qdrant
    Worker --> State
```

### 3.1 Target architecture (not fully implemented)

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
        CTReader["Source-record reader<br/>(any table or view: text/HTML, file links, record fields)"]
        FileFetcher["Base URL + record file link<br/>authenticated download and change check"]
        Parse["Content detection + extraction<br/>PdfPig / OpenXml / ExcelDataReader / CsvHelper"]
        Chunk["Chunker + Embedder"]
    end

    subgraph Infra["Docker Compose"]
        Ollama["Ollama container<br/>(chat, embedding and vision OCR models)"]
        Qdrant["Qdrant container<br/>(volume-mounted storage)"]
        StateDb["PostgreSQL shared state<br/>(migrations and Data Protection keys)"]
        Tika["Apache Tika sidecar (PROPOSED, DF)<br/>OCR via Tesseract + legacy formats<br/>internal network only"]
    end

    SQLServer["SQL Server 2012<br/>(existing, external, read-only login)"]
    FileWebApp["Legacy web application / file servers<br/>(serve files over HTTP/S; files may sit on network drives)"]

    UI --> SK
    SK --> RAGPlugin
    SK --> SQLPlugin
    RAGPlugin --> Qdrant
    RAGPlugin --> Ollama
    SQLPlugin --> SQLServer
    SQLPlugin --> Ollama

    CTReader --> SQLServer
    CTReader --> StateDb
    CTReader -->|SQL file path| FileFetcher
    FileFetcher -->|HTTP/S with authorized identity| FileWebApp
    FileFetcher --> StateDb
    FileFetcher --> Parse
    CTReader -->|BLOB or text/HTML column| Parse
    Parse --> Chunk --> Qdrant
    Parse -->|scanned pages, images, .doc/.rtf| Tika
    Parse -->|handwritten or low-quality pages| Ollama
    Chunk --> Ollama
```

### 3.2 Target Design Decisions & Rationale

| Decision | Rationale |
|---|---|
| **Semantic Kernel** for orchestration | Native .NET; plugin model maps cleanly to RAG + SQL tools. It talks to Ollama through the **GA OpenAI connector** against Ollama's OpenAI-compatible `/v1` endpoint (replacing the alpha-only Ollama connector), and the same connector reaches hosted OpenAI-compatible providers (Phase 9). |
| **.NET 10 (LTS)** runtime | .NET 8 support ended 2026-11-10. .NET 10 and .NET 11 (STS) both end support on 2028-11-14, so the LTS release is preferred. |
| **`qwen3:8b`** chat model, thinking disabled | Q4_K_M digest `500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41`. At an 8K context it used about 6.7 GB resident and passed the CPU-only Gate 3 suite with production output/retrieval defaults (100% SQL routing; 11.1 s median). Thinking must be disabled per request (`reasoning_effort=none`), otherwise answers take over 100 s on CPU. |
| **Qdrant** over Milvus Lite / ChromaDB | Mature official **.NET client** (`Qdrant.Client`), disk-backed storage (RAM-friendly), Docker-friendly, supports metadata filtering + HNSW. Milvus Lite is Python-first; ChromaDB is RAM-heavy and caps ~1M vectors. |
| **Bounded/parameterized SQL functions**, not free-form Text-to-SQL | SQL Server 2012 has limited security surface; letting an LLM generate arbitrary SQL against production data is an unacceptable risk. Expose specific, reviewed, parameterized query functions as SK plugin functions instead. |
| **PostgreSQL for shared state** | EF Core migrations run from the one-shot init command; PostgreSQL stores sync state, admin settings, pending commands, per-document ingestion status, conversations and shared Data Protection keys. Conversation history expires after 90 days of inactivity. SQLite is retained only as a read-only legacy import format. |
| **Separate Ingestion Worker container** | Keeps heavy parsing/embedding workload isolated from the web app's request/response cycle; avoids blocking chat latency. |
| **Content-based format detection; managed .NET extractors for born-digital files; Apache Tika sidecar for OCR and legacy formats; vision-language model for handwriting** (PROPOSED, section 5.1) | Any file reached through a path column (text or scanned PDF, Word, Excel, CSV, images, handwriting) must end indexed or failed with a reason. Managed libraries keep page/sheet structure and avoid native code in the worker; Tika (Apache-2.0, Tesseract included) isolates OCR and native crashes in a stateless, horizontally scalable sidecar. Tesseract cannot read handwriting, so only handwritten or low-quality pages go to a vision-language model on the inference tier. |
| **One multilingual embedding model (`bge-m3`, decided 2026-11-26); normalization; right-to-left UI** (embedding implemented; normalization and RTL PROPOSED, section 5.2) | Content and questions are in English, Urdu and Arabic, including cross-language questions. A single multilingual model in one collection avoids a translation step. |
| **The SQL record is the unit of indexing; any table or column; files by URL** (PROPOSED, section 5.3) | Content can be in any table or column, and each file must stay linked to its record. Mappings are picked from the live catalog (no typed SQL), and every chunk carries the record's identity and selected fields, which are also embedded as a short header, so record details find file content. |
| **Blazor Server** for UI | .NET-native, real-time streaming of chat responses, no separate frontend framework/build pipeline needed. Scale-out needs sticky sessions plus persisted conversations (section 9.4). |
| **GPU-capable local model serving** | Use a pinned runtime/build that supports the target GPU (including Intel Arc on the development host) and exposes an OpenAI-compatible endpoint. The runtime must automatically use an available GPU for supported inference workloads; CPU-only operation is permitted only on a host without a GPU. In the scale-out design it is one interchangeable model server behind an OpenAI-compatible gateway (section 9.4). |

---

## 4. Request Flow (Chat Query, current)

```mermaid
sequenceDiagram
    participant User
    participant UI as Blazor UI
    participant Orchestrator as Chat Orchestrator
    participant Embed as Embedding Endpoint
    participant SQL as SQL Plugin
    participant Qdrant
    participant ChatModel as Chat Endpoint

    User->>UI: Ask question
    UI->>Orchestrator: Invoke chat (system instructions + history)
    Orchestrator->>Embed: Embed latest user query
    Embed-->>Orchestrator: Query vector
    Orchestrator->>Qdrant: Similarity search (top-k, Rag:ScoreThreshold)
    Qdrant-->>Orchestrator: Up to k chunks above the threshold + metadata
    Orchestrator->>ChatModel: /v1 chat completion (retrieved context + SQL tools if a SQL connection string is available)
    alt Model requests a bounded SQL tool
        ChatModel-->>Orchestrator: Tool-call request
        Orchestrator->>SQL: Invoke named SQL function
        SQL-->>Orchestrator: Structured result rows
        Orchestrator->>ChatModel: Continue with tool result
        ChatModel-->>Orchestrator: Answer stream
    else Order question answered without a tool call
        Note over Orchestrator: Draft held back and discarded (Ollama ignores tool_choice)
        Orchestrator->>ChatModel: Retry once: system reminder, temperature 0
        ChatModel-->>Orchestrator: Tool call or answer stream
    else No tool call needed
        ChatModel-->>Orchestrator: Answer stream
    end
    Orchestrator-->>UI: Answer + citations
    UI-->>User: Rendered answer with citations
```

---

## 5. Ingestion Flow

**Sources (confirmed 2026-11-20):** content can be in any table, view or column (section 5.3). SQL Server columns hold only text (HTML or plain text), which is cleaned and ingested directly from the column (planned, DF.19). All files (PDF, scans, Word, Excel, CSV, images) are downloaded by URL: the SQL record holds the details and a file link, and the application prepends a configured base URL. Files may physically sit on network drives or other servers, but the application never mounts shares. Content is in English, Urdu and Arabic (section 5.2).

For web-served files, configure a base URL for each file source and map the SQL table, key and file-path column. For example, base `https://legacy.example/files/` plus SQL path `reports/report.pdf` resolves to `https://legacy.example/files/reports/report.pdf`. The path is not a full external URL or a local filesystem path. The worker retrieves the actual file bytes from the legacy web application, rather than indexing the URL or an HTML login page, and extracts the downloaded file through the content-detecting extraction pipeline (section 5.1) before chunking and embedding it. Store the source row identity and a usable source reference in vector metadata for citations.

The worker runs independently of an interactive browser session. Protected files therefore require an explicitly configured, least-privilege service identity and an authentication mechanism supported by the legacy application; a user's browser login is not automatically available to the worker. Store credentials as secrets, never in URLs or citations. If access fails, the response is a login page, or the file type is unsupported, report the failure and do not mark the file successfully ingested.

Treat database paths as untrusted: validate and resolve them within the configured HTTP(S) base URL and allowed path prefix, rejecting absolute URLs, traversal and redirects outside the allowed destination. Apply bounded download sizes and timeouts. The current scope does not include user-specific filtering; do not index protected content.

SQL Change Tracking can detect row/path changes, but a file can change without its SQL row changing. Recheck web-served content on a schedule using server validators such as ETag or Last-Modified when available, or a content hash after download; reconcile removed or changed paths and stale vectors. Advance sync state only after successful processing and vector updates.

**Implementation status:** SQL text, HTML and XML columns are implemented (content kind `Text`, change tracking, markup stripped, `NULL`/empty values skipped; verified against AdventureWorks on 2026-11-26). `SqlRecord` mappings combine selected scalar text columns, can separately store selected scalar metadata (capped at 2 KiB serialized UTF-8 JSON), and can render metadata-backed citation labels and embedding-only headers without changing stored chunk text. The text columns still form one combined record part. A `SqlRecord` can also bind multiple file-link columns to configured sources, with independent file parts and state; the legacy single-column `FileLink` mapping remains supported. Links are validated, downloaded with checked redirects, size limits and `None`/`Basic`/`Header` authentication, and cited by file URL. Change tracking or full scans find record changes; due files are periodically rechecked and missing parts removed after the configured threshold. Metadata/header changes currently require redownload and re-extraction. The older `Url` content kind still reads full URLs from SQL as web pages. Windows/forms-login authentication and per-text-column replacement remain. See [Source Records and Web Files (RF)](./01-development-plan.md#source-records-and-web-files-rf---partly-implemented).

```mermaid
sequenceDiagram
    participant Worker as Ingestion Worker
    participant SQLServer
    participant Legacy as Legacy file-serving web app
    participant StateDb as PostgreSQL Shared State
    participant Parser as Extraction (detect + extract)
    participant Tika as Tika sidecar (OCR, legacy)
    participant Ollama
    participant Qdrant

    loop Poll interval
        Worker->>SQLServer: Read text/HTML column changes and mapped file paths
        SQLServer-->>Worker: Text values or row keys and file paths
        Worker->>StateDb: Check previous sync state
        alt Web-served file
            Worker->>Worker: Resolve and validate base URL + SQL path
            Worker->>Legacy: Authenticated HTTP/S request for file
            Legacy-->>Worker: File bytes and optional validators
            Worker->>Worker: Detect content change
        else SQL text / HTML column
            Worker->>Worker: Use column text (BLOB bytes for legacy mappings)
        end
        alt New or changed content
            Worker->>Parser: Extract(bytes, hints: content kind, file name, MIME)
            Parser->>Parser: Detect format from content, apply limits
            opt Weak PDF pages, images, embedded images, legacy formats
                Parser->>Tika: OCR or extract
                Tika-->>Parser: Text per page
            end
            opt Handwritten or low-quality OCR pages
                Parser->>Ollama: Vision OCR (transcribe page image)
                Ollama-->>Parser: Text per page
            end
            alt Text extracted
                Parser-->>Worker: Sections with page / sheet / row locators
                Worker->>Worker: Chunk per section
                Worker->>Ollama: Generate embeddings
                Ollama-->>Worker: Vectors
                Worker->>Qdrant: Replace source vectors and metadata
                Worker->>StateDb: Update sync state after success
            else Extraction failed
                Parser-->>Worker: Failure reason (Encrypted, Unsupported, OcrFailed, ...)
                Worker->>StateDb: Record failure and reason (retry only if transient)
            end
        end
    end
```

### 5.1 Document format coverage (PROPOSED; detection and failure reasons partly implemented)

**Implemented subset (2026-11-26):** content-based detection routes every BLOB and URL through `DocumentParserResolver.ExtractSectionsAsync`. Password-protected PDFs and Office files fail with `Encrypted`, malformed files with `Corrupt`, formats without a parser (for example legacy OLE2 `.doc`/`.xls`) with `UnsupportedDocumentFormatException`, and extraction or OCR that yields no letters or digits with `NoExtractableText`; the stored error starts with the reason. All of these are permanent (dead-lettered after one attempt, not retried). On `NoExtractableText` the source's earlier chunks are deleted, and a URL's content hash is recorded so an empty page is not refetched until it changes or is due again. Parsers return sections: one per PDF page (flagged when OCR'd) and one per Excel sheet; chunks never cross a section, and each chunk's label carries its locator (`…, page 4 (OCR)`, `…, sheet 'Q1'`). The locator lives in the label only, so no payload fields or re-index were needed. `TooLarge`, `Timeout`, `OcrFailed`, `EngineUnavailable`, row ranges, Word headings and the structured `ExtractedDocument` contract remain proposed.

**Requirement (2026-11-20):** the target system ingests any document reached through a file path (the legacy web application, PA16), a URL or a legacy BLOB column: text-layer PDF, image-based (scanned) PDF, Word, Excel and CSV, plus plain text, images, handwriting and common legacy formats, in English, Urdu and Arabic. Text and HTML stored directly in SQL columns are ingested as well. This is not the current source capability; see the implementation status in section 3.0. Plan: [Document Format Coverage (DF)](./01-development-plan.md#document-format-coverage-df---proposed).

**Principles:**
- **Every file ends indexed or failed with a reason.** Empty extraction is a failure (`NoExtractableText`), never a silent success. Reasons are `Encrypted`, `Corrupt`, `Unsupported`, `TooLarge`, `Timeout`, `NoExtractableText`, `OcrFailed` and `EngineUnavailable`; each is permanent or transient, which drives retries.
- **Detect by content, not by configuration.** Magic bytes plus ZIP/OLE2 inspection decide the format. The mapping's `ContentKind`, file name and MIME type are hints only; a new `FileBlob` content kind means "auto-detect".
- **Native first, OCR only where needed; the vision model only for handwriting.** Born-digital files are extracted in-process with managed libraries. PDFs are checked **per page**, and only pages without a usable text layer are OCR'd with Tesseract (`eng+urd+ara`). Pages expected to be handwritten, or where Tesseract quality is low, go to a vision-language model (VLM) on the inference tier, and their citations are labelled "(handwriting)".
- **Keep structure for citations.** Extraction returns sections with page, sheet, row-range and heading locators. Chunks never span two pages or sheets, and labels read for example `Contract 123, page 4 (OCR)` or `Prices.xlsx, sheet 'Q1', rows 2-41`.
- **Bounded and isolated.** Size, page, row and time limits plus a zip-bomb guard run before parsing. OCR and legacy parsing run in the Apache Tika sidecar (internal network only, no egress, memory-limited), so a crash there never takes down the worker.
- **Honest limits.** Handwriting accuracy, especially for Urdu and Arabic, is measured on real samples rather than guaranteed, and the vision model can invent text, so its output is cross-checked and flagged (`LowQualityOcr`). Corrupt files are reported (`Corrupt`); password-protected files are not expected but would fail with `Encrypted`. Spreadsheets are indexed for lookups; aggregations stay with SQL functions.

```mermaid
flowchart TD
    In["File bytes + hints<br/>(content kind, file name, MIME)"] --> Lim{"Limits OK?<br/>size, zip-bomb guard"}
    Lim -->|no| FTL["Failed: TooLarge / Corrupt"]
    Lim -->|yes| Det{"Detect format<br/>from content"}
    Det -->|"%PDF-"| Pdf["PdfPig per page"]
    Pdf --> Weak{"Weak pages?<br/>few chars or garbage"}
    Weak -->|none| Sec["Sections with<br/>page / sheet / row locators"]
    Weak -->|some or all| OcrP["Tika OCR of weak pages<br/>eng+urd+ara, merge by page number"]
    OcrP --> HW{"Handwriting expected<br/>or low OCR quality?"}
    HW -->|no| Sec
    HW -->|yes| Vlm["Vision-language model OCR<br/>(handwriting)"]
    Vlm --> Sec
    Det -->|"ZIP: word/"| Docx["OpenXml: body, tables,<br/>headers, footers, notes, text boxes"]
    Docx -->|text sparse| OcrI["Tika OCR of<br/>embedded images"]
    Docx --> Sec
    OcrI --> Sec
    Det -->|"ZIP: xl/ or OLE2 .xls"| Xls["ExcelDataReader<br/>sheets, header rows, row groups"]
    Xls --> Sec
    Det -->|"decodable text"| Csv["CsvHelper or plain text<br/>BOM / UTF-8 / fallback encoding"]
    Csv --> Sec
    Det -->|"JPEG / PNG / TIFF / BMP"| Img["Tika OCR"]
    Img --> Sec
    Det -->|"OLE2 .doc, RTF, ODT, PPTX"| Leg["Tika text extraction<br/>(allow-list)"]
    Leg --> Sec
    Det -->|"encrypted"| FEnc["Failed: Encrypted"]
    Det -->|"anything else"| FUn["Failed: Unsupported<br/>(MIME type recorded)"]
    Sec --> Q{"Any usable text?"}
    Q -->|no| FNo["Failed: NoExtractableText / OcrFailed"]
    Q -->|yes| Chunk["Chunk per section<br/>embed, upsert with locators"]
```

| Format | Extractor | Locator |
|---|---|---|
| PDF, text layer | PdfPig (in-process) | Page |
| PDF, scanned or mixed | PdfPig + Tika/Tesseract OCR (`eng+urd+ara`) for weak pages | Page, "(OCR)" |
| Handwritten pages (scans or images) | Vision-language model (`qwen3-vl` family) | Page, "(handwriting)" |
| Word `.docx`/`.docm` | OpenXml (in-process), OCR of embedded images when sparse | Heading |
| Word `.doc`, RTF, ODT, PPTX | Tika (best effort) | None / slide |
| Excel `.xlsx`/`.xlsm`/`.xlsb`/`.xls` | ExcelDataReader (in-process) | Sheet + rows |
| CSV / TSV / text | CsvHelper / direct (in-process) | Rows |
| Images (JPEG, PNG, TIFF, BMP) | Tika/Tesseract OCR | Page (TIFF frame) |
| HTML | HtmlAgilityPack (existing) | None |
| SQL text / HTML column, any table or view | Read as text; HTML (including entity-encoded HTML) stripped with HtmlAgilityPack; RTF via Tika | Record + column |

**Scale:** OCR is the only expensive step (roughly 1-3 s per page per core). Tika is stateless and scales with replicas; in the scale-out design the processors route OCR work through a separate lane with its own concurrency limit (section 9.4), and section 9.6 holds the capacity estimate. Handwriting OCR runs on a vision model pool in the inference tier at lower priority than chat (section 9.3).

### 5.2 Languages: English, Urdu, Arabic (PARTLY IMPLEMENTED)

**Requirement (2026-11-20):** documents and questions are in English, Urdu and Arabic, and a question in one language may need a document in another. The multilingual embedding model, answer-language prompt, right-to-left chat UI, and a bilingual chat-evaluation set are implemented (2026-11-26); normalization, token-based chunking, language tags, multilingual OCR and Urdu/Arabic answer quality remain open. Plan: [Multilingual (ML)](./01-development-plan.md#multilingual-ml---english-urdu-arabic---proposed).

- **Embedding - DECIDED for the POC (2026-11-26): `bge-m3`** (1024 dimensions, F16, MIT; digest pinned by the model pull scripts). One multilingual model for all languages in one collection, with no translation step. The ML.0 evaluation on a self-made 30-document, 60-question set gave `bge-m3` recall@5 = 1.00 and MRR = 1.00 for English, Urdu, Arabic and all cross-language directions; `qwen3-embedding:0.6b` also reached recall@5 = 1.00 but cross-language MRR 0.90, and `nomic-embed-text` failed cross-language retrieval (recall@5 = 0.03). `bge-m3` also used the fewest tokens per word for Urdu (1.32) and Arabic (1.92) and was fastest on the dev CPU. It needs no query or document prefix. An existing collection with a different vector size now fails fast instead of being mixed. Real documents and questions must re-confirm the choice before production; changing it later means a full re-index.
- **Normalization:** Unicode NFKC and removal of tatweel and zero-width characters (keeping the zero-width non-joiner) at ingestion and query time. Letter variants (ی/ي, ک/ك, ہ/ه) and Arabic-Indic digits are folded only for keyword matching; stored text and citations stay as in the source.
- **Chunking by tokens, not words:** Urdu and Arabic produce more tokens per word, so chunk size is budgeted in estimated tokens to stay within the section 9.6 assumptions and the embedding model's input limit.
- **Language tag:** each chunk records `en`, `ur`, `ar` or `mixed` for diagnostics and optional filtering; it is never used for authorization.
- **Answers (prompt and evaluation implemented 2026-11-26):** the system prompt asks the model to answer in the question's language and quote sources in their own language, and, when nothing is retrieved, not to answer from general knowledge or invent sources. The 24-case `qwen3:8b` chat evaluation passes routing, citation, refusal and script checks in English, Urdu and Arabic. Manual review still finds awkward Urdu and mixed-script Arabic place names; this small synthetic set does not establish answer quality for real users (see ML.6).
- **Relevance threshold (implemented 2026-11-26):** passages scoring below `Rag:ScoreThreshold` (0.45 for `bge-m3` cosine) are dropped by Qdrant, so a question with no related document (for example an order lookup answered by SQL) no longer cites unrelated passages. The value was calibrated so every same- and cross-language target in the ML.0 set is kept (lowest 0.469) while order-number questions (at most 0.412) are rejected; it is model-specific and is re-checked by the embedding evaluation (SR.8).
- **UI (implemented 2026-11-26 for the chat page):** right-to-left rendering with `dir="auto"` per message, input and citation, `<bdi>` isolation for citation labels, a `lang` attribute from a script detector (Urdu-only letters distinguish Urdu from Arabic), and locally bundled Noto Nastaliq Urdu and Noto Naskh Arabic fonts (SIL OFL, no CDN) with taller Urdu line height.
- **OCR (PROPOSED):** Tesseract `eng+urd+ara`; Urdu Nastaliq scans are a known weak spot and escalate to the vision model (section 5.1). The current engine is English-only.

### 5.3 Source records: any table, text columns and linked files (PARTLY IMPLEMENTED)

**Requirement (2026-11-20):**
- Content can be in any table and column, and the names are not known in advance.
- Text and HTML columns are indexed with the HTML stripped.
- Files are downloaded by URL: a configured base URL plus the file link in the SQL record. The files may sit on network drives or any server.
- Each file stays linked to its SQL record in the vector store.

**Clarification (2026-11-26):** After a user configures a SQL Server connection,
they should be able to select a whole table or individual columns; ingestion
must construct its own bounded queries from those selections without code
tailored to a particular schema. Whole-table selection must identify supported
columns and explicitly report unsupported types or missing keys rather than
silently omit them. The system validates and quotes catalog identifiers and
parameterizes values; it does not execute free-form SQL generated by an LLM.
This generic ingestion requirement is separate from the named order-lookup
tools, which use explicitly selected, schema-specific live queries.
The Admin page can browse visible SQL Server tables and their columns, including
types, primary-key membership and change-tracking status. A user can select
multiple columns or all columns and stage one record mapping per table. A
confirmed rebuild clears the selected collection, queue and checkpoints before
activating the selection; a staged connection is validated before the same
reset and clears the selection. Cooperative workers sharing one state database
use PostgreSQL advisory locks to coordinate resets and active ingestion. Each
worker run captures a persisted index generation, and Qdrant reads and writes
are routed to that generation's collection. A reset creates a new collection
and atomically advances the active generation, so writes from work that began
under the old generation cannot appear in the rebuilt index even if its lock
session is lost. Sync state is generation-scoped as well. Keep all workers on
the updated version and use one `All` worker for Admin connection/selection
changes; publishing staged settings is separate from the generation switch, so
concurrent command publication is not yet a supported operating mode.
Supported single and composite primary keys identify rows; otherwise full
scans use a content hash, coalescing identical selected rows and storing their
selected values in PostgreSQL. Tables without change tracking and views use
full scans. Unsupported selected types are rejected explicitly. SQL Server is
the only supported database engine today.

Plan: [Source Records and Web Files (RF)](./01-development-plan.md#source-records-and-web-files-rf---partly-implemented).

**Implemented (2026-11-26):** a paged table/view and column catalog browser, selected scalar columns combined into one `SqlRecord` text part, separate metadata and embedding-only headers, independent file-link parts, supported composite keys, and hash-based full scans for tables without change tracking or a suitable primary key and for views. Reset, connection and selection changes advance a persisted index generation; generation-scoped Qdrant collections fence late writes from earlier work, and sync state is generation-scoped. For file links: link resolution, the base-URL and allowed-host checks, checked redirects, login-page detection, `None`/`Basic`/`Header` authentication, per-record chunks carrying the file's URL (citations open the file), part-scoped link-change, delete and missing-file rules, and conditional rechecks. **Not yet:** independent text-column parts, Windows and forms login, and the shared extraction cache (a file linked from several records is downloaded once per record). Staged configuration publication still uses the documented single-`All`-worker procedure. Selected binary values are represented as hex, not extracted as files; selected values and records have explicit size limits.

The chunk embedder accepts an optional header for embedding only. The vector
store supports part-scoped IDs and deletes and up to 2 KiB of record metadata
(serialized UTF-8 JSON). Existing ingestion pipelines do not yet supply these
fields, render record headers, or process multi-part records.

```mermaid
flowchart LR
    subgraph SQL["SQL Server (any table or view, chosen from the catalog)"]
        Row["Row<br/>key, metadata columns,<br/>text/HTML columns, file link"]
    end
    Row -->|text/HTML column| Clean["Sniff + strip HTML<br/>normalize"]
    Row -->|file link| Res["Resolve link<br/>strip prefix, fix slashes, encode,<br/>base URL + allowed host check"]
    Res --> Dl["Authenticated download<br/>(None / Windows / Basic / Header)"]
    Dl -->|login page, 401/403, 404| Fail["Part failed with reason<br/>(record still indexed)"]
    Dl --> Cache["Extracted-text cache<br/>(by content hash)"]
    Cache --> Ext["DF extraction<br/>(PDF, OCR, Word, Excel, CSV, handwriting)"]
    Clean --> Chunk
    Ext --> Chunk["Chunks per part"]
    Row -->|metadata columns| Hdr["Record header + record payload<br/>(label, selected fields, record URL)"]
    Hdr --> Chunk
    Chunk --> Q[("Qdrant points<br/>source_key = mapping + row key<br/>part_key = text:col / file:col<br/>record fields, file name, page, ACL")]
```

- **Any table or column, safely.** The admin picks tables, views and columns from the live SQL catalog. Names are validated against the catalog and quoted, and no free-form SQL or `WHERE` clause can be entered; a filtered or joined source is a view created by the DBA. Tables without change tracking and views currently use full scans with row hashes.
- **One record, several parts.** A row becomes one source record whose parts are its text/HTML columns and its linked files. Every chunk carries `source_key` (mapping plus row key) and `part_key`, so a change to one column, a new file link or a deleted row updates exactly the affected points.
- **Linking file and record.** Selected record columns are stored in each chunk's payload and rendered into a short header that is embedded with the chunk (not stored in the chunk text). A question about a case number or title therefore finds content inside the record's files. Citations show the record label, the file name and the page, and link to the file and the record in the legacy application, where the user's own login applies.
- **Files by URL only.** Links are normalized (configured prefixes such as `\\fileserver\docs\` removed, backslashes turned into slashes, each segment URL-encoded once, so Urdu and Arabic file names work), joined to the file source's base URL, and must stay under that base URL and an allowed host. Redirects are checked, and a login page is detected and reported, never indexed. Several file sources (servers) can be configured.
- **Shared files.** A file linked from several records is downloaded and extracted once (content-hash cache) but indexed for each record, so each keeps its own context and access rules.
- **Authentication** is configured per file source: none, Windows (Negotiate/NTLM service account), Basic, an API-key/token header, or forms login as a last resort. The mechanism is still to be confirmed (development-plan PA18; RF.0 probes it).

---

## 6. Solution / Project Structure

```
LocalRag.sln
??? src/
?   ??? LocalRag.Web                 (Blazor Server - Chat UI, Admin, Citations)
?   ??? LocalRag.Orchestration       (Semantic Kernel setup, plugin registration, system-instruction management)
?   ??? LocalRag.Plugins.Rag         (RAG plugin: vector search + citation builder)
?   ??? LocalRag.Plugins.Sql         (Bounded/read-only SQL tool functions)
?   ??? LocalRag.Ingestion.Worker    (BackgroundService: SQL reader, web file fetcher, parser, chunker, embedder)
?   ??? LocalRag.Data.Sql            (SQL Server 2012 access - Change Tracking, BLOB and file-path retrieval)
?   ??? LocalRag.Data.VectorStore    (Qdrant client abstraction: upsert, search, filtering)
?   ??? LocalRag.Documents.Parsing   (format detection, PdfPig / OpenXml / ExcelDataReader / CsvHelper extractors, Tika client, chunking logic)
?   ??? LocalRag.Shared              (DTOs, interfaces, options/config classes shared across projects)
?   ??? LocalRag.SyncState           (PostgreSQL shared state, EF migrations, Data Protection keys)
??? tests/
?   ??? LocalRag.Plugins.Rag.Tests
?   ??? LocalRag.Plugins.Sql.Tests
?   ??? LocalRag.Documents.Parsing.Tests
?   ??? LocalRag.Ingestion.Worker.Tests
??? docker/
    ??? docker-compose.yml            (Ollama, Qdrant, rag-init, rag-web, rag-ingestion; Tika after DF)
    ??? Dockerfile.web
    ??? Dockerfile.ingestion
```

### 6.1 Project Responsibilities Quick Reference

> **Current baseline overrides:** The rows below that say "planned" describe target work, not the current implementation. Current worker, SQL-repository, and parser behavior is summarized in section 3.0; that section is authoritative if older project notes elsewhere in this document disagree.

- **LocalRag.Web** � Chat UI, citation rendering, admin page for system instructions (persisted, not hardcoded).
- **LocalRag.Orchestration** � Owns `Kernel` construction, OpenAI-compatible connector registration (Ollama `/v1`), plugin registration, prompt/system-instruction injection.
- **LocalRag.Plugins.Rag** � `SearchKnowledgeBase`-style SK function; calls `LocalRag.Data.VectorStore`; builds `Citation` objects.
- **LocalRag.Plugins.Sql** � Specific named functions (e.g., `GetOrderById`, `SearchInvoicesByDate`) � **never** free-form SQL generation.
- **LocalRag.Ingestion.Worker** � Polls SQL BLOBs, text columns and file-link columns; file links are resolved against a configured file source's base URL and downloaded, then files are parsed, chunked and embedded, Qdrant is updated, and sync state is tracked in PostgreSQL.
- **LocalRag.Data.Sql** � Repository layer; Change Tracking queries (`CHANGETABLE(CHANGES ...)`); VARBINARY BLOB extraction and mapped file-path retrieval.
- **LocalRag.Data.VectorStore** � Qdrant collection management, upsert, filtered similarity search.
- **LocalRag.Documents.Parsing** � PdfPig (PDF), DocumentFormat.OpenXml (Word), HtmlAgilityPack (HTML), token-aware chunker today. After DF (section 5.1): content-based format detection, a structured extraction contract with page/sheet/row locators and failure reasons, ExcelDataReader (Excel), CsvHelper (CSV/TSV), and a Tika HTTP client for OCR and legacy formats.
- **LocalRag.SyncState** � PostgreSQL shared state with EF migrations and database-backed Data Protection keys. SQLite is used only by the one-time legacy-state importer.
- **LocalRag.Shared** � `ChatMessage`, `Citation`, `ChunkMetadata`, `SystemInstructionSettings`, `IOptions<T>` config classes.

Per-project conventions and detailed responsibilities are also tracked in [`project-guidelines.md`](./project-guidelines.md).

---

## 7. Key NuGet Packages

| Project | Packages |
|---|---|
| `LocalRag.Orchestration` | `Microsoft.SemanticKernel`, `Microsoft.SemanticKernel.Connectors.OpenAI` (used against Ollama `/v1`; replaces the removed alpha Ollama connector) |
| `LocalRag.Data.VectorStore` | `Qdrant.Client` |
| `LocalRag.Documents.Parsing` | Current: `PdfPig`, `DocumentFormat.OpenXml`, `HtmlAgilityPack`, `Tesseract`, `PDFtoImage`, `ClosedXML`, and `CsvHelper`. The OCR fallback is local and English-only; Apache Tika is not deployed. |
| `LocalRag.Data.Sql` | `Dapper`, `Microsoft.Data.SqlClient` |
| `LocalRag.SyncState` | PostgreSQL via `Npgsql.EntityFrameworkCore.PostgreSQL` and EF migrations; SQLite provider remains only for legacy import |
| `LocalRag.Ingestion.Worker` | `Microsoft.Extensions.Hosting` |
| `LocalRag.Web` | Blazor Server built-in (`Microsoft.AspNetCore.Components.Web`) |

---

## 8. Security - Authentication and Role-Based Access (PROPOSED)

> **Historical, superseded (2026-11-25):** This former proposal is outside the current project scope and is not an implementation plan. The application currently has **no authentication or authorization**: `/admin` is open, and every chat user can retrieve every indexed chunk. Keep it on a trusted network and do not load protected or production data.

### 8.1 Why RAG needs more than page-level roles

In a RAG application, the model can only reveal what is placed in its prompt. Access control therefore has to be enforced **before** content reaches the LLM:

- in the vector search (document chunks);
- in the SQL functions (structured rows).

Instructions such as "don't show HR documents to non-HR users" in the system prompt are **not** a security control. Prompt injection, through the user's question or through text inside indexed documents, can override them. The worker reads with a privileged service identity, so without data-level filtering its access would silently become every chat user's access.

Access control is built in four layers:

| Layer | Question answered | Mechanism |
|---|---|---|
| 1. Authentication | Who is the user? | Organizational identity provider; no local passwords. |
| 2. Functional roles (RBAC) | Which screens and actions can they use? | App roles mapped from directory groups; ASP.NET Core authorization policies. |
| 3. Data authorization | Which documents and rows can they see? | ACL payload on every vector chunk, enforced as a Qdrant pre-filter. User-scoped predicates in the bounded SQL functions. |
| 4. Platform hardening | Can anyone bypass layers 1-3? | Qdrant and Ollama are not reachable from the network; PostgreSQL is internal-only; secrets protected; TLS; audit log. |

### 8.2 Authentication

- **Recommended: OpenID Connect** (`Microsoft.AspNetCore.Authentication.OpenIdConnect` with a cookie session) against the organization's identity provider:
  - Active Directory through AD FS;
  - Microsoft Entra ID, if the organization is hybrid;
  - Keycloak federating Active Directory, if neither is available.

  OIDC works the same in Linux containers and behind a reverse proxy.
- **Alternative: Windows Integrated Authentication** (`Negotiate`/Kerberos). It gives seamless sign-in on domain PCs, but in Linux containers it needs a service principal, a keytab and Kerberos configuration. It is a better fit if the web app is hosted on Windows/IIS.
- **Not recommended:** authenticating against the legacy web app's own user/password tables. This would mean handling passwords in a new system. The legacy app's role and permission **data** can still be used for authorization (8.4).
- Blazor Server specifics:
  - Authentication happens at the HTTP level before the circuit starts.
  - Set a fallback policy of `RequireAuthenticatedUser` (the whole app, including the Blazor hub, requires sign-in), and use `AuthorizeRouteView` with cascading authentication state.
  - Re-validate the session periodically with `RevalidatingServerAuthenticationStateProvider`, so a disabled account or removed group ends long-lived circuits.

### 8.3 Functional roles

| App role | Can | Typical source group |
|---|---|---|
| `LocalRag.User` | Use chat; see answers and citations limited to their data permissions. | `GG-LocalRag-Users` |
| `LocalRag.Admin` | Everything in `/admin`: system instruction, source mappings, connection strings, reset vector store, re-ingest. Admin rights do **not** bypass data ACLs in chat. | `GG-LocalRag-Admins` |
| `LocalRag.Auditor` (optional) | Read-only access to the audit log and ingestion status. | `GG-LocalRag-Auditors` |

- Map directory groups to app roles in configuration (`Authorization:RoleMappings`) through an `IClaimsTransformation`, so the group names are not hard-coded.
- Define named policies (`ChatUser`, `Admin`, `Auditor`). Apply them to pages with `[Authorize(Policy = ...)]`, **and** check them again in the admin services (settings store writes, pending-command creation) as defence in depth.
- If the admin role needs splitting later, the natural split is `ContentAdmin` (instructions, mappings) versus `SystemAdmin` (connection strings, reset).

### 8.4 Data authorization (security trimming)

**Documents and web-served files (vector store)**

- **At ingestion**, each chunk gets an `acl` payload field: a keyword array of the access-group identifiers allowed to read the source (for example `["HR", "Managers"]`). An optional `classification` field (for example `Public`, `Internal`, `Confidential`) supports later policy decisions such as which content may go to a hosted LLM in Phase 9.
- **Where ACLs come from**: each `IngestionSourceMapping` gets an ACL rule, using one of:
  - (a) a column on the source row holding the group or groups;
  - (b) a reviewed, parameterized lookup against the legacy permission tables by row key;
  - (c) a fixed ACL for the whole source.

  The source system (the legacy application's permission model) stays the system of record. LocalRag does not maintain its own copy of who can see which document.
- **Default deny**: a chunk whose ACL cannot be resolved is not indexed as visible; it is reported in the ingestion status. An empty ACL never means "everyone". Public content must be labelled explicitly (for example `["AllStaff"]`).
- **At query time**:
  - `ChatOrchestrator` builds a server-side `UserSecurityContext` (user id plus access groups from claims), never from chat text.
  - `RagPlugin` passes it to `IVectorStore.SearchAsync` as a filter: Qdrant `must` / `MatchAny(acl, userGroups)`, with a keyword payload index on `acl`.
  - Because this is a **pre-filter**, the top-K results are chosen only from permitted chunks. Post-filtering would leak nothing, but it would return fewer or empty results.
- **Permission changes**:
  - The worker stores a hash of each source's ACL in SyncState. When the ACL changes, it updates the payload in place (Qdrant `SetPayload` filtered by `source_key`); no re-embedding is needed.
  - Changes are detected through Change Tracking on the permission tables, plus a nightly full ACL reconciliation.
  - **Revocation latency** is one poll interval (5 minutes by default). Document it as the service level, and offer an admin "re-sync permissions now" command.
- **Citations**: only filtered chunks can produce citations. Citation links to the legacy app are checked again by that app's own authentication when clicked.

**Structured data (SQL plugin)**

- SQL Server 2012 has **no Row-Level Security** (introduced in SQL Server 2016), so scoping must be enforced in bounded repository functions before protected data is exposed. The POC `Orders` functions are placeholders; the real schema and user-scope predicates remain prerequisites before production use.
- Each function receives the `UserSecurityContext` from a server-side accessor, using the same `AsyncLocal` pattern as `SqlCitationCollector`. The context is **never** a `[KernelFunction]` parameter the model can set. The function applies mandatory scope predicates, for example `WHERE OrderId = @Id AND RegionId IN @AllowedRegions`.
- Only `Sql.*` functions are offered, and only while a SQL connection string is available (configured, or saved on the Admin page when nothing is configured). Recognized order-data requests require a SQL tool call; other requests use automatic selection. Because Ollama ignores `tool_choice`, the orchestrator verifies the requirement itself: text is held back until a tool call is observed, and an answer produced without one is discarded and retried once with a system reminder at temperature 0 (if the retry also skips the tool, its answer is returned and a warning is logged). SQL citations are collected in a per-turn `AsyncLocal` scope; because the streaming orchestrator resumes on its consumer's execution context after each `yield`, it re-attaches that scope before every model stream step, so a citation is never lost when text precedes the tool call. The auto-invocation filter stops after three rounds and audits function/argument names only. This POC behavior does not replace the planned per-role function policy.

**Other leakage paths**

- Chat history is per user (Blazor circuit); if it is ever persisted, it is keyed and authorized by user id.
- No cross-user answer or semantic cache.
- Logs record chunk ids and citations, not retrieved text.

### 8.5 Platform hardening (prevent bypass)

- Qdrant and Ollama have no authentication by default, and `docker-compose.yml` currently **publishes 6333, 6334 and 11434 on the host**. Anyone who can reach the host can read every chunk directly and bypass all ACLs. Therefore:
  - remove the host port mappings, or bind them to `127.0.0.1` for local debugging;
  - keep these services on the internal compose network;
  - enable a Qdrant API key (`QDRANT__SERVICE__API_KEY`; `VectorStoreOptions.ApiKey` is already supported).
- Terminate TLS at a reverse proxy; set forwarded headers and secure, `SameSite` cookies; resolve the current HTTPS-redirect inconsistency.
- PostgreSQL stores encrypted connection strings and the shared Data Protection key ring. The legacy `sync_data` volume is mounted read-only only by the opt-in migration service.
- Use least-privilege SQL logins: ingestion (read source tables and permission tables) and web (`SELECT` only on the tables exposed to the SQL plugin).

### 8.6 Audit

- Log every chat turn: user id, timestamp, retrieved chunk ids, citations, tool calls with argument names, and the result count. Store prompts minimally; set a retention period.
- Log every admin change and command with the user id. Add a `ModifiedBy` column to `AdminSetting` and `PendingCommand`.

```mermaid
sequenceDiagram
    participant U as User browser
    participant IdP as Identity provider (AD FS / Entra / Keycloak)
    participant W as LocalRag.Web
    participant CO as ChatOrchestrator
    participant Q as Qdrant (internal only)
    participant S as SqlPlugin (bounded)
    participant L as Ollama (internal only)

    U->>W: open app
    W-->>U: redirect to sign-in (OIDC)
    U->>IdP: authenticate
    IdP-->>W: id token (user, groups)
    W->>W: claims transformation: groups -> app roles + access groups
    U->>W: chat question (Blazor circuit, policy ChatUser)
    W->>CO: history + UserSecurityContext (server-side)
    CO->>Q: vector search with filter acl MatchAny(user access groups)
    Q-->>CO: only permitted chunks
    CO->>L: prompt (permitted context only, role-filtered tools)
    L-->>CO: tool call
    CO->>S: function + UserSecurityContext (not model-supplied)
    S-->>CO: user-scoped rows
    CO->>L: tool results
    L-->>CO: answer
    CO-->>W: answer + citations (permitted sources only)
    W->>W: audit log (user, chunk ids, tool calls)
```

```mermaid
flowchart LR
    subgraph Source["Source of truth"]
        LegacyPerm["Legacy permission tables<br/>(SQL Server 2012)"]
        Rows["Document / path rows"]
    end
    Worker["Ingestion worker<br/>(service identity)"]
    Sync["SyncState<br/>ACL hash per source"]
    Qd["Qdrant chunk payload<br/>acl[], classification"]

    Rows --> Worker
    LegacyPerm -->|ACL rule per mapping| Worker
    Worker -->|embed + upsert with acl| Qd
    Worker -->|ACL changed: SetPayload, no re-embed| Qd
    Worker --> Sync
```

---

## 9. Scalability Architecture (PROPOSED)

> Requirement (2026-11-20): the architecture must scale horizontally. For the target design, hardware capacity and model capability are **not** treated as constraints. Any model reached through an OpenAI-compatible endpoint is acceptable, whether local or frontier.
>
> **Decided targets (2026-11-20):**
> - 1,000 peak concurrent users.
> - 3 s response time, interpreted as p95 time to first streamed token (section 9.6).
> - About 200,000 documents.
> - 1% daily change (about 2,000 documents per day).
>
> **Decided platform:**
> - Phase 1 is Docker (Compose) only; phase 2 is on-premises Kubernetes (section 9.7).
> - The state database is PostgreSQL.
> - A readable secondary or reporting copy of SQL Server 2012 is available.
>
> The deployment stays on-premises with open-source components (section 2).

### 9.1 Principles

1. **Each tier scales independently.** Web, inference, retrieval and ingestion each have their own scale unit and scaling signal.
2. **Stateless compute, state in purpose-built stores.** Nothing that must survive a request, reconnect or node loss lives in process memory or on a node-local disk.
3. **Inference is the bottleneck.** It costs orders of magnitude more per request than everything else. The application never calls a model server directly; it goes through an OpenAI-compatible gateway with admission control, which decision D2 (OpenAI-compatible connector) already enables.
4. **Ingestion is event-driven and idempotent.** Change detection is separate from processing, work is distributed through a durable queue, and reprocessing a message is always safe.
5. **Everything is bounded.** Every read, batch, prompt, queue prefetch and outbound call has a size, concurrency and time limit.
6. **Observable by default.** Traces, metrics and health endpoints provide the autoscaling and capacity signals.

### 9.2 Current architecture - scale assessment

The current design is a correct single-node design. These are the issues that stop it scaling, ordered by tier. Items marked **(defect)** are also correctness bugs at today's size.

| # | Tier | Issue | Evidence | Impact at scale |
|---|---|---|---|---|
| 1 | Web | Conversation history is persisted in PostgreSQL and can be loaded by `/c/{id}`; all unauthenticated sessions currently share a placeholder user ID. Prompt budgeting is already bounded in the orchestrator. | `Pages/Chat.razor`, `IConversationStore` | Reconnect and replica recovery work, but the placeholder identity does not provide user isolation; authentication remains a production blocker. |
| 2 | Web | Streaming and bounded per-replica admission are implemented, but two-replica proxy behavior has not yet been exercised end to end. | `ChatOrchestrator.StreamResponseAsync`, `IChatAdmission`, Caddy | Proxy/Docker DNS and sticky-session behavior still need a controlled multi-replica validation; per-replica limits do not provide a cluster-wide quota. |
| 3 | Web | `EnsureCollectionAsync().GetAwaiter().GetResult()` runs at startup on every replica. | `Startup.Configure` | Startup races between replicas, startup is blocked when Qdrant is slow, and schema ownership is unclear. |
| 4 | State | Shared admin settings, sync state, pending commands and Data Protection keys use PostgreSQL. | `AddSyncState`, EF migrations, Compose PostgreSQL (`SS.1-SS.6`) | Multi-node access is supported; a single PostgreSQL instance remains a phase-1 availability dependency, with backups and standby configuration still pending. |
| 5 | Inference | One Ollama instance. Embeddings are called in two provider-specific ways: native `/api/embed` and the SK Ollama generator. | `OllamaTextEmbedder`, `AddOrchestration` | Requests can't be pooled, routed or metered across replicas, and Ollama has low concurrency per instance. Two code paths also risk embedding drift. |
| 6 | Ingestion | All roles now use the PostgreSQL queue: `All` mode runs admin commands, then the leader-elected detector, then the queue processor each cycle; `Detector` and `Processor` roles scale separately. | `QueuedAllIngestionRunner`, `IngestionDetectorRunner`, `IngestionQueueProcessor` (SI.1-SI.4) | Queue fencing does not protect Qdrant side effects, and losing the advisory lock mid-processing is not yet detected (SI.8). Admin commands run only in `All` mode, so at least one `All` replica is required for them. |
| 7 | Ingestion | **(defect)** All changed BLOBs are fetched in one `IN @Keys` query. | `SqlServerRepository.GetBlobRowsAsync` | Fails above 2,100 keys (SQL Server's parameter limit). Memory equals the total size of every changed BLOB, so the initial 10 GB load will not complete. |
| 8 | Ingestion | **(defect)** The table watermark is advanced only after every document in the batch succeeds. | `BlobIngestionPipeline.RunAsync` | One unparseable document blocks the whole table forever, and every retry reprocesses the entire batch. |
| 9 | Ingestion | **(defect)** No delete or replace semantics: deleted rows (`SYS_CHANGE_OPERATION = 'D'`) are ignored, and a shorter new version of a document leaves its old higher-numbered chunks behind. | `BlobIngestionPipeline`, `ChunkEmbedder` | Stale chunks produce wrong answers and, once ACLs exist, permission leaks. |
| 10 | Ingestion | **(defect)** `CHANGE_TRACKING_MIN_VALID_VERSION` is not checked, and there is no initial snapshot mode. | `GetChangedRowsAsync` | If the worker is down longer than the change-tracking retention period, changes are silently lost. |
| 11 | Ingestion | The URL pipeline downloads every file on every cycle to compare hashes. | `UrlIngestionPipeline.RunAsync` | Traffic grows as O(all files) every 5 minutes, putting continuous load on the legacy web app. |
| 12 | Ingestion | Each document's chunks are embedded in one unbounded request. | `OllamaTextEmbedder.EmbedAsync` | Large documents cause timeouts and memory spikes. |
| 13 | Retrieval | Single-node Qdrant, no payload indexes, a fixed collection, and a vector size fixed per deployment (configurable, default 1024 for `bge-m3`; an existing collection with a different size now fails fast) with no re-index path. Reset deletes the live collection. | `QdrantVectorStore`, compose | ACL and source filters degrade as the corpus grows, there is no high availability, and changing the embedding model requires downtime. |
| 14 | Source | The SQL plugin queries the production SQL Server 2012 OLTP database for every tool call, with no command timeout, row cap or cancellation (Dapper is called without `CommandDefinition`). | `SqlServerRepository` | Chat load becomes production database load, and long queries hold connections after the user has gone. |
| 15 | Cross-cutting | No health checks, OpenTelemetry, resilience policies or capacity metrics. | all hosts | There are no autoscaling signals and failures are hard to diagnose. |

**What already scales and stays:**
- The layered project boundaries and the `IVectorStore`, `ISqlRepository` and `ISystemInstructionProvider` abstractions.
- Deterministic point IDs (idempotent upserts).
- Bounded SQL functions.
- The OpenAI-compatible connector (D2).
- The ACL payload filter design (section 8.4), which scales with a payload index.

### 9.3 Target architecture

```mermaid
graph TB
    Users["Users (browser)"] --> LB["Reverse proxy / load balancer<br/>TLS, WebSockets, sticky sessions"]
    LB --> Web["LocalRag.Web x N<br/>Blazor Server UI + orchestrator<br/>no durable state in process"]

    subgraph StateTier["Shared state (HA)"]
        PG[("PostgreSQL<br/>conversations, admin settings, sync state,<br/>document status, audit, DP keys,<br/>ingestion work queue")]
        Cache["HybridCache<br/>in-process"]
    end

    subgraph RetrievalTier["Retrieval tier"]
        QD[("Qdrant cluster<br/>sharded + replicated, payload indexes,<br/>alias per index version")]
        RR["Reranker (optional)"]
    end

    subgraph InferenceTier["Inference tier (OpenAI-compatible)"]
        GW["LLM gateway<br/>routing, admission control, quotas,<br/>retries, token metering"]
        ChatPool["Chat model pool x N<br/>(local or frontier)"]
        EmbPool["Embedding model pool x N"]
        VisPool["Vision OCR model pool<br/>(handwriting, low priority)"]
    end

    subgraph IngestionTier["Ingestion tier"]
        Det["Change detector x 1 (leased)<br/>CT pages, URL validators"]
        Proc["Ingestion processors x N<br/>scaled on pending work items<br/>(Fast and OCR lanes)"]
        Tika["Extraction / OCR pool x N<br/>Apache Tika + Tesseract, stateless"]
    end

    SQL[("SQL Server 2012<br/>primary (change tracking, BLOBs)")]
    SQLRO[("Readable secondary or<br/>reporting copy (chat SQL functions)")]
    Legacy["Legacy web app (files)"]
    OTel["OpenTelemetry collector<br/>traces, metrics, logs"]

    Web --> PG
    Web --> Cache
    Web --> QD
    Web --> RR
    Web --> GW
    Web -->|bounded, user-scoped SQL functions| SQLRO
    GW --> ChatPool
    GW --> EmbPool
    GW --> VisPool
    Det --> SQL
    Det -->|watermark + work items in one transaction| PG
    PG -->|claim work items: FOR UPDATE SKIP LOCKED| Proc
    Proc --> SQL
    Proc --> Legacy
    Proc --> GW
    Proc --> QD
    Proc --> PG
    Proc -->|OCR, legacy formats| Tika
    Web -.-> OTel
    Det -.-> OTel
    Proc -.-> OTel
```

### 9.4 Tier design

**Web tier (`LocalRag.Web`, N replicas)**
- **Conversations are persisted** in PostgreSQL (`Conversation` and `ConversationMessage` tables keyed by user ID) and loaded at `/c/{id}`. The web host removes conversations after 90 days of inactivity. Until AU authentication is implemented, all sessions use the same placeholder user ID; this is not user isolation and is not suitable for protected content. Conversation tables are not yet connected to the audit log (section 8.6).
- **Token-budgeted prompts:** system instruction + retrieved context + the most recent messages that fit the model's context budget. Older turns are dropped or summarized and are never silently truncated by the server.
- **Streaming:** `GetStreamingChatMessageContentsAsync` renders tokens at most every 50 ms, then appends citations at completion. A Stop action or circuit disposal cancels the turn's linked `CancellationToken`, freeing inference capacity.
- **Admission control:**
  - Per-user rate limit (10 turns/minute) and per-replica concurrency limit (2 active turns, 8 queued), using `System.Threading.RateLimiting`. ASP.NET Core's HTTP rate-limiting middleware does not see Blazor Server circuit events.
  - The UI shows a queued state while waiting and a busy/rate-limit message when admission is rejected.
- **SignalR scale-out:** Caddy dynamically discovers web replicas and uses a sticky cookie; each replica retains at most 1,000 disconnected circuits for up to 3 minutes.
  - Global quotas are enforced at the LLM gateway.
- **Blazor Server specifics:**
  - The load balancer must support WebSockets with sticky sessions.
  - The Data Protection key ring is shared through the database (`PersistKeysToDbContext`) so all replicas can read antiforgery tokens and protected secrets.
  - Circuit retention limits are set explicitly.
  - No SignalR backplane is needed, because nothing broadcasts across circuits.
- **Startup does no schema work:** creating Qdrant collections and running EF migrations move to an init job that runs once per deployment.
- **Option, not required now:** the orchestration library is already separate, so a stateless `LocalRag.Api` (HTTP + server-sent events) can be extracted cheaply when a second client appears (Teams bot, mobile app, other systems). The Blazor UI would then call it as a backend-for-frontend.

**Inference tier**
- Chat and embedding calls use separately configured OpenAI-compatible `/v1` endpoints, models, API keys and timeouts (`Llm:Chat:*` and `Llm:Embedding:*`) so they scale independently. Ollama remains an OpenAI-compatible development backend; API keys belong in environment variables or secrets, not committed settings.
  - Web query embeddings and worker ingestion embeddings use `Microsoft.Extensions.AI` `IEmbeddingGenerator` against `/v1/embeddings`; the worker uses `Microsoft.Extensions.AI.OpenAI` and does not depend on Semantic Kernel. The previous native Ollama `/api/embed` path is removed. Legacy flat `Llm:*` and worker `Ingestion:OllamaEndpoint` / `Ingestion:EmbeddingModel` values remain temporary fallbacks; migrate deployments to nested settings.
- An **LLM gateway** sits in front of the model pools and handles:
  - load balancing;
  - per-user and per-deployment quotas;
  - retries and fallback between pools or providers;
  - token metering.

  Examples are an OpenAI-compatible proxy such as LiteLLM, or a thin YARP-based gateway.
- **Model servers are interchangeable behind the gateway:**
  - a GPU-capable local runtime for development and small installations;
  - a continuous-batching server (for example vLLM) for high concurrency;
  - a hosted frontier provider, subject to the data-residency decision in Phase 9.
- **GPU execution is mandatory when a GPU is available.** Chat, embedding and vision OCR workloads supported by the selected backend must use the GPU. CPU execution is allowed only on hosts without a GPU; a detected but unusable GPU must fail startup/readiness explicitly, never trigger silent CPU fallback.
- **Production chat and embedding pools use a continuous-batching server** (vLLM-class) on data-centre GPUs. The decided targets need about 200 concurrent sequences (section 9.6).
- **Thinking/reasoning is disabled at the serving layer**, through the server's default chat-template settings or a non-thinking instruct model. Correctness and latency therefore do not depend on a provider-specific request flag: the `reasoning_effort=none` flag in Stage 2 works for Ollama, but vLLM uses different parameters. The application's `ReasoningEffort` setting stays optional.
- **Prompt-prefix caching** on the model server is enabled. The system instruction is a shared prefix, so placing it first and keeping it stable reduces prefill time.
- Ingestion embeddings are batched. For repeated retrieval queries, orchestration uses a separate in-process `HybridCache`, keyed by endpoint, model and exact-query SHA-256 hashes. Entries expire after five minutes and the local serialized-entry size limit is 16 MiB; runtime overhead is additional. No distributed backend or ingestion cache is used. Cache entries are shared across users in the same process, can reveal repeated-query timing, and contain sensitive embeddings; hashes are not encryption. Cross-user timing isolation remains unverified, and AU/AC production security gates still apply. Replacing a model under the same name requires a restart or waiting for expiry to avoid stale query vectors.

**Retrieval tier (Qdrant)**
- **Distributed mode:** at least 3 nodes, `shard_number` sized to the corpus and `replication_factor` ≥ 2 for availability and read throughput.
- **Payload indexes:** initialization creates keyword indexes on `source_key`, `source_type`, `acl` and the existing string `source_version`. The `acl` index does not itself enforce access; ACL payloads and mandatory filters remain pending (section 8.4). A separate typed change-tracking version field and migration are needed before the planned integer index; URL versions can be hashes.
- **Memory:** Qdrant supports configurable on-disk vectors, optional int8 scalar quantization and HNSW tuning. The current defaults preserve the single-node, in-memory, unquantized POC; choose production values only after representative corpus and retrieval-quality measurements.
- **Embedding dimension validation:** the one-shot init command embeds a small probe with the configured ingestion embedding model and compares its actual vector length with `VectorStore:VectorSize` before database migrations or collection creation. A missing/unresponsive model or dimension mismatch fails initialization rather than creating an incompatible index. The model must be provisioned before deployment startup.
- **Versioned indexes:** the physical collection is named `localrag_{embeddingModel}_{n}`, and the application uses an **alias** (`localrag`). Changing the embedding model, chunking or vector size means building a new collection in the background and switching the alias atomically. There is no downtime, and "reset" no longer deletes the live index.
- **Retrieval quality at scale:** dense search uses Qdrant `QueryAsync`; precision can drop as the corpus grows. The planned design therefore adds:
  - hybrid search: dense + sparse/BM25 vectors fused with reciprocal rank fusion through `QueryAsync`;
  - an optional reranker (top 50 → top k);
  - a recorded evaluation set to measure each change.

**Ingestion tier**
- **Current implementation (SI.1-SI.4, partial):** PostgreSQL stores the queue; a PostgreSQL session advisory lock elects one detector. Blob mappings use paged SQL Server Change Tracking and snapshots, transactionally committing queued work and the final captured watermark; full snapshots are throttled. URL mappings enqueue due conditional-HTTP checks, and Processor supports URL upserts with conditional validators, source-version hash checks and response-size limits. PostgreSQL `UrlRowSyncState` associates each mapping row key with its current URL and content hash, so URL deletes, missing rows and URL changes remove the row's previous vectors when no other tracked row still uses that URL. URL detector row scans use bounded keyset pages. Known limitations: (1) while another row shares a URL, chunks labelled for the removed row remain; (2) a content-changed ingest for one row drops older-version chunks of other rows sharing that URL until they are reprocessed; (3) "URL used by another row" only sees rows that already have state; (4) there is no sweep for orphaned row state. Separate `Detector` and `Processor` roles are available. `All` mode (`QueuedAllIngestionRunner`) runs, in each cycle, pending admin commands, the detector (which returns early if another replica holds the lease) and the queue processor; the legacy inline pipeline has been removed.
- **Current vector identity:** Point IDs hash the deterministic mapping scope together with the chunk ID, and replacement/deletion filters include the scope, so equal row keys in different mappings do not overwrite or delete each other's points (verified by an isolated Qdrant regression test). Shared URL identities still have ownership ambiguity, and RF.7 still defines the future record/part identity model. Pre-release collections with older point IDs are deleted and rebuilt, not migrated.
- **Detector leadership:** Queue batches and watermark updates use the same PostgreSQL session that holds the advisory lock; the lease never reopens a lost connection. Connect directly to PostgreSQL or use session pooling, not transaction/statement pooling, which breaks session affinity. A test terminates that session, lets a successor commit newer work, and verifies the former lease cannot overwrite it. This is not a full process-crash or network-partition validation; cross-replica end-to-end testing remains pending. Mixing older unfenced detector versions with this implementation is unsafe during rollout.
- **Change detector (target: exactly one active instance):**
  - Before each cycle, checks `CHANGE_TRACKING_MIN_VALID_VERSION` and runs a full snapshot when the stored watermark is too old.
  - Reads `CHANGETABLE` in pages (key, version, operation).
  - Writes work items and the new watermark in **one PostgreSQL transaction**. A crash can therefore neither lose a change nor advance the watermark past unqueued work. No outbox relay or message broker is needed (section 9.6).
  - Change tracking is read from the **primary**. SQL Server does not support change tracking on AlwaysOn readable secondaries (verify on the installed version), and a reporting copy usually does not carry change-tracking data. Ingestion's load on the primary is small (about 2,000 documents per day) and capped; the initial full load is throttled and scheduled off-hours.
  - URL mappings scan configured `(key, URL)` rows in bounded keyset pages, queue only those due for revalidation, and cap queued checks per cycle. Source-row URL changes/deletions are reconciled through per-row URL state (not SQL Server Change Tracking). The target path detector uses change tracking on the path table plus conditional `GET` (`ETag` / `If-Modified-Since`), spreading content rechecks over a configurable window.
- **Processors (target: N replicas, scaled on the number and age of pending work items):**
  - The current processor claims bounded batches with fenced leases and `SKIP LOCKED` semantics, processes blob upserts/deletes and URL upserts/deletes, completes successful claims, retries transient failures with bounded exponential backoff, and dead-letters exhausted or classified permanent failures. Fencing protects queue state transitions only, not Qdrant or document-status side effects. An isolated PostgreSQL/Qdrant test demonstrates that an expired blob processor can overwrite a newer completed version and its status even though its own completion is rejected. Do not rely on queue completion as proof that vectors or status remain current. A claim check before a vector operation alone cannot fence an operation that finishes after lease loss; a complete design must cover in-flight writes, deletes and status as well as URL identity. URL deletes/missing rows are processed through per-row URL state. Crash recovery and cross-replica behavior remain for SI.8.
  - BLOBs are read from the primary by key; inserts and updates use replace-by-source semantics. The current parser failure taxonomy is incomplete until DF.1 introduces typed extraction failures; do not assume all permanent/transient extraction cases are classified correctly.
  - **OCR lane:** a work item that needs OCR moves to an `Ocr` lane with its own concurrency limit, so text documents are never queued behind slow OCR work. Permanent extraction failures (`Encrypted`, `Unsupported`, `Corrupt`, `TooLarge`) are recorded once and not retried.
  - Deletes remove all points for the `source_key`; every processing step must remain idempotent.
- **Failure isolation (target):**
  - Retry with exponential backoff (a `NotBefore` timestamp on the work item), then mark it **dead-lettered** after N attempts.
  - Per-document status (`Pending` / `Indexed` / `Failed`, error, attempts, hash, version) is stored in PostgreSQL and shown in the admin UI with a "retry" action.
  - **Implemented:** the admin UI lists dead-lettered queue items with **Requeue** and **Discard** actions. Requeue resets the item to `Pending` with zero attempts; if a newer item for the same mapping and source already exists, the dead letter is closed as *superseded* instead, so stale content never overwrites newer content. Discard closes the item and keeps its last error for audit.
  - One bad document never blocks a table.
- **Back-pressure on legacy systems:** processor count, claim batch size and per-source concurrency limits cap the load on SQL Server 2012 and the legacy web app.
- **Admin commands** ("reset", "re-ingest source") become work items in the same PostgreSQL queue instead of rows in a SQLite table.
- **Broker option:** `IIngestionQueue` hides the queue implementation. A message broker (for example RabbitMQ) can replace the PostgreSQL queue if volumes grow by orders of magnitude; it is not justified at about 2,000 changes per day.

**State tier**
- **PostgreSQL (implemented under SS.1-SS.6, SW.1 and SI.1)** replaces SQLite through the EF Core provider plus EF migrations. It holds:
  - admin settings, sync state and document status;
  - conversations (90-day inactivity retention); audit remains pending AU.8;
  - the Data Protection key ring;
  - the ingestion work-queue schema/API, blob change detector and blob/URL queue processors. Blob detection uses a PostgreSQL advisory lock and atomically commits its final queue batch with the watermark. URL scan paging/deletion reconciliation, typed extraction failure classification and full detector/processor production rollout remain pending under SI and DF.
- Phase 1 runs a single instance with backups; phase 2 adds a standby replica.
- Hot reads (system instruction, role mappings, source mappings) are cached with `HybridCache` in-process and a short TTL (for example 30 s), so admin changes propagate without pub/sub. Redis is not needed at the decided load.
- Conversation and audit tables are partitioned by month, with a retention policy. At peak they receive about 35-50 inserts/s.

**Legacy source (SQL Server 2012)**
- **Decided (2026-11-20): a readable secondary or reporting copy is available.** Chat-time SQL functions read only from it, never from the OLTP primary. Answers can therefore lag the primary by the replication delay, which is acceptable for chat and documented in the UI help.
- Ingestion keeps reading change tracking and BLOBs from the primary (see Ingestion tier).
- Every query has a command timeout, a row cap, a cancellation token and a connection-pool cap, plus a circuit breaker.
- Results can be cached briefly per user scope; the cache key includes the `UserSecurityContext` scope (section 8.4).

**Cross-cutting**
- **OpenTelemetry** traces cover web → Qdrant → gateway → SQL, using Semantic Kernel's built-in activity sources and token-usage metrics. Metrics include:
  - active circuits;
  - chat time-to-first-token and total latency;
  - queue depth and age;
  - documents per minute and dead-letter count;
  - Qdrant latency.
- **Health checks:** `/health/live` and `/health/ready` (database, Qdrant, gateway, SQL replica) on every host.
- **Resilience:** `Microsoft.Extensions.Http.Resilience` on the gateway and legacy-web HTTP clients. LLM calls get a long attempt timeout and no automatic retry of non-idempotent streaming calls.
- **Deployment:** phase 1 uses Docker Compose; phase 2 uses Kubernetes (section 9.7). The same images and configuration keys are used in both phases, and a one-shot init command owns collection creation and, after SS, database migrations.

**Implementation checkpoint:** Both current hosts register OpenTelemetry traces and metrics with optional OTLP export via `OTEL_EXPORTER_OTLP_ENDPOINT`. HTTP path/query attributes are redacted; SQL query parameter values and exception events are not exported. The current chat API is non-streaming, so `localrag.chat.duration` measures response completion, not time-to-first-token. True TTFT, collector-backed end-to-end trace validation, and verification of Semantic Kernel token-usage measurements remain pending. The web app exposes aggregate-only `/health/live` and `/health/ready` probes for the sync-state database, Qdrant, LLM models endpoint, and SQL when configured. The worker exposes an internal `/health/live` endpoint; its container uses the ASP.NET Core runtime and exposes port 8081 only to the Compose network.

```mermaid
sequenceDiagram
    participant D as Change detector (1, leased)
    participant S as SQL Server 2012 primary
    participant P as PostgreSQL (state + work queue)
    participant W as Processor (N)
    participant E as Embedding pool (via gateway)
    participant V as Qdrant

    D->>S: check CHANGE_TRACKING_MIN_VALID_VERSION
    D->>S: CHANGETABLE page (key, version, operation)
    D->>P: one transaction: work items + new watermark
    W->>P: claim work items (FOR UPDATE SKIP LOCKED, visibility timeout)
    P-->>W: work item, status = Processing
    alt operation = delete
        W->>V: delete points where source_key = key
    else insert or update
        W->>S: read one row (streamed BLOB)
        W->>W: parse + chunk
        W->>E: embed in batches
        W->>V: upsert points with source_version = v
        W->>V: delete points where source_key = key and source_version != v
    end
    W->>P: complete work item, document status = Indexed (hash, version)
    Note over W,P: Failure: retry with backoff (NotBefore), dead-lettered after N attempts (visible in admin UI)
```

### 9.5 Scale units

| Tier | Scale unit | Scaling signal | Holds state? |
|---|---|---|---|
| Web | Replica | Active circuits, CPU, p95 time-to-first-token | No (sticky circuits only) |
| Chat inference | Model-server replica or provider quota | Gateway queue wait, tokens/s, accelerator utilization | No |
| Embedding inference | Model-server replica | Gateway queue wait | No |
| Retrieval | Qdrant node, shard and replica | p95 search latency, RAM/disk per node | Yes |
| Ingestion processors | Replica | Queue depth and oldest-message age | No |
| Extraction / OCR (Tika) | Replica | OCR lane depth, CPU, OCR seconds per page | No |
| Vision OCR (handwriting) | Model-server replica (GPU) | Vision lane depth, gateway queue wait; yields to chat at peak | No |
| Change detector | Exactly 1 active (lease) | Not applicable | Watermark in PostgreSQL |
| State | PostgreSQL primary + standby | Connections, I/O | Yes |
| Ingestion queue | Table in PostgreSQL | Pending items, oldest item age | Yes (in PostgreSQL) |

### 9.6 Capacity model for the decided targets

**Working assumptions** (validate in development-plan stages ST.2, ST.3 and SV):
- **"3 seconds" means p95 time to the first streamed token** for answers grounded in documents. The answer then streams. A complete ~300-token answer within 3 s for 1,000 users would need about 100 tokens/s per stream under full load, which is not a realistic target for any serving stack, including hosted frontier APIs.
- At peak, every concurrent user asks **one question per minute**, so about 17 turns/s. Typical enterprise use is lower; this is the design point.
- Prompt about 3,500 tokens: instruction ~200 + 3 chunks × ~650 tokens (500-token chunks plus labels; Urdu and Arabic are budgeted in tokens, development-plan ML.4) + trimmed history ~800 + tool schemas ~500. Answer about 300 tokens.
- About 30% of turns call a SQL function, which adds a second model pass of about 3,700 prompt tokens.
- Documents average about 10 chunks (about 4,500 words). Confirm from a sample in ST.3; the upper estimate is 25 chunks.
- OCR (development-plan PA13, until ST.3 measures it): 30% of documents are scanned, at about 10 pages each; Tesseract needs about 1-3 s per page per core at 300 DPI.
- Handwriting (development-plan PA13, PA17): about 5% of OCR pages are handwritten and go to a vision-language model, at roughly 3-10 s per page on a GPU.

| Quantity | Estimate | Derivation |
|---|---|---|
| Chat turns at peak | ≈ 17/s | 1,000 users × 1 per minute |
| Prompt (prefill) tokens | ≈ 78,000/s | 17 × (3,500 + 0.3 × 3,700) |
| Generated tokens | ≈ 5,300/s | 17 × (300 + 0.3 × 30) |
| Concurrent generations | ≈ 140; plan for 200 | Little's law: 17/s × about 8 s per turn at about 40 tokens/s per stream |
| Query embeddings | ≈ 17/s | One per turn; repeats are cached |
| Vector searches | ≈ 17-35/s | 1-2 per turn (hybrid) |
| State database writes | ≈ 35-50/s | Messages, audit, token usage |
| Blazor circuits | 1,000 WebSockets | 3 web replicas, so one can fail with headroom left |
| Indexed chunks | ≈ 2 million (upper ≈ 5 million) | 200,000 documents × 10 (× 25) |
| Qdrant footprint | ≈ 8 GB vectors + ≈ 7 GB payload on disk, ≈ 2 GB RAM with int8 quantization (upper ≈ 20 + 16 GB disk, ≈ 5 GB RAM) | 1,024 × 4 bytes per vector (multilingual embedding, PA6; 768 with `nomic-embed-text`); about 3.3 KB of text per chunk |
| Daily changes | ≈ 2,000 documents, ≈ 20,000 chunks | 1%; about 1.4 documents/minute on average |
| Full (re)index | 200,000 documents, ≈ 2 million chunks | Duration measured in ST.3; bounded by the legacy read cap and embedding throughput |
| OCR pages, daily | ≈ 6,000 pages, ≈ 2-5 core-hours | 2,000 × 30% × 10 pages; 4-8 Tika cores |
| OCR pages, initial load | ≈ 600,000 pages, ≈ 170-500 core-hours | 200,000 × 30% × 10; about 5-16 h on 32 cores. A full re-index (SR.3) reuses the cached extracted text (development-plan DF.17), so OCR does not run again |
| Handwritten pages, initial load | ≈ 30,000 pages, ≈ 25-85 GPU-hours | 5% of OCR pages; vision lane, outside chat peaks |
| Handwritten pages, daily | ≈ 300 pages, ≈ 0.25-1 GPU-hour | 5% of daily OCR pages |

**Conclusions:**
- **Inference is the only tier that needs significant hardware.** About 78,000 prefill tokens/s and about 200 concurrent sequences require a continuous-batching server on data-centre GPUs, across several replicas. Replica count = required throughput ÷ the per-replica throughput measured at p95 time-to-first-token ≤ 3 s (SV). Ollama on the development CPU (≈ 8 tokens/s) cannot serve this load.
- **Everything else is small at these numbers.**
  - One Qdrant node holds the corpus; phase 2 adds replicas for availability, not capacity.
  - PostgreSQL write rates are low.
  - The ingestion queue sees about 2,000 items per day. **A message broker is therefore not justified:** the queue lives in PostgreSQL, which also removes the outbox relay. Redis is not needed either.
- **The main levers on time to first token** are bounded prompts (TopK, history trimming), prompt-prefix caching, and gateway admission control. Under overload, admission control queues users visibly instead of letting every request slow down.

**Latency budget (p95, document answers):**

| Step | Budget |
|---|---|
| Web, admission, conversation load | 50 ms |
| Query embedding | 50 ms |
| Hybrid vector search with ACL filter | 100 ms |
| Reranking (optional) | 200 ms |
| Gateway and model-server queue wait | 500 ms |
| Prefill (~3,500 tokens) to first token | 700 ms |
| Headroom | ~1.4 s |
| **Time to first token** | **≤ 3 s** |

Turns that call a SQL function add three steps: a tool-call generation pass (~0.5 s), the query on the read replica (target ≤ 300 ms, 2 s timeout), and a second prefill (~0.7 s). The UI shows a "Looking up data..." status for these turns. **Assumed target for them: ≤ 5 s p95 to the first answer token** (to be confirmed).

### 9.7 Delivery phases

**Phase 1 - Docker (decided first):**
- The same images, code and configuration keys as phase 2; no Kubernetes-specific code.
- **Application host(s)**, one Compose project:
  - a reverse proxy with TLS, WebSockets and sticky sessions (for example Traefik or nginx);
  - 3 `rag-web` replicas (`deploy.replicas`; requires removing `container_name` and the host port mapping);
  - the ingestion worker as 1 detector + N processors;
  - an Apache Tika pool (OCR and legacy formats, internal network only);
  - PostgreSQL;
  - single-node Qdrant;
  - the LLM gateway;
  - an OpenTelemetry collector.
- **Inference host(s):** GPU servers running the chat and embedding servers in their own Compose projects, reached only through the gateway. Compose is single-host, so cross-host placement is by separate Compose projects plus configuration, not by an orchestrator.
- **Capacity:** phase 1 can meet the 1,000-user capacity target if the inference hosts are sized per section 9.6. Phase 2 adds availability and elasticity, not capacity.
- **Accepted phase 1 limitations:**
  - no automatic failover across hosts (restart policies only);
  - fixed replica counts sized from section 9.6, no autoscaling;
  - single PostgreSQL and Qdrant instances protected by backups and restore drills;
  - maintenance windows for upgrades of stateful services.

**Phase 2 - on-premises Kubernetes:**
- A Helm chart with a HorizontalPodAutoscaler for web.
- Processors scaled by KEDA's PostgreSQL scaler on pending work items.
- Qdrant with 3 nodes and replication factor 2; PostgreSQL through an operator (primary + standby).
- GPU inference pools as deployments; network policies; rolling updates.

```mermaid
graph LR
    subgraph AppHost["Phase 1 application host (Docker Compose)"]
        Proxy["Reverse proxy<br/>TLS, sticky sessions"]
        W1["rag-web 1"]
        W2["rag-web 2"]
        W3["rag-web 3"]
        Det1["ingestion detector x 1"]
        P1["ingestion processors x N"]
        TkC["Tika x N (OCR)"]
        PGc[("PostgreSQL")]
        QDc[("Qdrant (single node)")]
        GWc["LLM gateway"]
        OT["OTel collector"]
    end

    subgraph GpuHosts["Inference host(s) (Docker Compose)"]
        ChatSrv["Chat model server(s)<br/>continuous batching"]
        EmbSrv["Embedding server"]
    end

    SQLP[("SQL Server 2012 primary")]
    SQLR[("Readable secondary / reporting copy")]

    Proxy --> W1
    Proxy --> W2
    Proxy --> W3
    W1 --> PGc
    W1 --> QDc
    W1 --> GWc
    W1 --> SQLR
    Det1 --> SQLP
    Det1 --> PGc
    P1 --> PGc
    P1 --> SQLP
    P1 --> GWc
    P1 --> QDc
    P1 --> TkC
    GWc --> ChatSrv
    GWc --> EmbSrv
    W1 -.-> OT
    P1 -.-> OT
```

The diagram shows `rag-web 1`'s connections only; replicas 2 and 3 connect the same way.

Plan: [01-development-plan.md](./01-development-plan.md#scalability---proposed).

---

## 10. Open Questions / Assumptions Log

> Update this section as decisions are made or requirements change.
>
> **POC (2026-11-20):** the design is accepted for the proof of concept. Items below marked **POC assumption** are covered by the working assumptions PA1-PA20 in [01-development-plan.md](./01-development-plan.md#poc-delivery---readiness-and-coding-order-agreed-2026-11-20) and must still be confirmed before production. That section also lists which stages each open item blocks.

- [x] **Embedding model - DECIDED for the POC (2026-11-26): `bge-m3`** (1024 dimensions), selected by the ML.0 evaluation over `qwen3-embedding:0.6b` and `nomic-embed-text` before real content is indexed (section 5.2). This replaces the earlier PA6 default `qwen3-embedding:0.6b`. Later changes go through the alias re-index (section 9.4).
- [x] **LLM gateway - POC assumption (PA11):** the open-source LiteLLM proxy; a YARP-based service only if LiteLLM fails a requirement.
- [x] **POC identity provider - POC assumption (PA8):** a Keycloak development realm over OIDC. The production IdP below remains open.
- [x] **Chat model - DECIDED (2026-11-20): `qwen3:8b`** (Q4_K_M, digest `500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41`). The 2026-11-20 Gate 3 evidence was collected on CPU (Core Ultra 9 285H, 32 GB RAM; Arc iGPU unused by the then-current Ollama build): 8K context, 100% order-SQL routing on the 18-question set, no SQL calls for RAG-only/out-of-scope questions, and 11.1 s median end-to-end latency. This CPU run is historical baseline evidence; the required GPU execution policy is tracked by G.1-G.3.
  - Reasoning is disabled per request with `reasoning_effort=none`; no reasoning markers appeared in the accepted Qwen run.
  - The `/no_think` prompt switch does not work.
  - Mistral-7B baseline scored 0% SQL routing and produced unsupported SQL claims; its local model was removed after acceptance. `qwen3:4b` remains a speed fallback; `qwen27b` was removed as too large.
  - Implementation: [01-development-plan.md](./01-development-plan.md#platform-modernization-approved-2026-11-20), Stage 3.
- [x] **LLM connector - DECIDED (2026-11-20): Semantic Kernel GA OpenAI connector against Ollama `/v1`**; the alpha Ollama connector is removed.
  - Correction of an earlier entry: the Ollama connector *does* support tool calling. The Phase 5 blocker was the model plus `EnableFunctionCalling=false`.
  - SK 1.82 accepts `ReasoningEffort` only as `new ChatReasoningEffortLevel("none")`; the string `"none"` throws.
  - The LLM `HttpClient` timeout becomes configurable; the 100 s default is too short for CPU inference.
  - Implementation: Stage 2 of the same plan.
- [x] **Runtime - DECIDED (2026-11-20): .NET 10 LTS** (Stage 1 of the same plan).
- [ ] Embedding model choice for production (POC: `bge-m3`, chosen by ML.0 on self-made data; re-confirm with real documents and questions).
- [x] **Content languages - DECIDED (2026-11-20):** English, Urdu and Arabic, including cross-language questions (section 5.2).
- [ ] Urdu script style in scanned documents: mostly Nastaliq (calligraphic, harder for OCR) or Naskh? **POC assumption PA19:** a mix, sized for the worst case (Nastaliq). DF.0 measures both, and ST.3 records the actual share.
- [x] **Tables and columns - ANSWERED (2026-11-20):** content can be in any table, view or column, so nothing is hard-coded. The admin selects them from the live catalog, and HTML is stripped (section 5.3, PA20). Still needed for RF.0: DBA access to the catalog and a few sample rows, and change tracking enabled on the largest tables where possible.
- [ ] Change Tracking must be enabled on relevant SQL Server 2012 tables � confirm DBA access to enable this. (The AdventureWorks test database enables it on its mapped tables in `docker/adventureworks/setup-adventureworks.sql`; the read-only login needs `VIEW CHANGE TRACKING` on each table.)
- [x] **Primary SQL source for now - DECIDED (2026-11-26):** Microsoft AdventureWorks2022 sample on SQL Server 2022 Developer at compatibility level 110, in a local container (`docker/start-adventureworks.ps1`). A future non-AdventureWorks source remains a separate integration.
- [ ] The legacy web application's (or file servers') base URL(s) and the authentication mechanism for a non-interactive worker service account. **POC assumption PA18:** None, Windows, Basic or a header token are supported; RF.0 identifies the mechanism by requesting one file URL without credentials. The supported document types are covered by DF.
- [x] **Scalability targets - DECIDED (2026-11-20):** 1,000 peak concurrent users; 3 s response time; about 200,000 documents; 1% daily change. Capacity model in section 9.6.
- [x] **Platform - DECIDED (2026-11-20):** phase 1 Docker (Compose) only, phase 2 on-premises Kubernetes (section 9.7).
- [x] **State database - DECIDED (2026-11-20):** PostgreSQL.
- [x] **SQL read replica - DECIDED (2026-11-20):** a readable secondary or reporting copy is available. Chat-time SQL functions use it; ingestion stays on the primary because change tracking is not readable there (section 9.4).
- [ ] Confirm the interpretation of "3 s": p95 time to the **first streamed token** for document answers, and ≤ 5 s for turns that call a SQL function (section 9.6). **POC assumption PA1.**
- [ ] Confirm the peak usage assumption of one question per user per minute (it sizes the inference tier). **POC assumption PA2.**
- [ ] Which replica exactly: an AlwaysOn readable secondary or a reporting copy (restore, log shipping or replication)? What is its typical lag, and is a dedicated read-only login available on it? What maximum ingestion read load is allowed on the primary and the legacy web app, especially for the initial 200,000-document load? **POC assumption PA3.**
- [ ] Average document length (pages or words) and the share of documents that are scanned images. **Updated 2026-11-20:** OCR is now in scope (section 5.1); scanned pages are OCR'd instead of failed. **POC assumption PA13** (30% scanned, about 10 pages each) sizes the OCR pool until ST.3 measures it.
- [x] **Where files live - ANSWERED (2026-11-20):** files may sit on network drives or any server, but the application always downloads them by URL. The SQL record holds the details and a file link, the application prepends a configured base URL, and each file is linked to its record in the vector store (section 5.3, PA16). The file name and type come from the link and the HTTP response. Still to confirm in RF.0: the link formats in use and which file formats are served (for the `Extraction:Tika:AllowedTypes` list).
- [x] **OCR languages - DECIDED (2026-11-20):** English, Urdu and Arabic (`eng+urd+ara`, PA12), using a derived Tika image with the extra Tesseract models.
- [x] **Handwriting - DECIDED (2026-11-20):** must be searchable. Handwritten and low-quality pages go to a vision-language model (PA13, PA17; development-plan DF.18). Accuracy is measured, not guaranteed.
- [ ] Real samples for DF.0, ML.0 and the handwriting accuracy gate: scanned PDFs, Excel and CSV files, Urdu and Arabic documents, and at least 20 handwritten pages per language. None supplied yet; self-made fixtures are used until then.
- [x] **Password-protected files - ANSWERED (2026-11-20):** none expected; a defensive `Encrypted` failure remains (PA14).
- [ ] Spreadsheets: expected rows per sheet, and whether users expect calculated answers (totals, averages) from them. **POC assumption PA14** (lookups only, sheets capped at 100,000 rows; aggregations via SQL functions).
- [x] **OCR engine - DECIDED (2026-11-20):** Apache Tika 3.x `-full` sidecar (PA15); a Java sidecar on-premises is acceptable. Review Tika 4.x after the POC.
- [ ] Will clients other than the Blazor UI (Teams bot, other systems) need the chat API? If so, extract `LocalRag.Api` (section 9.4). **POC assumption PA5** (Blazor only).
- [x] **GPU execution policy - DECIDED (2026-11-21):** GPU-capable inference workloads must use an available GPU. CPU-only execution is permitted only when no GPU is present; if a detected GPU cannot be initialized or exposed to the model runtime, startup/readiness must fail explicitly. Implementation and GPU-backed validation are required by development-plan G.1-G.3. GPU hardware/runtime access remains necessary to complete the validation.
