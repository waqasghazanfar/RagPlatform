# LocalRag - Getting Started (Developer Setup)

> **Scope:** Developer setup and host-debugging notes. The root [README.md](../README.md) is the authoritative, current Docker Compose quick start, including secret generation, model provisioning, TLS, and operational caveats. See [solution-design.md](./solution-design.md) for architecture and [project-guidelines.md](./project-guidelines.md) for coding conventions.

---

## 1. Prerequisites

- .NET 10 SDK 10.0.100 or a later .NET 10 feature-band SDK. `global.json` requests 10.0.100 with `latestFeature` roll-forward; .NET 9 is not sufficient.
- Docker Desktop or Docker Engine with Docker Compose v2.
- Visual Studio 2022 or VS Code for editing and debugging.
- Optional: a reachable SQL Server and a least-privilege read-only login for ingestion. The actual production schema and access rules have not been integrated.

## 2. Clone and restore

```powershell
git clone https://github.com/waqasghazanfar/RagPlatform
cd RagPlatform
dotnet restore
```

## 3. Start the supported local stack

Follow the root [README.md](../README.md) Quick start from the repository root. It describes creating local secrets, starting Qdrant, Ollama, and PostgreSQL, provisioning the digest-pinned `qwen3:8b` and `bge-m3` models, and running the web and ingestion containers.

The full stack requires PostgreSQL as well as Qdrant and Ollama. The base Compose file keeps Qdrant and Ollama private to the Compose network; the local override binds their debugging ports to loopback. The web UI also binds to loopback by default. Do not expose the unauthenticated application to an untrusted network.

## 4. Run .NET projects directly on the host

For host debugging, provide PostgreSQL, Qdrant, and Ollama on loopback and configure the required credentials/settings through user secrets or environment variables. Appsettings defaults point to:

- PostgreSQL: `localhost:5432`
- Qdrant gRPC: `localhost:6334`
- Ollama OpenAI-compatible API: `http://localhost:11434/v1`
- Chat model: `qwen3:8b`
- Embedding model: `bge-m3` (1024 dimensions; chosen by the 2026-11-26 English/Urdu/Arabic evaluation, see [progress-tracker.md](./progress-tracker.md))

If a Qdrant collection created with a different embedding model already exists (for example a 768-dimension `nomic-embed-text` collection), the web app and `--init` now stop with a vector-size error. Nothing has been released, so delete that development collection (and reset sync state) instead of migrating it.

The Compose override publishes Qdrant and Ollama ports, but does not publish PostgreSQL. Either use the root README's Compose procedure or start the persistent loopback-only instance with `.\docker\start-dev-postgres.ps1` (section 4a) and configure `State:ConnectionString` (with `State:PasswordFile` for the password; the script prints both). Do not copy container-only service names or secret paths into host settings. `dotnet run` uses each project's folder as its content root (the worker now matches the web app), so `appsettings.{Environment}.json` files and relative paths inside them, such as `Sql:PasswordFile`, resolve from there.

The worker's source mappings are configured through worker settings/environment (`Ingestion:Sources`) or the Admin page. The SQL Server connection can be set using `Sql:ConnectionString`, optionally without its password plus `Sql:PasswordFile`, or staged on the Admin page. A successfully applied Admin connection takes precedence over configured and older saved connections. Applying it resets the selected vector collection and ingestion state and clears the source selection; the worker validates the connection before resetting. The web app and worker must share the same state database and data-protection keys. SQL tools are offered to the chat model only while a connection string is available. Keep secrets out of tracked files. Change Tracking must be enabled on SQL Server tables used by BLOB and text-column mappings.

For a local Windows SQL Server using Windows authentication, a connection can
use `Server=localhost\SQLEXPRESS;Database=AvelynPro;Integrated Security=True;Encrypt=True;TrustServerCertificate=True`.
`TrustServerCertificate=True` is only suitable for a trusted local server with
a self-signed certificate; use a trusted certificate for other environments.
The host process uses its Windows identity, which should have read-only access.
The schema-only `SqlSchemaSmokeTests` can validate a connection without reading
table rows: set `LOCALRAG_SCHEMA_TEST_CONNECTION`,
`LOCALRAG_SCHEMA_TEST_SCHEMA`, and `LOCALRAG_SCHEMA_TEST_TABLE`, then run the
test by its class name. It does not configure the application or index data.

