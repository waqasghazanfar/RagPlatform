# LocalRag (RagPlatform)

LocalRag is an on-premises chat assistant that answers questions from an
organisation's own SQL Server data and documents, with citations. It runs
entirely on local hardware with free, open-source components: a .NET 10
Blazor web app, a .NET ingestion worker, Ollama (`qwen3:8b` and `bge-m3`),
Qdrant and PostgreSQL.

> **Proof of concept.** There is no sign-in, no roles and no per-document access
> control. Run it only on a trusted network and do not load protected or
> production data.

## What it does

- **Chat with citations** - streamed answers grounded in retrieved passages;
  sources link to web pages, linked files and uploaded documents.
- **Indexes SQL Server content** - documents stored in columns (PDF, Word,
  Excel, CSV, images with OCR), text/HTML/XML columns, any selected columns of
  tables and views, web pages and files linked from rows.
- **Live order lookups** - the model calls fixed, parameterised SQL functions
  for order questions; it never writes SQL.
- **Important documents** - administrators upload reference documents directly.
- **English, Urdu and Arabic** - multilingual retrieval, answers in the
  question's language, right-to-left display.
- **Admin page** - system instruction, SQL connection, schema browser and
  source selection, uploads, maintenance, queue and failure dashboards.

## How it works

```mermaid
flowchart LR
    U(["Browser"]) --> W["LocalRag.Web<br/>Chat + Admin"]
    W --> O["Ollama<br/>qwen3:8b, bge-m3"]
    W --> Q[("Qdrant")]
    W --> P[("PostgreSQL")]
    W --> S[("SQL Server<br/>read-only")]
    I["LocalRag.Ingestion.Worker"] --> S
    I --> F["File servers /<br/>web pages"]
    I --> O
    I --> Q
    I --> P
```

The worker detects changes in the sources, extracts and chunks text, embeds it
and stores it in Qdrant. The web app embeds each question, retrieves the best
passages, lets the model call the SQL tools when needed and streams the answer
with its sources. Details: [02 - Solution Design](docs/02-solution-design.md).

## Quick start

Prerequisites: .NET 10 SDK (10.0.100 or later 10.0), Docker Desktop with
Compose v2, the Ollama CLI. Full instructions, including the one-time secret
setup, are in [03 - Getting Started](docs/03-getting-started.md).

**Host development with the AdventureWorks test database** (PowerShell, from the
repository root, after creating `.env` as described in the guide):

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d qdrant ollama
$env:OLLAMA_HOST = 'http://127.0.0.1:11434'; .\scripts\003-pull-models.ps1
.\scripts\004-start-dev-postgres.ps1
.\scripts\005-start-adventureworks.ps1 -AcceptEula
$env:VectorStore__ApiKey = ((Get-Content .\.env | Where-Object { $_ -like 'QDRANT_API_KEY=*' }) -replace '^QDRANT_API_KEY=', '')
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks -- --init
dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks   # terminal 1
dotnet run --project .\src\LocalRag.Web --launch-profile AdventureWorks                # terminal 2 (same API key variable)
```

Open <http://127.0.0.1:5000>.

**Everything in Docker Compose:**

```powershell
docker compose -f .\docker\docker-compose.yml -f .\docker\docker-compose.override.yml up -d --build
```

Open <http://localhost:8080>.

**New Windows, macOS or Ubuntu machine** (installs what is missing, pulls the pinned
models and starts LocalRag; add the test options for the AdventureWorks profile):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula   # Windows
```

```sh
sh ./scripts/001-setup-machine.sh --test --accept-sql-eula                                      # macOS, Ubuntu
```

Without the test options the full Compose stack starts. On a new machine run only
script 001; it calls the numbered scripts it needs. Details:
[03 - Getting Started](docs/03-getting-started.md#one-command-setup-on-a-new-machine);
every script (numbered 001 onwards) is explained step by step in
[Scripts Reference](docs/scripts.md).

## Build and test

```powershell
dotnet build RagPlatform.sln -c Release
dotnet test RagPlatform.sln -c Release --filter "Category!=Integration"
```

The PostgreSQL tests need Docker. Integration tests, SQL Server tests and
model-quality evaluations are opt-in; see
[03 - Getting Started](docs/03-getting-started.md#7-run-the-tests).

## Repository layout

| Path | Contents |
|---|---|
| `src/` | Ten projects: web app, orchestration, RAG and SQL plugins, ingestion worker, document parsing, SQL Server, Qdrant and PostgreSQL data access, shared contracts. |
| `tests/` | One xUnit project per source project. |
| `scripts/` | Every PowerShell and shell script: new-machine setup, start and stop, model provisioning, GPU checks, evaluation runners, and `scripts/tests/` (Pester tests of the scripts). See [Scripts Reference](docs/scripts.md). |
| `docker/` | Compose files (base, override, TLS, scale, NVIDIA), Dockerfiles and the Caddyfile. The scripts also keep their git-ignored `secrets/` and `.cache/` here. |
| `docs/` | Documentation, numbered in reading order (start with `01`). |

## Documentation

Read the documents in `docs/` **in order**; each one builds on the previous one,
from "what is it" to "what do I work on next":

| # | Document | What you learn |
|---|---|---|
| 01 | [LocalRag Overview](docs/01-localrag-overview.md) | The problem, users, requirements and their status, scope, and how to use the Chat and Admin pages. |
| 02 | [Solution Design](docs/02-solution-design.md) | Architecture, key concepts, how a question is answered, security and deployment. |
| 03 | [Getting Started](docs/03-getting-started.md) | Set up, run and test LocalRag; common tasks and troubleshooting. |
| 04 | [Ingestion Design](docs/04-ingestion-design.md) | How content is detected, extracted, chunked, embedded and kept in sync. |
| 05 | [Data Model](docs/05-data-model.md) | PostgreSQL tables, Qdrant points and SQL Server queries. |
| 06 | [Configuration Reference](docs/06-configuration-reference.md) | Every setting, default and environment variable. |
| 07 | [Project Guidelines](docs/07-project-guidelines.md) | Rules, responsibilities, testing, definition of done and how-to recipes. |
| 08 | [Development Plan and Progress Tracker](docs/08-development-plan-and-progress-tracker.md) | Current state and the next tasks in order. |

Reference, outside the reading sequence: [Scripts Reference](docs/scripts.md) explains
what every script in `scripts/` does, step by step, and how to run it.

## Versions

| Component | Version |
|---|---|
| .NET SDK | 10.0.100 (`global.json`, rolls forward within 10.0) |
| Semantic Kernel | 1.82.0 |
| Qdrant | v1.20.2 (client 1.20.0) |
| Ollama | 0.40.16 |
| PostgreSQL | 17.6 |
| Chat model | `qwen3:8b` (Q4_K_M), digest-pinned |
| Embedding model | `bge-m3` (1024 dimensions), digest-pinned |

The chat UI bundles the Noto Nastaliq Urdu and Noto Naskh Arabic fonts under
the SIL Open Font License (`src/LocalRag.Web/wwwroot/fonts`).
