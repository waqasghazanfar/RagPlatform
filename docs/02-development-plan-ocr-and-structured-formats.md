# LocalRag � Development Plan Addendum: OCR, Excel & CSV Ingestion

> **Scope of this document**: This is a follow-on addendum to [`01-development-plan.md`](./01-development-plan.md). Phase 6 ("Document Parsing & Real Ingestion") in that document is marked **COMPLETE**, but its scope only covered native-text PDF, Word, and URL/HTML parsing (via PdfPig, OpenXml, and HtmlAgilityPack). It did not cover:
> - Scanned or handwritten PDF pages (pages with no native text layer)
> - Standalone image files (PNG/JPEG/etc.)
> - Excel spreadsheets
> - CSV files
>
> Per the project's documentation rules, this gap is called out explicitly here rather than silently reopening a completed phase in [`01-development-plan.md`](./01-development-plan.md). See [`solution-design.md`](./solution-design.md) for architecture/rationale and [`project-guidelines.md`](./project-guidelines.md) for conventions.

---

## Relationship to `01-development-plan.md`

- Insert this as **Phase 6.1**
- Does not require changes to `LocalRag.SyncState`, `LocalRag.Ingestion.Worker`'s pipeline shape, or `IngestionSourceMapping` � those are already generic over `IngestionContentKind`.
- Explicitly **out of scope for this phase** (deferred, tracked as future work below): Ollama-vision-model OCR escalation, and a separate DeepSeek/LLM-based PDF-to-Markdown service for hard/handwritten cases. These were discussed and consciously deferred pending real-world data on how often Tesseract OCR proves insufficient.

---

## Phase 6.1 � Local OCR (Tesseract) + Excel/CSV Ingestion � ? COMPLETE

**Goal**: Extend document ingestion to handle scanned/handwritten PDF pages, standalone images, Excel workbooks, and CSV files � fully locally, no cloud dependency, no GPU requirement.

**Status**: All steps below (6.1.1�6.1.11) implemented and verified. Solution build succeeds with 0 errors/0 warnings. Full solution test run (`dotnet test RagPlatform.sln`) passes: `LocalRag.Documents.Parsing.Tests` 18/18, `LocalRag.Data.VectorStore.Tests` 4/4, `LocalRag.Ingestion.Worker.Tests` 8/8, `LocalRag.SyncState.Tests` 12/12, `LocalRag.Plugins.Rag.Tests` 4/4, `LocalRag.Plugins.Sql.Tests` 3/3, `LocalRag.Orchestration.Tests` 8/9 (1 pre-existing skip unrelated to this phase). `docs/solution-design.md` ingestion flow diagram updated accordingly.

**Decisions locked in for this phase**:
- OCR engine: **Tesseract**, English-only (no bundled multi-language trained data).
- CSV and Excel output format: **Markdown tables**, for retrieval/embedding quality.
- Ingestion concurrency model: **single-threaded/sequential** � a single long-lived `TesseractEngine` instance is sufficient; no pooling/locking needed at this time.
- Cloud OCR (Azure AI Document Intelligence) and GPU-hosted vision-language OCR models (e.g., Baidu Unlimited-OCR) were evaluated and explicitly ruled out for this phase � no cloud dependency, and the target hardware (Intel Arc) is not CUDA-compatible.

**Verification status (reviewed 2026-11-25):** SDK 10.0.100 is available in a user-local directory without changing `global.json`. The CI-mode locked restore and Release solution build passed with 0 warnings and 0 errors. The CI unit-test run passed 156 tests, with one model-evaluation test skipped; this includes all 19 parser tests, 55 worker tests and 36 sync-state tests. Eight Qdrant integration tests and one queue-lock integration test subsequently passed in isolated containers. Model integration tests remain blocked by missing models, registry TLS trust and limited container memory; see the [progress tracker](./progress-tracker.md). The implementation-era counts in the status paragraph above are historical and are not current-checkout results.

