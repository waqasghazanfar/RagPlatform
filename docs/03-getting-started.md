# 03 - Getting Started

**Document 3 of 8** · Previous: [02 - Solution Design](./02-solution-design.md) · Next: [04 - Ingestion Design](./04-ingestion-design.md)

**Read this when:** you set up a development machine, run LocalRag for the
first time, or run the tests. Commands are for **PowerShell on Windows** from
the repository root unless stated otherwise. Every script used here is explained
step by step in the [Scripts Reference](./scripts.md).

---

## 1. Prerequisites

| Tool | Notes |
|---|---|
| .NET 10 SDK **10.0.100** or a later 10.0 feature band | `global.json` requests 10.0.100 and rolls forward to newer 10.0 SDKs. .NET 9 cannot build the solution. |
| Docker Desktop (or Docker Engine) with Compose v2 | Runs Qdrant, Ollama, PostgreSQL and the AdventureWorks SQL Server. The PostgreSQL unit tests also need Docker. |
| Ollama CLI on the host | Used by `scripts\003-pull-models.ps1` to download models into the Ollama container. |
| Git, Visual Studio 2022 / VS Code | Editing and debugging. |
| About 25 GB of free disk and 16 GB+ RAM | Models ≈6 GB, SQL Server image and AdventureWorks backup, container volumes. |

