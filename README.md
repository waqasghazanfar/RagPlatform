# RagPlatform

LocalRag is a .NET 10 proof of concept for local retrieval-augmented chat, using Qdrant for vector search, Ollama for model inference, and an optional bounded SQL plugin.

> **POC only — not production-ready.** The web app has no authentication or authorization, all chat users can access the same indexed content, and the sample `Orders` SQL queries are placeholders. Do not expose this deployment to an untrusted network or connect it to protected/production data. See the [security plan](docs/01-development-plan.md#security---authentication-and-role-based-access---proposed) and [SQL schema blocker](docs/01-development-plan.md#platform-modernization-approved-2026-11-20).
>
> **GPU requirement is not yet enforced.** The current Compose and host configurations can silently run inference on CPU even when a GPU exists. Do not treat them as compliant with the required GPU policy until G.1-G.3 in the [development plan](docs/01-development-plan.md#required---gpu-execution-when-available) are completed. The diagnostic below provides a point-in-time check, not an automatic safeguard.

## Prerequisites

- .NET 10 SDK (the verified build used 10.0.404).
- Docker Engine/Desktop with Docker Compose v2.
- Ollama CLI on the host for the model provisioning script; Python 3 and `curl` are also required for the POSIX script.
- Optional: a SQL Server reachable from the containers. The POC SQL plugin is not production-schema ready.

## Quick start (Docker Compose)

Run commands from the repository root. On first setup, generate a Qdrant API key and PostgreSQL password. The following PowerShell writes the API key to the ignored `.env` file and the database password to an ignored Docker secret file without displaying either value:

```powershell
$secretDirectory = Join-Path $PWD 'docker\secrets'
$secretFile = Join-Path $secretDirectory 'postgres_password'
if (Test-Path $secretFile) { throw 'The PostgreSQL secret already exists; preserve it for the existing database.' }
New-Item -ItemType Directory -Force -Path $secretDirectory | Out-Null
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object 'Byte[]' 32
$rng.GetBytes($bytes)
$key = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
$rng.GetBytes($bytes)
$password = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
[IO.File]::WriteAllText($secretFile, $password, [Text.Encoding]::ASCII)
$passwordPath = (Resolve-Path $secretFile).Path.Replace('\', '/')
Set-Content -Path .env -Encoding Ascii -Value "QDRANT_API_KEY=$key`r`nLOCALRAG_POSTGRES_PASSWORD_FILE=$passwordPath"
$rng.Dispose()
Remove-Variable rng, bytes, key, password, passwordPath, secretDirectory, secretFile
```

Keep `.env` and `docker\secrets\postgres_password` private; never commit or share them. Compose requires the Qdrant key and password-file path. Preserve the same PostgreSQL password for the lifetime of its data volume; changing the secret file alone does not rotate the database password. For production, use the deployment platform's secret store rather than local files.

The base Compose file keeps Qdrant and Ollama ports private to the Compose network and binds the unauthenticated web UI to `127.0.0.1` by default. For local development, explicitly include the override to bind the debug/model-provisioning ports to loopback only. Start the model and vector-store services first:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d qdrant ollama
```

Provision and verify the models. The script contacts the Ollama endpoint in `OLLAMA_HOST` (default `http://127.0.0.1:11434`), pulls `qwen3:8b` and the `bge-m3` embedding model, and verifies both pinned digests (a changed embedding model would invalidate every stored vector):

```powershell
$env:OLLAMA_HOST = 'http://127.0.0.1:11434'
.\docker\pull-models.ps1
```

On Linux/macOS, use `export OLLAMA_HOST=http://127.0.0.1:11434` and `sh ./docker/pull-models.sh`. If a host-installed Ollama service already occupies port 11434, stop it before starting the Compose Ollama service.

Optionally configure separate least-privilege SQL logins before starting the application:

```powershell
$env:LOCALRAG_SQL_CONNECTION = 'Server=<host>;Database=<db>;User Id=<ingestion-read-only-user>;Password=<secret>;'
$env:LOCALRAG_SQL_CONNECTION_WEB = 'Server=<host>;Database=<db>;User Id=<web-read-only-user>;Password=<secret>;'
```

The ingestion worker uses `LOCALRAG_SQL_CONNECTION`; the web app uses `LOCALRAG_SQL_CONNECTION_WEB` (each maps to that process's `Sql:ConnectionString`; outside Compose, `Sql:PasswordFile` can supply the password from a file instead). Keep credentials out of source control. Configuration takes precedence: a connection string saved on the Admin page is used only by a process with no connection configured, and then applies without a restart. SQL tools are offered to the chat model only while a connection string is available, and chat can still run without SQL. For a local SQL Server test source and a persistent index built from it on the host (with `docker\start-dev-postgres.ps1` for the state database), see [AdventureWorks testing](docs/getting-started.md#4a-test-with-the-adventureworks-sample-database). Files linked from SQL records are downloaded from configured file sources (`Ingestion:FileSources`: base URL, allowed hosts, `None`/`Basic`/`Header` authentication) through `FileLink` mappings; see [File-link mappings](docs/getting-started.md#file-link-mappings). The worker role defaults to `All` (`LOCALRAG_INGESTION_ROLE`), which runs admin commands, the detector and the queue processor each cycle. `Detector` enqueues blob mapping changes and due URL rechecks; `Processor` consumes both types, using conditional HTTP validators and configured response-size limits for URL upserts. URL deletes, missing rows and URL changes remove the row's previously indexed URL points unless another row in the same mapping still indexes that URL. URL row scans use bounded keyset pages. Do not run Detector alone for active ingestion until a Processor is deployed and configured. Full snapshots are throttled to 1,000 keys/minute by default (`LOCALRAG_INGESTION_SNAPSHOT_ROWS_PER_MINUTE`, range 1-1,000,000). `LOCALRAG_INGESTION_CHANGE_PAGE_SIZE` defaults to 500 (range 1-500), and `LOCALRAG_INGESTION_EMBEDDING_BATCH_SIZE` defaults to 32 (range 1-256); the latter bounds each embedding request. URL checks default to one day apart and at most 100 per cycle (`LOCALRAG_INGESTION_URL_RECHECK_INTERVAL`, `LOCALRAG_INGESTION_URL_MAX_CHECKS_PER_CYCLE`, range 1-1000); each response is limited to 20 MiB by default, configurable up to 100 MiB with `LOCALRAG_INGESTION_MAX_URL_RESPONSE_BYTES`. `LOCALRAG_SQL_COMMAND_TIMEOUT_SECONDS` defaults to 15. The worker makes at most three attempts (two retries) for SqlClient-classified transient errors; web SQL calls do not retry. Set `LOCALRAG_OTLP_ENDPOINT` to an OpenTelemetry collector to export traces and metrics; export is disabled when it is unset. HTTP telemetry redacts URL paths and queries; SQL query parameter values and exception details are excluded. The web app exposes `/health/live` and `/health/ready`; the worker exposes an internal-only `/health/live` endpoint on port 8081 (on `127.0.0.1:5081` when run on the host with `dotnet run`). The SQL tools query the AdventureWorks sample schema (`Sales.SalesOrderHeader`) for testing; the real SQL schema and data-scoping rules are not implemented, so do not provide production credentials.

For host `dotnet run`, AdventureWorks is the default primary-source profile for now; set it up as described in [Getting started](docs/getting-started.md#4a-test-with-the-adventureworks-sample-database). Compose and `--no-launch-profile` do not automatically use this host profile.

Build and start the stack (keep both Compose files in the command so the model provisioning endpoint remains available only on loopback). Compose runs the one-shot `rag-init` service first to verify the configured embedding dimension against `bge-m3`, apply database migrations, and create/verify the Qdrant collection and keyword indexes for `source_key`, `source_type`, `source_version` and `acl`; the web and ingestion services start only after it succeeds. Provision the embedding model before running Compose; initialization fails before changing the database schema or Qdrant collection if the model is unavailable or its dimension does not match `VectorStore__VectorSize`, and it also fails when an existing collection holds vectors of a different size (for example a 768-dimension collection from the former `nomic-embed-text` default). Nothing has been released, so delete such a development collection and reset sync state rather than migrating it. The ACL index does not provide authorization: ACL payloads and enforced filtering are not implemented. Existing deployments need to run the updated init command during an approved rollout to add the new indexes. New collection tuning can be configured through `LOCALRAG_QDRANT_ON_DISK_VECTORS`, `LOCALRAG_QDRANT_HNSW_M`, `LOCALRAG_QDRANT_HNSW_EF_CONSTRUCT`, `LOCALRAG_QDRANT_SHARD_NUMBER`, `LOCALRAG_QDRANT_REPLICATION_FACTOR`, `LOCALRAG_QDRANT_WRITE_CONSISTENCY_FACTOR`, and `LOCALRAG_QDRANT_SCALAR_QUANTIZATION`; defaults preserve single-node, unquantized behavior. These settings apply only when the collection is created: `--init` does not mutate an existing collection, so changing live settings requires a separately planned re-index/migration. Replication factors above one require distributed Qdrant. If initialization fails, inspect its logs before retrying:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d --build
```

Open <http://localhost:8080>. Useful commands:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml ps
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs rag-init
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs -f rag-web
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml down
```

`down` stops containers but preserves the named data volumes. The base Compose deployment does not publish Qdrant or Ollama ports; the local override binds them to `127.0.0.1` only, and the web UI is also loopback-only by default. Compose file changes do not alter already-running containers: review the deployment and recreate affected services after setting `QDRANT_API_KEY`. Recreating containers preserves named volumes; do not use `down -v` unless you intend to delete the stored data. To serve users over a VPN, set `LOCALRAG_WEB_BIND_ADDRESS` in `.env` to the specific trusted VPN interface address, never `0.0.0.0`; also enforce VPN/firewall restrictions. The web app has no authentication and must not be exposed to an untrusted network.

### One-time migration from SQLite state

Back up the existing `sync_data` volume and keep a copy of both `localrag-sync.db` and its sibling `dp-keys` directory before migration. Stop the old web and ingestion containers so the SQLite state is quiescent. Using the same Compose project name that owns the old volume, run:

```powershell
docker compose -f .\docker\docker-compose.yml --profile migration run --rm rag-import-sqlite
```

The importer reads the legacy volume read-only, applies PostgreSQL migrations, and transactionally imports settings, sync watermarks, URL validators, pending commands and Data Protection keys. It refuses to overwrite a non-empty PostgreSQL state database and requires the matching key ring when an encrypted SQL connection string exists. Verify the import log and confirm the admin SQL connection string decrypts before starting the new web/worker services. Do not remove the legacy volume until the new deployment is verified; `docker compose down -v` deletes named data volumes.

### Optional TLS reverse proxy

The optional Caddy deployment requires a certificate and private key issued for the DNS name clients will use. Store the files outside the repository and add their absolute paths and DNS name to the ignored root `.env` file:

```text
LOCALRAG_TLS_DOMAIN=rag.example.internal
LOCALRAG_TLS_CERT_PATH=C:/secrets/rag.crt
LOCALRAG_TLS_KEY_PATH=C:/secrets/rag.key
LOCALRAG_HTTPS_BIND_ADDRESS=127.0.0.1
```

Use a trusted VPN interface address for `LOCALRAG_HTTPS_BIND_ADDRESS` only when remote VPN clients need access; keep firewall rules restricted to that VPN. Start the stack with the TLS Compose file:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml -f .\docker\docker-compose.tls.yml up -d --build
```

Caddy terminates TLS on host port 8443 and proxies to dynamically discovered web replicas with a sticky cookie for SignalR circuit affinity. ASP.NET Core accepts only `X-Forwarded-For` and `X-Forwarded-Proto` from Caddy's fixed Compose IP, with one proxy hop. The default Compose subnet is `172.30.0.0/24` and Caddy address is `172.30.0.3` (Qdrant uses `.2`); if that subnet overlaps an existing network, choose a non-overlapping subnet and set `LOCALRAG_CADDY_IP` to an address inside it. The web container's HTTP-to-HTTPS redirect is disabled because TLS is terminated at Caddy. Access by the DNS name in the supplied certificate, for example `https://rag.example.internal:8443`. This proxy does not add authentication; restrict access to a trusted network until Stage AU is implemented. The Caddy image is pinned to a verified digest; review and update that pin deliberately when upgrading.

For two web replicas, remove the direct host port mapping with the scale override and let Caddy provide the public endpoint:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml -f .\docker\docker-compose.scale.yml -f .\docker\docker-compose.tls.yml up -d --build --scale rag-web=2
```

The scale override uses Compose's `!reset` tag (requires a recent Docker Compose v2). The approved TLS certificate and the required safe rollout of existing infrastructure remain operational prerequisites; do not recreate existing stateful containers as part of this configuration change.

## Build and tests

```powershell
dotnet build .\RagPlatform.sln
dotnet test .\RagPlatform.sln
```

The vector-store integration tests use Qdrant on loopback port `6334` by default. To run them against a separate disposable instance, set `LOCALRAG_TEST_QDRANT_PORT` to its gRPC port and `LOCALRAG_REQUIRE_INTEGRATION=1` to fail rather than skip if it is unavailable. Tests create and then delete temporary collections; still prefer an isolated test instance.

The manual model evaluations are opt-in. After Ollama and Qdrant are available, run `tests\run-chat-evaluation.ps1` (defaults to `qwen3:8b`) for SQL routing, citations (including no document citations on order-number or out-of-scope questions) and refusals, and `tests\run-embedding-evaluation.ps1` for English, Urdu, Arabic and cross-language retrieval (compares `nomic-embed-text`, `qwen3-embedding:0.6b` and `bge-m3` by default and asserts the recall and off-topic rejection targets for `bge-m3` at the retrieval score threshold). Retrieval drops passages below `Rag:ScoreThreshold` (Compose: `LOCALRAG_RAG_SCORE_THRESHOLD`, default 0.45, calibrated for `bge-m3`; set it empty to disable). The threshold is model-specific: after changing the embedding model, try values with `LOCALRAG_EMBEDDING_EVAL_SCORE_THRESHOLD` and the embedding evaluation. Both evaluations write a CSV under the system temporary directory. After `.\docker\start-adventureworks.ps1 -AcceptEula`, `tests\run-adventureworks-tests.ps1` runs the SQL Server integration tests (change tracking, schema-qualified tables, text/XML columns, sales-order lookups and the ingestion pipeline) against the AdventureWorks container.

### Check Ollama model device

For a native Windows Ollama server on loopback with the configured models already installed, run:

```powershell
.\docker\verify-ollama-device.ps1 -ExpectedDevice Auto -Endpoint 'http://127.0.0.1:11434'
```

`Auto` verifies that the listener is a native Windows Ollama process, then checks Windows display controllers for Intel, NVIDIA or AMD PCI GPUs. It rejects remote or containerized endpoints, unrecognized controllers, and hosts without a detected supported display GPU: this inventory cannot establish the absence of all accelerators. For other trusted endpoints, use `-ExpectedDevice Gpu` after independently inspecting the model-server host; use `-ExpectedDevice Cpu` only after independently establishing that host has no GPU.

The script sends synthetic chat and embedding requests, then checks Ollama's reported `size_vram` for each loaded model. It fails on missing or invalid telemetry and when a GPU is required but either model is CPU-only. Pass `-ChatModel` and `-EmbeddingModel` if using different model names. Requests can load or keep models resident for three minutes and affect other server users. This is a point-in-time check, not proof of device utilization, continuous enforcement, vision OCR or container passthrough.

For native Windows development, the following optional launcher starts the validated Ollama 0.40.16 build on an isolated loopback port with Vulkan and integrated-GPU discovery enabled. Provide the existing Ollama model directory containing both models; it does not pull models or stop an existing server. Keep this terminal open:

```powershell
.\docker\start-ollama-gpu.ps1 -ModelsPath 'D:\path\to\existing\models' -Port 21437
```

Wait for `Verified GPU Ollama is running` before connecting. The launcher checks the listener belongs to its own process, requires the validated runtime version, and stops its process if verification fails. It binds to loopback but the server listens during verification, so do not connect other clients until verification succeeds. Stop it with Ctrl+C. GPU use can still change after verification; this is not continuous enforcement.

After configuring PostgreSQL and Qdrant, run the optional application launcher in two separate terminals. It checks the server before starting each process and passes the verified endpoint and model names as command-line configuration, overriding the corresponding appsettings and environment values:

```powershell
.\docker\start-localrag-verified.ps1 -Service Web -Endpoint 'http://127.0.0.1:21437'
.\docker\start-localrag-verified.ps1 -Service Worker -Endpoint 'http://127.0.0.1:21437'
```

Pass matching `-Endpoint`, `-ChatModel` and `-EmbeddingModel` to both commands when using nondefault values. This launcher only supports the native Windows loopback `Auto` check described above. It fails before starting the process if verification fails, but does not prevent later device fallback, check readiness continuously, protect direct `dotnet run` or Compose deployments, or validate vision OCR. It does not configure or start Ollama. On Windows, run `Invoke-Pester -Script .\tests\verify-ollama-device.Tests.ps1`, `Invoke-Pester -Script .\tests\start-localrag-verified.Tests.ps1` and `Invoke-Pester -Script .\tests\start-ollama-gpu.Tests.ps1` for the diagnostic and launcher tests.

For an opt-in real-server gate test, start an isolated native loopback Ollama with the two default models already available, set `LOCALRAG_STARTUP_GATE_TEST_ENDPOINT` to its origin, and set `LOCALRAG_STARTUP_GATE_TEST_MODE` to `Gpu` for a GPU-backed server or `Cpu` for an intentionally CPU-only server on a host with a detectable GPU. Run `Invoke-Pester -Script .\tests\start-localrag-verified.Integration.Tests.ps1`; without either mode the tests are skipped. The test uses a fake application executable but performs real inference and can consume GPU memory. Do not point the CPU-mode test at a shared service.

To test the GPU server launcher's failure and cleanup paths on a Windows host with a supported detected GPU, Ollama 0.40.16, and both default models installed, set `LOCALRAG_OLLAMA_GPU_TEST_MODELS` to the existing model directory and run `Invoke-Pester -Script .\tests\start-ollama-gpu.Integration.Tests.ps1`. The tests start isolated servers on port `21439`, which must be free, and perform real CPU inference; they skip when the environment variable is unset.

## Verified POC release

- Release: `v0.1.0` (local tag; not published).
- SDK: .NET 10.0.404.
- Compose images: `qdrant/qdrant:v1.20.2`, `ollama/ollama:0.40.16`, and locally built web/worker images using .NET `10.0` SDK/runtime base tags.
- Chat model: `qwen3:8b`, Q4_K_M, digest `500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41`.
- Embedding model at release: `nomic-embed-text`, digest `0a109f422b47e3a30ba2b10eca18548e944e8a23073ee3f3e947efcf3c45e59f`. **Replaced on 2026-11-26** by `bge-m3` (F16, 1024 dimensions, MIT), digest `7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab`, after the English/Urdu/Arabic evaluation; see the [progress tracker](docs/progress-tracker.md).
- Gate 3: 18-question CPU evaluation passed; 100% SQL routing, valid citation references, no out-of-scope SQL calls, and 11.1 s median latency with production output/retrieval defaults. The real SQL schema remains a blocker.

The image and model tags above are identifiers, not all immutable artifact pins. The model pull scripts verify the `qwen3:8b` and `bge-m3` digests; review tag/digest drift before upgrades.

## Documentation

- [Solution design](docs/solution-design.md)
- [Project guidelines](docs/project-guidelines.md)
- [Development plan and known blockers](docs/01-development-plan.md)