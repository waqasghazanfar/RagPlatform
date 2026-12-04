# 06 - Configuration Reference

**Document 6 of 8** · Previous: [05 - Data Model](./05-data-model.md) · Next: [07 - Project Guidelines](./07-project-guidelines.md)

**Read this when:** you need the exact name, default, allowed range or owner of
a setting. For what the settings do at runtime, see
[02 - Solution Design](./02-solution-design.md) and
[04 - Ingestion Design](./04-ingestion-design.md).

---

## 1. How configuration is loaded

Both hosts (`LocalRag.Web` and `LocalRag.Ingestion.Worker`) use the standard
ASP.NET Core configuration stack. Later sources override earlier ones:

1. `appsettings.json` in the project folder.
2. `appsettings.{Environment}.json`. The environment comes from
   `ASPNETCORE_ENVIRONMENT`. The `AdventureWorks` launch profile sets it to
   `AdventureWorks`, which loads `appsettings.AdventureWorks.json`.
   `appsettings.Development.json` is git-ignored; use it only for local,
   private overrides.
3. Environment variables. A section separator is a double underscore, for
   example `Llm__Chat__ModelId` or `Ingestion__Sources__0__TableName`.
4. Command-line arguments, for example `--Llm:Chat:ModelId=qwen3:8b`.