On a new machine you do not install these by hand: `scripts/001-setup-machine.ps1` and
`scripts/001-setup-machine.sh` check them and install what is missing (see
[One-command setup on a new machine](#one-command-setup-on-a-new-machine)).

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

The manual Compose setup needs the local secrets from step 4.1. The existing
AdventureWorks demo launcher instead reuses its own previously configured secrets.

### One-command setup on a new machine

`scripts/001-setup-machine.ps1` (Windows PowerShell 5.1 or PowerShell 7) and
`scripts/001-setup-machine.sh` (macOS and Ubuntu/Debian; it first installs PowerShell 7
for the current user) check the prerequisites, install what is missing, pull and
verify the pinned models, and start LocalRag. On a new machine run only this script
(number 001): it calls the other numbered scripts it needs. Run it from the repository root:

```powershell
# Windows. A new machine blocks scripts by default; -ExecutionPolicy Bypass applies to this process only.
powershell -ExecutionPolicy Bypass -File .\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula
```

```sh
# macOS and Ubuntu (run with sh, so no executable bit is needed)
sh ./scripts/001-setup-machine.sh --test --accept-sql-eula
```

| Mode | Options | What runs |
|---|---|---|
| Compose (default) | none | Option B: Qdrant, Ollama, PostgreSQL, web app and worker in containers at `http://127.0.0.1:8080`. Needs Docker only. No SQL Server is connected; add one on the Admin page. |
| Test | `-Test -AcceptSqlEula` | The AdventureWorks profile (Option A): Qdrant, PostgreSQL and a SQL Server 2022 Developer container with AdventureWorks2022 in Docker; web app and worker on the host at `http://127.0.0.1:5000`, started hidden with logs in `docker/.cache/run`. Needs the .NET 10 SDK. |

The shell script takes the same options in `--kebab-case` (`--test`, `--accept-sql-eula`, `--ollama`, `--web-port`, `--skip-install`, `--dry-run`, `--stop`).

| Parameter | Meaning |
|---|---|
| `-Test`, `-AcceptSqlEula` | Test mode. `-AcceptSqlEula` accepts the SQL Server Developer EULA and is required. |
| `-Ollama Auto\|Container\|Native` | Auto is native on macOS in Test mode and a container elsewhere. `Native` needs `-Test`; on Windows and Linux it uses an Ollama that you installed yourself. |
| `-WebPort` | Web port in Test mode: 5000, or 5001 on macOS, where AirPlay Receiver uses 5000. The worker uses 5081. |
| `-SkipInstall` | Never install anything; stop with a message when a prerequisite is missing. |
| `-DryRun` | Print the steps without changing the machine. |
| `-Stop` | Stop the host processes that the script started and the LocalRag containers. Data and secrets are kept. |

What it installs, only when missing:

| Prerequisite | Windows | macOS | Ubuntu/Debian | Administrator rights |
|---|---|---|---|---|
| Docker | Docker Desktop through `winget` (needs hardware virtualization and WSL 2; a restart may be requested) | Docker Desktop through Homebrew | Docker Engine through `get.docker.com`; log out and in afterwards for the `docker` group | **Yes** |
| Homebrew (when required) | not needed | pinned official installer, if Docker or Tesseract is missing | not needed | May request administrator approval |
| PowerShell 7 | not needed | pinned release, SHA-256 verified | same | No |
| .NET 10 SDK (Test mode) | `dotnet-install`, per user | same | same | No |
| Ollama | container image | native 0.40.16, SHA-256 verified, in Test mode; otherwise the container image | container image | No |
| Tesseract (Test mode) | bundled with the .NET package | native Tesseract through Homebrew | `tesseract-ocr` through apt | macOS and Linux may require administrator rights |

The script calls `002-start-localrag.ps1`, `004-start-dev-postgres.ps1`, `005-start-adventureworks.ps1`
and `003-pull-models.ps1`, so images, models and the AdventureWorks backup keep their pinned
digests and hashes, and every step is safe to repeat.

- A native Ollama that the script starts uses the Compose serving defaults
  (`OLLAMA_CONTEXT_LENGTH=8192`, one parallel request, cloud features off). An Ollama
  server that is already running keeps its own settings; Ollama's default context is 4096.
- On macOS, setup installs Homebrew if it is needed for Docker or Tesseract and
  missing. Its installer may request administrator approval. Test mode installs
  native Tesseract for OCR if it is missing.
- On Ubuntu/Debian, Test mode installs the `tesseract-ocr` package if it is
  missing. The worker's Compose image includes Tesseract.
- Reruns reuse matching models. When switching from Compose to a script-started
  native Ollama, stop the stack first; setup copies verified pinned models from
  the existing container to the native model store rather than downloading them again.
  An already-running external native Ollama uses its own model store. Switching
  from native to container Ollama can still require downloads because their
  model stores are separate.
- Apple silicon: the SQL Server image exists for x86-64 only and runs under emulation. Turn on
  **Use Rosetta for x86_64/amd64 emulation** in Docker Desktop. Docker on macOS cannot use the
  Apple GPU, so only Test mode (native Ollama) uses Metal.
- Pinned versions: PowerShell 7.6.6 and its hashes in `001-setup-machine.sh`; Ollama 0.40.16 and
  the macOS archive hash in `001-setup-machine.ps1`. Keep Ollama in step with the Compose image tag.
- The macOS and Ubuntu paths are new and not yet verified on real machines
  ([08 - Development Plan](./08-development-plan-and-progress-tracker.md), task B.5).
- LocalRag has no sign-in. Every port is bound to `127.0.0.1`; keep the machine on a trusted network.

---

## 4. Option A - host development with AdventureWorks

### One-command demo on an existing setup

On Windows, start Docker Desktop and run `.\scripts\006-start-demo.ps1` from the
repository root. The script starts the existing `localrag-qdrant`,
`localrag-dev-postgres` and `localrag-adventureworks` containers and the local
Ollama server if stopped. It checks the pinned models, builds and initializes
the AdventureWorks profile, then starts the worker and web app in separate
minimized windows. Open <http://127.0.0.1:5000>. The web app and worker run on
the Windows host, not in containers.

To stop the demo, run `.\scripts\007-stop-demo.ps1` from the repository root. It
stops the demo web app, worker and three existing containers, retaining their
data and secrets. The containers may also be used by other local applications.
Ollama is left running because it may be shared; pass `-StopOllama` to stop the
local Ollama server too. To start the demo again, run `.\scripts\006-start-demo.ps1`.

This launcher requires the previously configured containers, password files,
.NET SDK and Ollama with both models already installed. It preserves existing
state and does not create SQL Server or accept its licence on the user's behalf.
For first-time provisioning, follow sections 4.1-4.6 instead. Ports 5000 and
5081 must be free unless this launcher already started the demo. Keep this
unauthenticated demo on a trusted network and check that the existing Qdrant
ports are not exposed to untrusted clients.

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
.\scripts\003-pull-models.ps1
```

This pulls `qwen3:8b` and `bge-m3` and verifies their pinned digests. Without
the Ollama CLI, use `docker exec localrag-ollama ollama pull qwen3:8b` and
`docker exec localrag-ollama ollama pull bge-m3`.

### 4.4 Start PostgreSQL and the AdventureWorks database

```powershell
.\scripts\004-start-dev-postgres.ps1
.\scripts\005-start-adventureworks.ps1 -AcceptEula
```

- `004-start-dev-postgres.ps1` runs PostgreSQL 17.6 on `127.0.0.1:15432` (volume
  `localrag_dev_postgres_data`, password in `docker\secrets\dev_postgres_password`).
- `005-start-adventureworks.ps1` runs SQL Server 2022 Developer edition on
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

SQL tables and columns are not indexed by default. In Admin, browse the
AdventureWorks schema, select the tables and columns you want, then choose
**Index selection / Rebuild index** to start indexing. Later edits to selected
tables are picked up through Change Tracking within one poll cycle (10 seconds
in this profile). Tables without Change Tracking use full scans; the demo
profile allows up to 10,000 rows per minute for these scans, though larger
tables may still take time before queue processing begins.

### 4.7 Check that it works

1. Open <http://127.0.0.1:5000>.
2. After selecting and indexing the relevant AdventureWorks tables in Admin,
   ask "What do customers say about the mountain bike socks?" - the answer
   should cite the selected source records.
3. Ask "What is the status of order 43659?" - the answer should come from the
   SQL tool and cite `Order #43659`.
4. Ask the same order question with Arabic-Indic digits (٤٣٦٥٩) or in Arabic.
5. Open <http://127.0.0.1:5000/admin> and check the ingestion queue and
   document statuses. The **Ingestion worker** panel in the sidebar should show
   the `All` worker as **Working** or **Idle**.
6. Health: <http://127.0.0.1:5000/health/ready> should return `Healthy`.

---

## 5. Option B - full Docker Compose

### One-command startup on Windows

Start Docker Desktop, open a PowerShell terminal at the repository root, and run:

```powershell
.\scripts\002-start-localrag.ps1
```

The script creates `.env` and `docker\secrets\postgres_password` on a fresh
installation, starts Qdrant and Ollama, downloads and verifies the pinned
models, builds and starts the Compose stack, and checks web readiness at
<http://127.0.0.1:8080>. It reuses existing secrets and data. If `.env` is
missing but an existing password or database volume is found, restore the
original secrets rather than creating replacements. The script uses the
Compose override, so ports 6333, 6334, 11434 and 8080 must be available; it
expects the default loopback web binding. The first run downloads large images
and models. SQL Server is not included: configure a read-only connection
separately or through Admin. See the commands below to inspect or stop the stack.

### Manual startup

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
4. **Admin → SQL Server Schema:** browse tables and pick columns. Stage each
   table with **Add selected columns**, or apply the currently open column
   selection directly with **Index selection / Rebuild index**.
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
.\scripts\011-run-adventureworks-tests.ps1
```

Other opt-in SQL tests use `LOCALRAG_SYNTHETIC_SQL_CONNECTION`,
`LOCALRAG_AVELYNPRO_TEST_CONNECTION` or the `LOCALRAG_SCHEMA_TEST_*`
variables; see [06 - Configuration Reference](./06-configuration-reference.md#14-test-environment-variables).

### 7.3 Quality evaluations (manual)

```powershell
.\scripts\012-run-chat-evaluation.ps1        # 24 questions: SQL routing, citations, refusals, EN/UR/AR
.\scripts\013-run-embedding-evaluation.ps1   # EN/UR/AR and cross-language retrieval
```

Both need Ollama on `localhost:11434`; the chat evaluation also needs the
key-less Qdrant on `localhost:6334` described in 7.2. Each writes a CSV to
`%TEMP%`. Pass criteria are in
[01 - LocalRag Overview](./01-localrag-overview.md#7-quality-checks).

### 7.4 PowerShell script tests

```powershell
Invoke-Pester -Script .\scripts\tests
```

This runs every test in `scripts/tests`: `001-setup-machine`, `008-start-ollama-gpu`,
`009-verify-ollama-device`, `010-start-localrag-verified` and `script-paths`
(which fails when a script, document or code comment points at a path that does
not exist, or when a script has no number or is named without it). Run one file with
`Invoke-Pester -Script .\scripts\tests\<number>-<name>.Tests.ps1`. On a machine with the
default execution policy, run it as
`powershell -ExecutionPolicy Bypass -Command "Invoke-Pester -Script .\scripts\tests"`.
The tests use Pester 3/4 syntax. The `*.Integration.Tests.ps1` files skip unless
their environment variables are set; see
[Scripts Reference](./scripts.md#pester-tests).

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
| Export telemetry | Set `OTEL_EXPORTER_OTLP_ENDPOINT` to your collector URL. |

### Hardware acceleration

The web app and worker call the configured Ollama endpoint; the model server,
not the .NET applications, selects the accelerator. The default Compose stack
does not pass through a GPU.

- **Apple Silicon MacBook:** run Ollama natively on macOS. Ollama uses Metal
  for supported models automatically. Run the web app and worker on the host
  so their default `http://localhost:11434/v1` endpoint reaches native Ollama.
  A Linux Ollama container cannot use macOS Metal. Provision the pinned models
  into the native Ollama server with `sh ./scripts/003-pull-models.sh`; this is
  separate from any Compose Ollama volume. `sh ./scripts/001-setup-machine.sh --test`
  installs and starts the native Ollama and runs the apps on the host for you.
- **NVIDIA GPU:** native Ollama uses CUDA when compatible drivers are installed.
  For host-native Ollama, provision the pinned models with
  `.\scripts\003-pull-models.ps1` (without `-UseContainer`).
  For Compose on Linux or Docker Desktop with NVIDIA GPU support, install
  NVIDIA Container Toolkit and start the stack with:

  ```powershell
  docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml -f .\docker\docker-compose.nvidia.yml up -d
  ```

- **Windows Intel Arc GPU:** use native Ollama with the repository's Vulkan
  launcher. It requires the validated Ollama `0.40.16` and an existing Ollama
  models directory:

  ```powershell
  .\scripts\008-start-ollama-gpu.ps1 -ModelsPath "$HOME\.ollama\models" -Port 21437 -PullModels
  ```

  Set `Llm__Chat__Endpoint` (Web) and `Llm__Embedding__Endpoint` (Web and
  Worker) to `http://127.0.0.1:21437/v1` in the Visual Studio debug
  environment. `-PullModels` downloads the repository's pinned chat and
  embedding models into that native model directory. The launcher verifies
  that both models use GPU memory before it reports success.
- **Intel NPU / AI Boost:** the current Ollama integration does not use the
  NPU. The Windows Intel Arc GPU path above must be started explicitly; using
  the NPU requires a separate compatible inference backend and model support.

To check a running Ollama server directly, run:

```powershell
.\scripts\009-verify-ollama-device.ps1 -ExpectedDevice Gpu -Endpoint http://127.0.0.1:11434
```

Replace the endpoint when using another port. The check runs a small chat
request and embedding request and fails if Ollama reports zero GPU memory for
either model. A non-zero GPU reading in Task Manager alone does not identify
which process used the GPU.

`scripts\010-start-localrag-verified.ps1` is **not reliable** at the moment: it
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
| Sidebar shows **Ingestion worker: Status unavailable** | PostgreSQL is not reachable, or the database schema is older than the code. Start PostgreSQL and run the worker once with `--init`. |
| Sidebar shows **Stopped** | No worker has sent a heartbeat for 45 seconds. Start `LocalRag.Ingestion.Worker`; if it is running, check its log for "Could not publish the worker heartbeat". |
| `running scripts is disabled on this system` | Windows blocks scripts by default. Start the script with `powershell -ExecutionPolicy Bypass -File ...` (this process only), or run `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`. |
| `001-setup-machine` times out waiting for Docker | Docker Desktop is waiting for its first-run prompts (licence, WSL 2 update, privileged helper). Finish them, then run the script again. |
| Linux: `permission denied` on the Docker socket | Run `sudo usermod -aG docker $USER`, log out and back in (or run `newgrp docker`), then run the script again. |
| macOS: port 5000 is in use | AirPlay Receiver uses it. `001-setup-machine` defaults to 5001 on macOS; pass `-WebPort`/`--web-port` for another port, or turn AirPlay Receiver off. |
| macOS (Apple silicon): the SQL Server container does not start | Turn on **Use Rosetta for x86_64/amd64 emulation** in Docker Desktop (Settings, General), run the script again, and check `docker logs localrag-adventureworks`. |
| Test mode: the web app or worker stops while starting | Read `docker/.cache/run/web.err.log` or `worker.err.log` and the matching `.out.log`. |

More background: [02 - Solution Design](./02-solution-design.md),
[04 - Ingestion Design](./04-ingestion-design.md).

---

**Next:** [04 - Ingestion Design](./04-ingestion-design.md) - how content gets indexed.
