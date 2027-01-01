# Solution Architecture

This solution is a layered .NET application for enterprise AI chat. It keeps AI workflows separate from HTTP handling and external technologies such as databases and model providers.

## High-level hierarchy

```text
Angular frontend (web/)
        |
        | HTTP + JWT
        v
API layer
        |
        v
Application layer
        |
        +--> Domain layer
        |
        v
Infrastructure layer
        |
        +--> SQLite / SQL Server
        +--> OpenAI / Azure OpenAI / Ollama
        +--> Qdrant / Redis
```

The project dependencies follow this direction:

```text
API --> Application --> Domain
                 ^
                 |
Infrastructure --> Application --> Domain
```

The important rule is that **outer layers know about inner layers, but inner layers should not know about outer layers**.

## Frontend

**Location:** `web/`

The Angular frontend provides the user interface for chat and knowledge management.

Its responsibilities are:

- Sign-in and token handling
- Sending chat requests
- Displaying answers and citations
- Starting and reopening conversations
- Adding, listing, and deleting knowledge documents
- Showing role-based actions

The frontend calls the API using HTTP. It should not access the database or AI providers directly.

## 1. Domain layer

**Project:** `src/AiNativeEnterprise.Domain`

The Domain layer contains the core business objects used throughout the solution.

Examples include:

- `KnowledgeDocument`
- `DocumentChunk`
- `Conversation`
- `ConversationMessage`
- `PromptTemplate`
- `AiUsageRecord`
- `EvaluationCase`
- `EvaluationResult`
- `SupportTicket`

These entities are defined in `src/AiNativeEnterprise.Domain/Entities.cs`.

**Responsibility:** represent the information and concepts that belong to the business domain.

**Dependencies:** none.

Think of this layer as the shared vocabulary of the system.

## 2. Application layer

**Project:** `src/AiNativeEnterprise.Application`

The Application layer contains the workflows and AI behavior. It coordinates the Domain objects and infrastructure interfaces, but it does not implement database or external provider details.

| Area | Responsibility |
|---|---|
| `Chat` | Chat conversations, RAG context, history, guardrails, and responses |
| `Agents` | Bounded agent execution and enterprise tool calling |
| `Rag` | Knowledge ingestion, chunking, embedding, indexing, and retrieval |
| `Guardrails` | Input and output safety checks |
| `Abstractions` | Interfaces for AI providers, vector indexes, caches, stores, and usage |
| `Mcp` | Handling MCP JSON-RPC requests |
| `Evaluation` | Running and scoring AI evaluation cases |
| `Observability` | AI traces and metrics |
| `Prompts` | Loading and rendering prompt templates |
| `Configuration` | AI provider and model options |

The main chat workflow is in `src/AiNativeEnterprise.Application/Chat/ChatServices.cs`.

The `ChatService.AskAsync` method performs these steps:

1. Checks the input with guardrails.
2. Redacts sensitive data.
3. Gets or creates a conversation.
4. Loads recent conversation history.
5. Loads the active system prompt.
6. Creates an embedding for the user's message.
7. Searches the vector index for relevant knowledge.
8. Filters and redacts retrieved knowledge.
9. Builds the final prompt.
10. Calls the configured AI chat client.
11. Checks the generated answer.
12. Saves messages and usage information.

### Application interfaces

The Application layer communicates with Infrastructure through interfaces, such as:

- `IChatClient`
- `IEmbeddingClient`
- `IVectorIndex`
- `IConversationStore`
- `IConversationCache`
- `IKnowledgeStore`
- `IPromptStore`
- `IUsageStore`
- `ITicketStore`
- `IEvaluationStore`

These contracts are defined in `src/AiNativeEnterprise.Application/Abstractions/Contracts.cs`.

This pattern is called **dependency inversion**:

- The Application layer defines what it needs.
- The Infrastructure layer provides implementations.
- The Application workflow does not need to know whether SQLite or SQL Server is used, or whether the model provider is OpenAI or Ollama.

## 3. Infrastructure layer

**Project:** `src/AiNativeEnterprise.Infrastructure`

The Infrastructure layer contains implementations and external integrations.

Examples include:

- Entity Framework database access
- SQLite and SQL Server persistence
- OpenAI-compatible model clients
- Extractive chat behavior
- Hash-based embeddings
- In-memory vector search
- Qdrant vector search
- Redis conversation caching
- In-memory conversation caching
- HTTP clients
- OpenTelemetry exporters

The registrations are defined in `src/AiNativeEnterprise.Infrastructure/DependencyInjection.cs`.

Examples of interface implementations include:

```text
IChatClient        -> OpenAiCompatibleClient
IChatClient        -> ExtractiveChatClient
IEmbeddingClient   -> OpenAiCompatibleClient
IEmbeddingClient   -> HashEmbeddingClient
IVectorIndex       -> InMemoryVectorIndex
IVectorIndex       -> QdrantVectorIndex
IConversationStore -> EnterpriseStore
IKnowledgeStore    -> EnterpriseStore
IPromptStore       -> EnterpriseStore
IUsageStore        -> EnterpriseStore
```

**Responsibility:** connect the application to databases, caches, vector stores, AI providers, and other external services.

## 4. API layer

**Project:** `src/AiNativeEnterprise.Api`

The API layer is the HTTP entry point for the solution.

It contains:

- ASP.NET Core controllers
- Authentication and authorization
- Swagger configuration
- Health checks
- API exception handling
- Dependency registration
- Startup configuration

Application startup is in `src/AiNativeEnterprise.Api/Program.cs`.

During startup, the API registers both the application and infrastructure services:

```csharp
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
```

Controllers are deliberately thin. They:

1. Read HTTP request data.
2. Validate the request.
3. Convert authentication claims into a `UserContext`.
4. Call the appropriate Application service.
5. Return the result to the caller.

## Communication between layers

For a chat request:

```text
Angular
  -> ChatController
  -> ChatService
  -> Guardrails
  -> Embedding client
  -> Vector index
  -> Prompt store
  -> AI chat client
  -> Conversation and usage stores
  -> HTTP response
  -> Angular
```

In more detail:

1. Angular sends `POST /api/chat`.
2. `ChatController` validates the request and user roles.
3. `ChatController` calls `ChatService.AskAsync`.
4. `ChatService` works through application-level interfaces.
5. Infrastructure implementations access databases, vector stores, caches, and AI services.
6. `ChatService` creates a `ChatResponse`.
7. The API serializes the response as JSON and sends it to Angular.

The API does not contain the main AI business workflow. The Application layer owns the workflow. Infrastructure does not decide application behavior. The Domain layer contains shared entities.

## Dependency injection

Dependency injection connects interfaces to implementations at runtime.

```text
API startup
  -> Register Application services
  -> Register Infrastructure services
  -> ASP.NET Core creates requested services
```

For example, when `ChatService` requests an `IChatClient`, the dependency container provides the configured implementation. This may be `OpenAiCompatibleClient`, `ExtractiveChatClient`, or another implementation registered by Infrastructure.

This makes it possible to change providers or storage technologies without changing the controller or the main chat workflow.

## Tests

**Location:** `tests/AiNativeEnterprise.UnitTests`

The tests verify core behavior, model clients, and Qdrant/in-memory vector behavior.

Run the complete test suite with:

```shell
dotnet test AiNativeEnterprise.slnx
```
