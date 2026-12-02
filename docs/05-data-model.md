# 05 - Data Model

**Document 5 of 8** · Previous: [04 - Ingestion Design](./04-ingestion-design.md) · Next: [06 - Configuration Reference](./06-configuration-reference.md)

**Read this when:** you change how data is stored or read, add a migration,
debug vectors or ingestion state, or need to know which table holds what.

LocalRag uses three data stores:

| Store | Role | Access |
|---|---|---|
| **SQL Server** (customer database, for example AdventureWorks) | Source data: rows, text columns, documents in `varbinary` columns, links to files. Also answers live order questions. | **Read-only.** Parameterised queries only. |
| **PostgreSQL** (state database) | Everything LocalRag owns except vectors: settings, ingestion state and queue, uploaded originals, conversations, encryption keys. | Read/write through EF Core (`LocalRag.SyncState`). |
| **Qdrant** (vector database) | Text chunks with their embedding vectors and citation metadata. | Read/write through `LocalRag.Data.VectorStore`. |

---

## 1. PostgreSQL state database

`SyncStateDbContext` (`src/LocalRag.SyncState/SyncStateDbContext.cs`) defines
all tables. The schema is created and upgraded **only** by the worker's
`--init` command (EF Core migrations). The web app never migrates.

### 1.1 Tables

```mermaid
erDiagram
    Conversations ||--o{ ConversationMessages : contains
    Conversations {
        uuid Id PK
        string UserId
        string Title
        timestamptz CreatedUtc
        timestamptz UpdatedUtc
    }
    ConversationMessages {
        uuid Id PK
        uuid ConversationId FK
        string Role
        text Content
        jsonb CitationsJson
        int TokenCount
        timestamptz CreatedUtc
    }
    AdminSettings {
        string Key PK
        text Value
    }
    PendingCommands {
        bigint Id PK
        int Type
        string Payload
        timestamptz CreatedUtc
        timestamptz ProcessedUtc
    }
    UploadedDocuments {
        uuid Id PK
        string FileName
        bytea Content
        string ContentKind
        string Status
        bigint IndexedGeneration
        string LastError
    }
    IngestionWorkItems {
        bigint Id PK
        bigint IndexGeneration
        string MappingId
        string SourceKey
        string SourceVersion
        string Operation
        string Status
        int Attempts
        uuid ClaimToken
        timestamptz ClaimedUntilUtc
        timestamptz NotBeforeUtc
    }
    IngestionWorkerHeartbeats {
        string WorkerId PK
        string Role
        string MachineName
        int ProcessId
        string State
        string Activity
        timestamptz LastHeartbeatUtc
        timestamptz NextCycleUtc
        string LastError
    }
    DocumentIngestionStatuses {
        bigint IndexGeneration PK
        string TableName PK
        string DocumentKey PK
        string SourceVersion
        string Status
        int Attempts
        string LastError
    }
    TableSyncStates {
        bigint IndexGeneration PK
        string TableName PK
        bigint LastChangeVersion
    }
    UrlRowSyncStates {
        bigint IndexGeneration PK
        string MappingScope PK
        string TableName PK
        string RowKey PK
        string Url
        string ContentHash
        int ConsecutiveMissingCount
        string ExtractionError
    }
    SqlRecordFileStates {
        bigint IndexGeneration PK
        string StateId PK
        string RecordId
        string PartKey
        string Url
        string ContentHash
        string ContextHash
        int ConsecutiveMissingCount
    }
    SqlKeylessRecords {
        bigint IndexGeneration PK
        string TableName PK
        string RecordKey PK
        text Payload
        uuid ScanId
    }
```

