# 04 - Ingestion Design

**Document 4 of 8** · Previous: [03 - Getting Started](./03-getting-started.md) · Next: [05 - Data Model](./05-data-model.md)

**Read this when:** you work on `LocalRag.Ingestion.Worker` or
`LocalRag.Documents.Parsing`, add a source type or parser, or need to explain
why something was (or was not) indexed. Storage details are in
[05 - Data Model](./05-data-model.md); every setting is in
[06 - Configuration Reference](./06-configuration-reference.md).

---

## 1. Overview

Ingestion turns source content into searchable chunks in Qdrant. It runs in
the **ingestion worker**, a separate process from the web app.

```mermaid
flowchart LR
    subgraph Sources
        SQL[("SQL Server<br/>(read-only)")]
        WEB["Web pages and<br/>file servers"]
        UP["Uploaded documents<br/>(stored in PostgreSQL)"]
    end
    subgraph Worker["Ingestion worker"]
        CMD["Admin command<br/>processor"]
        DET["Detector"]
        PROC["Queue processor"]
        UPR["Upload runner"]
        PIPE["Pipelines:<br/>read - extract - chunk - embed"]
    end
    PG[("PostgreSQL<br/>state, queue, uploads")]
    OLL["Embedding model<br/>(Ollama /v1)"]
    QD[("Qdrant")]

    SQL --> DET
    DET -- "work items" --> PG
    PG -- "claimed items" --> PROC
    PROC --> PIPE
    SQL --> PIPE
    WEB --> PIPE
    UP --> UPR --> PIPE
    PIPE --> OLL
    PIPE -- "chunks + vectors" --> QD
    PIPE -- "status, checkpoints" --> PG
    CMD -- "resets" --> QD
    CMD --> PG
```

The work is split into steps that can run in one process or in several:

1. **Admin commands** - resets and configuration changes queued by the Admin page.
2. **Upload runner** - indexes and removes uploaded "important documents".
3. **Detector** - finds new, changed and deleted source rows and enqueues
   **work items** in a PostgreSQL queue.
4. **Queue processor** - claims work items and runs the matching **pipeline**,
   which reads the source, extracts text, chunks it, embeds it and writes
   chunks to Qdrant.

All steps are idempotent: point IDs are deterministic, so processing the same
item twice produces the same result.

---

## 2. Worker roles and the poll cycle

### 2.1 Startup modes

| Command | What it does |
|---|---|
| `LocalRag.Ingestion.Worker --init` | One-shot initialisation, then exit: (1) embeds a probe text and fails if the vector length differs from `VectorStore:VectorSize`; (2) applies PostgreSQL migrations; (3) creates the Qdrant collection if missing (fails if it exists with another vector size). Run it before first use and after every upgrade. Compose runs it as the `rag-init` service. |
| `LocalRag.Ingestion.Worker --import-sqlite <path>` | One-time import of a legacy SQLite state file into an empty PostgreSQL database (settings, checkpoints, commands, Data Protection keys). |
| `LocalRag.Ingestion.Worker` | Normal mode: runs the poll loop and serves `/health/live` (port 8081 in Compose, `http://127.0.0.1:5081` with the launch profiles). |

### 2.2 Roles

`Ingestion:Role` selects what each cycle runs:

| Role | Runs each cycle, in order | Use |
|---|---|---|
| `All` (default) | admin commands → upload runner → detector → queue processor | Single-worker deployments. **Required for admin commands.** |
| `Detector` | detector | Optional separate detector. Only one detector is active at a time (PostgreSQL lock); other detectors skip their cycle. |
| `Processor` | upload runner → queue processor | Extra processing capacity. Run as many as needed. |

Rules for several workers:

- Run exactly one `All` worker; it is the only one that executes admin commands.
- When applying an Admin **SQL connection** or **source selection**, stop all
  other workers and run only one `All` worker until the change is applied.
- All workers must run the same version and share the same PostgreSQL state
  database, Qdrant and configuration.

### 2.3 The cycle

