# LocalRag - Simple Progress Tracker

**Last updated:** 2026-11-26

Start at **Step 1** and follow the steps in order. A blocked item does not
prevent work on another item that does not depend on it.

- 🟢 **Done** - completed and checked.
- 🟡 **In progress** - started but not finished.
- ⚪ **To do** - not started or still needs verification.
- 🔴 **Blocked** - needs an external service, information, or approval.

> **Current use:** This is an unauthenticated development proof of concept.
> Keep it on a trusted network and do not load protected or production data.
> User roles, permissions, and document access controls are outside the current
> project scope; this does not add protection to the application.

## What is already working

- 🟢 The solution builds with .NET 10; the chat UI, local model connection,
  vector store, document parsers, and basic ingestion are implemented.
- 🟢 The Release build passes with warnings treated as errors. The previous
  full local run (2026-11-26) passed 374 unit tests (two opt-in evaluations skipped),
  the five model integration tests, nine Qdrant integration tests, eight
  AdventureWorks SQL Server integration tests (including file links), and 30
  Pester script tests.
- 🟢 After view support and reset fencing, the solution build passed with zero
  warnings/errors; focused runs passed 18 vector-store tests, 14 PostgreSQL
  state tests, and all 14 opt-in AdventureWorks SQL Server integration tests.
- 🟢 Both opt-in model evaluations pass: the 24-question chat suite for
  `qwen3:8b` achieved 100% SQL routing (including an Arabic-Indic order ID),
  5/5 out-of-scope refusals, valid expected citations, zero localized-script
  failures, and an 8.5 s median on CPU. The English/Urdu/Arabic embedding
  suite also passes for `bge-m3`. Manual review still flags Urdu fluency and
  mixed-script place-name rendering; passing the script check is not a quality
  guarantee.
- 🟢 End to end on the AdventureWorks test database: a persistent index built
  from scratch (kept in the `localrag_adventureworks` collection and state
  database), updated through change tracking, and chat answers with SQL and
  document citations in English and Arabic.
- 🟢 Vector point IDs include the source-mapping identity. Because nothing has
  been released, old development vectors are deleted rather than migrated.

## Step-by-step plan

### 1. 🟢 Get a clean, repeatable build and test run

- [x] 🟢 Fix the orchestration nullable warning; the orchestration project
      rebuilds with CI warnings treated as errors.
- [x] 🟢 Fix the web project's `KnownNetworks` deprecation.
- [x] 🟢 Run the locked restore, Release build and unit tests with CI settings.
- [x] 🟢 Rerun the PostgreSQL tests; the sync-state suite passed all 38 tests.
- [x] 🟢 Run the eight Qdrant integration tests and the queue-lock integration
      test against isolated services.
- [x] 🟢 Run the five model integration tests with `qwen3:8b` and the
      embedding model, with `LOCALRAG_REQUIRE_INTEGRATION=1` (2026-11-26, host
      Ollama 0.40.17 on CPU; rerun after the embedding switch to `bge-m3`).
      The tests and evaluations now delete the Qdrant collections they create;
      132 leftover test collections from earlier runs were removed.
- [x] 🟢 Run the separately opted-in model quality evaluation. The first run
      missed one SQL route because Ollama ignores `tool_choice`; the
      orchestrator now holds back text on order questions until a SQL tool call
      is seen and retries once with a reminder. Later runs passed every gate.
      A code review also found that a SQL citation was silently dropped when
      any text was streamed before the tool ran (an `AsyncLocal` scope lost
      across `yield`); the scope is now re-attached at every step.

**Note:** these runs used the CPU. GPU execution is still tracked in Step 6.
The lock file `src/LocalRag.Web/packages.lock.json` changes when restored with
SDK 10.0.404 instead of the pinned 10.0.100; do not commit that change. A
local, git-ignored `src/LocalRag.Web/appsettings.Development.json` on the dev
machine still selected the removed `mistral` model, which broke every chat turn
when the web app ran in Development; that override was removed.

### 2. 🟢 Finish safe source identity

- [x] 🟢 Verify matching row keys in different source mappings do not
      overwrite or delete each other's new vectors, including updates and replay.
- [x] 🟢 Delete existing development vectors instead of migrating them
      (pre-release decision). The dev machine's `localrag` collection was empty
      and has been deleted so it is recreated with 1024-dimension vectors. Any
      other development environment must delete its `localrag` collection and
      reset sync state before indexing again; the app now refuses to start
      against a collection with the wrong vector size.
