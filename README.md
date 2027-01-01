# AI-Native Enterprise API

A layered .NET reference service demonstrating secure LLM integration around enterprise chat, retrieval, agent tools, conversation memory, evaluation, and telemetry. The application layer depends on provider and storage interfaces; infrastructure supplies EF Core persistence, an OpenAI-compatible HTTP client, local hashing embeddings, an in-memory semantic index, and optional Redis conversation caching.

## Run locally

1. Start `src/AiNativeEnterprise.Api` with the `Development` environment. By default, the service uses a local SQLite database, extractive responses, and deterministic hashing embeddings; no hosted-model key is required.
2. In Development only, request a short-lived local bearer token at `POST /api/dev/token?userId=local-user&role=Admin`. The endpoint is disabled outside Development. Do not expose the development signing key or endpoint in shared deployments.
3. Open `/swagger` for API documentation and send protected requests with `Authorization: Bearer <token>`. Health is available at `/health`.

For hosted models, configure secrets outside source control, for example `Llm__Provider=OpenAI`, `Llm__ApiKey`, `Llm__Model`, `Llm__EmbeddingProvider=OpenAI`, and `Llm__EmbeddingModel`. Azure OpenAI is supported using `Llm__Provider=AzureOpenAI`, `Llm__ApiStyle=Azure`, `Llm__Endpoint`, `Llm__ApiKey`, deployment names for the chat and embedding models, and `Llm__AzureApiVersion`. OpenAI-compatible endpoints and Ollama can use `Llm__Endpoint`; Ollama does not require an API key. Use environment variables or a managed secret store for credentials.

Storage is selected through `ConnectionStrings:Enterprise`: SQLite is the default for local development and SQL Server is selected for a SQL Server connection string. Set `ConnectionStrings:Redis` to enable Redis-backed conversation memory; otherwise a process-local cache is used. Knowledge content and embeddings are persisted in the relational store. `VectorStore:Provider=InMemory` uses a local cosine-search adapter rebuilt from stored embeddings at startup; set it to `Qdrant` and configure `VectorStore:Qdrant:Endpoint`, `Collection`, and optional `ApiKey` for managed/distributed semantic search.

For production, configure a strong `Authentication:SigningKey` (at least 32 bytes) and the correct issuer and audience, integrate a trusted identity provider, use SQL Server migrations/deployment rather than the local `EnsureCreated` bootstrap, and configure durable/distributed vector search and Redis as required. OpenTelemetry traces and metrics are enabled for ASP.NET Core, HTTP dependencies, and AI operations; configure `Telemetry:OtlpEndpoint` for OTLP export.

## API surface

- `POST /api/chat` and `POST /api/chat/agent`: guarded RAG chat and bounded tool-calling agent.
- `GET /api/chat/conversations` and `GET /api/chat/conversations/{id}/messages`: caller-owned conversation history.
- `POST/GET /api/knowledge`, `GET/DELETE /api/knowledge/{id}`: role-protected document ingestion and management.
- `POST /api/mcp`: authenticated Model Context Protocol JSON-RPC tool endpoint, with tools filtered by caller role.
- `/api/admin`: administrator-only usage summaries, prompt versioning, evaluations, index rebuild, and dependency checks.

Run automated tests with `dotnet test AiNativeEnterprise.slnx`.

## Angular web app

The Angular 21 single-page application lives in `web/`. It provides a local workspace for chatting with the API and managing the knowledge documents used by chat.

### Features and access

- Sign in with a user ID and a Development-only token, choosing `Admin`, `Analyst`, or `User`.
- Start conversations, view recent conversations, reopen message history, and ask questions in chat. Responses can include citations and model usage details.
- Admins and Analysts can browse and add knowledge documents. Admins can also delete documents. The API enforces these permissions; hiding a UI action is not the security boundary.
- Tokens are held in memory and are cleared on sign-out or page reload.

### Run locally

Start the API in the `Development` environment on `https://localhost:7256`, then run:

```sh
cd web
npm install
npm start
```

Open the URL printed by Angular CLI (normally `http://localhost:4200`). The Angular development server proxies `/api` and `/health` to `https://localhost:7256`, avoiding browser CORS configuration. Its proxy accepts the API's local development certificate; this is for local development only.

The UI obtains a bearer token from `POST /api/dev/token` and sends it with protected chat and knowledge requests. The development token endpoint is disabled outside Development. For production, use a trusted identity provider and deploy the UI behind a same-origin API reverse proxy.

Build the web app with `npm run build` from `web/`.