For AvelynPro live order tools, set `Sql:OrderLookupSchema` to `AvelynPro`
in the web host (for PowerShell, `$env:Sql__OrderLookupSchema = 'AvelynPro'`)
alongside the AvelynPro SQL connection. The default is `AdventureWorks`; the
connection and schema setting must match, including after an Admin connection
change. AvelynPro queries `dbo.[Order]` and `dbo.Customer`, by `Order.Id` or
customer-name substring, returning at most 20 search results. The output labels
`CreatedDate` as the creation date and `Gross` as gross amount. `OrderStatus`
is returned as a numeric code with its meaning explicitly unknown; `WebOrder`
is not searched. For a play database the current Windows identity can run the
checks, but use a dedicated read-only identity for deployments.

For an isolated synthetic full-scan integration test, set
`LOCALRAG_SYNTHETIC_SQL_CONNECTION` to a SQL Server connection whose identity
can create and drop a temporary database, and run
`dotnet test .\tests\LocalRag.SyncState.Tests\LocalRag.SyncState.Tests.csproj --filter "FullyQualifiedName~SyntheticSqlRecordIntegrationTests"`.
Docker must be available. The test creates a uniquely named SQL database with
fabricated rows and disposable PostgreSQL and Qdrant containers, then removes
them; it does not read the configured database. It uses deterministic test
vectors, so it does not validate real embedding quality or target data.
Use a trusted local SQL Server and a test-only identity for this elevated setup.

Mappings can use schema-qualified tables (`Production.ProductDescription`). Content kinds are `PdfBlob`, `WordBlob`, `Excel`, `Csv`, `Image` (`VARBINARY` columns), `Url`, `Text` for text, HTML or XML columns (`char`, `nchar`, `varchar`, `nvarchar`, `text`, `ntext`, `xml`), and `FileLink` for a column holding a file path or link; markup is stripped and `NULL` or empty values are skipped, not failed.

The Admin page can browse visible SQL Server tables and columns, select content
columns and optional metadata columns independently, enter a worker file-source
ID next to each file-link column, and stage one `SqlRecord` mapping per table.
The worker validates each file source and SQL character type before a staged
selection resets the index. An optional record-header template (for example
`Case {CaseNumber} - {Title}`) is prepended to embedding input only; selected
metadata is stored with each chunk and is capped at 2 KiB of serialized UTF-8
JSON per record. Confirm
**Apply selection and rebuild** to delete and rebuild the selected collection
and ingestion state. Before changing the connection or applying a selection,
stop all other workers and run exactly one worker in `All` mode. PostgreSQL
advisory locks coordinate normal work and resets between updated workers sharing
the same state database. Each worker run is scoped to a persisted index
generation; reset advances to a new Qdrant collection, so late writes from an
older run cannot appear in the active index even if its database lock session
is lost. Keep all workers on the updated version. The single-`All`-worker
procedure remains required for Admin connection/selection changes because
publishing staged settings is not atomic with the generation switch.
Supported single and composite primary keys are used for row identity. Tables
without a suitable key use a content hash and full scans: identical selected
rows share one identity, and a value change replaces that identity. Their
selected values are also stored in the state database. Views are catalogued
and use full scans with keyless content identities. Unsupported selected types
are reported rather than silently omitted. Each value is limited to 65,536
characters and each record to 1,048,576 characters; binary values are indexed
as hex, not parsed as documents. Tables without change tracking are scanned
repeatedly and unchanged records are skipped by hash, which can be expensive
on large tables. Invalid saved source selections stop ingestion rather than
fall back to configured mappings. Run the worker's `--init` after upgrading to
apply the keyless-record, index-generation and file-part state migrations before starting
either host.
The separate live order-lookup tools use the configured reviewed order schema;
they do not make ingestion dependent on that schema. Only SQL Server is supported.