| Table | Key | Purpose |
|---|---|---|
| `AdminSettings` | `Key` | Key/value settings written by the Admin page and the worker (see 1.3). |
| `PendingCommands` | `Id` | Maintenance commands queued by the Admin page for the worker (see 1.4). |
| `UploadedDocuments` | `Id` (GUID) | Admin-uploaded "important documents": original bytes (`bytea`), detected kind, status `Pending`/`Indexed`/`Failed`/`Deleting`, `IndexedGeneration`, last error. |
| `IngestionWorkItems` | `Id` | The ingestion work queue (see [04 - Ingestion Design](./04-ingestion-design.md#4-the-work-queue)). |
| `IngestionWorkerHeartbeats` | `WorkerId` (random per process) | Each running worker's role, host, PID, state (`Starting`, `Working`, `Idle`, `Failed`, `Stopped`), current activity, cycle times, next cycle time and a short last error. Written every 10 s by the worker and shown in the web sidebar; rows silent for one day are removed when a worker starts (see [04 - Ingestion Design, 2.4](./04-ingestion-design.md#24-worker-status)). |
| `DocumentIngestionStatuses` | (generation, table, document key) | Per source row/document result: `Indexed`, `Failed` or `DeadLettered`, attempts, last error and indexed source version. Shown on the Admin page (URL mappings are not included). |
| `TableSyncStates` | (generation, table) | Last processed SQL Server Change Tracking version per table. |
| `UrlRowSyncStates` | (generation, mapping scope, table, row key) | Per row of a `Url` or `FileLink` mapping: current URL, ETag/Last-Modified, content hash, check times, missing-file count, last extraction error. |
| `SqlRecordFileStates` | (generation, state id) | Per file part of a `SqlRecord` (one per file column per record): URL, validators, content hash, context hash, check times, missing count, extraction error. `StateId` = SHA-256 of `[scope, table, rowKey, partKey]`; `RecordId` = SHA-256 of `[scope, table, rowKey]`. |
| `SqlKeylessRecords` | (generation, table, record key) | For tables/views without a usable primary key: the content-hash identity and selected values of each row, marked with the id of the last scan that saw it. |
| `UrlSyncStates` | (generation, URL) | Legacy per-URL state. Written only by the SQLite import; current pipelines use `UrlRowSyncStates`. |
| `Conversations`, `ConversationMessages` | `Id` | Chat history. Messages store citations as `jsonb`. Deleted after 90 days without activity. |
| `DataProtectionKeys` | `Id` | ASP.NET Core Data Protection key ring that encrypts Admin secrets. Losing it makes saved SQL connection strings unreadable. |

### 1.2 Index generations

The **index generation** is a number stored in `AdminSettings` under the key
`VectorIndexGeneration` (default `0`). It increases by one on every index reset
(Admin **Reset Vector Store**, applying a SQL connection or applying a source
selection).

- The ingestion-state tables (`IngestionWorkItems`, `DocumentIngestionStatuses`,
  `TableSyncStates`, `UrlSyncStates`, `UrlRowSyncStates`, `SqlRecordFileStates`
  and `SqlKeylessRecords`) have an `IndexGeneration` column, and all reads and
  writes filter by the generation the current run captured.
- The Qdrant collection name includes the generation (section 2.1).
- `UploadedDocuments.IndexedGeneration` records which generation a document was
  indexed into; documents indexed into an older generation are re-indexed.

This lets a reset switch to a new, empty index immediately. Work that an older
worker run started can only write to the old generation's collection and
state, which are no longer read. See
[04 - Ingestion Design](./04-ingestion-design.md#7-maintenance-commands-and-index-resets).

A reset (and **Re-ingest From Scratch**) deletes **all rows** of
`IngestionWorkItems`, `SqlKeylessRecords`, `SqlRecordFileStates`,
`TableSyncStates`, `UrlSyncStates`, `UrlRowSyncStates` and
`DocumentIngestionStatuses` (`EfSyncStateStore.ClearAllAsync`). It never deletes
uploads, settings, conversations or keys.

### 1.3 Admin settings keys

Defined in `src/LocalRag.SyncState/AdminSettingKeys.cs`.

| Key | Stored as | Meaning |
|---|---|---|
| `SystemInstruction` | text | Active system instruction. Empty means the built-in default. |
| `IngestionSources` | JSON list of `IngestionSourceMapping` | Active source mappings. When present (even `[]`), it replaces `Ingestion:Sources` from configuration. |
| `PendingSourceSelection` | JSON `PendingSourceSelection` | Staged mappings waiting for the worker (id, mappings, server and database name). |
| `PendingUserSqlConnectionString` | encrypted `PendingSqlConnection` | Staged SQL connection waiting for the worker. |
| `ActiveUserSqlConnectionString` | encrypted | Applied Admin SQL connection; highest precedence. |
| `AppliedSqlConnectionRequest` | text | Id of the last applied connection request; the Admin page uses it to show progress. |
| `SqlConnectionString` | encrypted | Older Admin-saved connection; lowest precedence. |
| `VectorIndexGeneration` | number | Current index generation (section 1.2). |

Encrypted values use ASP.NET Core Data Protection (purpose
`LocalRag.AdminSettings`) with keys stored in `DataProtectionKeys`. Most
settings are cached for 30 seconds in each process; the connection, selection
and source keys are always read from the database.

### 1.4 Pending commands

`PendingCommandType` (`src/LocalRag.SyncState/PendingCommandType.cs`):

| Value | Name | Queued by | Effect |
|---|---|---|---|
| 1 | `ResetVectorStore` | Admin **Reset Vector Store** | New index generation; everything is re-indexed. |
| 2 | `ReingestFromScratch` | Admin **Re-ingest From Scratch** | Clears ingestion state and queues uploads again; vectors stay and are overwritten. |
| 3 | `ApplySourceSelection` | Admin **Apply selection and rebuild** | New index generation, then the staged mappings become active. |
| 4 | `ApplySqlConnection` | Admin **Save Connection and Rebuild** | Connection tested, new index generation, mappings cleared, then the staged connection becomes active. |

Only a worker in the `All` role processes commands. While any command is
pending, detection, queue processing and upload indexing pause.

### 1.5 PostgreSQL advisory locks

All locks are session-level: each holds one open database connection for its
lifetime. Use direct connections or session pooling, not transaction pooling.

| Lock | Key | Mode | Protects |
|---|---|---|---|
| Detector leadership (`EfIngestionDetectorLock`) | `0x4C6F63616C526167` | try, exclusive | Only one detector runs at a time across all workers. |
| Per-source processing (`EfIngestionProcessorLock`) | `hashtextextended('{len}:{mappingId}{sourceKey}', 0)` | blocking, exclusive | Only one worker processes a given source row or uploaded document at a time. |
| Lifecycle (`EfIngestionLifecycleLock`) | `(1279345234, 1380271956)` | try; shared for normal work, exclusive for commands | Commands (resets) never run while ingestion work runs, and vice versa. |

### 1.6 Migrations

Located in `src/LocalRag.SyncState/Migrations`, applied in order by `--init`:

| Migration | Adds |
|---|---|
| `20261120215525_InitialPostgresSchema` | Admin settings, table and URL sync state, pending commands, Data Protection keys. |
| `20261120221000_AddDocumentIngestionStatuses` | Per-document status. |
| `20261120221422_AddConversationPersistence` | Conversations and messages. |
| `20261120222522_AddIngestionWorkQueue` | Work queue with a unique pending item per source. |
| `20261123100733_AddQueueStatusUpdatedIndex` | Queue index for dashboards. |
| `20261125142442_AddUrlRowSyncStates` | Per-row URL state. |
| `20261126144745_AddFileLinkRowState` | Missing-file count and extraction error on row state. |
| `20261126192651_AddSqlKeylessRecords` | Keyless record identities. |
| `20261126195803_AddIndexGenerationScopes` | `IndexGeneration` on all ingestion-state tables. |
| `20261126211021_AddSqlRecordFileStates` | Per-file-part state. |
| `20261126224209_AddUploadedDocuments` | Uploaded documents. |
| `20261202122131_AddIngestionWorkerHeartbeats` | Worker heartbeats for the web status panel. |

To add a migration, see
[07 - Project Guidelines](./07-project-guidelines.md#7-how-to-recipes).

---

## 2. Qdrant vector store

Implemented by `QdrantVectorStore` (`src/LocalRag.Data.VectorStore/QdrantVectorStore.cs`)
behind `IVectorStore`. The .NET client uses Qdrant's gRPC port (6334).

### 2.1 Collections

- Name: `VectorStore:CollectionName` for generation 0, otherwise
  `{CollectionName}__g{generation}`, for example `localrag__g3`.
- Created by `--init` or by a reset, never by the web app. Parameters: vector
  size `VectorStore:VectorSize` (1024 for `bge-m3`), distance Cosine, HNSW
  `m=16`, `ef_construct=100`, optional int8 quantization, shards and replicas
  from configuration.
- If an existing collection has a different vector size, `--init` fails with an
  "embedding model changed" error. Reset the index instead of migrating it.
- A reset creates the next generation's collection, switches the generation,
  then deletes the collections of all older generations.

### 2.2 Points

Each point is one text chunk. The vector is the chunk's embedding. The payload:

| Field | Always | Meaning |
|---|:-:|---|
| `chunk_id` | ✓ | `{prefix}-{position}`, for example `Production.ProductReview-3-0`. |
| `source_type` | ✓ | `SqlRow`, `Document` or `Url` (becomes the citation type). |
| `source_key` | ✓ | Row key, URL (for `Url` mappings) or uploaded document id. |
| `text` | ✓ | The chunk text shown to the model. |
| `label` | ✓ | Citation label, including any page/sheet locator, for example `Document #7, page 4 (OCR)`. |
| `source_scope` | | `mapping:<SHA-256>` for source mappings; `localrag:uploaded-documents` for uploads. |
| `part_key` | | Part of a record: `record` (text columns), `file:{Column}` (a file column) or `document` (an upload). |
| `replacement_token` | | GUID of the write that produced a part's current chunks. |
| `source_version` | | Version used to remove stale chunks: change-tracking version, content hash or `scan:<hash>`. |
| `url` | | Link for the citation: a web URL, a linked file URL or `documents/{id}` for uploads. |
| `record` | | Selected metadata columns, at most 2 KiB of UTF-8 JSON. |
| `position` | | Chunk position within the source. |

Keyword payload indexes exist on `source_key`, `source_scope`, `part_key`,
`source_version`, `source_type` and `acl`. (`acl` is indexed but never written;
there is no access control.)

### 2.3 Point IDs

Point IDs are deterministic, so re-processing the same source overwrites the
same points. The ID is the MD5 hash of an identity, used as a GUID:

| Chunk has | Identity hashed |
|---|---|
| a part key | JSON `[sourceScope, sourceKey, partKey, chunkId]` |
| a scope, no part key | JSON `[sourceScope, chunkId]` |
| neither | UTF-8 bytes of `chunkId` |

The scope (`IngestionSourceIdentity.GetScope`) is
`mapping:` + SHA-256 of JSON `[TableName, KeyColumn, SourceColumn, ContentKind]`.
Two mappings on the same table therefore never overwrite each other's points.
Changing the scheme changes every ID: delete the development collection and
re-index instead of migrating.

### 2.4 Writes, stale chunks and deletes

- `UpsertAsync` writes a batch of chunks (one embedding batch at a time).
- **Stale chunks** are removed after each successful write:
  - without a part key: points with the same scope and source key but a
    different `source_version` are deleted;
  - with a part key: every write uses a new `replacement_token`, then points
    of the same scope, source key and part with a different token are deleted.
    This also removes leftovers when the new content has fewer chunks.
- `DeleteBySourceAsync` removes all points of a source key (optionally limited
  to a scope and part) when a row is deleted or a document is removed.

### 2.5 Search

`SearchAsync` runs a dense vector query on the current generation's collection
with `Rag:TopK` results and the `Rag:ScoreThreshold` minimum score. Optional
filters on `source_type` and `source_key` exist but chat retrieval does not use
them. There is no keyword or hybrid search and no reranker.

---

## 3. SQL Server source database

All SQL lives in `LocalRag.Data.Sql`. Rules that every query follows:

- **Read-only, bounded and parameterised.** Values are always parameters.
  Table and column names are validated against the live catalog or a strict
  identifier pattern and quoted with `[...]` (`SqlIdentifier`). Never accept SQL
  fragments from configuration, the Admin page or the model.
- Every command uses `Sql:CommandTimeoutSeconds` and the caller's cancellation.
- The connection string comes from `ISqlConnectionStringProvider` per
  connection, so an Admin change applies without a restart.
- The code targets SQL Server 2012 (compatibility level 110) features.

### 3.1 Queries by feature

| Feature | Class / method | Query pattern and limits |
|---|---|---|
| Change detection | `SqlServerRepository.GetChangedRowsAsync` | `CHANGETABLE(CHANGES ...)` between the stored and current version, keyset-paged by (version, key), ≤ 500 rows per page. |
| Change-tracking checks | `GetCurrentChangeVersionAsync`, `GetMinimumValidChangeVersionAsync` | `CHANGE_TRACKING_CURRENT_VERSION()`, `CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(@Table))`. A null minimum means change tracking is off. |
| Full snapshot | `GetSnapshotKeysAsync` | Keyset-paged primary keys, ≤ 500 per page, throttled by `Ingestion:SnapshotRowsPerMinute`. |
| Documents in columns | `GetBlobRowsAsync` | `varbinary` column for ≤ 500 keys (the worker requests one key at a time). |
| Text columns | `GetTextRowsAsync` | `CAST(col AS nvarchar(max))` for ≤ 500 keys. |
| URL and file-link rows | `GetUrlRowsPageAsync`, `GetUrlRowAsync` | Keyset-paged (key, link) pairs, or one row by key. |
| Schema browser | `SqlSchemaCatalog` | `sys.objects` (tables `U`, views `V`), `sys.columns`, `sys.indexes`, `sys.change_tracking_tables`; 100 objects or columns per page. |
| SQL records | `SqlRecordReader.ReadAsync` | One row by (composite) key, `SELECT TOP (2)` to detect duplicates. Values converted to text: binary as hex, dates in ISO style. ≤ 1,024 columns, ≤ 65,536 characters per value, ≤ 1,048,576 per record. |
| Keyless records | `SqlRecordReader.ScanKeylessAsync` | Full streaming scan of the selected columns. |
| Composite keys | `SqlCompositeKeyRepository` | Snapshot and change paging on 1-32 key columns; re-checks the primary key definition before every query. |
| Chat order tools | `GetOrderByIdAsync`, `SearchOrdersByCustomerAsync` | Fixed queries per `Sql:OrderLookupSchema`; customer search uses an escaped `LIKE` and `TOP 20`. |

### 3.2 Keys

- A single integer or GUID key is used as text (`CAST(... AS nvarchar(1024))`).
- A composite key, or a single string key, is encoded as a JSON array string,
  for example `["SO43659","1"]`, at most 512 characters (`SqlCompositeKey`).
- Usable primary-key column types: `int`, `bigint`, `smallint`, `tinyint`,
  `uniqueidentifier`, `char`, `nchar`, `varchar`, `nvarchar`.
- Without a usable key the row identity is the SHA-256 of the selected values
  (keyless record). Identical rows share one identity, and any value change
  looks like a delete plus an insert.

### 3.3 Order-lookup schemas

| `Sql:OrderLookupSchema` | Tables | Output |
|---|---|---|
| `AdventureWorks` (default) | `Sales.SalesOrderHeader` with `Sales.Customer`, `Sales.Store`, `Person.Person` | Order date, status text (codes 1-6: In process, Approved, Backordered, Rejected, Shipped, Cancelled), total due. |
| `AvelynPro` | `dbo.[Order]` left join `dbo.Customer` | Creation date, gross amount, raw status code reported as "meaning not configured". Customer names must be 1-128 characters. |

Amounts are formatted without a currency symbol and dates as `yyyy-MM-dd`
(culture-invariant).

---

**Next:** [06 - Configuration Reference](./06-configuration-reference.md) - every setting and its default.
