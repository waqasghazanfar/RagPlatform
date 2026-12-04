# 08 - Development Plan and Progress Tracker

**Document 8 of 8** · Previous: [07 - Project Guidelines](./07-project-guidelines.md)

**Last updated:** 2026-12-04 · **Do next:** Step 1 (make CI green again)

**Read this when:** you choose what to work on next or record progress. Every
remaining task appears once, in the order to work on it, with a one-line
description. The design documents (02-06) explain the details.

🟢 Done · 🟡 Partly done · ⚪ To do · 🔴 Blocked (needs an external input)

> LocalRag is an unauthenticated proof of concept. Keep it on a trusted network
> and do not load protected or production data.

---

## Current state (checked 2026-11-30)

- 🟢 Release build with CI settings: **0 warnings, 0 errors** (SDK 10.0.100).
- 🔴 **CI is red:**
  - the locked restore fails with SDK 10.0.100 (`NU1004`, web lock file) → **B.1**;
  - unit tests: **435 passed, 2 skipped, 1 failed**
    (`IngestionRoleRegistrationTests`, `Processor` role) → **B.2**.
- 🟢 AdventureWorks end to end: 907 rows indexed into 786 chunks in about
  4 minutes on a CPU; chat answers with SQL and document citations in English
  and Arabic (last run 2026-11-26).
- 🟢 Quality evaluations pass for `qwen3:8b` and `bge-m3` (last run 2026-11-26):
  24-question chat suite with 100% SQL routing and an 8.5 s median on a CPU;
  English/Urdu/Arabic and cross-language retrieval targets met.

---

## The steps at a glance

```mermaid
flowchart LR
    S1["1. Foundation and<br/>build health"]:::partly --> S2["2. Safe source<br/>identity"]:::done
    S2 --> S3["3. Reliable<br/>ingestion"]:::done
    S3 --> S4["4. Connect<br/>sources"]:::partly
    S4 --> S5["5. Documents and<br/>languages"]:::partly
    S5 --> S6["6. Retrieval<br/>quality"]:::todo
    S6 --> S7["7. GPU and production<br/>readiness"]:::todo
    S7 --> S8["8. Later"]:::todo
    classDef done fill:#c8e6c9,stroke:#2e7d32,color:#1b5e20
    classDef partly fill:#fff59d,stroke:#f9a825,color:#4e342e
    classDef todo fill:#eeeeee,stroke:#757575,color:#212121
```

Task id prefixes: **B** build · **RF** records and files · **SC**/**SI**
ingestion · **DF** documents · **ML** languages · **SR** retrieval ·
**G**/**SL** GPU and models · **SX**/**SO**/**SW**/**SS**/**SV**/**ST**/**H**
production readiness · **SD** Kubernetes. Ids are stable; code comments refer
to some of them (see the last section).

---

## Steps (work from top to bottom)

### Step 1 · 🟡 Foundation and build health ← start here

- 🟢 .NET 10 solution with central package versions, lock files, CI workflow,
  Dockerfiles, Compose, health checks and OpenTelemetry.
- 🟢 Chat with streaming, saved conversations, citations and admission limits;
  Admin page.
- 🟢 Local models through the OpenAI-compatible API (`qwen3:8b`, `bge-m3`);
  order lookup tools for AdventureWorks and AvelynPro.
- 🟢 Chat and retrieval quality evaluations in English, Urdu and Arabic.
- ⚪ **B.1** Make the locked restore pass with SDK 10.0.100: regenerate
  `src/LocalRag.Web/packages.lock.json` with that SDK (or move `global.json`
  and CI to the newer SDK).
- ⚪ **B.2** Fix `IngestionRoleRegistrationTests`: the `Processor` role now runs
  `QueuedAllIngestionRunner` (uploads, then the queue).
- ⚪ **B.3** Fix `scripts/010-start-localrag-verified.ps1` to pass `Llm:Chat:*` and
  `Llm:Embedding:*` keys instead of legacy keys that `appsettings.json`
  overrides.