```mermaid
sequenceDiagram
    autonumber
    participant Svc as IngestionBackgroundService
    participant Cmd as PendingCommandProcessor
    participant Up as UploadedDocumentRunner
    participant Det as IngestionDetectorRunner
    participant Proc as IngestionQueueProcessor
    participant PG as PostgreSQL

    loop every Ingestion:PollInterval
        Svc->>Cmd: process pending commands
        Cmd->>PG: exclusive lifecycle lock, run commands in order
        Svc->>Up: index or remove up to 10 uploads
        Svc->>Det: detect changes
        Det->>PG: detector lock, enqueue work items, save checkpoints
        Svc->>Proc: process work
        Proc->>PG: claim items, per-source lock, complete / retry / dead-letter
    end
```

- A cycle is retried up to `Ingestion:MaxAttempts` times with a doubling delay
  starting at `Ingestion:RetryInitialDelay`. If it still fails, the error is
  logged and the next cycle starts after the poll interval.
- The upload runner, detector and processor take the **shared** lifecycle
  lock and skip the cycle while any admin command is pending. Commands take the
  **exclusive** lifecycle lock, so a reset never runs alongside other work.
- Each step captures the current **index generation** and works only in it
  (see section 7).

### 2.4 Worker status

Every worker process publishes a heartbeat so the web UI can show what ingestion
is doing.

```mermaid
flowchart LR
    Loop[IngestionBackgroundService<br/>and its steps] -->|report state and activity| Act[WorkerActivity<br/>in memory]
    Act -->|every 10 s| Hb[WorkerHeartbeatService]
    Hb -->|upsert| PG[(IngestionWorkerHeartbeats)]
    PG -->|read every 5 s| UI[Sidebar under Chat and Admin]
```

- `WorkerActivity` holds the state: `Starting`, `Working` (with the current
  step, for example "Full scan of [Person].[Person]: 2,000 rows checked" or
  "Indexing queued item 25 of 100 from [Person].[Person]"), `Idle` (with the
  next cycle time), `Failed` (the last cycle failed after all retries; it runs
  again after the poll interval) or `Stopped` (graceful shutdown).
- `WorkerHeartbeatService` writes the state on its own 10-second timer, so the
  heartbeat stays fresh during long steps such as full scans. Write failures
  are logged once per outage and never stop ingestion.
- The sidebar lists every worker whose heartbeat is at most 45 seconds old,
  with its role, activity, cycle duration or time to the next cycle, host and
  PID. When none is fresh it shows **Stopped** with the last-seen time, so a
  killed or crashed worker is detected without a graceful shutdown.
- The web UI has no authentication, so only a short exception type and
  message are published; stack traces stay in the worker log.
- The table is created by `--init` (migration
  `AddIngestionWorkerHeartbeats`). Until then the sidebar shows
  **Status unavailable**.

---

## 3. Source mappings

A **source mapping** (`IngestionSourceMapping`) tells the worker which SQL
Server table and column to read and how to treat its content.

- **Where mappings come from:** if the Admin setting `IngestionSources` exists
  (saved from the Admin page, even as an empty list), it is used; otherwise
  `Ingestion:Sources` from configuration.
- **Default:** SQL indexing is opt-in. The default and AdventureWorks worker
  configurations contain no source mappings, so no SQL tables or columns are
  selected; an operator chooses them in Admin and applies the selection before
  the worker ingests SQL data.
- **Scope:** each mapping has a stable scope,
  `mapping:` + SHA-256 of `[TableName, KeyColumn, SourceColumn, ContentKind]`,
  stored on every chunk and used for scope-keyed record state.
- **Queue mapping id:** the work queue uses the configured `TableName` string
  as `MappingId`; the detector, processor and Admin progress view must use that
  same value to associate work with a selected table.
- **Scope changes:** editing any of those four fields creates a new scope. Old
  chunks are not migrated; apply mapping changes through **Apply selection and
  rebuild** (which rebuilds the index).