- [x] 🟢 Build the first AdventureWorks test index from scratch
      (2026-11-26): from an empty state database
      and collection, `--init` plus one worker run indexed all 907 rows into
      786 vectors in about 4 minutes on CPU, with no errors, one attempt per
      row, every point carrying its mapping scope and no duplicate chunk
      positions. Further cycles added nothing. **Reset Vector Store** (the
      Admin rebuild path) then rebuilt it with exactly the same 786 point IDs.
      The index persists in the `localrag_adventureworks` collection and the
      state database of the new loopback PostgreSQL
      (`.\docker\start-dev-postgres.ps1`).
  - [x] 🟢 Fixed while verifying it through the web app: the worker and web
        app both bound port 5000 on the host (the worker now uses 5081), the
        web launch profile was invalid JSON so profile selection only worked
        by accident (now explicit `AdventureWorks` launch profiles), the chat
        page was not interactive outside Development (`blazor.server.js`
        returned 404), and the SQL tool reported totals in the server's
        currency (pounds on this machine) and would use a Hijri calendar on
        an `ar-SA` server (now culture-invariant).
- [x] 🟢 Build the primary-source index from scratch: **AdventureWorks is the
      primary source for now** (user decision, 2026-11-26). Its existing index
      satisfies this milestone; it is not an index of a different real source.
      Rechecked: 907 indexed rows, 786 vectors, no failed or pending work, all
      vectors scoped and no duplicate positions; SQL and retrieval checks
      passed. The default host launch profiles now use AdventureWorks.
      Future non-AdventureWorks source onboarding remains blocked in Step 4.

### 3. 🟢 Finish reliable ingestion

- [x] 🟢 Track each URL row's previous URL so changes and deletes remove stale
      vectors correctly (`UrlRowSyncState`, migration `AddUrlRowSyncStates`).
- [x] 🟢 Test queue processing after worker interruption and lock loss
      (shutdown, timeouts, unexpected errors, lost claims; unit-tested).
      Detecting a lost advisory lock *during* processing is part of crash
      recovery (SI.8).
- [x] 🟢 Complete queue-backed `All` mode (`QueuedAllIngestionRunner`: admin
      commands → detector → queue processor each cycle; legacy inline
      `IngestionRunner` removed).
- [x] 🟢 Finish retry/dead-letter operations: Admin page **Requeue** (closed
      as superseded when newer work exists) and **Discard** (keeps the last
      error); PostgreSQL-tested.

### 4. 🟡 Connect sources (AdventureWorks primary for now)