### File-link mappings

A `FileLink` mapping names a file source; the worker resolves each record's link against it, downloads the file over HTTP(S) and indexes it under the record, with the file's URL as the citation link. Change tracking must be enabled on the table. Example (worker `appsettings`, or the equivalent `Ingestion__FileSources__legacy__BaseUrl` environment variables):

```json
"Ingestion": {
  "FileSources": {
    "legacy": {
      "BaseUrl": "https://legacy.example/files/",
      "StripPrefixes": [ "\\\\fileserver\\docs\\", "D:\\Uploads\\" ],
      "Auth": { "Mode": "Basic", "UserName": "svc-reader", "PasswordFile": "/run/secrets/legacy_files_password" }
    }
  },
  "Sources": [
    { "TableName": "dbo.CaseFile", "KeyColumn": "CaseId", "SourceColumn": "FilePath", "ContentKind": "FileLink",
      "FileSource": "legacy", "CitationLabelTemplate": "Case #{KeyValue} ({FileName})" }
  ]
}
```

- Links may be relative paths, backslash paths, or UNC or drive paths covered by `StripPrefixes`; each path segment is decoded once and percent-encoded as UTF-8, so Urdu and Arabic file names work. Traversal (`..`), other schemes, control characters, query strings (unless `AllowQueryString`) and absolute URLs (unless `AllowAbsoluteUrls`, and then only to `AllowedHosts`, which default to the base URL's host) are rejected as `InvalidLink`.
- `Auth:Mode` is `None`, `Basic` (`UserName` plus `Password` or `PasswordFile`) or `Header` (`HeaderName` plus `HeaderValue` or `HeaderValueFile`); credentials require an HTTPS `BaseUrl` and are never sent over plain HTTP, so an allowed absolute `http://` link fails as `InvalidLink`. Windows and forms login are not implemented yet. The worker refuses to start when a configured file source or file-link mapping is invalid.
- Redirects are followed only to allowed hosts (at most three). A redirect to a login page or an HTML page is reported as `LoginPage` (other markup, such as XML or SVG files, is indexed as text); `401`/`403` as `AccessDenied`; `404`/`410` as `FileNotFound`. These failures keep what is already indexed; the record's chunks are removed when its link changes to a file that cannot be fetched, when its link is emptied, or when the file is missing on `Ingestion:FileMissingDeleteAfter` (default 2) consecutive checks. A file that cannot be parsed stays reported as failed, without being parsed again, until it changes. Indexed files are rechecked with conditional requests every `Ingestion:UrlRecheckInterval` (default 24 hours). `Ingestion:MaxFileBytes` (default 100 MiB) and `Ingestion:FileDownloadTimeout` (default 10 minutes) bound each download.

For a `SqlRecord`, use `RecordFileColumns` instead of `FileSource`, for example
`"RecordFileColumns": [{"Column": "FirstPath", "FileSource": "legacy"}, {"Column": "SecondPath", "FileSource": "legacy"}]`.
Each file is replaced or deleted independently; the selected text fields remain
one combined part. Rechecks select a bounded page of due file states and queue
distinct records; processing a queued record checks all of its file columns, so
the number of downloads can exceed `UrlMaxChecksPerCycle` when records have
multiple files. Metadata or header changes force an unconditional download and
re-extraction to avoid stale context (including OCR); if that fails, the stale
file part is removed until it can be reindexed. The extracted-text cache needed
to avoid that work is not implemented.

## 4a. Test with the AdventureWorks sample database

The Microsoft AdventureWorks2022 sample is the primary SQL source for now (user decision, 2026-11-26). `docker/start-adventureworks.ps1` runs SQL Server 2022 Developer edition (development and test use only; you must accept its [EULA](https://go.microsoft.com/fwlink/?linkid=857698) with `-AcceptEula`) on `127.0.0.1:14333`, restores the database at SQL Server 2012 compatibility level (110), enables change tracking on the mapped tables and creates the read-only `localrag_reader` login. It is idempotent; passwords are generated into the ignored `docker\secrets` folder and never printed.

```powershell
.\docker\start-adventureworks.ps1 -AcceptEula
```

The `AdventureWorks` configuration profile (`appsettings.AdventureWorks.json` in the worker and web projects) points both at that database through `Sql:ConnectionString` and `Sql:PasswordFile`, uses the separate Qdrant collection `localrag_adventureworks` with its own state database `localrag_adventureworks`, and maps four text/XML sources: product descriptions in six languages (English, French, Arabic, Hebrew, Thai and Chinese), product reviews, product-model catalog XML and job-candidate résumé XML. The SQL tools look up AdventureWorks sales orders (`Sales.SalesOrderHeader`). The profile expects the persistent host PostgreSQL started by `docker\start-dev-postgres.ps1` (the same pinned image as Compose, on `127.0.0.1:15432` only, password generated into the ignored `docker\secrets\dev_postgres_password`, data in the `localrag_dev_postgres_data` volume). With Qdrant and Ollama available on loopback (section 4), build the index from scratch from the repository root:

```powershell
.\docker\start-dev-postgres.ps1
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks -- --init
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks
dotnet run --project .\src\LocalRag.Web --launch-profile AdventureWorks
```

The `AdventureWorks` launch profiles (in each project's `Properties\launchSettings.json`) select the configuration profile and bind the web app to `http://127.0.0.1:5000` and the worker's health endpoint to `http://127.0.0.1:5081`, so both run side by side; browse to `http://127.0.0.1:5000`. They are the default project profiles for plain host `dotnet run`. To select the former profiles explicitly, use `--launch-profile LocalRag.Web` or `--launch-profile LocalRag.Ingestion.Worker`. Compose and `--no-launch-profile` use their own configuration and do not automatically select AdventureWorks.

On the very first `--init`, EF Core logs one `fail: ... An error occurred using the connection to database 'localrag_adventureworks'` while it checks for the not-yet-created database; it then creates the database and applies the migrations. The first worker cycle snapshots the 907 mapped rows (throttled to 1,000 rows per minute) and indexes them into 786 vectors in about 4 minutes on the dev CPU; rows whose column is `NULL` (most catalog descriptions) are recorded as indexed with no vectors. Afterwards, edits in AdventureWorks are picked up through change tracking within one poll cycle. The index and its sync state persist in the Qdrant and PostgreSQL volumes, so later runs only process changes. To rebuild from scratch, use **Reset Vector Store** on the Admin page (the worker drops and recreates the collection and clears this profile's sync state, then re-indexes everything), or stop the worker, delete the `localrag_adventureworks` collection and drop the `localrag_adventureworks` database, and run `--init` again. To point ingestion at a different database, copy the profile (or set `Sql__ConnectionString`, `Sql__PasswordFile` and `Ingestion__Sources__N__*` environment variables) and give the copy its own collection and state database; `TrustServerCertificate=True` in the profile is for the local container's self-signed certificate only. `tests\run-adventureworks-tests.ps1` runs the opt-in integration tests against this container.

The parser library supports `PdfBlob`, `WordBlob`, `Url`, `Excel`, `Csv`, and `Image`. The Admin UI offers PDF BLOB, Word BLOB, URL, text-column and file-link mappings (file sources themselves are configured on the worker). Excel/CSV/Image/OCR implementation details and historical test evidence are in [02-development-plan-ocr-and-structured-formats.md](./02-development-plan-ocr-and-structured-formats.md).

## 5. Launch locally

```powershell
dotnet run --project .\src\LocalRag.Web
```

Browse to the URL printed by ASP.NET Core (the default AdventureWorks profile uses `http://127.0.0.1:5000`). To run the worker in a separate terminal:

```powershell
dotnet run --project .\src\LocalRag.Ingestion.Worker
```

The worker's launch profile binds its health endpoint to `http://127.0.0.1:5081` so it does not collide with the web app; Compose uses port 8081 inside the container. The worker defaults to the `All` role, which runs admin commands, the detector and the queue processor in one process. `Detector` and `Processor` roles can be run separately to scale out, but admin commands only run in `All` mode; see the current limitations in the root README and [progress-tracker.md](./progress-tracker.md).

## 6. Build and test

```powershell
dotnet build .\RagPlatform.sln
dotnet test .\RagPlatform.sln
```

Integration tests may skip when external dependencies are unavailable. Set `LOCALRAG_REQUIRE_INTEGRATION=1` for tests that support it to make missing dependencies fail instead of skip. The project was validated with .NET SDK 10.0.100 without changing `global.json`; current focused test results and environment-dependent gaps are recorded in [progress-tracker.md](./progress-tracker.md). PostgreSQL-backed tests require Docker, and Qdrant/model integration tests require their respective services. Model integration tests and evaluations delete the temporary Qdrant collections they create.

Two opt-in evaluations measure model quality: `tests\run-chat-evaluation.ps1` (24-question SQL routing, citation, refusal and English/Urdu/Arabic suite for `qwen3:8b`, including Arabic-Indic order digits) and `tests\run-embedding-evaluation.ps1` (English, Urdu, Arabic and cross-language retrieval over the self-made set in `tests\LocalRag.Orchestration.Tests\Fixtures`; set `LOCALRAG_EMBEDDING_EVAL_MODELS` to compare models). Both write a CSV under the system temporary directory. The embedding evaluation also checks the retrieval score threshold (`Rag:ScoreThreshold`, default 0.45 for `bge-m3`): relevant passages must stay above it and off-topic questions below it. If you change the embedding model, find a new value with `LOCALRAG_EMBEDDING_EVAL_SCORE_THRESHOLD` and set `Rag:ScoreThreshold` to match; an empty value disables the threshold.

## 7. Admin UI and safety limits

Once the web app is running, `/admin` can edit the system instruction, save an encrypted/masked SQL connection string, manage the UI's supported PDF BLOB/Word BLOB/URL mappings, and queue vector-store maintenance commands.

The **Important documents** section uploads individual files independently of
SQL mappings. Select up to 20 files at once, each at most 20 MiB; repeat to add
more. Supported extensions are PDF, DOCX, XLSX, CSV, TXT, HTML, PNG, JPEG, TIFF,
BMP and GIF. Content detection and existing OCR/parser limitations still apply.
The worker's `All` or `Processor` role indexes uploads in batches of 10 per
poll cycle. Refresh their status in Admin; failed uploads can be retried.
Remove a document to delete its chunks and stored original asynchronously; to
replace one, remove it and upload the new file. Citations link to the stored
original and include available page or sheet labels. Uploads are retained
across restarts and re-indexed after a reset or full re-ingestion.

After upgrading an existing deployment, run the worker's `--init` command to
apply the uploaded-document migration before using this feature. Compose runs
its `rag-init` service during startup; for host execution use
`dotnet run --project .\src\LocalRag.Ingestion.Worker -- --init` with the same
state and vector-store settings as the worker.

The Admin page is unauthenticated. A SQL connection string saved there can redirect the web app and worker after an applied reset; keep access restricted. The SQL plugin's order functions use the explicitly configured schema, not arbitrary schemas. Do not expose the UI to untrusted users, connect it to protected production content, or treat the POC as having document-level access controls.

## 8. Reference documentation

- [solution-design.md](./solution-design.md) - architecture, diagrams, decisions, and explicit target designs.
- [project-guidelines.md](./project-guidelines.md) - coding conventions and project responsibilities.
- [01-development-plan.md](./01-development-plan.md) and [02-development-plan-ocr-and-structured-formats.md](./02-development-plan-ocr-and-structured-formats.md) - sequenced work and implementation history.
- [progress-tracker.md](./progress-tracker.md) - current status and recommended next work.
- [Copilot instructions](../.github/copilot-instructions.md) - entry point to project guidance.
