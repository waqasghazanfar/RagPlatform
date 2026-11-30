# 03 - Getting Started

**Document 3 of 8** · Previous: [02 - Solution Design](./02-solution-design.md) · Next: [04 - Ingestion Design](./04-ingestion-design.md)

**Read this when:** you set up a development machine, run LocalRag for the
first time, or run the tests. Commands are for **PowerShell on Windows** from
the repository root unless stated otherwise.

---

## 1. Prerequisites

| Tool | Notes |
|---|---|
| .NET 10 SDK **10.0.100** or a later 10.0 feature band | `global.json` requests 10.0.100 and rolls forward to newer 10.0 SDKs. .NET 9 cannot build the solution. |
| Docker Desktop (or Docker Engine) with Compose v2 | Runs Qdrant, Ollama, PostgreSQL and the AdventureWorks SQL Server. The PostgreSQL unit tests also need Docker. |
| Ollama CLI on the host | Used by `docker\pull-models.ps1` to download models into the Ollama container. |
| Git, Visual Studio 2022 / VS Code | Editing and debugging. |
| About 25 GB of free disk and 16 GB+ RAM | Models ≈6 GB, SQL Server image and AdventureWorks backup, container volumes. |

Optional: Pester (PowerShell script tests), an OpenTelemetry collector.

---

## 2. Get the code and build it

```powershell
git clone https://github.com/waqasghazanfar/RagPlatform
cd RagPlatform
dotnet restore RagPlatform.sln
dotnet build RagPlatform.sln -c Release
```

CI uses `dotnet restore --locked-mode` and treats warnings as errors
(`CI=true`). Do not commit `packages.lock.json` changes that come only from a
different SDK version.

---

## 3. Choose how to run

| Option | What runs where | Use it for |
|---|---|---|
| **A. Host development** (recommended) | Qdrant + Ollama in Compose, PostgreSQL and AdventureWorks SQL Server in containers from scripts, web app and worker with `dotnet run`. | Coding and debugging with the AdventureWorks test data. |
| **B. Full Docker Compose** | Everything in containers. | Trying the packaged application or a single-host deployment. |

Both options need the local secrets from step 4.1.

---

## 4. Option A - host development with AdventureWorks

### 4.1 Create local secrets (once)

