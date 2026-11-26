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

Follow the root [README.md](../README.md) Quick start from the repository root. It describes creating local secrets, starting Qdrant, Ollama, and PostgreSQL, provisioning the pinned `qwen3:8b` and `nomic-embed-text` models, and running the web and ingestion containers.

The full stack requires PostgreSQL as well as Qdrant and Ollama. The base Compose file keeps Qdrant and Ollama private to the Compose network; the local override binds their debugging ports to loopback. The web UI also binds to loopback by default. Do not expose the unauthenticated application to an untrusted network.

## 4. Run .NET projects directly on the host

For host debugging, provide PostgreSQL, Qdrant, and Ollama on loopback and configure the required credentials/settings through user secrets or environment variables. Appsettings defaults point to:

- PostgreSQL: `localhost:5432`
- Qdrant gRPC: `localhost:6334`
- Ollama OpenAI-compatible API: `http://localhost:11434/v1`
- Chat model: `qwen3:8b`
- Embedding model: `nomic-embed-text`

The Compose override publishes Qdrant and Ollama ports, but does not publish PostgreSQL. Either use the root README's Compose procedure or arrange an isolated PostgreSQL instance and configure `State:ConnectionString`. Do not copy container-only service names or secret paths into host settings.

The worker's source mappings are configured through worker settings/environment. The SQL connection string saved in the Admin UI is not currently wired into the worker or SQL plugin configuration. Keep secrets out of tracked files. Change Tracking must be enabled on SQL Server tables used by the blob ingestion path.

The parser library supports `PdfBlob`, `WordBlob`, `Url`, `Excel`, `Csv`, and `Image`, but the current Admin UI only exposes PDF BLOB, Word BLOB, and URL mapping choices. Excel/CSV/Image/OCR implementation details and historical test evidence are in [02-development-plan-ocr-and-structured-formats.md](./02-development-plan-ocr-and-structured-formats.md).

## 5. Launch locally

```powershell
dotnet run --project .\src\LocalRag.Web
```

Browse to the URL printed by ASP.NET Core. To run the worker in a separate terminal:

```powershell
dotnet run --project .\src\LocalRag.Ingestion.Worker
```

The worker defaults to the `All` role, which runs admin commands, the detector and the queue processor in one process. `Detector` and `Processor` roles can be run separately to scale out, but admin commands only run in `All` mode; see the current limitations in the root README and [progress-tracker.md](./progress-tracker.md).

## 6. Build and test

```powershell
dotnet build .\RagPlatform.sln
dotnet test .\RagPlatform.sln
```

Integration tests may skip when external dependencies are unavailable. Set `LOCALRAG_REQUIRE_INTEGRATION=1` for tests that support it to make missing dependencies fail instead of skip. The project was validated with .NET SDK 10.0.100 without changing `global.json`; current focused test results and environment-dependent gaps are recorded in [progress-tracker.md](./progress-tracker.md). PostgreSQL-backed tests require Docker, and Qdrant/model integration tests require their respective services.

## 7. Admin UI and safety limits

Once the web app is running, `/admin` can edit the system instruction, save an encrypted/masked SQL connection string, manage the UI's supported PDF BLOB/Word BLOB/URL mappings, and queue vector-store maintenance commands.

The Admin page is unauthenticated. The saved SQL connection string is not currently consumed by the worker/SQL plugin; configure those independently. The SQL plugin still contains placeholder `Orders` functions. Do not expose the UI to untrusted users, connect it to protected production content, or treat the POC as having document-level access controls.

## 8. Reference documentation

- [solution-design.md](./solution-design.md) - architecture, diagrams, decisions, and explicit target designs.
- [project-guidelines.md](./project-guidelines.md) - coding conventions and project responsibilities.
- [01-development-plan.md](./01-development-plan.md) and [02-development-plan-ocr-and-structured-formats.md](./02-development-plan-ocr-and-structured-formats.md) - sequenced work and implementation history.
- [progress-tracker.md](./progress-tracker.md) - current status and recommended next work.
- [Copilot instructions](../.github/copilot-instructions.md) - entry point to project guidance.
