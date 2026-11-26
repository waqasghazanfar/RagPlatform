# LocalRag - User Guide

LocalRag lets you ask questions about documents and selected SQL Server data.
It searches indexed content and gives the local language model relevant
passages to use in its answer. Sources are shown below the answer when they
are available.

## 1. Start the application

The Docker setup requires Docker Desktop/Engine with Compose, the .NET 10 SDK
and the Ollama CLI. LocalRag uses PostgreSQL for application state, Qdrant for
the search index, and Ollama for the language and embedding models. Compose
starts those services; SQL Server is optional.

For the first Docker setup, follow the
[root README quick start](../README.md#quick-start-docker-compose). It covers
creating the required local settings, starting the services and downloading the
`qwen3:8b` chat model and `bge-m3` embedding model.

After that setup, run this from the repository root:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d --build
```

Open [http://localhost:8080](http://localhost:8080). Select **Chat** to ask
questions or **Admin** to manage documents and sources. The ingestion worker
must be running to process documents.

When upgrading an existing deployment, the worker's initialization command
must apply database migrations before using new features. Compose uses its
`rag-init` service; for host execution see
[Getting started](./getting-started.md#7-admin-ui-and-safety-limits). The
host-run AdventureWorks profile normally uses
[http://127.0.0.1:5000](http://127.0.0.1:5000).

## 2. Upload important documents

Use this option for reference documents such as policies, information-security
rules, DPIA rules, regulations or constitutions. A SQL connection is not
required for these uploads.

1. Open **Admin** and find **Important documents**.
2. Select the files to upload. You can select up to **20 files at a time**,
   each up to **20 MiB**, and repeat the process to add more. There is no
   fixed limit on the total number of documents.
3. The application saves the files and the worker processes them in the
   background. Select **Refresh status** to check progress.
4. Once a document shows **Indexed**, its contents can be retrieved for chat.
   If it shows **Failed**, check **Details** and use **Retry** when appropriate.
5. Use **Remove** to queue removal. The worker removes the document's indexed
   content and stored original. To replace a document, remove the old one and
   upload the replacement.

Supported upload extensions are PDF, DOCX, XLSX, CSV, TXT, HTML, HTM, PNG,
JPG, JPEG, TIF, TIFF, BMP and GIF. Uploaded originals are stored in PostgreSQL
and re-indexed after an index reset or full re-ingestion. The worker processes
up to 10 uploaded documents per poll cycle; the default interval is five
minutes.

## 3. Ask questions and use citations

1. Open **Chat**.
2. Enter a question, such as "What does the security policy say about reporting
   lost devices?", then select **Send**.
3. Read the answer and check the **Sources** list underneath it. Citations for
   uploaded files link to the original document. When available, their labels
   include a PDF page or spreadsheet sheet.
4. Ask a follow-up in the same conversation, or use **Stop** while an answer is
   being generated.

Answers depend on what was successfully indexed and retrieved; a citation is
not a guarantee that every detail in an answer is correct. If the answer does
not contain the expected information, check the document status and try a
more specific question.

## 4. Connect SQL Server (optional)

SQL Server is a separate source from important-document uploads. The Admin
page can browse tables and views and select columns for indexing.

1. Under **SQL Server Connection**, enter the connection string.
2. Review and confirm the rebuild notice, then select **Save Connection and
   Rebuild**. Select **Refresh connection status** and wait for the worker to
   apply the connection.
3. Under **SQL Server Schema**, select **Browse tables and views**, then
   **Columns** for the table or view you want.
4. Select content columns and any metadata columns. For a file-link column,
   enter its configured worker file-source ID. Select **Add selected columns**.
5. Repeat for other tables or views as needed. Review the list in **Ingestion
   Sources**, confirm the notice and select **Apply selection and rebuild**.
   The worker then builds the index from the selected sources.

Changing the connection or applying a selection resets the selected vector
index and ingestion state; changing the connection also clears the existing
source selection. Stop additional workers and run one worker in **All** mode
while applying these changes. Uploaded originals are retained and re-indexed.

For a host-run app connecting to the local AvelynPro database with Windows
authentication, an example connection string is:

```text
Server=localhost\SQLEXPRESS;Database=AvelynPro;Integrated Security=True;Encrypt=True;TrustServerCertificate=True
```

The host processes use their Windows identity. This example is for a trusted
local SQL Server with a self-signed certificate; container networking and
authentication require their own appropriate configuration.

Tables without change tracking and views use full scans for `SqlRecord`
mappings. Legacy BLOB and text-column mappings require SQL Server Change
Tracking. Selecting a binary column as a generic record indexes its hex value,
not the document: use a PDF/Word BLOB mapping for document extraction.
File-link sources need a configured base URL and other worker settings. See
[Getting started](./getting-started.md#file-link-mappings) for details.

To configure a PDF or Word BLOB using the manual fields under **Ingestion
Sources**, enter the table, key column and binary source column; select **PDF
BLOB** or **Word BLOB**, optionally enter a label template, and select **Add**.
Select **Save Sources** for manual mappings. This button is disabled if the
list contains a catalog-selected `SqlRecord`; see
[Getting started](./getting-started.md#4-run-net-projects-directly-on-the-host)
for configuration and mapping details, including other binary formats.

The optional live order tools use a separately selected schema: AdventureWorks
by default, or AvelynPro when explicitly configured. They do not automatically
support every database. See [Getting started](./getting-started.md#4-run-net-projects-directly-on-the-host).

## 5. Administration and maintenance

- **System Instruction:** edit the instruction and select **Save Instruction**
  to change the guidance supplied to the model.
- **Important documents:** refresh statuses, retry failures, and remove files.
- **Ingestion queue:** inspect pending, claimed and dead-lettered work; requeue
  or discard a dead-lettered item as appropriate.
- **Tracked document statuses:** inspect and retry failed source documents.
- **Reset Vector Store:** queues an index reset. The worker rebuilds the index
  and re-indexes retained uploads and configured sources.
- **Re-ingest From Scratch:** queues a full re-ingestion. The worker clears
  sync checkpoints and processes the sources again.

Maintenance commands run asynchronously and require an **All** worker.
Rebuilding can take time; answers may not use a source until it is indexed
again.

## 6. Common issues

| Issue | What to check |
| --- | --- |
| The page does not open | Confirm the stack is running and use the correct URL for Compose or the host profile. |
| An upload stays pending | Confirm an `All` or `Processor` worker is running; select **Refresh status** and allow time for its next poll. |
| An upload fails | Read **Details**. Empty, encrypted, corrupt or unsupported documents can fail extraction. Retry after resolving the cause. |
| A scanned document is missing text | OCR is currently English-only; Urdu/Arabic handwriting accuracy has not been validated. |
| SQL data is not appearing | Check the connection, selected sources, worker status and whether the mapping requires Change Tracking. |
| A cited document no longer opens | An uploaded original is unavailable after its removal; use the current replacement if one was uploaded. |

For setup and operational details, see [Getting started](./getting-started.md).
For current feature status and limitations, see the
[progress tracker](./progress-tracker.md).

For a Docker Compose deployment, these commands from the repository root help
check or stop the services:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml ps
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs rag-init
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs rag-ingestion
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml down
```

`down` stops the services without deleting their named data volumes.
