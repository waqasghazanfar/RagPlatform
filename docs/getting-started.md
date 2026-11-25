# LocalRag — Getting Started (Developer Setup)

> **Scope of this document**: Step-by-step instructions for a new developer to clone, configure, and run the LocalRag solution locally. See [`solution-design.md`](./solution-design.md) for architecture/rationale and [`project-guidelines.md`](./project-guidelines.md) for coding conventions.

---

## 1. Prerequisites

- **.NET 8 SDK**
- **Docker Desktop** (for Qdrant + Ollama containers) — or install Qdrant/Ollama natively if you prefer
- Visual Studio 2022 (or VS Code) for editing/debugging
- Access to a **SQL Server 2012** instance with a read-only login (only required if you want to test real ingestion — you can skip this initially and just run the chat UI against manually-seeded vectors)

---

## 2. Clone and Restore

```powershell
git clone https://github.com/waqasghazanfar/RagPlatform
cd RagPlatform
dotnet restore
```

---

## 3. Start Infrastructure (Qdrant + Ollama)

The easiest path is Docker Compose, which also builds the web app and ingestion worker containers. But for day-to-day development, it's more convenient to run **only Qdrant + Ollama** in Docker and run the .NET apps directly from Visual Studio/CLI (faster iteration, debugging support).

### Option A — Everything via Docker Compose (closest to production)

```powershell
cd docker
docker compose up -d --build
```

Then pull the models once:

```powershell
docker compose exec ollama ollama pull mistral
docker compose exec ollama ollama pull nomic-embed-text
```

The web app will be reachable at `http://localhost:8080`.

### Option B — Only Qdrant + Ollama in Docker, run .NET apps locally (recommended for development)

```powershell
cd docker
docker compose up -d qdrant ollama
docker compose exec ollama ollama pull mistral
docker compose exec ollama ollama pull nomic-embed-text
```

---

## 4. Configure Local Settings

`LocalRag.Web` and `LocalRag.Ingestion.Worker` already ship `appsettings.json` defaults pointing at `localhost:11434` (Ollama) and `localhost:6334` (Qdrant), so Option B works out of the box with no changes needed for the chat UI itself.

If you want the **ingestion worker** to pull real data from your SQL Server 2012 instance, create `src/LocalRag.Ingestion.Worker/appsettings.Development.json` (gitignored) with your connection string and source mappings:

```json
{
  "Sql": {
    "ConnectionString": "Server=YOUR_SERVER;Database=YOUR_DB;User Id=readonly_user;Password=***"
  },
  "Ingestion": {
    "Sources": [
      {
        "TableName": "Documents",
        "KeyColumn": "Id",
        "SourceColumn": "FileContent",
        "ContentKind": "PdfBlob",
        "CitationLabelTemplate": "Document #{KeyValue}"
      }
    ]
  }
}
```

`ContentKind` supports `PdfBlob`, `WordBlob`, `Url`, `Excel`, `Csv`, `Image` (Excel/CSV/Image/OCR were added in Phase 6.1 — see [`02-development-plan-ocr-and-structured-formats.md`](./02-development-plan-ocr-and-structured-formats.md)). Change Tracking must be enabled on the relevant SQL Server tables — confirm this with your DBA.

If you skip SQL setup for now, the worker will simply have no sources configured and do nothing on each poll — the chat UI still works against whatever you've manually seeded into Qdrant (see the Phase 3 integration tests for an example of seeding).

---

## 5. Run the Web App

From Visual Studio: set `LocalRag.Web` as the startup project and press F5/Ctrl+F5.

Or via CLI:

```powershell
dotnet run --project src/LocalRag.Web
```

Browse to the URL shown in the console (typically `https://localhost:5001` or similar) — you should land on the chat page.

---

## 6. (Optional) Run the Ingestion Worker

```powershell
dotnet run --project src/LocalRag.Ingestion.Worker
```

This polls SQL Server on the configured interval (default every 5 minutes) and populates Qdrant with parsed/embedded content.

---

## 7. Run the Tests

To confirm your environment is healthy before making changes:

```powershell
dotnet build RagPlatform.sln
dotnet test RagPlatform.sln
```

Some integration tests (`*IntegrationTests`) will **skip automatically** if Qdrant/Ollama aren't reachable — that's expected and not a failure.

---

## 8. Explore the Admin UI

Once the web app is running, visit `/admin` to:

- Edit the system instruction
- Configure the SQL connection string (masked/encrypted at rest)
- Add/edit table?content-kind mappings (including the `Excel`/`Csv`/`Image` kinds)
- Trigger "Reset Vector Store" or "Re-ingest From Scratch"

---

## 9. Reference Documentation

For deeper context as you work in the codebase:

- [`solution-design.md`](./solution-design.md) — architecture, diagrams, rationale
- [`project-guidelines.md`](./project-guidelines.md) — coding conventions, per-project responsibilities, package list
- [`01-development-plan.md`](./01-development-plan.md) and [`02-development-plan-ocr-and-structured-formats.md`](./02-development-plan-ocr-and-structured-formats.md) — phased implementation history and current state
- [`../.github/copilot-instructions.md`](../.github/copilot-instructions.md) — quick pointer to all of the above
