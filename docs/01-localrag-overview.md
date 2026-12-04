# 01 - LocalRag Overview

**Document 1 of 8** · Start here · Next: [02 - Solution Design](./02-solution-design.md)

**Read this when:** you are new to LocalRag. It explains what problem the
product solves, who uses it, which requirements every change must respect, and
how people use it day to day. How it is built is explained in
[02 - Solution Design](./02-solution-design.md).

> **Proof of concept.** LocalRag has no sign-in, roles or per-document access
> control. Everyone who can open it can use every page, including Admin. Use it
> only on a trusted network and do not load protected or production data.

---

## 1. The problem

An organisation keeps its knowledge in a **SQL Server 2012** database of about
10 GB that keeps growing:

- some tables hold documents directly (PDF and Word files in binary columns);
- some tables hold paths or links to files stored elsewhere (a file server or
  an older web application);
- other tables hold text, HTML and business data such as orders.

People need to **ask questions in plain language** and get answers drawn from
that data, with a reference to the source of every fact. Administrators need
to control how the assistant behaves. Everything must run **on the
organisation's own hardware**, cost as little as possible and use free,
open-source software.

## 2. The product

LocalRag is a web chat assistant that:

1. indexes documents and selected database content into a local search index;
2. answers questions with a local language model, using the most relevant
   passages and, for order questions, live read-only database lookups;
3. shows the sources (citations) for each answer, with links to the original
   documents where possible;
4. lets an administrator set the system instruction, choose what to index,
   upload reference documents and run maintenance from an Admin page.

**How the answers are produced (RAG).** LocalRag uses *retrieval-augmented
generation*: content is split into small passages ("chunks") and each passage
is turned into a list of numbers (an *embedding*) that captures its meaning.
When a question arrives, it is embedded the same way, the passages with the
closest meaning are found in a vector database, and the language model writes
the answer from those passages only. Because the passages are known, each
answer can cite them.

## 3. Users

| User | Needs | In the product |
|---|---|---|
| **End user** | Ask questions in English, Urdu or Arabic; trust answers through citations. | Chat page (`/`). |
| **Administrator** | Connect the database, choose tables/columns, upload important documents, set the system instruction, fix failed items. | Admin page (`/admin`). |
| **Developer / operator** | Run, monitor, extend and deploy the system. | Docker Compose or host runs, health endpoints, logs, metrics. |

Roles are descriptive only: the application has no sign-in. See the scope in
section 5.

---

## 4. Requirements

Status: ✅ met · 🟡 partly met · ⚪ not yet met.

### 4.1 Core requirements

| # | Requirement | How LocalRag meets it | Status |
|---|---|---|:-:|
| R1 | **Lowest possible cost**; free, open-source components; no paid APIs. | .NET 10, Ollama, Qdrant, PostgreSQL, Tesseract and open-source libraries only. | ✅ |
| R2 | **Runs on the available hardware:** Intel Core Ultra 9, 32 GB RAM, Intel Arc GPU. | A 4-bit 8B chat model (`qwen3:8b`, ≈5 GB) and `bge-m3` embeddings run on this machine. CPU works today; GPU use works with a manually started native Ollama but is not configured or enforced. | 🟡 |
| R3 | **Use the SQL Server 2012 database** (≈10 GB, growing) as the main source. | Read-only access with SQL Server 2012-compatible queries; incremental ingestion through Change Tracking or full scans. Validated on the AdventureWorks sample at compatibility level 110; not yet on the real database. | 🟡 |
| R4 | **Index documents stored in tables** (PDF, Word). | `PdfBlob` and `WordBlob` mappings, plus Excel, CSV and images; English OCR for scanned pages. | ✅ |
| R5 | **Index files referenced by tables** but stored elsewhere. | `FileLink` mappings and file columns of SQL records download files over HTTP(S) from configured file sources (no auth, Basic or header auth). `Url` mappings index web pages. Windows and forms-login authentication are not supported yet. | 🟡 |
| R6 | **Web chat** that answers from the data **with citations**. | Blazor chat with streamed answers and a Sources list; links open web pages, linked files and uploaded originals. | ✅ |
| R7 | **Administrators can set the system instruction.** | Admin page, stored in PostgreSQL, applied to the next turn. | ✅ |
| R8 | **Data growth** must not require redesign. | Incremental change detection, a work queue, scale-out roles and index generations. Not yet load-tested at target size. | 🟡 |