| Content kind | Pipeline | Change detection | Requires Change Tracking |
|---|---|---|:-:|
| `PdfBlob`, `WordBlob`, `Excel`, `Csv`, `Image`, `Text` | Blob/Text (5.1) | SQL Server Change Tracking | yes |
| `Url` | URL (5.2) | Periodic recheck of every row with conditional HTTP | no |
| `FileLink` | File link (5.3) | Change Tracking for rows, plus periodic file rechecks | yes |
| `SqlRecord` | SQL record (5.4) | Change Tracking when enabled; otherwise full scans with content hashes | no |
| uploads | Upload runner (5.5) | Status in `UploadedDocuments` | n/a |

If a mapping that requires Change Tracking points at a table without it, the
detector fails the cycle with an error.

---

## 4. The work queue

Implemented by `EfIngestionQueue` on the `IngestionWorkItems` table.

```mermaid
stateDiagram-v2
    [*] --> Pending: detector enqueues
    Pending --> Claimed: processor claims (lease)
    Claimed --> Completed: success
    Claimed --> Pending: transient failure (retry later)
    Claimed --> DeadLettered: permanent failure or attempts exhausted
    Claimed --> Claimed: lease expired, claimed again
    DeadLettered --> Pending: Admin Requeue
    DeadLettered --> Completed: Admin Discard or superseded
    Completed --> [*]
```

- **Work item:** mapping id (`TableName`), source key (row key or URL), source
  version, operation (`Upsert` or `Delete`), status, attempts, `NotBeforeUtc`,
  claim token and lease expiry.
- **Coalescing:** there is at most one `Pending` item per (generation, mapping,
  source key). A newer detection updates its version and operation.
- **Claim:** `ClaimAsync` takes up to `Ingestion:QueueClaimBatchSize` items with
  `FOR UPDATE SKIP LOCKED`, gives the batch a new claim token and a lease of
  `Ingestion:QueueClaimDuration`, and increments attempts. An item is not
  claimed while another item for the same source is claimed. Expired leases
  can be claimed again (crash recovery).
- **Per-source lock:** before processing, the worker takes a blocking advisory
  lock for (mapping, source key), waiting at most the lease length; then it
  re-checks that its claim is still current (**fencing**). Items are processed
  one at a time.
- **Results:**
  - success → `Completed` (rows are kept for history);
  - permanent failure → `DeadLettered` immediately;
  - transient failure → back to `Pending` with
    `NotBeforeUtc = now + min(15 min, RetryInitialDelay × 2^(attempts-1))`,
    dead-lettered after `Ingestion:MaxDocumentAttempts`.
  - Complete/retry/dead-letter only succeed while the claim token still
    matches, so a worker that lost its lease cannot overwrite newer results.
- **Admin operations:** the Admin page shows queue counts, the oldest pending
  age and the latest 100 dead letters. **Requeue** resets a dead letter to
  `Pending` with zero attempts, or closes it as superseded when newer work for
  the same source exists. **Discard** closes it as `Completed` and keeps the
  last error.
- An item whose mapping no longer exists is dead-lettered.

---

## 5. Pipelines

`RoutedIngestionWorkItemProcessor` sends each work item to a pipeline by the
mapping's content kind. Every pipeline writes chunks through `ChunkEmbedder`
(section 6.4) and records the result in `DocumentIngestionStatuses` (except
URL mappings).

### 5.1 Blob and text columns (`BlobIngestionPipeline`)

For `PdfBlob`, `WordBlob`, `Excel`, `Csv`, `Image` and `Text`.

**Detection**

1. If the table's stored Change Tracking version is missing or older than the
   table's minimum valid version, take a **snapshot**: page through all primary
   keys (throttled by `Ingestion:SnapshotRowsPerMinute`) and enqueue an
   `Upsert` for each, at the current version. The AdventureWorks demo profile
   uses a 10,000-row-per-minute limit; the general default is 1,000.
2. Otherwise read `CHANGETABLE(CHANGES ...)` since the stored version: deletes
   become `Delete` items; inserts and updates become `Upsert` items.
3. The new version is saved together with the last enqueued batch, so a crash
   never skips changes.