| Step | Project | Task | Status |
|---|---|---|---|
| 6.1.1 | `LocalRag.Shared` | Extend `IngestionContentKind` enum with `Excel`, `Csv`, `Image` (alongside existing `PdfBlob`, `WordBlob`, `Url`). | ? |
| 6.1.2 | `LocalRag.Documents.Parsing` | Add package references: `Tesseract`, an English-only Tesseract trained-data NuGet package, `ClosedXML`, `CsvHelper`, `PDFtoImage` (for PDF page rasterization). | ? |
| 6.1.3 | `LocalRag.Documents.Parsing` | Implement `TesseractOcrEngine`: a singleton wrapper around a single English-only `TesseractEngine` instance. Expose extracted text plus Tesseract's mean confidence score (confidence captured now, unused for now � reserved for the future escalation heuristic described below). Implements `IDisposable`. | ? |
| 6.1.4 | `LocalRag.Documents.Parsing` | Extend `PdfDocumentParser` into a hybrid parser: keep native PdfPig text extraction as the default path; for any page with empty/near-empty native text that contains embedded images, rasterize that page via `PDFtoImage` and run it through `TesseractOcrEngine`. Log (Information level) whenever the OCR fallback triggers, including the resulting confidence � this is the signal needed to later decide whether the deferred vision-model escalation is worth building. | ? |
| 6.1.5 | `LocalRag.Documents.Parsing` | Implement `ImageDocumentParser : IDocumentParser` for standalone image files, using `TesseractOcrEngine` directly on the raw image bytes. Register for `IngestionContentKind.Image`. | ? |
| 6.1.6 | `LocalRag.Documents.Parsing` | Implement `ExcelDocumentParser : IDocumentParser` using `ClosedXML`: convert each worksheet into a Markdown table (sheet name as heading, first row as header, remaining rows as pipe-delimited data rows). Register for `IngestionContentKind.Excel`. | ? |
| 6.1.7 | `LocalRag.Documents.Parsing` | Implement `CsvDocumentParser : IDocumentParser` using `CsvHelper`: convert records into the same Markdown-table format as Excel, for consistency. Register for `IngestionContentKind.Csv`. | ? |
| 6.1.8 | `LocalRag.Documents.Parsing` | Update `DocumentParserResolver` constructor and internal dictionary to include the three new parsers and their `IngestionContentKind` mappings. | ? |
| 6.1.9 | `LocalRag.Ingestion.Worker` (or wherever `LocalRag.Documents.Parsing` services are composed) | Register `TesseractOcrEngine` as a singleton (configured with the English trained-data path) and the three new parsers in DI. | ? |
| 6.1.10 | `tests/LocalRag.Documents.Parsing.Tests` | Add unit tests: `TesseractOcrEngine` against a bundled sample image with known printed text (deterministic, no skip-logic needed � Tesseract is CPU-only); `PdfDocumentParser` hybrid behavior against a fixture PDF with one native-text page and one synthetic image-only page; `ExcelDocumentParser` and `CsvDocumentParser` against small fixture files with known expected Markdown output; `DocumentParserResolver` coverage test verifying every `IngestionContentKind` value resolves to a registered parser. | ? (18/18 passing) |
| 6.1.11 | `docs/solution-design.md` | Update the ingestion flow diagram (Mermaid) to reflect the OCR fallback step. | ? |

**Exit criteria**: Ingesting a scanned/handwritten PDF, a standalone image file, an Excel workbook, and a CSV file each produce non-empty chunk text in Qdrant, and the chat UI can answer questions grounded in that content with correct citations � without any cloud service call and without requiring an NVIDIA GPU.

**Verified**: Unit-level exit criteria confirmed via passing tests for OCR text extraction, hybrid PDF native+OCR extraction, Excel/CSV Markdown-table output, and full `DocumentParserResolver` coverage across all `IngestionContentKind` values. End-to-end Qdrant/chat verification was out of scope for this unit-test pass and would require a running Qdrant/Ollama environment.

---

## Deferred / Future Work (explicitly not in scope for Phase 6.1)

Tracked here so it isn't lost, but intentionally not scheduled yet pending real usage data from Phase 6.1:

- **Ollama-vision-model escalation**: For pages/images where Tesseract's mean confidence is low, re-run through a local vision-capable model served by Ollama (e.g., MiniCPM-V, Llama 3.2 Vision) for a second opinion � expected to improve handwriting accuracy at the cost of latency.
- **DeepSeek-based (or similar LLM) PDF-to-Markdown service**: A separate, independently deployable service that uses an LLM to transcribe difficult/handwritten documents directly to Markdown for ingestion, as a higher-quality (but higher-risk, hallucination-prone) alternative to OCR for the hardest cases. Would need transcription-fidelity spot-checks before being trusted as a citation source, given RAG's grounding requirements.
- Both of the above were evaluated against `baidu/Unlimited-OCR` (MIT-licensed, but requires a CUDA GPU via vLLM/SGLang � incompatible with local Intel Arc hardware) and Azure AI Document Intelligence (ruled out per the "everything local" requirement for this phase).