### 4.2 Additional requirements

| # | Requirement | How LocalRag meets it | Status |
|---|---|---|:-:|
| R9 | **Any table, view or column** may hold useful content; names are not known in advance and no customer-specific code may be needed. | Admin schema browser builds `SqlRecord` mappings from the live catalog; composite keys and keyless tables are supported. | ✅ |
| R10 | **English, Urdu and Arabic** questions and content, including cross-language search. | `bge-m3` embeddings, answer-in-question-language instruction, right-to-left UI with bundled fonts. Urdu/Arabic OCR and a human review of answer quality are missing. | 🟡 |
| R11 | **Important reference documents** (policies, regulations) can be uploaded without a database. | Admin uploads stored in PostgreSQL, indexed by the worker, cited with a download link. | ✅ |
| R12 | **Live order questions** are answered from the database, never guessed. | Two fixed, parameterised SQL functions; the model must call them for order questions. Supported schemas: AdventureWorks (default) and AvelynPro. | ✅ |
| R13 | **Scanned and handwritten documents** become searchable. | English OCR for scanned PDF pages and images. No Urdu/Arabic OCR and no handwriting recognition yet. | 🟡 |
| R14 | **GPU required where available:** GPU-capable work must use an available GPU and fail clearly if a GPU is present but unusable. | Diagnostic and launcher scripts exist for native Windows Ollama; not enforced by the applications or Compose. | ⚪ |
| R15 | **Target scale:** up to 1,000 concurrent users; p95 time to first token ≤ 3 s (≤ 5 s when a SQL tool runs); ≈200,000 documents; ≈1% daily change. | Architecture supports scale-out (stateless web, shared state, queue-based workers). No GPU server, load test or capacity validation yet. | ⚪ |
| R16 | **On-premises only;** no data leaves the organisation. | No cloud services are called. | ✅ |

---

## 5. Scope of the proof of concept

**In scope**

- Chat with citations over indexed content and order lookups.
- Ingestion from SQL Server (documents, text, records, links), web pages,
  linked files and uploads.
- Admin page for configuration and maintenance.
- English, Urdu and Arabic text; English OCR.
- Docker Compose deployment on one host; development on Windows.

**Out of scope**

- Sign-in, user roles, permissions and per-document access control.
  Run only on a trusted network with non-sensitive test data.
- Production or protected data.
- Databases other than SQL Server; free-form "text-to-SQL".
- Cloud model providers.
- Kubernetes and high availability (later phase).

---

## 6. Constraints and assumptions

- SQL Server access is **read-only** through a dedicated login. Change Tracking
  should be enabled on tables used for documents, text columns and file links;
  other tables can be indexed by full scans.
- Files referenced from SQL are **downloaded by URL** from a configured base
  address; network shares are never mounted by the application.
- The embedding model must be the same for indexing and searching; changing it
  requires rebuilding the index.
- Model servers are reached only through the OpenAI-compatible `/v1` API, so
  any compatible server can replace Ollama.
- Until real data is available, the Microsoft **AdventureWorks2022** sample
  (restored at SQL Server 2012 compatibility) is the primary test source.

---

## 7. Quality checks