**Processing**

- `Delete`: remove the row's chunks and status.
- `Upsert`: read the row. `Text` content is cleaned with the HTML parser; an
  empty value removes the row's chunks and counts as indexed. Other kinds go
  through format detection and extraction (section 6). Chunks use source type
  `SqlRow` for `Text` and `Document` otherwise, source key = row key and
  source version = the Change Tracking version.

### 5.2 Web pages (`UrlIngestionPipeline`)

For `Url` mappings: a column holds an absolute URL of a web page.

**Detection:** page through the mapping's rows (at most
`Ingestion:UrlMaxChecksPerCycle` per cycle) and enqueue rows that are **due**:
no state yet, URL changed, never checked, or last checked at least
`Ingestion:UrlRecheckInterval` ago. Detection never creates `Delete` items.

**Processing**

1. Re-read the row. If it no longer exists, remove its URL's chunks (unless
   another row of the same mapping still uses that URL) and its state.
2. Skip the item if it is stale (the row's URL changed again) or no longer due.
3. `GET` the URL with `If-None-Match` / `If-Modified-Since` from the saved
   state. `304 Not Modified` only updates the check time.
4. Read at most `Ingestion:MaxUrlResponseBytes`, hash the body (SHA-256) and,
   when the hash changed, extract it as HTML/text and index it with source key =
   **the URL**, source type `Url`, version = content hash.
5. When a row's URL changes, the new URL is indexed first, then the old URL's
   chunks are removed if no other row uses it.

Permanent failures: extraction failures, oversize responses, invalid URLs and
HTTP 4xx (except 408 and 429). Everything else is retried.

### 5.3 Linked files (`FileLinkIngestionPipeline`)

For `FileLink` mappings (and file columns of SQL records): a column holds a
path or link to a file served over HTTP(S) by an existing file server or web
application. Files are **always downloaded by URL**; network shares are never
mounted.

**Link resolution** (`FileLinkResolver`, using the mapping's file source):

1. Empty link → the record has no file (its file chunks are removed).
2. Backslashes become `/`; configured `StripPrefixes` (for example
   `\\fileserver\docs\`) are removed.
3. Each path segment is decoded once and re-encoded as UTF-8, so Urdu and
   Arabic file names work. `.`/`..`, encoded slashes, control characters,
   other schemes, queries (unless allowed) and absolute URLs (unless allowed
   and on an allowed host) are rejected as `InvalidLink`.
4. The result is appended to `BaseUrl` and must stay under it.

**Download** (`FileDownloader`):

- Redirects are followed by hand (at most 3), only to allowed hosts, never from
  HTTPS to HTTP with credentials.
- Credentials (`Basic` or a custom header) are sent only over HTTPS. Cookies are
  not stored.
- A redirect to a login page, or an HTML response, is reported as `LoginPage`
  and never indexed. Outcomes: `401/403/407` → `AccessDenied`,
  `404/410` → `FileNotFound`, timeouts/5xx/408/429/network errors →
  `Unavailable` (the only transient reason), larger than
  `Ingestion:MaxFileBytes` → `TooLarge`.
- When the same URL was indexed before, the request is conditional; `304` or an
  identical SHA-256 means "unchanged".

**Processing and state**

- The file format is detected from the downloaded bytes (section 6.1). Chunks
  use source type `Document`, source key = the **row key** (a file linked from
  several rows is indexed once per row), the file hash as version and the
  file URL as the citation link. Labels can use `{FileName}`.
- State per row (`UrlRowSyncStates`) or per record file part
  (`SqlRecordFileStates`) keeps the URL, validators, hash, check times, a
  missing-file counter and the last extraction error.
- **Rechecks:** the detector enqueues files whose last check is older than
  `Ingestion:UrlRecheckInterval` (at most `UrlMaxChecksPerCycle` per cycle).
- **Failures keep good content:** a fetch failure keeps already-indexed chunks,
  except that chunks are removed when the link changed to something that
  cannot be fetched, the link was emptied, or the file was missing on
  `Ingestion:FileMissingDeleteAfter` consecutive checks. A file that cannot be
  parsed is not parsed again until its content changes.

### 5.4 SQL records (`SqlRecordIngestionPipeline`)

A `SqlRecord` mapping indexes selected columns of a table or **view** as one
record. It is created from the Admin schema browser.

```mermaid
flowchart LR
    ROW["SQL row<br/>(record key)"] --> TP["Text part<br/>part key: record"]
    ROW --> FP1["File part<br/>part key: file:ColumnA"]
    ROW --> FP2["File part<br/>part key: file:ColumnB"]
    ROW -. "metadata columns<br/>+ header template" .-> TP
    ROW -. "metadata columns<br/>+ header template" .-> FP1
    TP --> C1["chunks"]
    FP1 --> C2["chunks"]
    FP2 --> C3["chunks"]
```

- **Text part** (`record`): every selected text column is cleaned (HTML/XML
  markup removed) and appended as `Column: text`. An empty result removes the
  part. Source type `SqlRow`.
- **File parts** (`file:{Column}`): each selected file-link column is resolved
  against its own file source and processed like 5.3, with its own state,
  rechecks and failures. Source type `Document`.
- **Metadata columns** are stored on every chunk of the record (at most 2 KiB
  of UTF-8 JSON) and can be used in the label and header templates.
- **Record header** (`RecordHeaderTemplate`, for example
  `Case {CaseNumber} - {Title}`) is added to the **embedding input** of every
  chunk to give it context; it is not stored in the chunk text.
  If the label, header or metadata of a record changes, its file parts are
  downloaded and extracted again.
- **Keys:** a single primary key, a composite key (1-32 columns, encoded as a
  JSON array) or, when no usable key exists (and for views), a **content hash**
  of the selected values (`IsKeylessRecord`).
- **Detection:**
  - Table with Change Tracking and a key: like 5.1 (snapshot, then changes),
    plus a key reconciliation before snapshots.
  - Table without Change Tracking, with a key: **full scan** of all keys every
    cycle; a row is enqueued only when the hash of its values (`scan:<hash>`)
    differs from the indexed version; keys that disappeared get `Delete` items.
  - Keyless table or view: full scan of all rows; identities are stored in
    `SqlKeylessRecords`; new identities are enqueued and identities not seen in
    the scan are deleted. A changed value therefore looks like delete + insert,
    and identical rows share one identity.
  - Full scans are throttled by `Ingestion:SnapshotRowsPerMinute` but still read
    every row each cycle; they are expensive on large tables.
- **Limits:** at most 1,024 columns, 65,536 characters per value and 1,048,576
  characters per record. Binary columns selected as record columns are indexed
  as hexadecimal text, not as documents (use a `PdfBlob`/`WordBlob` mapping for
  documents in columns).

### 5.5 Uploaded documents (`UploadedDocumentRunner`)

Admins upload "important documents" (policies, regulations and similar) on the
Admin page. The original bytes are stored in PostgreSQL (`UploadedDocuments`).

- Each cycle the runner (in `All` and `Processor` roles) takes up to 10
  documents that are `Pending`, `Deleting`, or `Indexed` in an older index
  generation, each under the per-source lock.
- **Indexing:** extract by content (the extension gives the initial hint),
  chunk and embed with scope `localrag:uploaded-documents`, part key
  `document`, source type `Document`, label `Important document: {FileName}`,
  citation link `documents/{id}` and metadata `documentClass = important`.
  Then mark it `Indexed` in the current generation.
- **Failure:** remove its chunks and mark it `Failed` with the error. There is
  no automatic retry; the Admin **Retry** button sets it back to `Pending`.
- **Removal:** **Remove** marks it `Deleting`; the runner deletes its chunks,
  then the row (and the stored original).
- After a reset or re-ingestion, every upload is indexed again automatically.

Allowed extensions: `.pdf`, `.docx`, `.xlsx`, `.csv`, `.txt`, `.html`, `.htm`,
`.png`, `.jpg`, `.jpeg`, `.tif`, `.tiff`, `.bmp`, `.gif`. Limits: 20 files per
selection and 20 MiB per file.

---

## 6. Extraction, chunking and embedding

### 6.1 Format detection

`DocumentFormatDetector` decides the format from the **content**; the content
kind, file name or MIME type is only a hint.

| Signature | Format |
|---|---|
| `%PDF-` | PDF |
| ZIP with `word/document.xml` | DOCX |
| ZIP with `xl/workbook.xml` | XLSX |
| ZIP with `ppt/...` or an ODF `mimetype` entry | PPTX / ODF (not supported) |
| OLE2 header (`.doc`, `.xls`, encrypted Office files) | OLE2 (encrypted Office is reported as `Encrypted`; others not supported) |
| `{\rtf` | RTF (not supported) |
| PNG, JPEG, TIFF, GIF, BMP headers | Image |
| Valid UTF-8 text without NUL and with ≤ 1% control characters | HTML if it starts with `<`, otherwise text |
| anything else | not supported |

`DocumentParserResolver` picks the parser. If the detected format differs from
the hint but has a parser (for example a PDF stored in a `WordBlob` column), it
logs a `FormatMismatch` warning and uses the detected parser. Unsupported
formats raise `UnsupportedDocumentFormatException` (permanent).

### 6.2 Parsers

| Parser | Library | Output |
|---|---|---|
| PDF | PdfPig | One section per page. Pages without text but with images are rendered (PDFtoImage) and OCR'd; those sections are marked as OCR. Blank pages are skipped. |
| Word (`.docx`) | Open XML SDK | Text of all body paragraphs (including inside tables) as one section. No headings/table structure, headers, footers or embedded images. |
| HTML / text / XML | HtmlAgilityPack | Visible text; scripts, styles and comments removed; block elements become line breaks. XML attribute values are kept. |
| Excel (`.xlsx`) | ClosedXML | One section per non-empty sheet, as a Markdown table (first row is the header). |
| CSV | CsvHelper | One Markdown table section (comma separator; first row is the header). |
| Image | Tesseract | OCR text as one section, marked as OCR. |

**OCR:** Tesseract 5, English (`eng`) only, using the trained data from the
`Tesseract.Data.English` package. Windows uses the in-process engine; Linux and
macOS use the native `tesseract` executable with image bytes piped through
standard input, a two-minute timeout and bounded output. It is not handwriting
recognition and has no Urdu/Arabic model yet.

### 6.3 Extraction failures

`DocumentParserResolver.ExtractSectionsAsync` raises
`DocumentExtractionException` with an `ExtractionFailureReason`; the message
starts with the reason:

| Reason | Meaning | Handling |
|---|---|---|
| `Encrypted` | Password-protected PDF or Office file. | Permanent. |
| `Corrupt` | The parser library rejected malformed bytes. | Permanent. |
| `NoExtractableText` | No letters or digits after extraction and OCR. Existing chunks are removed. | Permanent. |
| (unsupported format) | `UnsupportedDocumentFormatException`. | Permanent. |

Other errors (for example an OCR engine fault) propagate unchanged and are
retried as transient.

### 6.4 Chunking and embedding (`ChunkEmbedder`)

1. Each section is chunked separately by `TextChunker`: 500 words per chunk
   with a 50-word overlap. Chunks never cross a page or sheet.
2. Chunk IDs are `{prefix}-{position}`; the prefix is `{TableName}-{key}` for
   mappings and `uploaded-{id}` for uploads.
3. The citation label comes from the mapping's `CitationLabelTemplate` plus a
   locator: `, page N` for PDF pages, `, sheet 'X'` for sheets and ` (OCR)`
   for OCR text.
4. Embedding input is the chunk text, prefixed with the rendered record header
   when one is configured. Chunks are embedded in batches of
   `Ingestion:EmbeddingBatchSize` through the OpenAI-compatible embedding
   endpoint, and each batch is upserted to Qdrant immediately.
5. After all batches succeed, stale chunks of the same source are deleted
   (by source version, or by replacement token for parts). See
   [05 - Data Model](./05-data-model.md#24-writes-stale-chunks-and-deletes).

---

## 7. Maintenance commands and index resets

The Admin page queues commands in `PendingCommands`; only an `All` worker runs
them, in id order, under the exclusive lifecycle lock. A command that fails
stays pending and is retried every cycle; **while any command is pending, all
other ingestion pauses**, so check the worker log when nothing progresses.

### 7.1 Index reset

`ResetIndexAsync` is used by `ResetVectorStore`, `ApplySourceSelection` and
`ApplySqlConnection`:

```mermaid
flowchart TD
    A["Read current generation N"] --> B["Create Qdrant collection<br/>for generation N+1"]
    B --> C["Advance generation N to N+1<br/>(compare-and-swap)"]
    C --> D["Delete all ingestion state<br/>(queue, checkpoints, row states, statuses)"]
    D --> E["Delete collections of<br/>generations 0..N"]
    E --> F["Next cycles: detector snapshots every mapping,<br/>uploads re-index into N+1"]
```

Because every worker run captures its generation, work started before the
reset can only write to the old generation, which is no longer read or kept.

### 7.2 Commands

| Command | Steps |
|---|---|
| `ResetVectorStore` | Index reset. Everything is re-indexed from the sources and stored uploads. |
| `ReingestFromScratch` | Delete all ingestion state and queue every upload for re-indexing. Vectors are kept and overwritten by the same point IDs. |
| `ApplySourceSelection` | Load the staged selection (ignored if a newer request replaced it); check the worker is connected to the same server and database used to select the sources; validate file sources and file-column types; index reset; save the selection as the active `IngestionSources`. |
| `ApplySqlConnection` | Decrypt the staged connection (ignored if superseded); test it; index reset; set `IngestionSources` to an empty list; activate the connection; record the applied request id. |

After a connection change, the configured `Ingestion:Sources` are no longer
used: select sources again on the Admin page.

---

## 8. Failure handling summary

| Where | Permanent (dead-letter / failed, no retry) | Transient (retried with back-off) |
|---|---|---|
| Blob/Text | Extraction failures, unsupported format, invalid data | Everything else (SQL, embedding, Qdrant errors) |
| URL | Extraction failures, oversize, invalid URL, HTTP 4xx except 408/429 | Network errors, 5xx, 408, 429, timeouts |
| File link and record file parts | `InvalidLink`, `LoginPage`, `AccessDenied`, `FileNotFound`, `RedirectRejected`, `TooLarge`, `HttpError`, extraction failures | `Unavailable` and other errors |
| Uploads | Any failure marks the document `Failed` (manual Retry) | - |
| Admin commands | - | Retried every cycle until they succeed |

Where to look: the Admin page shows dead letters, failed source documents and
failed uploads with their last error; the worker log has full details.
Document text is never logged.

---

## 9. Limits and known gaps

- `Blob`, `Text` and `FileLink` mappings need SQL Server Change Tracking; only
  `SqlRecord` works without it (full scans).
- Full scans read every row each cycle; plan for this on large tables.
- URL rows deleted from SQL are cleaned up only when their row is processed
  again; there is no delete detection for `Url` mappings.
- OCR is English-only; there is no handwriting OCR and no extraction limit on
  pages or rows besides the download size limits.
- Word extraction ignores headings, table structure, headers and footers. CSV
  always uses a comma separator. PPTX, ODF, RTF, `.doc` and `.xls` are not
  supported.
- Chunking counts words, not model tokens, and has fixed sizes.
- Extracted text is not cached: a changed record header or metadata forces
  linked files to be downloaded and extracted again.
- A worker that loses its PostgreSQL session during a Qdrant write is not
  fenced at Qdrant within the same generation.
- Planned work for these gaps is listed in
  [08 - Development Plan and Progress Tracker](./08-development-plan-and-progress-tracker.md).

---

**Next:** [05 - Data Model](./05-data-model.md) - where everything is stored.