Compose needs a Qdrant API key and a PostgreSQL password file. This writes them
to the git-ignored `.env` and `docker\secrets\` without displaying them:

```powershell
$secretDirectory = Join-Path $PWD 'docker\secrets'
$secretFile = Join-Path $secretDirectory 'postgres_password'
if (Test-Path $secretFile) { throw 'The PostgreSQL secret already exists; keep it for the existing database.' }
New-Item -ItemType Directory -Force -Path $secretDirectory | Out-Null
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$bytes = New-Object 'Byte[]' 32
$rng.GetBytes($bytes); $key = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
$rng.GetBytes($bytes); $password = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
[IO.File]::WriteAllText($secretFile, $password, [Text.Encoding]::ASCII)
$passwordPath = (Resolve-Path $secretFile).Path.Replace('\', '/')
Set-Content -Path .env -Encoding Ascii -Value "QDRANT_API_KEY=$key`r`nLOCALRAG_POSTGRES_PASSWORD_FILE=$passwordPath"
$rng.Dispose(); Remove-Variable rng, bytes, key, password, passwordPath, secretDirectory, secretFile
```

Never commit or share `.env` or `docker\secrets\`.

### 4.2 Start Qdrant and Ollama

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d qdrant ollama
```

The override publishes Qdrant (`127.0.0.1:6333`, `127.0.0.1:6334`) and Ollama
(`127.0.0.1:11434`) on loopback only. Stop any Ollama already installed on the
host first if it uses port 11434.

### 4.3 Download the models (once)

```powershell
$env:OLLAMA_HOST = 'http://127.0.0.1:11434'
.\docker\pull-models.ps1
```

This pulls `qwen3:8b` and `bge-m3` and verifies their pinned digests. Without
the Ollama CLI, use `docker exec localrag-ollama ollama pull qwen3:8b` and
`docker exec localrag-ollama ollama pull bge-m3`.

### 4.4 Start PostgreSQL and the AdventureWorks database

```powershell
.\docker\start-dev-postgres.ps1
.\docker\start-adventureworks.ps1 -AcceptEula
```

- `start-dev-postgres.ps1` runs PostgreSQL 17.6 on `127.0.0.1:15432` (volume
  `localrag_dev_postgres_data`, password in `docker\secrets\dev_postgres_password`).
- `start-adventureworks.ps1` runs SQL Server 2022 Developer edition on
  `127.0.0.1:14333`, downloads and restores AdventureWorks2022 at SQL Server
  2012 compatibility, enables Change Tracking on four tables and creates the
  read-only login `localrag_reader` (passwords in `docker\secrets\`).
  `-AcceptEula` accepts the SQL Server Developer licence (development and test
  use only).

Both scripts are safe to run again; they reuse existing containers and data.

### 4.5 Point the .NET apps at the Qdrant key

The Compose Qdrant requires its API key. In **every terminal** that runs a
.NET app, load it from `.env` without printing it:

```powershell
$env:VectorStore__ApiKey = ((Get-Content .\.env | Where-Object { $_ -like 'QDRANT_API_KEY=*' }) -replace '^QDRANT_API_KEY=', '')
```

Everything else comes from the `AdventureWorks` profile
(`appsettings.AdventureWorks.json`): SQL Server, PostgreSQL database
`localrag_adventureworks` and Qdrant collection `localrag_adventureworks`.

### 4.6 Initialise, then run the worker and the web app

```powershell
# once, and after every upgrade: validates the embedding size, migrates PostgreSQL, creates the collection
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks -- --init

# terminal 1: ingestion worker (health: http://127.0.0.1:5081/health/live)
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks

# terminal 2: web app
dotnet run --project .\src\LocalRag.Web --launch-profile AdventureWorks
```

The first `--init` logs one EF Core connection error while it creates the
database; that is expected. The `AdventureWorks` profile is the default for
`dotnet run`, so `--launch-profile` can be omitted.

The worker's first cycle snapshots the four mapped AdventureWorks text columns
(907 rows) and indexes them in a few minutes on a CPU. Later edits in
AdventureWorks are picked up through Change Tracking within one poll cycle
(10 seconds in this profile).

### 4.7 Check that it works

1. Open <http://127.0.0.1:5000>.
2. Ask "What do customers say about the mountain bike socks?" - the answer
   should cite `Product review #...` sources.
3. Ask "What is the status of order 43659?" - the answer should come from the
   SQL tool and cite `Order #43659`.
4. Ask the same order question with Arabic-Indic digits (٤٣٦٥٩) or in Arabic.
5. Open <http://127.0.0.1:5000/admin> and check the ingestion queue and
   document statuses.
6. Health: <http://127.0.0.1:5000/health/ready> should return `Healthy`.

---

## 5. Option B - full Docker Compose

1. Create the local secrets (step 4.1).
2. Start Qdrant and Ollama and download the models (steps 4.2 and 4.3).
3. Optional: give the stack a SQL Server connection (read-only logins). You can
   also connect later from the Admin page.

   ```powershell
   # add to .env (never commit it)
   LOCALRAG_SQL_CONNECTION=Server=<host>;Database=<db>;User Id=<ingestion-reader>;Password=<...>;Encrypt=True
   LOCALRAG_SQL_CONNECTION_WEB=Server=<host>;Database=<db>;User Id=<web-reader>;Password=<...>;Encrypt=True
   ```

4. Build and start everything:

   ```powershell
   docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d --build
   ```

   `rag-init` runs first (embedding check, migrations, collection), then
   `rag-web` and `rag-ingestion` start.
5. Open <http://localhost:8080>.

Useful commands:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml ps
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs rag-init
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml logs -f rag-ingestion
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml down
```

`down` keeps the named volumes (data). `down -v` deletes all stored data.

**Remote users:** set `LOCALRAG_WEB_BIND_ADDRESS` in `.env` to a trusted VPN
interface address (never `0.0.0.0`). The application has no sign-in.

**TLS proxy (optional):** put a certificate for your DNS name outside the
repository and add `LOCALRAG_TLS_DOMAIN`, `LOCALRAG_TLS_CERT_PATH` and
`LOCALRAG_TLS_KEY_PATH` to `.env`, then add
`-f .\docker\docker-compose.tls.yml` to the command. Caddy serves
`https://<domain>:8443`. For two web replicas also add
`-f .\docker\docker-compose.scale.yml` and `--scale rag-web=2`.

**Legacy SQLite state:** an old SQLite-based deployment can be imported once
with `docker compose -f .\docker\docker-compose.yml --profile migration run --rm rag-import-sqlite`
(back up the `sync_data` volume first).

---

## 6. First steps in the application

See [01 - LocalRag Overview, section 8](./01-localrag-overview.md#8-using-localrag)
for full instructions. In short:

1. **Admin → System Instruction:** adjust the assistant's instruction.
2. **Admin → Important documents:** upload a PDF or Word file; wait for
   **Indexed** (the worker polls every 5 minutes by default, 10 seconds in the
   AdventureWorks profile).
3. **Admin → SQL Server Connection:** to use another database, enter a
   read-only connection string and **Save Connection and Rebuild** (run a
   single `All` worker while it applies).
4. **Admin → SQL Server Schema:** browse tables, pick columns and
   **Add selected columns**, then **Apply selection and rebuild**.
5. Ask questions on the Chat page.

---

## 7. Run the tests

### 7.1 Unit tests (what CI runs)

```powershell
dotnet test RagPlatform.sln -c Release --filter "Category!=Integration"
```

- `LocalRag.SyncState.Tests` start a disposable PostgreSQL container
  (Testcontainers), so Docker must be running.
- Tests marked `Category=ManualEvaluation` are included in this filter but skip
  unless their variables are set.

### 7.2 Integration tests

Integration tests (`Category=Integration`) skip when their services are
missing. Set `LOCALRAG_REQUIRE_INTEGRATION=1` to make a missing service fail
instead.

**Qdrant tests** need a Qdrant **without** an API key. Use a disposable one:

```powershell
docker run -d --rm --name localrag-test-qdrant -p 127.0.0.1:16334:6334 qdrant/qdrant:v1.20.2
$env:LOCALRAG_TEST_QDRANT_PORT = '16334'
$env:LOCALRAG_REQUIRE_INTEGRATION = '1'
dotnet test .\tests\LocalRag.Data.VectorStore.Tests --filter "Category=Integration"
docker stop localrag-test-qdrant
```

**Model tests** (`LocalRag.Orchestration.Tests`) need Ollama with `qwen3:8b` and
`bge-m3` on `localhost:11434` and a Qdrant **without an API key on
`localhost:6334`** (these ports are fixed). Stop the Compose Qdrant first, then:

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml stop qdrant
docker run -d --rm --name localrag-test-qdrant6334 -p 127.0.0.1:6334:6334 qdrant/qdrant:v1.20.2
$env:LOCALRAG_REQUIRE_INTEGRATION = '1'
dotnet test .\tests\LocalRag.Orchestration.Tests --filter "Category=Integration"
docker stop localrag-test-qdrant6334
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml start qdrant
```

The tests delete the Qdrant collections they create.

**SQL Server tests** against AdventureWorks (after step 4.4):

```powershell
.\tests\run-adventureworks-tests.ps1
```

Other opt-in SQL tests use `LOCALRAG_SYNTHETIC_SQL_CONNECTION`,
`LOCALRAG_AVELYNPRO_TEST_CONNECTION` or the `LOCALRAG_SCHEMA_TEST_*`
variables; see [06 - Configuration Reference](./06-configuration-reference.md#14-test-environment-variables).

### 7.3 Quality evaluations (manual)

```powershell
.\tests\run-chat-evaluation.ps1        # 24 questions: SQL routing, citations, refusals, EN/UR/AR
.\tests\run-embedding-evaluation.ps1   # EN/UR/AR and cross-language retrieval
```

Both need Ollama on `localhost:11434`; the chat evaluation also needs the
key-less Qdrant on `localhost:6334` described in 7.2. Each writes a CSV to
`%TEMP%`. Pass criteria are in
[01 - LocalRag Overview](./01-localrag-overview.md#7-quality-checks).

### 7.4 PowerShell script tests

```powershell
Invoke-Pester -Script .\tests\verify-ollama-device.Tests.ps1
Invoke-Pester -Script .\tests\start-localrag-verified.Tests.ps1
Invoke-Pester -Script .\tests\start-ollama-gpu.Tests.ps1
```

They use Pester 3/4 syntax. The `*.Integration.Tests.ps1` files skip unless
their environment variables are set.

---

## 8. Common tasks

| Task | How |
|---|---|
| Rebuild the index from scratch | Admin → **Reset Vector Store** (an `All` worker must be running). For a full manual reset: stop the worker, delete the Qdrant collection(s) and the state database, run `--init` again. |
| Point ingestion at another database | Admin → SQL Server Connection, or copy the `AdventureWorks` profile with its own `VectorStore:CollectionName` and `State:ConnectionString` database. |
| Add a mapping in configuration | Add an `Ingestion:Sources` entry ([06 - Configuration Reference](./06-configuration-reference.md#81-ingestionsources---source-mappings)). Admin-saved mappings, when present, replace the configured ones. |
| Index files linked from SQL | Configure an `Ingestion:FileSources:{id}` on the worker, then map the column as `FileLink` or as a file column of a SQL record. |
| Change the embedding model | Set `Llm:Embedding:ModelId` and `VectorStore:VectorSize` in **both** apps, re-calibrate `Rag:ScoreThreshold` with the embedding evaluation, then reset the index. |
| Scale ingestion | Run one `All` worker plus extra workers with `Ingestion:Role=Processor` (all sharing the same PostgreSQL and Qdrant). |
| Use the GPU on Windows | Start a native Ollama with `.\docker\start-ollama-gpu.ps1 -ModelsPath <models> -Port 21437` and set `Llm__Chat__Endpoint` and `Llm__Embedding__Endpoint` to `http://127.0.0.1:21437/v1` for both apps. `.\docker\verify-ollama-device.ps1 -ExpectedDevice Auto -Endpoint <url>` checks whether the models run on the GPU. |
| Export telemetry | Set `OTEL_EXPORTER_OTLP_ENDPOINT` to your collector URL. |

`docker\start-localrag-verified.ps1` is **not reliable** at the moment: it
passes legacy `Llm:*` keys that the `Llm:Chat:*`/`Llm:Embedding:*` values in
`appsettings.json` override, so the app may not use the endpoint it verified.

---

## 9. Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `A compatible .NET SDK was not found` | Install the .NET 10 SDK (10.0.100 or later 10.0). |
| `NU1004 ... lock file is inconsistent` with `--locked-mode` | The lock file was generated with another SDK. Use the SDK the lock file was created with, or regenerate lock files with the pinned SDK in a dedicated change. |
| Compose says `Set QDRANT_API_KEY in the root .env file` | Create the secrets (step 4.1) and run Compose from the repository root. |
| Qdrant `Unauthenticated` / permission errors from `dotnet run` | Set `VectorStore__ApiKey` (step 4.5). |
| `--init` fails: embedding size differs | `VectorStore:VectorSize` does not match the embedding model (1024 for `bge-m3`). |
| `--init` fails: "embedding model changed" | The collection was created with another vector size. Delete that development collection (or reset) and run `--init` again. |
| Model pull fails with certificate errors | A corporate proxy is inspecting TLS. Pull on another network, or trust the proxy's root certificate in the Ollama container. |
| Chat says the service is unavailable | Ollama is not running or the model is missing: `docker exec localrag-ollama ollama list`. |
| Answers have no sources | Nothing passed `Rag:ScoreThreshold`, or nothing is indexed yet. Check Admin document statuses and the worker log. |
| Nothing is ingested | No `All`/`Processor` worker is running, a pending Admin command keeps failing (check the worker log; all ingestion pauses while a command is pending), or the table lacks Change Tracking. |
| An upload stays `Pending` | No `All` or `Processor` worker is running, or its poll interval has not elapsed. |
| SQL tools never used | No SQL connection is configured, or `Llm:EnableFunctionCalling` is `false`. |
| Web and worker conflict on port 5000 | Use the launch profiles: web `5000`, worker `5081`. |

More background: [02 - Solution Design](./02-solution-design.md),
[04 - Ingestion Design](./04-ingestion-design.md).

---

**Next:** [04 - Ingestion Design](./04-ingestion-design.md) - how content gets indexed.
