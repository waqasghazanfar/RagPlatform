# LocalRag - Simple Progress Tracker

**Last updated:** 2026-11-25

Start at **Step 1** and follow the steps in order. A blocked item does not
prevent work on another item that does not depend on it.

- 🟢 **Done** - completed and checked.
- 🟡 **In progress** - started but not finished.
- ⚪ **To do** - not started or still needs verification.
- 🔴 **Blocked** - needs an external service, information, or approval.

> **Current use:** This is an unauthenticated development proof of concept.
> Keep it on a trusted network and do not load protected or production data.
> User roles, permissions, and document access controls are outside the current
> project scope; this does not add protection to the application.

## What is already working

- 🟢 The solution builds with .NET 10; the chat UI, local model connection,
  vector store, document parsers, and basic ingestion are implemented.
- 🟢 The Release build passes with warnings treated as errors. The latest
  local unit-test run passed 183 tests; 14 opt-in integration tests were skipped.
- 🟢 Eight isolated Qdrant integration tests and one isolated queue-lock
  integration test passed.
- 🟢 Vector point IDs include the source-mapping identity. Because nothing has
  been released, old development vectors are deleted rather than migrated; this
  work has not been committed.

## Step-by-step plan

### 1. 🟡 Get a clean, repeatable build and test run

- [x] 🟢 Fix the orchestration nullable warning; the orchestration project
      rebuilds with CI warnings treated as errors.
- [x] 🟢 Fix the web project's `KnownNetworks` deprecation.
- [x] 🟢 Run the locked restore, Release build and unit tests with CI settings.
- [x] 🟢 Rerun the PostgreSQL tests; the sync-state suite passed all 38 tests.
- [x] 🟢 Run the eight Qdrant integration tests and the queue-lock integration
      test against isolated services.
- [ ] 🔴 Run the five model integration tests with `qwen3:8b` and
      `nomic-embed-text`. Model download failed because the registry certificate
      is untrusted; the container runtime also has only 1.9 GB of memory.
- [ ] 🔴 Run the separately opted-in model quality evaluation when its
      configured models and sufficient resources are available.

**Next action:** Restore trusted access to the model registry and provide
sufficient inference memory, then rerun the model tests. Independent work in
Step 2 can proceed while these are blocked.

### 2. 🟡 Finish safe source identity

- [x] 🟢 Verify matching row keys in different source mappings do not
      overwrite or delete each other's new vectors, including updates and replay.
- [x] 🟢 Delete existing development vectors instead of migrating them
      (pre-release decision). This machine has no Qdrant instance or Docker
      volumes, so there were no old vectors to remove. Any other development
      environment must delete its `localrag` collection and reset sync state
      before indexing again.
- [ ] ⚪ Build the first index from scratch after the embedding model is chosen
      (Step 5) and the model services work (Step 1).

### 3. 🟢 Finish reliable ingestion

- [x] 🟢 Track each URL row's previous URL so changes and deletes remove stale
      vectors correctly (`UrlRowSyncState`, migration `AddUrlRowSyncStates`;
      unit-tested, uncommitted).
- [x] 🟢 Test queue processing after worker interruption and lock loss
      (shutdown, timeouts, unexpected errors, lost claims; unit-tested).
      Detecting a lost advisory lock *during* processing is part of crash
      recovery (SI.8).
- [x] 🟢 Complete queue-backed `All` mode (`QueuedAllIngestionRunner`: admin
      commands → detector → queue processor each cycle; legacy inline
      `IngestionRunner` removed; unit-tested).
- [x] 🟢 Finish retry/dead-letter operations: Admin page **Requeue** (closed
      as superseded when newer work exists) and **Discard** (keeps the last
      error); PostgreSQL-tested.

### 4. 🔴 Connect real sources

- [ ] 🔴 Obtain the SQL schema, sample records, file base URL, and the legacy
      file service's connection method.
- [ ] ⚪ Replace placeholder SQL functions with reviewed, bounded queries.
- [ ] ⚪ Implement source mappings for SQL text and file paths; test changes,
      removals, downloads, and citations using representative data.
- [ ] ⚪ Wire the saved SQL connection settings to the components that need them.

### 5. ⚪ Improve document and language support

- [ ] ⚪ Add content-based format detection and clear extraction failures.
- [ ] ⚪ Improve document structure and page/sheet citations; test scanned
      documents and handwriting with representative samples.
- [ ] ⚪ Evaluate English, Urdu, and Arabic retrieval, then choose the
      embedding model before the initial full index.
- [ ] ⚪ Add multilingual OCR and right-to-left UI support.

### 6. ⚪ Prepare for the target workload

- [ ] ⚪ Complete GPU startup/readiness checks and verify the deployment's
      GPU support.
- [ ] ⚪ Complete retrieval, model gateway, observability, and resilience work.
- [ ] 🔴 Obtain representative data and suitable hardware; test capacity,
      multi-instance operation, backup, recovery, and deployment.
- [ ] ⚪ Consider Kubernetes and additional model providers only after the
      preceding deployment and load tests.

## More detail

- [Development plan](./01-development-plan.md) - technical tasks and historical decisions.
- [Solution design](./solution-design.md) - architecture and known limitations.
- [Getting started](./getting-started.md) - developer setup.

The latest committed checkpoint is `6d118e5`; the current development and
documentation changes are uncommitted. Older tracker history is available in
Git. Update this checklist when a task is completed or its blocker changes.