- [x] 🟢 **Current primary source: Microsoft AdventureWorks2022 sample.**
      `.\docker\start-adventureworks.ps1 -AcceptEula` runs SQL Server 2022
      Developer on `127.0.0.1:14333`, restores the database at SQL Server 2012
      compatibility, enables change tracking on four tables and creates a
      read-only login. See
      [Getting started](./getting-started.md#4a-test-with-the-adventureworks-sample-database).
- [x] 🟢 The ingestion database is configuration: `Sql:ConnectionString`
      (optionally without its password plus `Sql:PasswordFile`) and
      `Ingestion:Sources`, so any database can be set per process. The
      `AdventureWorks` profile (`--launch-profile AdventureWorks`) is a ready
      example. A successfully applied Admin connection overrides configured and
      legacy values; applying it requires a confirmed index and state reset.
- [x] 🟢 SQL text, HTML and XML columns can be ingested (content kind `Text`,
      schema-qualified tables). Tested end to end: product descriptions in six
      languages, reviews, catalog and résumé XML; incremental updates are
      re-indexed through change tracking.
- [x] 🟢 SQL tools query AdventureWorks sales orders (status, customer, total);
      chat answered "order 43659" with the SQL citation.
- [x] 🟢 Testing on a real SQL Server found and fixed two bugs: change-tracking
      rows could never be read (column order) and integer keys failed.
- [x] 🟢 Schema-independent ingestion: after configuring a SQL Server
      connection, discover its tables and columns, allow selecting a whole
      table or individual columns, and generate bounded ingestion queries
      from the selection (RF.1-RF.3). This must not require application code
      tailored to each customer's schema. The Admin page now supports selecting
      all or multiple columns as one mapping per table. Composite keys and
      content-identity scans for tables without suitable keys are supported.
      Tables and views are catalogued; views and tables without change tracking
      use full scans. Reset/connection/selection changes use generation-scoped
      Qdrant collections and sync state, preventing late writes from an old
      worker run from appearing in the active index, even after lock-session
      loss. The opt-in AdventureWorks SQL Server suite passed, including the
      view catalog and keyless scan integration test.
  - [x] 🟢 Browse the visible SQL Server tables and columns in Admin, including
        data types, primary-key flags and change-tracking status. Catalog reads
        are paged and use the effective configured connection; verified against
        AdventureWorks and in the browser.
  - [x] 🟢 Select all or multiple individual columns as one record mapping.
        An isolated browser test indexed all 16 Department rows with all four
        columns and ProductReview rows with both selected columns.
  - [x] 🟢 Connection and selection changes validate the staged request, switch
        to a new Qdrant index generation, clear generation-scoped sync state,
        and activate the Admin connection or selected mappings. Shared/exclusive
        PostgreSQL advisory locks coordinate cooperating workers; pending
        commands pause detection and queue processing. Old work can finish only
        against its captured, inactive generation, so a lost lock session no
        longer lets its Qdrant writes contaminate the rebuilt index. Keep all
        workers updated and follow the single-worker procedure (stop additional
        workers and run one worker in `All` mode), since staged-setting
        publication is not atomic with the generation switch.
  - [x] 🟢 Tables without change tracking use full scans; composite keys work,
        and tables without suitable keys use content hashes. Unsupported column
        types are rejected explicitly. Isolated browser/worker tests verified
        updates and deletes for composite and keyless test tables; duplicate
        selected keyless rows share one identity.
- [ ] 🔴 Validate a future non-AdventureWorks deployment with its own
      representative schema and samples; file-service URL and authentication
      are needed only if that deployment has linked files. These are deployment
      inputs, not prerequisites for implementing generic ingestion.
  - [x] 🟢 Connected to `AvelynPro` on `localhost\SQLEXPRESS` using Windows
        authentication and verified application catalog discovery without
        reading or indexing records during discovery. The database has 74 visible tables and
        no change-tracked tables, so `SqlRecord` mappings need full scans.
  - [x] 🟢 On the same SQL Server instance, an isolated temporary database
        with a synthetic `dbo.Category` (`Id`, `Name`) verified the actual
        full-scan detector, PostgreSQL queue, Qdrant retrieval, update and
        delete paths. It used fabricated values and deterministic test vectors,
        not AvelynPro records or a real embedding model; temporary resources
        were removed. This is not a representative deployment validation.
  - [ ] 🔴 The user confirmed AvelynPro is a safe play database. End-to-end
        ingestion validation still needs selected representative records and an
        isolated state database and index. Use a least-privilege read-only
        Windows identity where possible; the current login is sysadmin. If the selected
        records include linked files, their file-service details are also needed.
        Do not switch or reset the existing AdventureWorks index for this test.
- [x] 🟢 AvelynPro live order lookup: opt in with
      `Sql:OrderLookupSchema=AvelynPro`. The existing order-by-ID and customer
      search tools use parameterized `dbo.Order`/`dbo.Customer` queries, with
      a 20-result cap. The tool reports the creation date, gross amount and
      raw status code; its meaning is not known and is not guessed. Tested a
      real AvelynPro order and isolated synthetic customer, null, wildcard and
      limit cases. Current play data has no named-customer orders, so a real
      positive customer search was not verified. Web orders are not included.
      AdventureWorks remains the default; these tools are separate from generic
      ingestion. Status-code meanings remain a business input for future work.
- [x] 🟢 **File-path mappings (RF.4-RF.6, file part of RF.7).** Content kind
      `FileLink`: a column holding a file link (relative, backslash, UNC or
      drive path, or an allowed absolute URL) is resolved against a configured
      file source (`Ingestion:FileSources:{id}`: base URL, allowed hosts,
      prefixes to strip, authentication `None`, `Basic` or `Header` over HTTPS)
      and downloaded with redirects checked by hand, a size cap and conditional
      requests. Each record keeps its own chunks with the file's URL, so the
      chat citation opens the file; Urdu and Arabic file names work. Login
      pages, denied access, invalid links and missing files fail with a reason
      and are never indexed; a link change replaces the record's chunks, and a
      file missing on two consecutive checks is removed. Change tracking finds
      record changes and deletes; indexed files are rechecked every
      `UrlRecheckInterval`. Tested with a real SQL Server table and an HTTPS
      file server with Basic authentication, and end to end in the worker and
      chat (English and Urdu answers citing the linked files).
- [ ] 🟡 Multi-part records: several text and file columns per record (RF.1,
      RF-D1); Windows and forms-login authentication wait for RF.0 🔴; linked
      file parts still need representative-data verification 🔴.
  - [x] 🟢 The chunk embedder accepts an optional record header and adds it to
        every embedding input without changing stored chunk text. SQL record
        ingestion now renders the configured header from mapped values.
  - [x] 🟢 The vector-store layer supports part-scoped IDs and deletion, plus
        record metadata limited to 2 KiB of UTF-8 JSON. Qdrant tests verify
        part, row and mapping isolation; the previous non-part ID encoding is
        unchanged. Part replacement also removes stale chunks when the same
        source version is replayed with shorter content.
  - [x] 🟢 SQL record mappings can separately select scalar metadata columns;
        those fields are included in change-detection reads, stored on chunks,
        and usable in citation-label and embedding-only header templates.
        Metadata exceeding 2 KiB of serialized UTF-8 JSON fails before
        embedding. Focused tests cover rendered headers, unchanged chunk text,
        payload metadata and the size limit.
  - [x] 🟢 File-link columns can be selected as independent `SqlRecord` parts.
        Each is bound to a worker file source, carries record metadata/header
        and a file URL citation, and has independent rechecks, replacement and
        missing-file state. A real SQL Server and HTTPS test covered two files,
        metadata updates and row deletion; unit tests cover keyless records,
        failures and conditional rechecks. Metadata changes currently redownload and
        re-extract files because DF.17's extracted-text cache is not implemented.
        SQL text columns still form one combined part. The worker suite passed
        218 tests (16 opt-in tests skipped); the SQL/HTTPS and Qdrant part
        isolation tests passed separately.
    - [x] 🟢 Added PostgreSQL state for individual record/file parts, including
          validators, content and record-context hashes, missing-file counts,
          bounded oldest-first recheck selection and generation-scoped cleanup.
          PostgreSQL tests cover part isolation, reset and late stale writes.
          The full sync-state suite passes 59 tests, including the historical
          migration test updated for generation-scoped queue indexes.
          The worker and Admin selection now use this store.
- [x] 🟢 Retrieval relevance threshold (SR.8): passages below
      `Rag:ScoreThreshold` (0.45, calibrated for `bge-m3`) are no longer sent to
      the model or cited. Before, every answer cited the top three passages,
      including order lookups; now order-number and out-of-scope questions cite
      no documents, and every relevant English, Urdu, Arabic and cross-language
      passage in the evaluation set is kept. Both model evaluations gate it.

### 5. 🟡 Improve document and language support

- [x] 🟢 Admins can upload important reference documents independently of SQL
      mappings. There is no fixed total document limit; each selection accepts
      up to 20 files, each up to 20 MiB. PostgreSQL retains the originals;
      the worker indexes them, shows failures for retry, removes their vectors
      when deleted, and re-indexes them after resets or re-ingestion. Replace a
      document by removing it and uploading the new version. Citations link to
      the original and include available page/sheet locators. A browser test
      uploaded two synthetic policy documents, verified a local-model answer
      citing both, downloaded a cited original, removed one and rebuilt the
      index. Focused PostgreSQL/Qdrant tests cover indexing, failure, retry,
      re-indexing, deletion, pagination and concurrent workers.
- [x] 🟢 Add content-based format detection and clear extraction failures.
      Every BLOB and URL goes through one extraction entry point. Failures are
      permanent and start with a reason: `Encrypted` (PDF or Office password),
      `Corrupt`, unsupported format, or `NoExtractableText` (nothing searchable,
      including after OCR), so an empty document is no longer marked indexed.
      Its earlier chunks are removed.
- [ ] 🟡 Improve document structure and page/sheet citations; test scanned
      documents and handwriting with representative samples.
  - [x] 🟢 PDFs are split by page and Excel workbooks by sheet; chunks never
        cross a page or sheet, and each chunk's citation label names its
        location, for example `Document #7, page 4 (OCR)` or
        `Document #9, sheet 'Q1'`. The source list still shows one citation per
        document; the model sees every chunk's page.
  - [ ] ⚪ Word headings/tables, spreadsheet row ranges and the structured
        extraction contract (DF.1, DF.5, DF.11).
  - [ ] 🔴 Test scanned documents and handwriting with representative samples.
    - Local exploratory handwriting probe (2026-11-26): five user-supplied
      images were processed without retaining OCR text. The application's
      English-only engine produced no Arabic-script characters. Separately,
      local Tesseract 5.4 with the `tessdata_fast` Urdu model at commit
      `87416418657359cb625c412a48b6e1d6d41c29bd` produced Arabic-script
      characters on three of five images; two produced none. This was not an
      application integration or an accuracy test: there is no verified
      transcription, and OCR confidence is not accuracy. One additional
      image disappeared from the shared folder during the run. Printed book
      scans were excluded because their reuse rights remain unverified.
- [x] 🟢 Evaluate English, Urdu, and Arabic retrieval, then choose the
      embedding model before the initial full index. **Chosen: `bge-m3`**
      (1024 dimensions, digest-pinned). On a self-made 30-document,
      60-question set it found the right document first for every same- and
      cross-language question; `qwen3-embedding:0.6b` was close (cross-language
      MRR 0.90) and `nomic-embed-text` failed cross-language retrieval
      (recall@5 0.03). Re-confirm with real documents. Run it with
      `tests\run-embedding-evaluation.ps1`.
- [ ] 🟡 Add multilingual OCR and right-to-left UI support.
  - [x] 🟢 Right-to-left chat UI: messages, input and citations use
        `dir="auto"` and a detected `lang`; bundled Noto Nastaliq Urdu and Noto
        Naskh Arabic fonts (no CDN). Verified in a browser.
  - [x] 🟢 The model is told to answer in the question's language and, when
        nothing is retrieved, not to answer from general knowledge or invent
        sources (it previously invented an Arabic answer with a fake link).
  - [ ] ⚪ Urdu and Arabic OCR (Tesseract `urd`/`ara` models, pinned and
        tested); the accuracy check needs real scans 🔴.
    - Candidate source: the user-supplied [Internet Archive collection](https://archive.org/details/book-scans-arabic-urdu-w)
      includes an image-container PDF identified as an Urdu translation of
      Sahih Ibn Hibban, volume 5; its derived page-image archive lists six
      pages. The user approved using these scans for testing, but the
      collection metadata does not specify reuse rights; verify the rights
      before downloading or incorporating scans into tests. The
      current application OCR engine is English-only; no Urdu accuracy test has been run.
      A human-verified transcription is needed for accuracy measurements.
  - [x] 🟢 Add Urdu and Arabic RAG, SQL and out-of-scope questions to the
        24-case chat evaluation. The `qwen3:8b` run passed routing, citation,
        refusal and localized-script checks.
  - [ ] 🟡 Urdu/Arabic answer quality remains open: manual review found awkward
        Urdu phrasing and mixed-script transliteration despite the automated
        script checks. Do not rely on these answers until representative
        questions receive a human quality review.

### 6. ⚪ Prepare for the target workload

- [ ] ⚪ Complete GPU startup/readiness checks and verify the deployment's
      GPU support.
- [ ] ⚪ Complete retrieval, model gateway, observability, and resilience work.
- [ ] 🔴 Obtain representative data and suitable hardware; test capacity,
      multi-instance operation, backup, recovery, and deployment.
- [ ] ⚪ Consider Kubernetes and additional model providers only after the
      preceding deployment and load tests.

**Next actions:** AdventureWorks is the current primary source. A future
deployment's representative data and, if applicable, file-service details are
needed to validate that deployment. Work that can start now: multi-column source
records with record headers (RF.1, RF-D2), pinned `urd`/`ara` Tesseract models, the
remaining DF.1/DF.11 structure, and Step 6's GPU readiness checks (G.1-G.3) and
retrieval work (SR.3 alias re-index).

## More detail

- [Development plan](./01-development-plan.md) - technical tasks and historical decisions.
- [Solution design](./solution-design.md) - architecture and known limitations.
- [Getting started](./getting-started.md) - developer setup.

The 2026-11-26 implementation above is committed locally. Older tracker history
is available in Git. Update this checklist when a task is completed or its
blocker changes.
