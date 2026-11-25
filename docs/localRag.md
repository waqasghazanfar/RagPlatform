> Historical conversation transcript only; do not use it as current requirements or implementation guidance. Its original URL-based description and proposed architecture are superseded by [`solution-design.md`](./solution-design.md). The path/base-URL behavior described there is a target requirement and is not implemented by the current worker.

## Page 1

On-Premises RAG Solution Design

https://gemini.google.com/app/ea2b052cd648a6d2

User prompt: | have to design a solution. 1) cheapest possible options and the solution must be
able to run on intel arc gpu with 32gb ram and ultra 9 processor. 2) i have a sql 2012 database
with almost 10gb of data and some tables have files in pdf and word fornat. 3) i also have a
some tables where i yave urls for files in a separate location. 4) i want to have a web interface
where user can ask questions and tall about the information. And the Al chat or agent or model
shouod be avle to respond from the data with citation. 5) i should be able to set the system
instructions. 6) my first priority would be to use op3n source existing github solutions that u i can
use for free. 7) my sq! data will grow with time and | also can hav3 more files for knowl3dge
base.

Response: Here is a comprehensive, open-source architecture designed to run entirely on-
premises, maximising your Intel Ultra 9 processor and Arc GPU within a 32GB RAM envelope.
This design ensures that the T.A.C.T.I.C. system remains cost-effective, scalable, and highly
customisable.

1. The Local Al Engine (Hardware Optimisation)

To run models efficiently on an Intel Arc GPU without relying on paid APIs, you need an
execution engine that supports Intel's hardware acceleration ecosystem.

e Execution Engine: Use Ollama or IPEX-LLM (Intel Extension for PyTorch). Ollama now
includes native experimental support for Intel GPUs via SYCL/oneAPI, making it the
easiest way to serve models locally and expose a local API.

¢ Model Selection: Deploy a heavily quantised (4-bit) model such as Llama-3-8B-
Instruct or Mistral-v@.3-7B. These require roughly 5 to 6 GB of VRAM/RAM, leaving
ample room within your 32GB limit for the OS, SQL Server, and vector database
operations.

2. The Orchestration & Ul Layer

For a free, open-source GitHub solution that provides a web interface, system prompt
configuration, and citations, you have two primary paths:

e Option A: Dify.ai (Highly Recommended) Dify is an open-source LLM application
development platform. It features a built-in web chat UI, allows you to define strict system
instructions, and natively supports Retrieval-Augmented Generation (RAG) with source
citations. It connects directly to your local Ollama instance and provides visual tools for
building data workflows.

e Option B: Chainlit + LangChain (Custom Code Route) If you require absolute control
over the interface, Chainlit is a Python library that generates a clean, conversational web
UI. You can build the backend logic using LangChain, explicitly defining how the Al routes
queries to your data sources.

3. Data Pipeline & Knowledge Base

## Page 2

Because your data is split across structured SQL tables, embedded files, and external URLs,
the system requires a dual-agent routing approach.

Structured Data (SQL 2012 Database)

You cannot simply feed 10GB of relational SQL data into an LLM. Instead, you deploy a Text-to-
SQL Agent.

e Using LangChain's SQLDatabaseToolkit, the Al assesses the user's natural language
question, writes a read-only SELECT query compatible with MS SQL Server 2012, executes
it against the database, and formulates an answer based on the returned data.

Unstructured Data (PDFs, Word Documents, and URLs)

e Extraction: Write a Python script using pyodbc to extract the PDF and Word files stored in
your SQL tables (typically stored as VARBINARY BLOBs) and download the files from the
referenced URLs to a local directory.

e Ingestion: Process these downloaded files using standard document loaders, chunk the
text, and store the embeddings in a free local Vector Database like ChromaDB or Milvus
Lite.

¢ Retrieval: When a user asks a question about the documents, the system queries this
vector database to find the most relevant text chunks. The LLM then generates an answer,
explicitly citing the source document in the web interface.

4. Scalability

As your knowledge base grows, the vector database will scale effortlessly on local storage. The
heavy computing load remains static, bounded by the parameters of the LLM rather than the
size of the database. You can schedule the extraction script to continuously sync new files and
URLs from SQL 2012 into the vector space without disrupting the live interface.

User prompt: which vector db should | pick, chromaDb or Milvus lite,

Response: For your specific hardware constraints and growth plans, Milvus Lite is the superior
choice over ChromaDB.

While both are free, open-source, and run locally within Python, your 32GB RAM limit is the
deciding factor. Running Windows, SQL Server 2012, and a local LLM via Ollama will consume
the majority of your system memory.

Why Milvus Lite Wins for Your Architecture

e Memory Efficiency: ChromaDB prioritises in-memory indexing, which will aggressively
compete for RAM with your LLM and SQL Server as your document base grows. Milvus
supports on-disk indexing, allowing you to offload vector storage to your SSD and
preserve precious RAM for the Ultra 9 processor and Arc GPU.

e Scalability Path: ChromaDB is capped by single-node limitations and generally struggles
beyond one million vectors. As your SQL data and external knowledge base grow, Milvus

## Page 3

Lite allows you to seamlessly upgrade to the standard Milvus Docker container without
rewriting your Python pipeline.

e Advanced Filtering: Since your data originates from SQL, you will likely pass metadata
(like document dates or categories) alongside your embeddings. Milvus handles hybrid
searches (combining vector similarity with metadata filtering) much more efficiently under
high concurrent loads than ChromaDB.

When to Consider ChromaDB Instead

You should only pivot to ChromaDB if you decide to use a pre-built orchestration tool (like Dify)
and want the absolute fastest prototype deployment. ChromaDB is the default vector store for
many of these frameworks, making initial setup slightly easier. However, you will eventually hit a
scalability ceiling as your file repository expands.

Feature Milvus Lite ChromaDB
Primary High performance, memory efficiency, and Extreme ease of use and rapid
Strength massive scalability. prototyping.
RAM Impact Lower (supports disk-based indexes). Higher (primarily in-memory).
Growth Billions of vectors (via easy upgrade to full ~1 Million vectors.
Ceiling Milvus).
14+ algorithms (including HNSW and
Index Types DiskANN). HNSW only.
Sources

1. Comparing Vector Databases: Milvus vs. Chroma DB - Zilliz blog
2. Choosing a Vector Database: Milvus vs. Chroma | by Zilliz - Medium