Two opt-in evaluations measure answer and retrieval quality
([03 - Getting Started](./03-getting-started.md#7-run-the-tests)):

| Evaluation | Passes when |
|---|---|
| Chat (`scripts\012-run-chat-evaluation.ps1`, 24 English/Urdu/Arabic questions, `qwen3:8b`) | SQL routing ≥ 90%; no missing or unrelated citations; no SQL calls for document-only or out-of-scope questions; every out-of-scope question answered with "I don't know"; answers in the question's script; median latency ≤ 15 s. |
| Retrieval (`scripts\013-run-embedding-evaluation.ps1`, self-made English/Urdu/Arabic set, `bge-m3`) | Recall@5 ≥ 0.8 within each language and ≥ 0.7 across languages; ≥ 80% of off-topic questions retrieve nothing above `Rag:ScoreThreshold`. |

Both use synthetic data. They must be repeated with representative documents
and questions before any real deployment.

---

## 8. Using LocalRag

This section is the user guide for the Chat and Admin pages. Installation is
covered in [03 - Getting Started](./03-getting-started.md).

### 8.1 Open the application

| How it was started | Address |
|---|---|
| Docker Compose | <http://localhost:8080> |
| `dotnet run` with the AdventureWorks profile | <http://127.0.0.1:5000> |
| Through the TLS proxy | `https://<your-dns-name>:8443` |

Use **Chat** to ask questions and **Admin** to manage content. The ingestion
worker must be running for new content to be indexed.

### 8.2 Ask questions

1. Open **Chat**.
2. Type a question and select **Send** (or press Enter), for example
   "What does the security policy say about reporting lost devices?" or
   "What is the status of order 43659?".
3. The answer appears while it is being written. Select **Stop** to cancel it.
4. Check the **Sources** list under the answer:
   - web pages, linked files and uploaded documents open in a new tab;
   - labels can include a page or sheet, for example `Document #7, page 4 (OCR)`;
   - order results show as `Order #<id>`.
5. Ask follow-up questions in the same conversation. The address changes to
   `/c/<id>`; bookmark it to return to the conversation later. Conversations
   are deleted after 90 days without activity.

Tips:

- Ask in English, Urdu or Arabic; the answer uses the language of the
  question. Urdu and Arabic text is shown right to left.
- Order numbers can be typed with Arabic-Indic digits (for example ٤٣٦٥٩).
- If nothing relevant is indexed, the assistant says it does not know instead
  of guessing. Rephrase the question or check that the content is indexed.
- A citation shows where information came from; it does not guarantee that
  every detail of the answer is correct.
- If you see "busy" or "turn limit" messages, wait a moment. Each web server
  accepts 10 questions per minute in total (everyone shares one identity
  because there is no sign-in) and writes only a few answers at once.

### 8.3 Upload important documents

Use this for reference documents such as policies, regulations or standards.
No database connection is needed.

1. Open **Admin → Important documents**.
2. Select up to **20 files** at a time, each up to **20 MiB**. Repeat to add
   more; there is no limit on the total number.
3. Supported files: PDF, DOCX, XLSX, CSV, TXT, HTML/HTM, PNG, JPG/JPEG,
   TIF/TIFF, BMP and GIF. The real format is detected from the content.
4. Select **Refresh status** to follow progress: `Pending` → `Indexed`.
   - `Failed`: read **Details** (for example encrypted, corrupt, or no
     readable text), fix the cause and select **Retry**.
   - `Pending re-index`: the index was rebuilt; the document will be indexed
     again automatically.
5. **Remove** deletes the document and its indexed content. To replace a
   document, remove it and upload the new version.

Scanned documents are read with English OCR only; handwriting is not
recognised.

### 8.4 Connect a SQL Server database

1. **Admin → SQL Server Connection (read-only login):** paste a connection
   string for a login that can only read, tick the confirmation and select
   **Save Connection and Rebuild**. The connection is tested and stored
   encrypted. Admin shows the effective endpoint, database and connection
   string with the password masked; this unauthenticated demo does not reveal
   database passwords.
2. The ingestion worker applies it on its next cycle. This **deletes the
   current index and the source selection** and starts a new, empty index
   (uploaded documents are kept and re-indexed). Select **Refresh connection
   status** until it reports that the connection is active.
3. While a connection or selection change is applied, only one ingestion worker
   (in `All` mode) should run. Ask your operator if unsure.

Example for a local SQL Server with Windows authentication (trusted test
server only):

```text
Server=localhost\SQLEXPRESS;Database=AvelynPro;Integrated Security=True;Encrypt=True;TrustServerCertificate=True
```

A connection configured by the operator on the server works the same way; a
connection applied on the Admin page takes precedence over it.

### 8.5 Choose what to index

**Tables, views and columns (recommended)**

1. SQL ingestion is **off by default**; no SQL tables or columns are indexed
   until selected. In **Admin → SQL Server Schema → Browse tables and views**,
   the list shows each object, whether it is a view and whether Change Tracking
   is enabled.
2. Check **Ingest** for a table or view to select its supported columns, then
   choose **Columns** to review or refine that selection. For each column choose:
   - **Include as text** - indexed as searchable text;
   - **Metadata** - stored with the text and usable in labels and headers;
   - **File source ID (optional)** - for a column holding a file path or link,
     the id of a file source configured on the worker by the operator.
3. Optionally enter an **Optional record header template** such as
   `Case {CaseNumber} - {Title}` to give every passage context.
4. Select **Add selected columns** or **Update table selection** to stage this
   table's choices (use **Select all supported columns** only when desired).
   Repeat for other tables. You can also apply the currently open column
   selection directly with **Index selection / Rebuild index**.
5. Review the selected tables and columns, tick the confirmation and select
   **Index selection / Rebuild index**. The worker rebuilds the index using
   only that selection. The Admin page shows per-table indexed, failed,
   queued and processing counts; refresh progress for current counts.

Tables with Change Tracking are updated incrementally. Tables without it, and
views, are re-scanned every cycle, which is slower for large tables.

**Single columns (manual mappings)**

Under **Ingestion Sources** you can add a mapping by hand: table, key column,
source column, a kind (**PDF BLOB**, **Word BLOB**, **URL**, **Text / HTML /
XML column** or **File link** with its file source id) and a label template
such as `Document #{KeyValue}`. Select **Add**, then **Save Sources**. These
mappings need SQL Server Change Tracking on the table (except URL). **Save
Sources** is disabled when the list contains table selections from the schema
browser; use **Apply selection and rebuild** instead.

### 8.6 Other administration

| Section | What you can do |
|---|---|
| **System Instruction** | View the active instruction (the saved Admin instruction or, when none is saved, the built-in default), edit it and select **Save Instruction**. Changes apply to new questions within about 30 seconds. |
| **Maintenance → Reset Vector Store** | Rebuild the whole index from the sources and uploaded documents. Answers miss content until it is indexed again. |
| **Maintenance → Re-ingest From Scratch** | Process every source again without first emptying the index. |
| **Ingestion queue** | See pending, claimed and dead-lettered work. For a dead-lettered item, **Requeue** tries again; **Discard** gives up and keeps the error for reference. |
| **Ingestion progress** | See indexed and failed row counts and the current queue state for each selected table; refresh to load current counts. |
| **Tracked document statuses** | See indexed, failed and dead-lettered counts and the latest failures; **Retry** a failed item. |

Maintenance actions run in the background on the worker's next cycle.

The **Ingestion worker** panel in the left sidebar (under Chat and Admin, on
every page) shows whether ingestion is running: **Working** with the current
step (for example which table is being scanned or which queued item is being
indexed), **Idle** with the time until the next cycle, **Retrying after error**
with a short error, or **Stopped** with when the worker was last seen. It
refreshes every 5 seconds.

### 8.7 Common issues

| Problem | What to check |
|---|---|
| The page does not open | Is the application running? Are you using the right address (8.1)? |
| An upload stays `Pending` | Is an ingestion worker running? The **Ingestion worker** panel in the sidebar shows **Stopped** when none is. |
| An upload or document `Failed` | Read the details: encrypted, corrupt, unsupported or empty files cannot be indexed. Fix and **Retry**. |
| A scanned document is not found | Only English text can be read from images; handwriting is not supported. |
| Database content is missing | Check the connection status, the selected sources, the ingestion queue and failures, and whether the table needs Change Tracking. |
| Nothing changes after an Admin action | The worker may be stopped, or a maintenance action may be failing; ask the operator to check the worker log. |
| A cited uploaded document does not open | It was removed; upload it again if still needed. |
| Answers ignore order data | The SQL connection may be missing, or the database is not one of the supported order schemas. |

---

**Next:** [02 - Solution Design](./02-solution-design.md) - how the system works end to end.