- ⚪ **B.4** Clean-ups: the stale `css/app.css` link in `Error.cshtml`; the
  unused `SystemInstruction` appsettings section and
  `ConfigurationSystemInstructionProvider`; the `DbSqlConnectionStringProvider`
  comment (an applied Admin connection wins); the doc list in the `Docs`
  folder of `RagPlatform.sln` (use the numbered docs) and the doc path in the
  `docker-compose.yml` header; Pester 5 syntax for the script tests.
- 🟡 **B.5** One-command setup for a new Windows, macOS or Ubuntu machine
  (`scripts/001-setup-machine.ps1` and `.sh`; see
  [03 - Getting Started](./03-getting-started.md#one-command-setup-on-a-new-machine)).
  Done: Windows plan and dry runs under Windows PowerShell 5.1 (not yet under
  PowerShell 7), Pester tests of the script and of the script paths.
  To do: run it end to end on a clean Windows machine, an Apple silicon Mac and
  Ubuntu 22.04/24.04 (Docker install, native Ollama on macOS, SQL Server under
  Rosetta, Tesseract OCR native libraries on macOS arm64).

### Step 2 · 🟢 Safe source identity

- 🟢 Point IDs include the mapping scope, so mappings never overwrite each other.
- 🟢 Old development vectors were deleted; collections use 1024-dimension
  `bge-m3` vectors.
- 🟢 The AdventureWorks index was built from scratch; **Reset Vector Store**
  rebuilds the same point IDs.

### Step 3 · 🟢 Reliable ingestion

- 🟢 PostgreSQL work queue with `All`/`Detector`/`Processor` roles, leases,
  fencing and per-source locks (**SI.1**, **SI.2**).
- 🟢 Bounded Change Tracking reads, snapshots, delete/replace semantics,
  statuses and retries, embedding batches, conditional URL checks
  (**SC.1**-**SC.6**).
- 🟢 Dead letters with Admin **Requeue** and **Discard**.
- 🟢 URL rows remove stale vectors when their link changes or the row disappears.
- 🟢 Index generations isolate resets from late writes.

### Step 4 · 🟡 Connect sources

- 🟢 The AdventureWorks test database is the primary source for now.
- 🟢 Generic SQL ingestion: schema browser (**RF.2**), table and column
  selection, composite keys, keyless tables and views, full scans, metadata
  and record headers.
- 🟢 Files linked from SQL rows: link resolver (**RF.4**), safe downloader
  (**RF.5**), None/Basic/Header authentication, file columns as record parts.
- 🟢 Important-document uploads, re-indexed after resets.
- 🟢 Retrieval score threshold 0.45 (**SR.8**).
- ⚪ **RF.1** Index each selected text column as its own part instead of one
  combined text part (completes **RF.7**, record parts).
- ⚪ **SC.10** Detect deleted rows for `Url` mappings (today they are cleaned up
  only when processed again).
- ⚪ **SI.6** Show URL mappings in the Admin document-status dashboard.
- ⚪ **SI.5** Re-ingest selected mappings only (a selection is rejected today and
  the command would stay pending).
- ⚪ **DF.17** Cache extracted text by content hash, so record context changes
  do not re-download and re-extract linked files.
- 🟡 **RF.3** Support tables without Change Tracking for `PdfBlob`, `WordBlob`,
  `Excel`, `Csv`, `Image`, `Text` and `FileLink` mappings (works for
  `SqlRecord` only).
- ⚪ **RF.8** Retrieval filters by record metadata (for example limit a question
  to one table).
- ⚪ **RF.10** Admin report of file download outcomes (counts by reason).
- 🔴 **RF.0** Collect deployment inputs: representative records, the file
  service base URL and authentication, a read-only service account.
  - 🔴 **RF.6** Windows (Negotiate/NTLM) and forms-login file authentication
    (None/Basic/Header done).
  - 🔴 **RF.11** End-to-end file-link test with the real file service
    (synthetic HTTPS tests done).
  - 🔴 **RF.12** Validate ingestion on the real database with an isolated state
    database and index and a least-privilege login.
- 🔴 **RF.13** Decode AvelynPro order status codes in the SQL tool (needs the
  code meanings).

### Step 5 · 🟡 Documents and languages

- 🟢 Content-based format detection (**DF.2**) and clear permanent failure
  reasons.
- 🟢 PDF pages and Excel sheets cited by location; English OCR for scanned
  pages and images; SQL text/HTML/XML columns (**DF.19**).
- 🟢 `bge-m3` chosen by the English/Urdu/Arabic retrieval evaluation
  (**ML.0**, **ML.1**); right-to-left chat with bundled fonts (**ML.7**);
  answers in the question's language and Arabic-Indic order digits (**ML.6**).
- ⚪ **ML.2** Normalise text (NFKC, remove tatweel and zero-width characters) at
  indexing and query time.
- ⚪ **ML.4** Chunk by model tokens (500/50) instead of words.
- ⚪ **ML.3** Store a language tag on each chunk (display and analytics only).
- ⚪ **DF.5** Word structure: headings, tables, headers and footers, footnotes,
  text boxes; remove the parsing project's warning opt-out.
- ⚪ **DF.3** Enforce extraction limits before parsing (bytes, pages, rows,
  cells, time, zip-bomb guard).
- 🟡 **DF.4** OCR PDF pages with too little text, not only empty pages; detect
  reversed right-to-left text.
- 🟡 **DF.1** Structured extraction results: locators (page, sheet, row,
  heading) as payload fields, warnings, transient failure reasons.
- ⚪ **DF.12** Admin extraction report (format, method and outcome per document).
- ⚪ **DF.14** Extraction metrics (formats, OCR pages, failures by reason).
- 🟡 **DF.15** Self-made fixtures covering every supported format and failure.
- ⚪ **DF.6** Older and macro Excel formats (`.xls`, `.xlsm`, `.xlsb`);
  spreadsheet row ranges in citations.
- ⚪ **DF.7** CSV/TSV and text files: detect encoding and separator.
- ⚪ **DF.9** Legacy formats (`.doc`, `.rtf`, `.odt`, `.ods`, `.ppt`, `.pptx`),
  for example through an Apache Tika sidecar (**DF.10**, **DF.13**).
- ⚪ **DF.8** Urdu and Arabic OCR with pinned Tesseract `urd`/`ara` models.
  - 🔴 The accuracy check needs real scans.
- ⚪ **ML.9** Right-to-left and Urdu/Arabic labels on the Admin page (optional).
- 🔴 **DF.18** Handwriting OCR with a vision-language model (needs a GPU and
  samples).
- 🔴 **ML.8** Human review of Urdu and Arabic answers; re-run the retrieval
  evaluation with real documents (needs a reviewer and documents).

### Step 6 · ⚪ Retrieval quality

- ⚪ **SR.3** Rebuild the index in the background and switch when complete, so a
  reset never serves an empty index.
- ⚪ **SR.5** Hybrid search: sparse keyword vectors plus dense vectors with rank
  fusion (needs a re-index), together with **ML.5** Urdu/Arabic tokenisation.
- ⚪ **SL.8** Make the model context window configurable instead of the fixed
  8,192 tokens.
- ⚪ **SR.6** Optional reranker.
- ⚪ **SR.2** Tune the collection for the target size (on-disk vectors,
  quantization, payload indexes).
- 🔴 **SR.7** Evaluation set of 50-100 representative questions with recall and
  MRR (needs documents).

### Step 7 · ⚪ GPU and production readiness

- 🟡 **G.1** Pin a GPU-capable model runtime (native Windows Ollama 0.40.16 with
  Vulkan verified by hand).
- 🟡 **G.2** Give the model server GPU access in the deployment (NVIDIA Compose
  override exists; Apple Metal and Intel Vulkan use native host Ollama).
- 🟡 **G.3** Verify GPU memory use for both models (diagnostic script exists;
  startup/readiness enforcement and hardware-matrix validation remain).
- ⚪ **G.4** Evaluate an Intel NPU inference backend and confirm support for the
  chat and embedding models before adding NPU execution.
- ⚪ **SL.2** Model gateway (for example LiteLLM) in front of model pools.
- ⚪ **SL.4** Token usage metering.
- ⚪ **SO.1** Validate time-to-first-token and token-usage telemetry.
- 🟡 **SX.1-SX.4** Production Compose: resource limits, health checks and
  restart policies for all services (TLS proxy exists).
- ⚪ **SX.5** Backup and restore (PostgreSQL, Qdrant snapshots) with a restore
  drill.
- ⚪ **SX.6** Operations runbook.
- 🟡 **SW.6** Tests for circuit reconnect, stop/cancel and two web replicas
  behind the proxy.
- 🟡 **SS.7** Conversation table growth (90-day cleanup exists; partitioning
  to do).
- 🟡 **SI.8** Failover tests with real process/network loss; fence Qdrant writes
  when a lock session is lost during a call.
- ⚪ **SI.7** Compose layout for one detector plus N processors.
- ⚪ **SV.2** Failure drills (lose any container without data loss).
- 🔴 Needs a GPU server:
  - **SL.3** Separate GPU pools for chat, embeddings and vision.
  - **SL.7** Serving defaults on the GPU server (thinking off, context length).
  - **ST.2** Serving benchmark.
  - **SV.1** Load test: 1,000 users, p95 time to first token ≤ 3 s (≤ 5 s with
    SQL).
  - **SV.3** Record the capacity model.
- 🔴 Needs other inputs:
  - **ST.3** Ingestion baseline on about 1,000 real documents.
  - **H.4** TLS certificate for the real DNS name.
  - **SC.9** Point the chat SQL tools at a read replica.

### Step 8 · ⚪ Later

- ⚪ **SD.1-SD.6** Kubernetes: non-root read-only containers, Helm chart with
  autoscaling, PostgreSQL operator, Qdrant cluster, network policies, secrets,
  CI/CD.
- ⚪ **SR.4** Qdrant cluster with replication.
- ⚪ **9.1-9.4** Other model providers (only with data-residency approval).

---

## Do next, in order

1. **B.1**, **B.2** - CI green.
2. **B.3**, **B.4** - tooling and clean-ups.
3. **ML.2**, **ML.4**, **ML.3** - they change stored chunks, so finish them
   before indexing real content.
4. **RF.1**, **SC.10**, **SI.6** - remaining source gaps.
5. **DF.5**, **DF.3**, **DF.4** - document quality.
6. **SR.3**, then **SR.5** - safer rebuilds, then hybrid search (needs a
   re-index).
7. When inputs arrive: **RF.0** → **RF.12**; with a GPU server → the 🔴 items
   of Step 7.

---

## Blocked items and what unblocks them

| Input needed | Unblocks |
|---|---|
| Representative records, file service URL and authentication, a read-only account | RF.0, RF.6, RF.11, RF.12 |
| AvelynPro order status meanings | RF.13 |
| Real documents and questions (English/Urdu/Arabic) | ML.8, SR.7, ST.3, the DF.8 accuracy check |
| A GPU server | DF.18, SL.3, SL.7, ST.2, SV.1, SV.3 |
| Read-replica details | SC.9 |
| A TLS certificate | H.4 |

## Out of scope

Sign-in, user roles, permissions, per-document access control and user-scoped
SQL. The application stays on a trusted network without protected data.

## Task ids referenced in code

| Id | Where | Meaning |
|---|---|---|
| G.1-G.3 | `docker/docker-compose.yml` | GPU runtime, GPU access, GPU readiness check. |
| RF.4 | `FileLinkResolver` | Resolve file links against a file source. |
| RF.5, RF.6 | `FileDownloader`, `FileFetchException` | Download files safely; file-source authentication. |
| RF.4-RF.7 | `FileLinkIngestionPipeline` | File-link ingestion and record file parts. |
| RF.11 | `AdventureWorksFileLinkIntegrationTests` | File-link end-to-end tests. |
| ML.0 | Embedding evaluation tests and fixture, `VectorStoreOptions` | English/Urdu/Arabic retrieval evaluation that chose `bge-m3`. |

## Updating this document

- At the end of each work session: change the emoji of finished items, add a
  short note only when something is blocked, and update **Last updated**,
  **Do next** and **Current state**.
- Never reuse a task id. A new task gets the next free number in its group (for
  example **RF.14**) and goes into the step where it should be done.
- When a task changes behaviour, also update the document that owns it
  ([07 - Project Guidelines, section 8](./07-project-guidelines.md#8-documentation-rules)).
