# Scripts Reference

Reference document, outside the numbered reading sequence. Related:
[03 - Getting Started](./03-getting-started.md) (setup walkthrough) and
[07 - Project Guidelines](./07-project-guidelines.md#78-add-or-change-a-script)
(how to add or change a script).

**Read this when:** you run, change or add a script in `scripts/`. It explains what
every script does, step by step, and how to run it.

> LocalRag is an unauthenticated proof of concept. Every script binds its
> services to `127.0.0.1`; keep the machine on a trusted network and do not
> load protected or production data.

---

## Overview

### Layout

```text
scripts/
├── 001-setup-machine.ps1             First-time setup and start on a new machine (any OS)
├── 001-setup-machine.sh              Starts 001-setup-machine.ps1 on macOS and Linux
├── 002-start-localrag.ps1            Docker Compose stack (or only its infrastructure) and models
├── 003-pull-models.ps1               Download and verify the pinned models
├── 003-pull-models.sh                The same for Linux and macOS
├── 004-start-dev-postgres.ps1        PostgreSQL container for the host-run apps
├── 005-start-adventureworks.ps1      SQL Server container with the AdventureWorks2022 test database
├── 006-start-demo.ps1                Start the host-run AdventureWorks demo (Windows)
├── 007-stop-demo.ps1                 Stop that demo (Windows)
├── 008-start-ollama-gpu.ps1          Native Windows Ollama on an Intel Arc GPU (Vulkan)
├── 009-verify-ollama-device.ps1      Check that the models run on the GPU or the CPU
├── 010-start-localrag-verified.ps1   Start the web app or worker after that check (Windows)
├── 011-run-adventureworks-tests.ps1  SQL Server integration tests
├── 012-run-chat-evaluation.ps1       Chat quality evaluation
├── 013-run-embedding-evaluation.ps1  Embedding model evaluation
├── adventureworks/
│   └── setup-adventureworks.sql      Database preparation run by 005-start-adventureworks.ps1
└── tests/                            Pester tests of the scripts
```

The setup, Compose health, model and database rerun tests are
`001-setup-machine.Tests.ps1`, `002-start-localrag.Tests.ps1`,
`003-pull-models.Tests.ps1` and `005-start-adventureworks.Tests.ps1`.

### Numbering

Every script file name starts with a three-digit number that identifies the work the
script does. The PowerShell and the shell version of one work share its number
(`001-setup-machine.ps1` and `001-setup-machine.sh`), and a Pester test file carries
the number and name of the script it tests (`001-setup-machine.Tests.ps1`).

- The numbers follow the order in which the one-command setup uses the scripts in Test
  mode. **001** is the whole setup in one command. **002** starts the infrastructure and
  calls **003** to pull the models. **004** and **005** start PostgreSQL and the
  AdventureWorks SQL Server. **006** and **007** start and stop the host-run demo on a
  machine that is already set up (Windows). **008** to **010** add GPU verification, and
  **011** to **013** run tests and evaluations.
- A new script takes the next free number and the numbers never skip.
  `script-paths.Tests.ps1` fails when a script name has no number, a number is used for
  two works, a number is skipped, or a document names a script without its number.

### How the scripts find their files

- The repository root is `Split-Path $PSScriptRoot -Parent`, so a script works from
  any current directory. The commands in this document run from the repository root.
- Compose files, Dockerfiles and the Caddyfile are in `docker/`.
- Generated, git-ignored files: `.env` in the repository root, `docker/secrets/`
  (password files) and `docker/.cache/` (downloads, logs and process ids). They stay
  in `docker/`, next to the Compose files that read the secrets.
- A script finds its sibling scripts and `scripts/adventureworks/` through
  `$PSScriptRoot`.

### Running a script

- **Windows:** Windows PowerShell 5.1 or PowerShell 7. A new Windows machine blocks
  scripts (execution policy `Restricted`). Start the script as
  `powershell -ExecutionPolicy Bypass -File .\scripts\<number>-<name>.ps1 <arguments>`; the
  bypass applies to that process only. Or allow scripts for your account once with
  `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.
- **macOS and Linux:** `sh ./scripts/001-setup-machine.sh <options>` installs PowerShell 7
  for the current user when needed. Other `.ps1` files that work on these systems run
  as `pwsh ./scripts/<number>-<name>.ps1 <arguments>`; the table below names the ones that are
  Windows-only.
- A script stops with an error message when a step fails; none of them continues
  after a failed step.

### Which script do I need?

**On a new machine run only script 001.** It installs what is missing, calls the
scripts it needs (002 to 005) and starts LocalRag. The other scripts run one step on
its own.

| No. | I want to | Script | Platform |
|---|---|---|---|
| 001 | Set up a new machine and start LocalRag | [001-setup-machine.ps1](#001-setup-machineps1), [001-setup-machine.sh](#001-setup-machinesh) | Windows, macOS, Linux |
| 002 | Start LocalRag in Docker Compose | [002-start-localrag.ps1](#002-start-localragps1) | Any |
| 003 | Download and verify the pinned models | [003-pull-models.ps1](#003-pull-modelsps1), [003-pull-models.sh](#003-pull-modelssh) | Any |
| 004 | Create the test PostgreSQL for host-run apps | [004-start-dev-postgres.ps1](#004-start-dev-postgresps1) | Any |
| 005 | Create the AdventureWorks test SQL Server | [005-start-adventureworks.ps1](#005-start-adventureworksps1) | Any |
| 006, 007 | Start or stop the host-run AdventureWorks demo | [006-start-demo.ps1](#006-start-demops1), [007-stop-demo.ps1](#007-stop-demops1) | Windows |
| 008 | Run the models on an Intel Arc GPU | [008-start-ollama-gpu.ps1](#008-start-ollama-gpups1) | Windows |
| 009 | Check that models use the GPU (or the CPU) | [009-verify-ollama-device.ps1](#009-verify-ollama-deviceps1) | Windows for `Auto`; any for `Gpu` and `Cpu` |
| 010 | Start the web app or worker only after that check | [010-start-localrag-verified.ps1](#010-start-localrag-verifiedps1) | Windows |
| 011 | Run the SQL Server integration tests | [011-run-adventureworks-tests.ps1](#011-run-adventureworks-testsps1) | Windows |
| 012, 013 | Run the quality evaluations | [012-run-chat-evaluation.ps1](#012-run-chat-evaluationps1), [013-run-embedding-evaluation.ps1](#013-run-embedding-evaluationps1) | Windows |
| none | Test the scripts themselves | [Pester tests](#pester-tests) | Windows |

"Any" means Windows PowerShell 5.1 or PowerShell 7 on Windows, macOS or Linux.
The macOS and Linux paths are not yet verified on real machines
([08 - Development Plan](./08-development-plan-and-progress-tracker.md), task B.5).

### How the scripts relate

```mermaid
flowchart LR
    setup["001-setup-machine.ps1 / .sh"] --> localrag["002-start-localrag.ps1"]
    setup --> devpg["004-start-dev-postgres.ps1"]
    setup --> aw["005-start-adventureworks.ps1"]
    localrag --> pull["003-pull-models.ps1"]
    aw --> sql["adventureworks/setup-adventureworks.sql"]
    gpu["008-start-ollama-gpu.ps1"] --> pull
    gpu --> verify["009-verify-ollama-device.ps1"]
    verified["010-start-localrag-verified.ps1"] --> verify
    demo["006-start-demo.ps1"] -. "needs the containers of" .-> devpg
    demo -. "needs the containers of" .-> aw
    stop["007-stop-demo.ps1"] -. "stops what started" .-> demo
    awtests["011-run-adventureworks-tests.ps1"] -. "needs the container of" .-> aw
```

Solid arrows are calls; dotted arrows are prerequisites.

---

## New machine

### 001-setup-machine.ps1

Prepares a new Windows, macOS or Ubuntu/Debian machine and starts LocalRag. It checks
the prerequisites, installs what is missing, and calls the other scripts for the
containers and models. It is safe to run again. The install matrix and platform
notes are in
[03 - Getting Started](./03-getting-started.md#one-command-setup-on-a-new-machine).

```powershell
.\scripts\001-setup-machine.ps1                          # Compose mode: everything in containers, http://127.0.0.1:8080
.\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula     # AdventureWorks test profile
.\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula -DryRun   # print the plan, change nothing
.\scripts\001-setup-machine.ps1 -Stop                    # stop what the script started
```

| Parameter | Meaning |
|---|---|
| `-Test` | Test mode: the AdventureWorks profile (SQL Server and PostgreSQL containers, web app and worker on the host). Without it the script starts the full Compose stack. |
| `-AcceptSqlEula` | Accepts the SQL Server Developer edition EULA. Required by `-Test`. |
| `-Ollama Auto`, `Container`, `Native` | Where Ollama runs. `Auto` is native on macOS in Test mode and a container elsewhere. `Native` needs `-Test`. |
| `-WebPort` | Port of the host-run web app in Test mode. Default 5000, or 5001 on macOS, where AirPlay Receiver uses 5000. The worker uses 5081. |
| `-SkipInstall` | Install nothing; stop with a message when a prerequisite is missing. |
| `-DryRun` | Print `[dry-run]` lines for every step that would change the machine. Read-only checks still run. |
| `-Stop` | Stop the host processes and containers that the script started. |

**Steps (setup)**

1. Validates the options: the operating system is supported, `-Test` has
   `-AcceptSqlEula`, and a native Ollama is combined with `-Test` (Compose containers
   cannot reach a loopback-only Ollama).
2. Prints the operating system, CPU architecture, mode and Ollama mode. On Windows it
   refreshes `PATH` from the registry, so tools installed after the terminal opened
   are found. It prints notes for macOS (a container Ollama runs on the CPU; SQL
   Server needs Rosetta emulation on Apple silicon).
3. **Docker.** If there is no `docker` command it installs Docker: `winget install
   Docker.DockerDesktop` on Windows (needs an elevated PowerShell), `brew install
   --cask docker-desktop` on macOS, the `get.docker.com` script on Linux (then it adds
   your user to the `docker` group and stops, asking you to log out and in). If the
   Docker engine does not answer, it starts Docker (Docker Desktop on Windows and
   macOS, `systemctl start docker` on Linux) and waits up to 5 minutes. On Linux it
   detects a "permission denied" on the socket and explains the `docker` group fix.
   Finally it checks that `docker compose version` works.
4. **.NET SDK (Test mode only).** Runs `dotnet --version` in the repository, so
   `global.json` decides. If that fails, it looks in the per-user folder
   (`%LOCALAPPDATA%\Microsoft\dotnet` or `~/.dotnet`) and adds it to `PATH` and
   `DOTNET_ROOT` for this run. If the SDK is still missing, it downloads
   `dotnet-install.ps1` or `dotnet-install.sh` into `docker/.cache` and installs
   channel 10.0 for the current user (no administrator rights).
5. **macOS and Linux OCR (Test mode).** Checks that `tesseract --version` works;
   installs Tesseract through Homebrew on macOS or apt on Ubuntu/Debian if missing.
   When Homebrew is needed for Docker or
   Tesseract and is missing, setup downloads the pinned official installer, verifies
   its SHA-256 and runs it. The installer may request administrator approval.
6. **Native Ollama (only when requested or chosen by `Auto`).** Finds the `ollama`
   command. On macOS, when missing, it downloads the pinned `Ollama-darwin.zip`,
   verifies its SHA-256 and extracts it into `~/.local/share/localrag/ollama-<version>`;
   on Windows and Linux it stops and asks you to install Ollama. It reuses a server
   that already answers on `127.0.0.1:11434` (and warns that LocalRag expects a
   context length of 8192). If the Compose Ollama container is running, setup
   stops and asks for it to be stopped before switching modes. Before starting
   native Ollama itself, it copies pinned models from an existing Compose container
   when missing from the native store, verifying the pinned manifest and every
   blob; it never overwrites existing blobs. It also restores a wrapped native
   manifest to its verified pinned form. It starts `ollama serve` with
   `OLLAMA_HOST=127.0.0.1:11434`, `OLLAMA_CONTEXT_LENGTH=8192`,
   `OLLAMA_NUM_PARALLEL=1`, `OLLAMA_KEEP_ALIVE=30m` and `OLLAMA_NO_CLOUD=1`, and waits
   up to 60 seconds.
7. **Infrastructure and models.** Runs [002-start-localrag.ps1](#002-start-localragps1): the
   full stack in Compose mode; `-InfrastructureOnly` in Test mode; plus `-NativeOllama`
   for a native Ollama.
8. **Test mode only.**
   1. Runs [004-start-dev-postgres.ps1](#004-start-dev-postgresps1).
   2. Runs [005-start-adventureworks.ps1](#005-start-adventureworksps1) `-AcceptEula` (with
      `-Platform linux/amd64` on an ARM processor).
   3. Builds the worker and the web app with `dotnet build` (this also restores
      packages).
   4. Runs `worker --init` with `ASPNETCORE_ENVIRONMENT=AdventureWorks` and the Qdrant
      key from `.env` (`VectorStore__ApiKey`): it migrates the state database and
      creates the Qdrant collection.
   5. Starts the worker on `127.0.0.1:5081` and the web app on `127.0.0.1:<WebPort>` as
      background processes (hidden on Windows, through `nohup` on macOS and Linux).
      Each gets `docker/.cache/run/<name>.pid`, `<name>.out.log` and `<name>.err.log`.
      An app whose recorded process is still alive is reused only if its health
      endpoint responds; a port that another program uses stops the script with a message.
      For a newly started process, it tracks that process until the worker's
      `/health/live` or the web app's `/health/ready` responds.
9. Prints the URLs, the command that stops everything and the trusted-network warning.

**Steps (`-Stop`)**

1. Stops the `web`, `worker` and `ollama` processes recorded in `docker/.cache/run`
   (only when the recorded process is a `dotnet` or `ollama` process) and removes the
   id files. A native Ollama is stopped only when this script started it.
2. When Docker answers, stops `localrag-adventureworks` and `localrag-dev-postgres` if
   they run, and runs `docker compose stop` for the Compose stack when `.env` exists.
   Containers, volumes, data and secrets are kept.

**Fails when:** a prerequisite is missing with `-SkipInstall`; Docker Desktop needs an
elevated PowerShell to install; Docker does not start within 5 minutes; a port for the
host-run apps is taken; an app stops during start-up (check its `.err.log` and `.out.log`).

### 001-setup-machine.sh

Starts [001-setup-machine.ps1](#001-setup-machineps1) on macOS and Linux, installing
PowerShell 7 for the current user first when it is missing. No administrator rights
are needed for this part.

```sh
sh ./scripts/001-setup-machine.sh                           # Compose mode
sh ./scripts/001-setup-machine.sh --test --accept-sql-eula  # AdventureWorks test profile
sh ./scripts/001-setup-machine.sh --stop
```

Options: `--test`, `--accept-sql-eula`, `--ollama auto|container|native`,
`--web-port PORT`, `--skip-install`, `--dry-run`, `--stop` and `-h`/`--help`. They map
to the PowerShell parameters of the same names; unknown arguments are passed on
unchanged.

**Steps**

1. Translates the `--kebab-case` options into PowerShell parameters.
2. Looks for `pwsh` on `PATH`, then in `~/.local/share/localrag/powershell/<version>/`.
3. When PowerShell is missing: with `--skip-install` it stops, and with `--dry-run`
   it only prints the install step.
   Otherwise it checks that the system is macOS or Linux and the CPU is x64 or arm64,
   requires `curl`, downloads the pinned PowerShell tarball from the PowerShell
   releases on GitHub, verifies its SHA-256 against the value written in the script,
   and extracts it into the per-user folder. A hash mismatch stops the script.
4. Replaces itself with `pwsh -NoProfile -File scripts/001-setup-machine.ps1 <options>`.

---

## Start, models and stop

### 002-start-localrag.ps1

Starts LocalRag with Docker Compose and provisions the pinned models. On a fresh
installation it creates the local secrets. It never replaces existing secrets.

```powershell
.\scripts\002-start-localrag.ps1                                      # full stack at http://127.0.0.1:8080
.\scripts\002-start-localrag.ps1 -InfrastructureOnly                  # only Qdrant, Ollama and the models
.\scripts\002-start-localrag.ps1 -InfrastructureOnly -NativeOllama    # only Qdrant; models go to the Ollama on this machine
```

| Parameter | Meaning |
|---|---|
| `-InfrastructureOnly` | Stop after the models are ready; do not build or start the web app, worker and PostgreSQL containers. |
| `-NativeOllama` | Do not start the Ollama container. The models are pulled with the Ollama command line tool into an Ollama server that already answers on `127.0.0.1:11434`. |

**Steps**

1. Resolves `.env`, `docker/secrets/postgres_password` and the Compose files
   `docker/docker-compose.yml` and `docker/docker-compose.override.yml` (the override
   publishes Qdrant and Ollama on `127.0.0.1` only).
2. Checks that the `docker` command exists and the engine answers.
3. When `.env` does not exist:
   1. Stops if `docker/secrets/postgres_password` exists (restore the original `.env`
      instead of creating new secrets).
   2. Stops if Docker volumes labelled `postgres_data` or `qdrant_storage` exist.
   3. Otherwise creates `docker/secrets/`, generates two random 32-byte hexadecimal
      values, writes one to `docker/secrets/postgres_password` and writes `.env` with
      `QDRANT_API_KEY` and `LOCALRAG_POSTGRES_PASSWORD_FILE`. The values are never
      printed.
4. Starts `qdrant` (and `ollama` unless `-NativeOllama`) with `docker compose up -d`,
   then waits up to 2 minutes each for `http://127.0.0.1:6333/readyz` and
   `http://127.0.0.1:11434/api/tags`.
5. Runs [003-pull-models.ps1](#003-pull-modelsps1) with `OLLAMA_HOST=http://127.0.0.1:11434`
   (with `-UseContainer` unless `-NativeOllama`).
6. With `-InfrastructureOnly` it stops here.
7. Runs `docker compose up -d --build`: builds the web and worker images, runs the
   one-shot `rag-init` (embedding check, PostgreSQL migrations, Qdrant collection), then
   starts `rag-web` and `rag-ingestion`. Waits for `http://127.0.0.1:8080/health/ready`
   and the ingestion container's `/health/live` health check, then prints `docker
   compose ps` and the address. An unhealthy or stopped worker fails setup.

SQL Server is not part of this stack; add a read-only connection on the Admin page.

### 003-pull-models.ps1

Downloads the chat and embedding models and checks them against pinned digests. Ollama
tags are mutable, and changing the embedding model's weights invalidates every stored
vector, so a mismatch must stop provisioning.
[002-start-localrag.ps1](#002-start-localragps1) and
[008-start-ollama-gpu.ps1](#008-start-ollama-gpups1) run it for you.

```powershell
.\scripts\003-pull-models.ps1                  # Ollama command line tool on this machine
.\scripts\003-pull-models.ps1 -UseContainer    # run the pull inside the localrag-ollama container
$env:OLLAMA_HOST = 'http://127.0.0.1:21437'; .\scripts\003-pull-models.ps1   # another server
```

**Steps**

1. Reads the server address from `OLLAMA_HOST` (default `http://127.0.0.1:11434`; a
   missing `http://` is added) and requests `/api/tags`.
2. For `qwen3:8b` and `bge-m3`, reuses the installed model if its digest matches.
   If missing, runs `ollama pull <model>` (or `docker exec localrag-ollama ollama
   pull <model>` with `-UseContainer`), then checks the reported digest. An existing
   mismatch stops without replacing the model; a pull failure or mismatch also stops.
   To change a pinned model see
   [07 - Project Guidelines](./07-project-guidelines.md#77-change-the-chat-or-embedding-model).

### 003-pull-models.sh

The same for Linux and macOS in POSIX `sh`. Needs the `ollama` command, `curl` and
`python3` (to read the JSON).

```sh
sh ./scripts/003-pull-models.sh
OLLAMA_HOST=http://127.0.0.1:11434 sh ./scripts/003-pull-models.sh
```

**Steps:** `curl` of `/api/tags` from `OLLAMA_HOST`; reuse matching models, pull
missing models, and check their digests; `Verified <model> digest <digest>.` per
model, or an error and exit code 1 on a pull failure or mismatch.
It has no container option; to pull into the Compose Ollama run
`docker exec localrag-ollama ollama pull <model>` and compare the digests yourself, or
use `003-pull-models.ps1 -UseContainer`.

### 004-start-dev-postgres.ps1

Starts a persistent PostgreSQL container on loopback for running the web app and worker
on the host. The Compose stack keeps its own PostgreSQL private, so host runs need this
one. Databases are created by the application (`--init`); each configuration profile
uses its own database.

```powershell
.\scripts\004-start-dev-postgres.ps1
.\scripts\004-start-dev-postgres.ps1 -Port 15433 -ContainerName my-postgres
```

| Parameter | Default | Meaning |
|---|---|---|
| `-Port` | `15432` | Host port on `127.0.0.1`. |
| `-ContainerName` | `localrag-dev-postgres` | Container name. |
| `-Image` | pinned `postgres:17.6-alpine` digest | The same image as Compose. |

**Steps**

1. Looks for the container and the volume `localrag_dev_postgres_data`.
2. When `docker/secrets/dev_postgres_password` is missing: stops if the container or
   volume already exists (the password is fixed when the data directory is created;
   restore the file, or remove both to start over). Otherwise generates a 32-character
   letters-and-digits password and writes it there.
3. When the container does not exist, runs it with user and database `localrag`, the
   password file mounted read-only, the data volume, `127.0.0.1:<Port>:5432` and
   `--restart unless-stopped`. When it exists but is stopped, starts it.
4. Waits up to 60 seconds for `pg_isready` inside the container.
5. Prints the connection settings (`State__ConnectionString`, `State__PasswordFile`).

### 005-start-adventureworks.ps1

Starts a SQL Server 2022 Developer container with the AdventureWorks2022 sample
database, prepared as LocalRag's ingestion and SQL-tool test source. SQL Server
Developer edition is licensed for development and test only, so the script requires
`-AcceptEula` (EULA: <https://go.microsoft.com/fwlink/?linkid=857698>). The sample
database is published under the MIT licence.

```powershell
.\scripts\005-start-adventureworks.ps1 -AcceptEula
.\scripts\005-start-adventureworks.ps1 -AcceptEula -Platform linux/amd64   # Apple silicon (needs Rosetta in Docker Desktop)
```

| Parameter | Default | Meaning |
|---|---|---|
| `-AcceptEula` | | Required. Accepts the SQL Server EULA. |
| `-Port` | `14333` | Host port on `127.0.0.1`. |
| `-ContainerName` | `localrag-adventureworks` | Container name. |
| `-Image` | pinned SQL Server 2022 digest | The server image (x86-64 only). |
| `-Platform` | empty | `linux/amd64` runs the image under emulation on ARM processors. |

**Steps**

1. Stops unless `-AcceptEula` is present.
2. Creates `docker/secrets/adventureworks_sa_password` and
   `adventureworks_reader_password` when missing (letters and digits, with one
   character of each class so the SQL Server policy is met). Existing files are reused.
3. Runs the container when missing (`ACCEPT_EULA=Y`, `MSSQL_PID=Developer`, 2 GB
   memory limit, `127.0.0.1:<Port>:1433`, volume `localrag_adventureworks_data`,
   `--restart unless-stopped`), or starts it when stopped.
4. Waits up to 2 minutes for `sqlcmd` inside the container to run `SELECT 1` as `sa`.
5. Checks for the database. Only when it is missing, downloads the backup if a
   verified cached copy is unavailable, verifies its SHA-256, and copies it into
   the container. A checksum mismatch deletes the cached file and stops.
6. Copies [setup-adventureworks.sql](#setup-adventureworkssql) into the container
   and runs it with `sqlcmd` as `sa` (see below).
7. Connects as `localrag_reader` and reads the number of product descriptions and the
   minimum valid Change Tracking version, to prove the login works.
8. Prints the address and the commands that start PostgreSQL, the worker and the web
   app with the `AdventureWorks` launch profile.

### setup-adventureworks.sql

Run by [005-start-adventureworks.ps1](#005-start-adventureworksps1) in the container through
`sqlcmd`; safe to run again. It reads two `sqlcmd` variables from environment
variables: `BackupPath` and `ReaderPassword`.

1. Restores `AdventureWorks2022` from the backup when the database does not exist.
2. Sets the compatibility level to 110 (SQL Server 2012 behaviour, the target
   environment).
3. Turns on Change Tracking for the database (7 days retention, automatic cleanup) and
   for `Production.ProductDescription`, `Production.ProductReview`,
   `Production.ProductModel` and `HumanResources.JobCandidate`.
4. Creates the login `localrag_reader` (or resets its password) and a database user
   for it, adds it to `db_datareader` and grants `VIEW CHANGE TRACKING` on the four
   tables. The login is read-only.

### 006-start-demo.ps1

Starts the AdventureWorks demo on a Windows machine that is already set up: the web
app and worker run on the host with the `AdventureWorks` profile. It does not create
containers, secrets or models, and it does not accept the SQL Server licence for you;
for first-time setup use [001-setup-machine.ps1](#001-setup-machineps1) or the manual steps in
[03 - Getting Started](./03-getting-started.md#4-option-a---host-development-with-adventureworks).

```powershell
.\scripts\006-start-demo.ps1
```

**Steps**

1. Requires the `docker`, `dotnet` and `ollama` commands and a running Docker engine;
   warns that the demo has no authentication.
2. If ports 5000 and 5081 are both in use by this repository's demo web app and worker,
   checks their health endpoints and reports that the demo is already running.
   Otherwise both ports must be free.
3. Requires the containers `localrag-qdrant`, `localrag-dev-postgres` and
   `localrag-adventureworks` and starts those that are stopped. Requires
   `docker/secrets/dev_postgres_password` and `adventureworks_reader_password`.
4. Waits for Qdrant (`http://127.0.0.1:6333/readyz`). Starts `ollama serve` (minimized)
   if nothing answers on `127.0.0.1:11434`.
5. Checks that `qwen3:8b` and `bge-m3` exist in Ollama with the pinned digests.
6. Builds the worker and web app with `dotnet build --no-restore` (restore the
   solution once first).
7. With `ASPNETCORE_ENVIRONMENT=AdventureWorks`: runs `worker --init`, starts the
   worker in a minimized window (health: `http://127.0.0.1:5081/health/live`), then
   starts the web app in another minimized window and waits for
   `http://127.0.0.1:5000/health/ready`.
8. Prints `http://127.0.0.1:5000` (admin: `/admin`). Close the two windows, or run
   [007-stop-demo.ps1](#007-stop-demops1), to stop.

### 007-stop-demo.ps1

Stops the demo started by [006-start-demo.ps1](#006-start-demops1), and copies of it started
from Visual Studio. Data, volumes and secrets are kept.

```powershell
.\scripts\007-stop-demo.ps1
.\scripts\007-stop-demo.ps1 -StopOllama     # also stop the local Ollama server
```

**Steps**

1. Requires a running Docker engine.
2. Finds the web app and worker processes of this repository by their command line
   (`dotnet <project>.dll` or the project's `.exe` under `src/*/bin`), stops them and
   waits up to 30 seconds for each. Reports "not running" when none exist.
3. Stops `localrag-qdrant`, `localrag-dev-postgres` and `localrag-adventureworks` when
   they run (60 second timeout) and warns if one had to be killed (exit code 137).
   Missing containers are reported, not treated as errors.
4. With `-StopOllama`, stops the process that listens on port 11434, but only when it
   is clearly `ollama.exe serve`; otherwise it stops nothing and reports why. Without
   the switch Ollama is left running because it may be shared.

---

## GPU and device verification

### 008-start-ollama-gpu.ps1

Starts a native Ollama server on a Windows machine with an Intel Arc GPU, using
Vulkan, and refuses to report success unless both models use GPU memory. Keep the
terminal open; stop the server with Ctrl+C. The launcher requires the validated Ollama
version 0.40.16.

```powershell
.\scripts\008-start-ollama-gpu.ps1 -ModelsPath "$HOME\.ollama\models" -Port 21437 -PullModels
```

| Parameter | Default | Meaning |
|---|---|---|
| `-ModelsPath` | required | An existing Ollama model directory (`OLLAMA_MODELS`). |
| `-Port` | `21437` | Port on `127.0.0.1`. |
| `-ChatModel`, `-EmbeddingModel` | `qwen3:8b`, `bge-m3` | Models to verify. |
| `-TimeoutSeconds` | `300` | Timeout of the verification requests (1 to 600). Waiting for the server to listen is capped at 30 seconds. |
| `-PullModels` | off | Run [003-pull-models.ps1](#003-pull-modelsps1) against this server first. |

**Steps**

1. Requires Windows and an existing models directory; finds `ollama.exe`.
2. Starts `ollama serve` with `OLLAMA_HOST=127.0.0.1:<Port>`, `OLLAMA_MODELS`,
   `OLLAMA_VULKAN=1`, `OLLAMA_IGPU_ENABLE=1`, `OLLAMA_NOPRUNE=1`, `OLLAMA_NO_CLOUD=1`,
   `OLLAMA_CONTEXT_LENGTH=8192` and `OLLAMA_NUM_PARALLEL=1`.
3. Waits (up to 30 seconds) until exactly this process listens on the port; any other
   listener stops the script.
4. Checks `/api/version` is `0.40.16`.
5. With `-PullModels`, runs `003-pull-models.ps1` with `OLLAMA_HOST` pointing at the server.
6. Runs [009-verify-ollama-device.ps1](#009-verify-ollama-deviceps1) with `-ExpectedDevice Auto`.
7. Prints that the GPU Ollama is verified and waits for the server to exit. A `finally`
   block stops the server it started.

Point the apps at it with `Llm__Chat__Endpoint` (web) and `Llm__Embedding__Endpoint`
(web and worker) set to `http://127.0.0.1:<Port>/v1`
([03 - Getting Started](./03-getting-started.md#hardware-acceleration)).

### 009-verify-ollama-device.ps1

Proves, with small real requests, that both models run where you expect. A non-zero GPU
reading in Task Manager does not identify which process used the GPU; this script asks
Ollama itself.

```powershell
.\scripts\009-verify-ollama-device.ps1 -ExpectedDevice Gpu -Endpoint http://127.0.0.1:11434
.\scripts\009-verify-ollama-device.ps1 -ExpectedDevice Cpu -Endpoint http://127.0.0.1:11434
.\scripts\009-verify-ollama-device.ps1 -ExpectedDevice Auto     # native Windows Ollama at 127.0.0.1 only
```

| Parameter | Default | Meaning |
|---|---|---|
| `-ExpectedDevice` | required | `Gpu` (GPU memory must be used), `Cpu` (it must not) or `Auto` (decide from the machine). |
| `-Endpoint` | `http://127.0.0.1:11434` | Ollama server origin. No credentials, path, query or fragment. |
| `-ChatModel`, `-EmbeddingModel` | `qwen3:8b`, `bge-m3` | Models to check. |
| `-TimeoutSeconds` | `300` | Timeout of each request (1 to 600). |

**Steps**

1. Validates the endpoint is an absolute `http` or `https` origin without credentials,
   path, query or fragment.
2. With `Auto` (Windows, `http://127.0.0.1` only): finds the single local listener on
   the port and requires it to be a native `ollama.exe ... serve` process; lists the
   display controllers (Intel, NVIDIA and AMD PCI devices count as GPUs; DisplayLink
   USB adapters are ignored; an unrecognized controller or no GPU stops the script);
   then expects `Gpu`.
3. Sends a short chat request (`/api/generate`, 8 tokens, model kept loaded for 3
   minutes) and requires generated tokens.
4. Reads `/api/ps` and requires exactly one loaded model that matches the chat model,
   with valid `size` and `size_vram`. `Gpu` needs `size_vram` greater than 0; `Cpu`
   needs 0. Prints `Verified <model>: GPU memory <n> bytes, model memory <n> bytes.`
5. Repeats steps 3 and 4 for the embedding model with one `/api/embed` request that
   must return one non-empty vector.

### 010-start-localrag-verified.ps1

Starts the web app or the worker on the host only after the models are proven to run on
the GPU. Windows only (it uses `Auto`).

```powershell
.\scripts\010-start-localrag-verified.ps1 -Service Web -Endpoint http://127.0.0.1:21437
.\scripts\010-start-localrag-verified.ps1 -Service Worker -Endpoint http://127.0.0.1:21437
```

| Parameter | Default | Meaning |
|---|---|---|
| `-Service` | required | `Web` or `Worker`. |
| `-Endpoint` | `http://127.0.0.1:11434` | Ollama server origin. |
| `-ChatModel`, `-EmbeddingModel` | `qwen3:8b`, `bge-m3` | Models to verify and pass on. |
| `-TimeoutSeconds` | `300` | Timeout of the verification requests. |

**Steps**

1. Runs [009-verify-ollama-device.ps1](#009-verify-ollama-deviceps1) with `-ExpectedDevice
   Auto`. Any failure stops the script before an application starts.
2. Builds the application arguments (the endpoint and the model ids) and runs
   `dotnet run --no-launch-profile --project src/LocalRag.Web` or
   `src/LocalRag.Ingestion.Worker`.
3. Stops with an error if the application exits with a non-zero code.

Known limitation: it passes the older `Llm:*` keys, which the `Llm:Chat:*` and
`Llm:Embedding:*` values in `appsettings.json` override, so the application may not use
the endpoint that was verified
([08 - Development Plan](./08-development-plan-and-progress-tracker.md), task B.3).

---

## Test and evaluation runners

### 011-run-adventureworks-tests.ps1

Runs the opt-in AdventureWorks integration tests against the container made by
[005-start-adventureworks.ps1](#005-start-adventureworksps1).

```powershell
.\scripts\011-run-adventureworks-tests.ps1
```

**Steps**

1. Requires `docker/secrets/adventureworks_reader_password` (otherwise tells you to run
   `005-start-adventureworks.ps1 -AcceptEula`).
2. Sets `LOCALRAG_TEST_SQL_CONNECTION` (`127.0.0.1,14333`, `AdventureWorks2022`, login
   `localrag_reader`), `LOCALRAG_TEST_SQL_PASSWORD_FILE`,
   `LOCALRAG_TEST_SQL_ADMIN_PASSWORD_FILE` and `LOCALRAG_REQUIRE_INTEGRATION=1`, so a
   missing service fails instead of skipping.
3. Runs `dotnet test tests/LocalRag.Ingestion.Worker.Tests` with the filter
   `FullyQualifiedName~AdventureWorks` and exits with the test run's exit code.

### 012-run-chat-evaluation.ps1

Runs the manual chat quality evaluation: a fixed question set (SQL routing, citations,
refusals; English, Urdu, Arabic). Needs Ollama on `localhost:11434` and a Qdrant
without an API key on `localhost:6334`
([03 - Getting Started](./03-getting-started.md#73-quality-evaluations-manual)).

```powershell
.\scripts\012-run-chat-evaluation.ps1
$env:LOCALRAG_EVAL_MODELS = 'qwen3:8b,qwen3:14b'; .\scripts\012-run-chat-evaluation.ps1
```

**Steps**

1. Sets `LOCALRAG_RUN_EVALUATION=1` and a results file
   `%TEMP%\localrag-chat-evaluation-<timestamp>.csv`.
2. Uses `LOCALRAG_EVAL_MODELS` when set, otherwise `qwen3:8b`.
3. Prints the models and the results path, runs the test
   `ChatQualityEvaluationTests.EvaluateModels_AgainstFixedQuestionSet` in
   `tests/LocalRag.Orchestration.Tests`, and exits with its exit code.

### 013-run-embedding-evaluation.ps1

Runs the manual embedding evaluation: English, Urdu, Arabic and cross-language retrieval
against the self-made set in `tests/LocalRag.Orchestration.Tests/Fixtures`. Needs Ollama
on `localhost:11434` with the models to compare.

```powershell
.\scripts\013-run-embedding-evaluation.ps1
$env:LOCALRAG_EMBEDDING_EVAL_MODELS = 'bge-m3'; .\scripts\013-run-embedding-evaluation.ps1
```

**Steps**

1. Sets `LOCALRAG_RUN_EMBEDDING_EVALUATION=1` and a results file
   `%TEMP%\localrag-embedding-evaluation-<timestamp>.csv`.
2. Uses `LOCALRAG_EMBEDDING_EVAL_MODELS` when set, otherwise
   `nomic-embed-text,qwen3-embedding:0.6b,bge-m3`.
3. Prints the models and the results path, runs `EmbeddingLanguageEvaluationTests` in
   `tests/LocalRag.Orchestration.Tests`, and exits with its exit code.

Pass criteria for both evaluations are in
[01 - LocalRag Overview](./01-localrag-overview.md#7-quality-checks).

---

## Pester tests

`scripts/tests/` holds the Pester tests of the scripts. They use Pester 3/4 syntax. A
test file carries the number and name of the script it tests; `script-paths.Tests.ps1`
covers all scripts and has no number.

```powershell
Invoke-Pester -Script .\scripts\tests                                  # everything
Invoke-Pester -Script .\scripts\tests\001-setup-machine.Tests.ps1      # one file
powershell -ExecutionPolicy Bypass -Command "Invoke-Pester -Script .\scripts\tests"   # default execution policy
```

| File | What it checks |
|---|---|
| `script-paths.Tests.ps1` | That moving or renaming a script cannot break a path: every path a script builds exists or is one of the generated locations under `docker/`; Compose files, secrets and the cache are never looked up next to the scripts; sibling scripts and assets that a script calls exist; no script sits in `docker/` or `tests/`; no document or code comment names a former location or a script without its number; every `scripts/...` file named in a document exists; every script and test file is named in this document; every script name starts with a three-digit number, the numbers run 001, 002, 003 and so on without gaps, one number belongs to one work, and every test file is named after a numbered script. |
| `001-setup-machine.Tests.ps1` | `001-setup-machine.ps1`: option defaults and validation, the planned steps per operating system and machine state (with every machine check mocked), environment, process-id and download-hash helpers, and the syntax and line endings of `001-setup-machine.sh`. |
| `009-verify-ollama-device.Tests.ps1` | `009-verify-ollama-device.ps1` with mocked Ollama responses: GPU and CPU expectations, missing or invalid telemetry, endpoint validation and device auto-detection. |
| `008-start-ollama-gpu.Tests.ps1` | The launcher's argument validation (missing models directory, invalid port). |
| `010-start-localrag-verified.Tests.ps1` | `010-start-localrag-verified.ps1` with a fake `dotnet`: the application starts with the verified endpoint and models, and does not start after a failed or unreachable verification. |
| `008-start-ollama-gpu.Integration.Tests.ps1` | With a real Ollama and models directory: the launcher stops its server when a model is missing or when the GPU is not used. Skipped unless `LOCALRAG_OLLAMA_GPU_TEST_MODELS` names a models directory. Uses port 21439. |
| `010-start-localrag-verified.Integration.Tests.ps1` | With a real Ollama: the application starts only after GPU residency, and does not start when an available GPU is unused. Skipped unless `LOCALRAG_STARTUP_GATE_TEST_MODE` is `Gpu` or `Cpu`; `LOCALRAG_STARTUP_GATE_TEST_ENDPOINT` names the server. |

Run the tests after changing a script, and add a test for new behaviour
([07 - Project Guidelines](./07-project-guidelines.md#78-add-or-change-a-script)).

---

## What the scripts create

### Files (git-ignored)

| Path | Created by | Contents |
|---|---|---|
| `.env` | `002-start-localrag.ps1` | `QDRANT_API_KEY` and `LOCALRAG_POSTGRES_PASSWORD_FILE`. |
| `docker/secrets/postgres_password` | `002-start-localrag.ps1` | Password of the Compose PostgreSQL. |
| `docker/secrets/dev_postgres_password` | `004-start-dev-postgres.ps1` | Password of the host-run PostgreSQL container. |
| `docker/secrets/adventureworks_sa_password`, `adventureworks_reader_password` | `005-start-adventureworks.ps1` | Passwords of `sa` and of the read-only `localrag_reader` login. |
| `docker/.cache/AdventureWorks2022.bak` | `005-start-adventureworks.ps1` | Verified sample backup. |
| `docker/.cache/dotnet-install.ps1`, `dotnet-install.sh`, `get-docker.sh` | `001-setup-machine.ps1` | Downloaded installers. |
| `docker/.cache/run/<name>.pid`, `.out.log`, `.err.log` | `001-setup-machine.ps1` | Process id and logs of the host-run `web`, `worker` and `ollama`. |
| `%TEMP%\localrag-*-evaluation-<timestamp>.csv` | the two evaluation runners | Evaluation results. |

Never commit or share `.env` or `docker/secrets/`. Per-user installs made by
`001-setup-machine`: the .NET SDK in `%LOCALAPPDATA%\Microsoft\dotnet` or `~/.dotnet`,
PowerShell 7 in `~/.local/share/localrag/powershell/<version>`, and the native Ollama on
macOS in `~/.local/share/localrag/ollama-<version>`.

### Containers and volumes

| Created by | Containers | Data volumes |
|---|---|---|
| `002-start-localrag.ps1` (Docker Compose) | `localrag-qdrant`, `localrag-ollama`, `localrag-postgres`, `localrag-ingestion` and the one-shot `localrag-init`; the web app service `rag-web` has no fixed container name | `qdrant_storage`, `ollama_data`, `postgres_data` (prefixed by the Compose project name) |
| `004-start-dev-postgres.ps1` | `localrag-dev-postgres` | `localrag_dev_postgres_data` |
| `005-start-adventureworks.ps1` | `localrag-adventureworks` | `localrag_adventureworks_data` |

### Ports (all on `127.0.0.1`)

| Port | Used for | Opened by |
|---|---|---|
| 8080 | Web app in Compose | `002-start-localrag.ps1` |
| 6333, 6334 | Qdrant REST and gRPC | `002-start-localrag.ps1` |
| 11434 | Ollama | `002-start-localrag.ps1`, a native Ollama |
| 15432 | Host-run PostgreSQL | `004-start-dev-postgres.ps1` |
| 14333 | AdventureWorks SQL Server | `005-start-adventureworks.ps1` |
| 5000 (5001 on macOS) | Host-run web app | `006-start-demo.ps1`, `001-setup-machine.ps1` |
| 5081 | Host-run worker (health) | `006-start-demo.ps1`, `001-setup-machine.ps1` |
| 21437 | GPU Ollama (default) | `008-start-ollama-gpu.ps1` |

---

## Common script errors

| Message | Cause and fix |
|---|---|
| `Docker was not found` or `Docker is not available` | Install and start Docker Desktop (or Docker Engine), then run the script again. |
| `The root .env file is missing but the PostgreSQL password file exists`, or `Existing Docker volumes labelled ... were found` | The data belongs to earlier secrets. Restore the original `.env` and `docker/secrets/postgres_password`; do not create new ones. |
| `... is missing but '<container>' or volume '<volume>' already exists` | The PostgreSQL password is fixed when its data directory is created. Restore `docker/secrets/dev_postgres_password`, or remove the container and the volume to start over. |
| `SQL Server Developer edition requires accepting its EULA` | Add `-AcceptEula` (`-AcceptSqlEula` for `001-setup-machine`). |
| `AdventureWorks2022.bak SHA-256 mismatch` | The download was damaged; the file was deleted. Run the script again. |
| `<model> digest mismatch` | The model on the server is not the pinned one. Review the model decision before continuing. |
| `Port 5000 is already in use` | Run `.\scripts\007-stop-demo.ps1`, or stop the other program. |
| `Missing ...adventureworks_reader_password` | Run `.\scripts\005-start-adventureworks.ps1 -AcceptEula` first. |
| `running scripts is disabled on this system` | See [Running a script](#running-a-script). |

More symptoms and fixes: [03 - Getting Started, section 9](./03-getting-started.md#9-troubleshooting).