`dotnet run` uses the project folder as the content root, so relative paths
such as `Sql:PasswordFile` resolve from `src\<Project>\`.

**Secrets:** never put passwords or keys in tracked files. Use a `*PasswordFile`
setting (the file holds only the secret), an environment variable, the
git-ignored root `.env` file (Compose), or a Docker secret.

### Which process reads which section

| Section | Web | Worker | Notes |
|---|:-:|:-:|---|
| `Llm` | ✓ | ✓ | Web uses chat and embedding; the worker uses embedding only. |
| `Rag` | ✓ | | Retrieval size and score threshold. |
| `ChatAdmission` | ✓ | | Per-process chat rate and concurrency limits. |
| `Sql` | ✓ | ✓ | SQL Server connection and order-lookup schema. |
| `State` | ✓ | ✓ | PostgreSQL state database. Both hosts must use the same one. |
| `VectorStore` | ✓ | ✓ | Qdrant. Both hosts must use the same collection settings. |
| `Ingestion` | | ✓ | Worker role, polling, limits, source mappings and file sources. |
| `Web`, `ForwardedHeaders` | ✓ | | HTTPS redirection and reverse-proxy trust. |
| `Logging`, `AllowedHosts` | ✓ | ✓ | Standard ASP.NET Core settings. |

---

## 2. `Llm` - model endpoints (web and worker)

Bound to `LlmProviderOptions` (`src/LocalRag.Shared/LlmProviderOptions.cs`) and
validated at startup.

| Key | appsettings.json | Rules and meaning |
|---|---|---|
| `Llm:ProviderKind` | `OpenAiCompatible` | `OpenAiCompatible` (use this). `Ollama` is a deprecated alias that appends `/v1` to endpoints. `Anthropic` is rejected at startup. |
| `Llm:Chat:Endpoint` | `http://localhost:11434/v1` | Absolute http(s) URL of an OpenAI-compatible API. A trailing `/` is removed. |
| `Llm:Chat:ModelId` | `qwen3:8b` | Required by the web app. |
| `Llm:Chat:ApiKey` | `ollama` | Empty means `ollama`. Ollama ignores the value. |
| `Llm:Chat:RequestTimeout` | `00:05:00` | Must be greater than zero. Also the HTTP resilience total timeout. |
| `Llm:Embedding:Endpoint` | `http://localhost:11434/v1` | Absolute http(s) URL. |
| `Llm:Embedding:ModelId` | `bge-m3` | Must produce `VectorStore:VectorSize` dimensions. Web and worker **must** use the same model. |
| `Llm:Embedding:ApiKey` | `ollama` | Empty means `ollama`. |
| `Llm:Embedding:RequestTimeout` | `00:01:40` | Must be greater than zero. |
| `Llm:ReasoningEffort` | `none` | `none`, `low`, `medium`, `high` or empty. `none` turns off `qwen3` thinking. |
| `Llm:Temperature` | `0.2` | 0 to 2. |
| `Llm:MaxOutputTokens` | `1024` | Greater than zero. Also reduces the prompt budget (see [02 - Solution Design](./02-solution-design.md#5-chat-request-flow)). |
| `Llm:EnableFunctionCalling` | `true` | Code default is `false`. When `true` and a SQL connection exists, the SQL tools are offered to the model. |

**Legacy keys (do not use in new configuration):** `Llm:Endpoint`,
`Llm:ModelId`, `Llm:EmbeddingModelId`, `Llm:ApiKey`, `Llm:RequestTimeout`,
`Ingestion:OllamaEndpoint` and `Ingestion:EmbeddingModel`. They are used only
when the matching `Llm:Chat:*` or `Llm:Embedding:*` value is empty. Because
`appsettings.json` sets the specific keys, legacy keys normally have no effect.
`Llm:RequestTimeout` (default 5 minutes) is the fallback when a specific
timeout is not set.

---

## 3. `Rag` - retrieval (web)

Bound to `RagPluginOptions` (`src/LocalRag.Plugins.Rag/RagPluginOptions.cs`).

| Key | Default | Rules and meaning |
|---|---|---|
| `Rag:TopK` | `3` | 1 to 20. Maximum passages retrieved per question. |
| `Rag:ScoreThreshold` | `0.45` | Passages with a lower cosine score are not sent to the model or cited. An empty value disables the threshold. The value is calibrated for `bge-m3`; re-calibrate with `scripts\013-run-embedding-evaluation.ps1` after changing the embedding model. |

---

## 4. `ChatAdmission` - chat load limits (web)

Bound to `ChatAdmissionOptions` in `LocalRag.Orchestration`. Limits apply per
web process.

| Key | Default | Range | Meaning |
|---|---|---|---|
| `ChatAdmission:TurnsPerMinute` | `10` | 1-1000 | Chat turns per user per minute (fixed window). All users currently share the id `local-user`. |
| `ChatAdmission:MaxConcurrentTurns` | `2` | 1-1024 | Turns generated at the same time. |
| `ChatAdmission:QueueLimit` | `8` | 0-10000 | Turns allowed to wait for a slot. Further turns are refused with a "busy" message. |

---

## 5. `Sql` - SQL Server (web and worker)

Bound to `SqlRepositoryOptions` (`src/LocalRag.Data.Sql/SqlRepositoryOptions.cs`).

| Key | Default | Rules and meaning |
|---|---|---|
| `Sql:ConnectionString` | empty | SQL Server connection string for a **read-only** login. Empty means no configured connection: SQL tools are disabled in chat and SQL ingestion cannot run until an Admin connection is applied. |
| `Sql:PasswordFile` | empty | Optional file holding the password. It is injected into the connection string; trailing CR/LF is trimmed; a missing file is an error. |
| `Sql:CommandTimeoutSeconds` | `15` | Greater than zero. Applies to every SQL command. |
| `Sql:EnableTransientRetries` | web `false`, worker `true` | When `true`, SqlClient-classified transient errors are retried (3 tries, 0.5-5 s back-off). |
| `Sql:OrderLookupSchema` | `AdventureWorks` | Schema used by the chat SQL tools: `AdventureWorks` or `AvelynPro`. Must match the database the effective connection points to. Any other value fails at startup. |

**Effective connection string** (`DbSqlConnectionStringProvider`), first match
wins:

1. A connection applied from the Admin page (encrypted admin setting
   `ActiveUserSqlConnectionString`).
2. `Sql:ConnectionString` (+ `Sql:PasswordFile`).
3. An older Admin-saved connection (encrypted admin setting
   `SqlConnectionString`).

---

## 6. `State` - PostgreSQL state database (web and worker)

| Key | appsettings.json | Rules and meaning |
|---|---|---|
| `State:ConnectionString` | `Host=localhost;Port=5432;Database=localrag;Username=localrag` | Required. Npgsql connection string without the password. Use direct connections or session pooling: advisory locks need a stable session. |
| `State:PasswordFile` | empty | File holding the PostgreSQL password. |

The web app and every worker must share the same state database; it also holds
the Data Protection key ring that encrypts Admin secrets. The design-time EF
factory (used by `dotnet ef`) reads `LOCALRAG_STATE_DESIGN_CONNECTION`
(default `Host=localhost;Database=localrag;Username=localrag`).

---

## 7. `VectorStore` - Qdrant (web and worker)

Bound to `VectorStoreOptions` (`src/LocalRag.Data.VectorStore/VectorStoreOptions.cs`).
Collection settings apply when `--init` or a reset **creates** a collection;
they do not change an existing collection.

| Key | Default | Rules and meaning |
|---|---|---|
| `VectorStore:Host` | `localhost` | Qdrant host. |
| `VectorStore:Port` | `6334` | Qdrant **gRPC** port. |
| `VectorStore:Https` | `false` | Use TLS to Qdrant. |
| `VectorStore:ApiKey` | empty | Required when Qdrant has an API key. The Compose Qdrant always does (`QDRANT_API_KEY`). |
| `VectorStore:CollectionName` | `localrag` | Base collection name. Index generation `n > 0` uses `{name}__g{n}`. |
| `VectorStore:VectorSize` | `1024` | Must equal the embedding model's dimension (`bge-m3`: 1024). `--init` checks it. |
| `VectorStore:Distance` | `Cosine` | Qdrant distance. |
| `VectorStore:OnDiskVectors` | `false` | Creates vectors with cold memory storage. |
| `VectorStore:HnswM` | `16` | HNSW graph degree. Greater than zero. |
| `VectorStore:HnswEfConstruct` | `100` | HNSW build parameter. Greater than zero. |
| `VectorStore:ShardNumber` | `1` | Greater than zero. |
| `VectorStore:ReplicationFactor` | `1` | Greater than zero. |
| `VectorStore:WriteConsistencyFactor` | `1` | Greater than zero and not above `ReplicationFactor`. |
| `VectorStore:EnableScalarQuantization` | `false` | Int8 scalar quantization (quantile 0.99, kept in RAM). |

---

## 8. `Ingestion` - worker

Bound to `IngestionOptions` (`src/LocalRag.Ingestion.Worker/IngestionOptions.cs`)
and checked by `IngestionOptionsValidator` and the component constructors at
startup.

| Key | Default | Range | Meaning |
|---|---|---|---|
| `Ingestion:Role` | `All` | `All`, `Detector`, `Processor` | What the worker runs each cycle. See [04 - Ingestion Design](./04-ingestion-design.md#2-worker-roles-and-the-poll-cycle). |
| `Ingestion:PollInterval` | `00:05:00` | | Delay between cycles. |
| `Ingestion:MaxAttempts` | `3` | | Attempts for a whole failed cycle. |
| `Ingestion:RetryInitialDelay` | `00:00:02` | | First retry delay for cycles; also the base of queue back-off. |
| `Ingestion:ChangePageSize` | `500` | 1-500 | Change-tracking and snapshot page size. |
| `Ingestion:SnapshotRowsPerMinute` | `1000` | 1-1,000,000 | Throttle for full snapshots and full scans; AdventureWorks profile uses `10000`. |
| `Ingestion:EmbeddingBatchSize` | `32` | 1-256 | Chunks per embedding request. |
| `Ingestion:QueueClaimBatchSize` | `10` | 1-100 | Queue items claimed per cycle. |
| `Ingestion:QueueClaimDuration` | `00:05:00` | > 0, ≤ 1 h | Claim lease length; also the per-source lock wait limit. |
| `Ingestion:MaxDocumentAttempts` | `3` | 1-10 | Attempts per queue item before dead-lettering. |
| `Ingestion:UrlRecheckInterval` | `1.00:00:00` | > 0 | How often URL rows and linked files are rechecked. |
| `Ingestion:UrlMaxChecksPerCycle` | `100` | 1-1000 | URL rows or file rechecks queued per mapping per cycle. |
| `Ingestion:MaxUrlResponseBytes` | `20971520` (20 MiB) | 1 B-100 MiB | Maximum size of a `Url` page. |
| `Ingestion:MaxFileBytes` | `104857600` (100 MiB) | 1 B-512 MiB | Maximum size of a linked file. |
| `Ingestion:FileDownloadTimeout` | `00:10:00` | > 0, ≤ 1 h | Time limit for one linked-file download. |
| `Ingestion:FileMissingDeleteAfter` | `2` | 1-10 | Consecutive "file not found" checks before a linked file's chunks are removed. |
| `Ingestion:Sources` | `[]` | | Configured source mappings (below). |
| `Ingestion:FileSources` | `{}` | | Named file sources for file links (below). Ids are case-insensitive. |

### 8.1 `Ingestion:Sources[]` - source mappings

Each entry is an `IngestionSourceMapping` (`src/LocalRag.Shared/IngestionSourceMapping.cs`).
Mappings saved from the Admin page (admin setting `IngestionSources`) replace
the configured list completely once they exist, including an empty saved list.

| Field | Required | Meaning |
|---|---|---|
| `TableName` | yes | `Table` or `Schema.Table`. For `SqlRecord`, the quoted `[schema].[object]` name. |
| `KeyColumn` | yes | Primary-key column. For a keyless `SqlRecord`, `__content_hash__`. |
| `SourceColumn` | yes | Column holding the content. For `SqlRecord`, the literal `record`. |
| `ContentKind` | yes | See the table below. |
| `CitationLabelTemplate` | yes | Citation label, for example `Document #{KeyValue}`. Placeholders: `{TableName}`, `{KeyValue}`, `{FileName}` (file links) and, for `SqlRecord`, any mapped column name. An unknown placeholder is an error. |
| `FileSource` | `FileLink` only | Id of an `Ingestion:FileSources` entry. |
| `SchemaName`, `ObjectName` | `SqlRecord` | Catalog schema and table/view name. |
| `RecordColumns` | `SqlRecord` | Text columns combined into the record text. |
| `RecordMetadataColumns` | no | Scalar columns stored with every chunk (≤ 2 KiB UTF-8 JSON per record). |
| `RecordFileColumns` | no | `[{ "Column": "...", "FileSource": "..." }]`: file-link columns, each indexed as its own part. Only for `SqlRecord`. |
| `RecordHeaderTemplate` | no | Text prepended to each chunk's **embedding input only** (≤ 2,048 characters), for example `Case {CaseNumber} - {Title}`. |
| `RecordKeyColumn`, `RecordKeyColumns` | no | Single or composite primary key (1-32 columns). |
| `IsKeylessRecord` | no | `true` when the table or view has no usable primary key; rows are identified by a content hash. |

| `ContentKind` | Column type | What is indexed |
|---|---|---|
| `PdfBlob` | `varbinary` | PDF document (native text, OCR for image-only pages). |
| `WordBlob` | `varbinary` | `.docx` document. |
| `Excel` | `varbinary` | `.xlsx` workbook. |
| `Csv` | `varbinary` | CSV text. |
| `Image` | `varbinary` | Image, through OCR. |
| `Text` | `char`, `nchar`, `varchar`, `nvarchar`, `text`, `ntext`, `xml` | Text, HTML or XML; markup is stripped. |
| `Url` | text | A web page fetched from the absolute URL in the column. |
| `FileLink` | text | A file path or link resolved against a file source and downloaded. |
| `SqlRecord` | any supported scalar | Selected columns of a table or view, created from the Admin schema browser. |

For non-`SqlRecord` kinds the format is detected from the content; the kind is
a hint. `PdfBlob`, `WordBlob`, `Excel`, `Csv`, `Image`, `Text` and `FileLink`
mappings require SQL Server Change Tracking on the table.

Environment-variable example:

```text
Ingestion__Sources__0__TableName=dbo.Documents
Ingestion__Sources__0__KeyColumn=Id
Ingestion__Sources__0__SourceColumn=FileContent
Ingestion__Sources__0__ContentKind=PdfBlob
Ingestion__Sources__0__CitationLabelTemplate=Document #{KeyValue}
```

### 8.2 `Ingestion:FileSources:{id}` - file sources for file links

Bound to `FileSourceOptions`. The worker refuses to start if a file source or a
mapping that uses it is invalid.

| Key | Default | Rules and meaning |
|---|---|---|
| `BaseUrl` | empty | Absolute http(s) URL without user info, query or fragment. A trailing `/` is added. Every resolved link must stay under it. |
| `AllowedHosts` | `[]` (base URL host only) | Host names allowed for absolute links and redirects. When set, must include the base URL host. |
| `StripPrefixes` | `[]` | Path prefixes removed from stored links, for example `\\fileserver\docs\` or `D:\Uploads\`. Case-insensitive; longest first. |
| `AllowAbsoluteUrls` | `false` | Accept absolute `http(s)` links (only to allowed hosts). |
| `AllowQueryString` | `false` | Accept links with a `?` query. |
| `Auth:Mode` | `None` | `None`, `Basic` or `Header`. Any mode other than `None` requires an `https` base URL. |
| `Auth:UserName` | | `Basic`: required; must not contain `:`. |
| `Auth:Password` / `Auth:PasswordFile` | | `Basic`: set exactly one. |
| `Auth:HeaderName` | | `Header`: a valid HTTP header name. |
| `Auth:HeaderValue` / `Auth:HeaderValueFile` | | `Header`: set exactly one. |

Example (worker `appsettings`):

```json
"Ingestion": {
  "FileSources": {
    "legacy": {
      "BaseUrl": "https://legacy.example/files/",
      "StripPrefixes": [ "\\\\fileserver\\docs\\", "D:\\Uploads\\" ],
      "Auth": { "Mode": "Basic", "UserName": "svc-reader", "PasswordFile": "C:/secrets/legacy_files_password" }
    }
  },
  "Sources": [
    { "TableName": "dbo.CaseFile", "KeyColumn": "CaseId", "SourceColumn": "FilePath",
      "ContentKind": "FileLink", "FileSource": "legacy",
      "CitationLabelTemplate": "Case #{KeyValue} ({FileName})" }
  ]
}
```

---

## 9. `Web` and `ForwardedHeaders` (web)

| Key | Default | Meaning |
|---|---|---|
| `Web:UseHttpsRedirection` | `true` | Redirect HTTP to HTTPS. Compose and the `AdventureWorks` profile set `false`. |
| `ForwardedHeaders:KnownProxies` | `[]` | IP addresses of trusted reverse proxies. When empty, `X-Forwarded-*` headers are ignored. When set, only `X-Forwarded-For` and `X-Forwarded-Proto` from those IPs are accepted (one hop). |

`SystemInstruction:InstructionText` in the web `appsettings.json` is bound but
**not used**. The active system instruction is the Admin setting
`SystemInstruction`; when that is empty a built-in default is used. The default
restricts answers to retrieved passages and available tool results, asks for
clarification when ambiguity could change the answer, requires citations for
factual claims, and instructs the assistant to abstain when evidence is
insufficient. A non-empty Admin instruction replaces the default.
The Admin page shows the effective instruction, including the built-in default
when no non-empty Admin setting has been saved, so it can be reviewed and
edited there.

---

## 10. Telemetry environment variables (both hosts)

| Variable | Default | Meaning |
|---|---|---|
| `OTEL_SERVICE_NAME` | `localrag-web` / `localrag-ingestion` | Service name in traces and metrics. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset | Absolute http(s) URL of an OpenTelemetry collector. When unset, nothing is exported. An invalid value stops startup. |

---

## 11. Fixed values (not configurable)

These are constants in code. Changing them is a code change.

| Value | Where |
|---|---|
| Chunk size 500 words, overlap 50 words | `TextChunker` |
| Model context window 8,192 tokens; prompt budget `8192 - MaxOutputTokens - 512` | `ChatOrchestrator` |
| At most 3 automatic tool-call rounds; 1 retry when a required SQL tool call is missing | `KernelFactory`, `ChatOrchestrator` |
| SQL tool search results capped at 20 rows | `SqlServerRepository` |
| Admin settings cache 30 s; query-embedding cache 5 min, 16 MiB | `CachedAdminSettingsStore`, `CachedQueryEmbeddingProvider` |
| Conversations deleted after 90 days without activity (checked every 24 h) | `ConversationRetentionService` |
| Uploads: 20 files per selection, 20 MiB per file, 50 rows per Admin page; the worker processes 10 per cycle | `Admin.razor`, `IUploadedDocumentStore` |
| SQL records: ≤ 1,024 columns, ≤ 65,536 characters per value, ≤ 1,048,576 characters per record, ≤ 2 KiB metadata | `SqlRecordReader`, `ChunkMetadata` |
| OCR language English (`eng`); tessdata from the `Tesseract.Data.English` package | `TesseractOcrEngine` (Windows), `TesseractCliOcrEngine` (macOS/Linux) |
| SQL tool order schema statuses: AdventureWorks codes 1-6 mapped; AvelynPro codes not mapped | `SqlServerRepository` |

---

## 12. Docker Compose variables (root `.env`)

Compose reads these from the git-ignored `.env` file in the repository root.

| Variable | Required | Default | Used for |
|---|:-:|---|---|
| `QDRANT_API_KEY` | yes | | Qdrant API key (server and both apps). |
| `LOCALRAG_POSTGRES_PASSWORD_FILE` | yes | | Path of the PostgreSQL password file (Docker secret). |
| `LOCALRAG_WEB_BIND_ADDRESS` | | `127.0.0.1` | Host address for the web port 8080. Use a trusted VPN interface address, never `0.0.0.0`. |
| `LOCALRAG_SQL_CONNECTION` | | empty | Worker `Sql:ConnectionString`. |
| `LOCALRAG_SQL_CONNECTION_WEB` | | empty | Web `Sql:ConnectionString` (can be a separate read-only login). |
| `LOCALRAG_SQL_COMMAND_TIMEOUT_SECONDS` | | `15` | Web `Sql:CommandTimeoutSeconds`. |
| `LOCALRAG_CHAT_API_KEY`, `LOCALRAG_EMBEDDING_API_KEY` | | `ollama` | Model API keys. |
| `LOCALRAG_RAG_SCORE_THRESHOLD` | | `0.45` | `Rag:ScoreThreshold`; set empty to disable. |
| `LOCALRAG_INGESTION_ROLE` | | `All` | `Ingestion:Role`. |
| `LOCALRAG_INGESTION_QUEUE_CLAIM_BATCH_SIZE`, `..._QUEUE_CLAIM_DURATION`, `..._SNAPSHOT_ROWS_PER_MINUTE`, `..._CHANGE_PAGE_SIZE`, `..._EMBEDDING_BATCH_SIZE`, `..._MAX_DOCUMENT_ATTEMPTS`, `..._URL_RECHECK_INTERVAL`, `..._URL_MAX_CHECKS_PER_CYCLE`, `..._MAX_URL_RESPONSE_BYTES` | | as section 8 | The matching `Ingestion:*` keys. |
| `LOCALRAG_QDRANT_ON_DISK_VECTORS`, `..._HNSW_M`, `..._HNSW_EF_CONSTRUCT`, `..._SHARD_NUMBER`, `..._REPLICATION_FACTOR`, `..._WRITE_CONSISTENCY_FACTOR`, `..._SCALAR_QUANTIZATION` | | as section 7 | Collection settings used by `rag-init`. |
| `LOCALRAG_OTLP_ENDPOINT` | | empty | `OTEL_EXPORTER_OTLP_ENDPOINT` for both apps. |
| `LOCALRAG_DOCKER_SUBNET` | | `172.30.0.0/24` | Compose network subnet. |
| `LOCALRAG_CADDY_IP` | | `172.30.0.3` | Fixed proxy IP, trusted by the web app. |
| `LOCALRAG_TLS_DOMAIN`, `LOCALRAG_TLS_CERT_PATH`, `LOCALRAG_TLS_KEY_PATH` | TLS only | | Certificate name and files for the Caddy proxy. |
| `LOCALRAG_HTTPS_BIND_ADDRESS` | | `127.0.0.1` | Host address for the proxy port 8443. |

In Compose, the services also set `Ollama`/`Qdrant`/`PostgreSQL` host names
(`ollama`, `qdrant`, `postgres`), `Ingestion:PollInterval` (5 minutes),
`Web:UseHttpsRedirection=false` and the state password file
`/run/secrets/postgres_password`.

---

## 13. The `AdventureWorks` profile

`appsettings.AdventureWorks.json` (web and worker) changes these values for the
local test database:

| Key | Value |
|---|---|
| `Sql:ConnectionString` | `Server=127.0.0.1,14333;Database=AdventureWorks2022;User Id=localrag_reader;Encrypt=True;TrustServerCertificate=True;Application Name=...` |
| `Sql:PasswordFile` | `../../docker/secrets/adventureworks_reader_password` |
| `State:ConnectionString` | `Host=127.0.0.1;Port=15432;Database=localrag_adventureworks;Username=localrag` |
| `State:PasswordFile` | `../../docker/secrets/dev_postgres_password` |
| `VectorStore:CollectionName` | `localrag_adventureworks` |
| `Web:UseHttpsRedirection` (web) | `false` |
| `Ingestion:PollInterval` (worker) | `00:00:10` |
| `Ingestion:QueueClaimBatchSize` (worker) | `100` |
| `Ingestion:SnapshotRowsPerMinute` (worker) | `10000` |
| `Ingestion:Sources` (worker) | Empty; SQL indexing is opt-in and starts only after an Admin selection is applied |

`TrustServerCertificate=True` is acceptable only for this local test container.

---

## 14. Test environment variables

Integration tests are skipped unless their services or variables are present.

| Variable | Default | Used by |
|---|---|---|
| `LOCALRAG_REQUIRE_INTEGRATION` | unset | `1` makes missing prerequisites **fail** instead of skip. |
| `LOCALRAG_TEST_QDRANT_PORT` | `6334` | `LocalRag.Data.VectorStore.Tests` only (key-less Qdrant on localhost). Orchestration integration tests always use `localhost:6334`. |
| `LOCALRAG_OLLAMA_ENDPOINT` | `http://localhost:11434` | Embedding parity test and the embedding evaluation. Other model tests always use `localhost:11434`. |
| `LOCALRAG_TEST_CHAT_MODEL` | `qwen3:8b` | Chat integration tests. |
| `LOCALRAG_TEST_SQL_CONNECTION`, `LOCALRAG_TEST_SQL_PASSWORD_FILE`, `LOCALRAG_TEST_SQL_ADMIN_PASSWORD_FILE` | | AdventureWorks tests; set by `scripts\011-run-adventureworks-tests.ps1`. |
| `LOCALRAG_AVELYNPRO_TEST_CONNECTION` | | AvelynPro order-lookup tests. |
| `LOCALRAG_SYNTHETIC_SQL_CONNECTION` | | Synthetic SQL Server tests (creates and drops a temporary database). |
| `LOCALRAG_SCHEMA_TEST_CONNECTION`, `..._SCHEMA`, `..._TABLE`, `..._KEY_COLUMN`, `..._TEXT_COLUMN` | | `SqlSchemaSmokeTests` (reads the catalog only). |
| `LOCALRAG_RUN_EVALUATION`, `LOCALRAG_EVAL_MODELS`, `LOCALRAG_EVALUATION_RESULTS` | | Chat quality evaluation (`scripts\012-run-chat-evaluation.ps1`). |
| `LOCALRAG_RUN_EMBEDDING_EVALUATION`, `LOCALRAG_EMBEDDING_EVAL_MODELS`, `LOCALRAG_EMBEDDING_EVAL_GATE_MODEL`, `LOCALRAG_EMBEDDING_EVALUATION_RESULTS`, `LOCALRAG_EMBEDDING_EVAL_SCORE_THRESHOLD` | | Embedding evaluation (`scripts\013-run-embedding-evaluation.ps1`). |
| `LOCALRAG_STARTUP_GATE_TEST_MODE`, `LOCALRAG_STARTUP_GATE_TEST_ENDPOINT` | | Pester GPU start-gate integration tests. |
| `LOCALRAG_OLLAMA_GPU_TEST_MODELS` | | Pester GPU launcher integration tests (port 21439). |

---

**Next:** [07 - Project Guidelines](./07-project-guidelines.md) - rules and recipes for changing the code.
