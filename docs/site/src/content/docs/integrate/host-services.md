---
title: Use Beacon's services from your host
description: "The Beacon services your own .NET code may call in-process: LLM calls, project knowledge, document import, prompt fencing and the run-as scope. What each needs from its scope, and which of them check project access (most do not)."
---

Your host runs in the same process as Beacon, so your own endpoints and jobs can inject Beacon's services: make an LLM call through Beacon's queue, retrieve a project's documentation for a prompt, or write documents into a project. This page lists the types that are supported for that, and what each one does **not** do for you.

:::danger[Call IProjectAccessEvaluator first: a projectId is trusted, not checked]
`IKnowledgeGraphService` and `IImportedDocumentWriter` never ask who the caller is. Whatever `projectId` you pass, they read or write that project, in any scope. This is by design: Beacon's REST API and MCP tools check access **before** they call them, and your code must do the same with `IProjectAccessEvaluator`. See [Check access first](#check-access-first).

An import through `IImportedDocumentWriter` is recorded in the security audit trail, which shows who wrote and never refuses anyone: see [Importing documents](#importing-documents).
:::

## What you may call

| Type | Package, namespace | Lifetime | Checks project access? |
|---|---|---|---|
| [`ILlmProvider`](#llm-calls) | `Moberg.Beacon.AI`, `Beacon.AI.Services.LlmProviders` | Singleton | No. It takes no project and does not look at the caller |
| [`IKnowledgeGraphService`](#project-knowledge) | `Moberg.Beacon.AI`, `Beacon.AI.Services.Knowledge` | Transient | **No. It returns the data of any `projectId` it is given** |
| [`IImportedDocumentWriter`](#importing-documents) | `Moberg.Beacon.Core`, `Beacon.Core.HostDocs` | Transient | **No. It writes to, and archives in, any `projectId` it is given** |
| [`PromptData`](#prompt-context) | `Moberg.Beacon.AI`, `Beacon.AI.Services` | Static | Not applicable: it only formats text |
| [`IRunAsScope`](#who-the-scope-acts-as) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | No. It sets who the scope acts as and **trusts the user id you name** |
| [`ISystemWorkScope`](#who-the-scope-acts-as) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | No. A marked scope has access to every project |
| [`IProjectAccessEvaluator`](#check-access-first) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | **Yes. This is the check** |

`AddBeaconServices` registers the Core types and `AddBeaconAI` the AI ones. Resolve the scoped ones from the request's or the job's scope, never from the root provider.

A test in Beacon's repository (`HostServiceSurfaceTests`) pins these types and the members listed on this page as public, with their signatures, so changing one is a deliberate step and not an accident. Members can still be added. Anything else in Beacon that happens to be `public` is not covered: see [Not supported in-process](#not-supported-in-process).

## Rules your code keeps

1. **Every model call goes through the queue.** Inject `ILlmProvider`, which does that for you. Never call a provider's HTTP API or SDK with Beacon's credentials.
2. **Retrieval always takes a `projectId` you have authorized.** Never pass on an id from a request body, a route or a model's answer without the check below.
3. **Stored text enters a prompt only as data**, through `PromptData`. Never put it into the system prompt.
4. **No question, SQL, prompt, answer, row or token in your logs.** Log ids and counts.

## Check access first

```csharp
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Authorization;
using Beacon.Core.HostDocs;

public sealed class ProjectDocs(IProjectAccessEvaluator projectAccess, IKnowledgeGraphService knowledge)
{
    public async Task<IReadOnlyList<DocChunkHit>?> FindAsync(int projectId, string question, CancellationToken cancellationToken)
    {
        var access = await projectAccess.GetScopeAsync(cancellationToken);
        if (!access.Allows(projectId, ProjectAction.Read))
        {
            return null;   // answer 404: do not tell the caller that the project exists
        }

        // Project: this caller may read the whole project
        return await knowledge.GetRelevantDocChunksAsync(projectId, question, DocumentAudienceScope.Project, topK: 5, cancellationToken);
    }
}
```

| Before you call | Ask for |
|---|---|
| Any `IKnowledgeGraphService` read | `ProjectAction.Read` |
| `GetSmartContextForAskAsync` with `liveValueProbes: true`, or a model call on a project's behalf | `ProjectAction.Query` |
| `IImportedDocumentWriter.WriteAsync` for a signed-in person | `ProjectAction.Curate` (a project admin or an Admin, in an interactive session only) |

- An Admin and a system scope are allowed **any** id, also one that does not exist. The evaluator does not tell you whether the project is there.
- The answer is read once per scope. In a long-running job, use a new scope for each unit of work.
- Pass on the `projectId` you checked, not one you read again from the input.
- For readers outside the project, such as visitors of your website, the check has no yes to give. Serve them only the documents opened to them: see [State the audience](#state-the-audience).

## Who the scope acts as

`IProjectAccessEvaluator` works out the caller from the DI scope. The services that read and write project data do not look at it.

| Scope | Acts as | Project access |
|---|---|---|
| Inside an HTTP request | The request's `HttpContext.User` | What that person or key has |
| No request, `IRunAsScope.RunAs(userId)` called | That user, with the access they have now | What they have, never `Curate` or `ManageMembers` (an Admin: everything) |
| No request, `ISystemWorkScope.MarkAsSystemWork()` called | The system | **Everything** |
| No request, neither called | Nobody | None. Beacon logs a warning, at most once a minute |

**In a request.** `HttpContext.User` counts when `Beacon.Api` or `Beacon.MCP` is registered, or your own [`IBeaconRequestPrincipal`](/integrate/extending/#replaceable-services); with Core alone no request is ever seen. Beacon's cookie and API keys do not authenticate your own routes, so there the caller is the user **your** authentication set. Beacon finds its user by matching the `NameIdentifier` claim with the user's external id. With user management on, a caller without a stored Beacon user gets nothing. Neither `RunAs` nor `MarkAsSystemWork` changes a request's caller.

**For a user, off a request.** Call `RunAs` first in the job's scope:

```csharp
using Beacon.Core.Authorization;

await using var scope = scopeFactory.CreateAsyncScope();
scope.ServiceProvider.GetRequiredService<IRunAsScope>().RunAs(ownerUserId);   // the user's Users.ExternalId

var projectAccess = scope.ServiceProvider.GetRequiredService<IProjectAccessEvaluator>();
var access = await projectAccess.GetScopeAsync(cancellationToken);
```

- `RunAs(string? ownerUserId)` checks nothing about the id: not that the user exists, and not that your code may act for them. Take it from a record you stored, never from input.
- It limits only code that asks the evaluator. In a scope that runs as a user without access, `IKnowledgeGraphService` still returns any project.
- An unknown, disabled or archived user gets no project. `null` (no owner) reaches no project either, only the data sources open to everyone. **With user management off, an id without a stored Beacon user acts as the system**, because there is no user to look up; Beacon logs that.
- It throws `InvalidOperationException` inside a request, on a second call, and after something in the scope has already resolved the caller, as the evaluator does.
- It takes precedence over a system mark. `IsSet` and `OwnerUserId` tell what was set.

**As the system.** `MarkAsSystemWork()` is for work no person asked for (`IsSystemWork` tells whether it was called). It removes every project limit, so do not use it for work done on someone's behalf. See [The system-work rule](/integrate/background-jobs/#the-system-work-rule).

## LLM calls

Inject `ILlmProvider`. The injected provider already goes through Beacon's [request queue](/integrate/ai/#the-request-queue), with its concurrency limit, rate limits and retries, and follows the provider chosen in Admin settings.

```csharp
using Beacon.AI.Services;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Data.Enums;

var response = await llm.CompleteAsync(
    new LlmRequest
    {
        SystemPrompt = "Answer from the documentation only. " + PromptData.Rule,
        Messages = [new ChatMessage(ConversationRole.User, prompt)],
        MaxTokens = 800,
        Priority = LlmRequestPriority.Interactive   // Background for a job
    },
    cancellationToken);
```

| Member | What it does |
|---|---|
| `ILlmProvider.CompleteAsync(request, cancellationToken)` | One completion, queued. Returns an `LlmResponse` (`Content`, `InputTokens`, `OutputTokens`, `Model`, `Cost`, `Truncated`) |
| `ILlmProvider.CountTokensAsync(text, cancellationToken)` | A local estimate, about four characters to a token. Not queued: no call is made |

- **Scope:** none needed. It works the same in a request, a job or an unmarked scope.
- **Access:** none checked. Beacon does not record who made the call or inspect the prompt. Whoever reaches your endpoint spends your model budget, so authorize and rate-limit it yourself.
- **Failures:** `InvalidOperationException` when no provider is configured, `LlmQueueSaturatedException` when the queue is full or the wait was too long, `LlmTransientException` after the last retry, otherwise `AiServiceException` or `HttpRequestException`.
- **Row data:** Beacon logs its own prompts that carry values read from a data source. A prompt you send is not logged, and `Beacon:Mcp:ForbidRowDataToLlm` does not inspect it: see [Keep row data out of a prompt](#keep-row-data-out-of-a-prompt).

## Project knowledge

`IKnowledgeGraphService` reads what Beacon knows about a project: catalog metadata, documentation, glossary and learned patterns.

**It does not check access.** It reads no caller, no run-as user and no system mark, and gives the same answer in every scope, an unmarked one included. A host that passes a `projectId` gets that project's data. What it does enforce is the project's boundary: only data of that project, and only data sources linked to it that are neither disabled nor migration targets.

| Member | Returns | When the project does not link the data source |
|---|---|---|
| `GetRelevantDocChunksAsync(projectId, question, audience, topK)` | The documentation chunks nearest to the question (`DocChunkHit`), of the documents that audience may read | Takes no data source |
| `SearchProjectAsync(query, projectId, audience, maxResults)` | Matches across the project; for an audience narrower than `Project`, imported documents only | Takes no data source |
| `SearchAsync(query, projectId, dataSourceId, maxResults)` | Matching tables and columns | Empty |
| `GetProjectDataSourcesAsync(projectId)` | An overview per linked data source | Takes no data source |
| `GetProjectContextForLlmAsync(projectId)` | The project as prompt text | Takes no data source; throws for an unknown project |
| `GetContextForLlmAsync(dataSourceId, projectId, schemaName, tableName)` | A data source or a table as prompt text | Throws |
| `GetTablesContextAsync(dataSourceId, projectId, tableNames)` | The named tables as prompt text | Throws |
| `GetSmartContextForAskAsync(dataSourceId, projectId, question, liveValueProbes)` | The grounding `ask` uses | Throws |
| `GetDataSourceKnowledgeAsync(dataSourceId, projectId)` | One data source's overview | Throws |
| `GetTableKnowledgeAsync(dataSourceId, projectId, schemaName, tableName)` | One table's knowledge | Throws |
| `GetLineageAsync(dataSourceId, projectId, schemaName, tableName)` | One table's lineage | Throws |
| `GetSchemaCatalogAsync(dataSourceId, projectId)` | Table names and their columns | Empty |
| `GetRelevantPatternsAsync(dataSourceId, projectId, tableNames, question, maxPatterns, budgetChars)` | Learned patterns stored for that project and data source | The link is not checked: patterns stored earlier are still returned |

Each takes an optional `CancellationToken`. "Throws" is an `InvalidOperationException` saying the data source or project was not found.

- **An empty list from `GetRelevantDocChunksAsync` has many causes:** no [embedder](/integrate/ai/) is registered, semantic retrieval is off, nothing is indexed, the project does not exist, or retrieval failed (logged). Fall back to `SearchProjectAsync` **with the same audience**, which also matches keywords.
- **`liveValueProbes: true` runs read-only SQL on the data source.** The service does not check that the caller may query it. Pass `true` only after `ProjectAction.Query` was allowed.
- **The nearest chunks are returned however weak they are.** If you want relevant ones only, set a threshold on `Score`. What counts as strong depends on the embedding model.
- Do not count on the returned text being fenced. Wrap it with `PromptData` before you send it to a model.

### State the audience

Imported documents have an [audience](/mcp/confluence/#audience): `Project` (the default), `SignedIn` or `Public`. `GetRelevantDocChunksAsync` and `SearchProjectAsync` take the audience you serve as a `DocumentAudienceScope` (`Beacon.Core.HostDocs`). It is part of the search itself, and the service **trusts it** as it trusts the `projectId`.

| Pass | When | What can be found |
|---|---|---|
| `DocumentAudienceScope.Project` | The evaluator allowed `ProjectAction.Read` | Everything in the project |
| `DocumentAudienceScope.SignedIn` | Your application has signed the user in | Imported documents for signed-in users, and public ones |
| `DocumentAudienceScope.Public` | Anyone else | Public imported documents |

- **Only ever narrow.** When you work out the audience yourself, start from the widest one the caller may have and never go past it. For an audience named in a request, check `highest.Allows(requested)` and refuse when it is false; then pass `DocumentAudienceScope.Of(requested)`.
- **For readers outside the project, take the `projectId` from your configuration**, never from the request.
- **When a narrower audience finds nothing, answer that nothing was found.** Do not fill it from generated documentation or from another member of this service. The others take no audience, so call them only for a caller who may read the project.
- Do not ask Beacon's `IDocumentAudienceResolver` on your own routes. It knows the limits of Beacon's API keys and MCP callers and answers `Project` for everyone else, a signed-out visitor included. If you replace it, your answer can narrow what a credential is served, never widen it: Beacon refuses the request.

### What a chunk tells you

These properties of `DocChunkHit` are pinned. Of the other return types, only the type is.

| Property | Meaning |
|---|---|
| `ChunkText`, `ContextualBlurb`, `ChunkId` | The text, an optional sentence that places it in its document, and the chunk's id |
| `FromSection`, `SectionType`, `SectionTitle` | Set for generated documentation: the section it was cut from |
| `FromImportedDocument`, `DocumentTitle`, `DocumentPath`, `SourceKey` | Set for an imported document |
| `SourceLink` | The `https` link to the document's page, or `null` when it has none that is safe to show |
| `Score` | Cosine similarity to the question, at most 1, or `null` when it could not be computed |
| `MatchedBy` | `DocChunkMatch.Vector`, or `Both` when a search term also occurs in the text, title or path |
| `MayListValues` | The text may list values read from your data: see below |

### Keep row data out of a prompt

Generated documentation can list values Beacon found in the data. `Beacon:Mcp:ForbidRowDataToLlm` keeps those sections out of **Beacon's** prompts. It does not filter what `GetRelevantDocChunksAsync` and `SearchProjectAsync` return to you, so under that lock your code leaves them out:

- **Chunks:** drop every `DocChunkHit` whose `MayListValues` is true. An imported document's chunk passes: Beacon does not read its text from a data source, and does not check what its author wrote in it.
- **Search results:** `SearchResult` has no such public property. Drop the results of type `documentation`.
- **The whole documentation:** `IProjectDocumentationService.ExportLatestWithoutListedValuesAsync(projectId)` is the only export made for this lock. `ExportLatestToMarkdownAsync` is not, also when you leave sections out: it appends learned patterns, which can hold values. The service checks no access and takes no audience, so call it only after `ProjectAction.Read` was allowed. It is not among the pinned types.

## Prompt context

Documentation, descriptions and stored examples are written by people and imported from other systems. `PromptData` marks them as data, so that text inside them is not taken for an instruction.

```csharp
var documentation = string.Join(
    "\n\n",
    chunks
        .Where(x => !x.MayListValues)   // needed under Beacon:Mcp:ForbidRowDataToLlm
        .Select(x => x.ContextualBlurb == null ? x.ChunkText : x.ContextualBlurb + "\n" + x.ChunkText));

var prompt = PromptData.Fence("project documentation", documentation)
    + "\n\nQuestion: " + PromptData.Neutralise(question);
```

| Member | Use |
|---|---|
| `PromptData.Rule` | State it once per prompt, in the system prompt |
| `PromptData.Fence(label, content)` | A labelled data block. The label is lowercase words, otherwise `ArgumentException` |
| `PromptData.OneLine(text)` | A name, title, path or source key inside one line of a block |
| `PromptData.Neutralise(text)` | The request's own text, such as the question, outside a block |

It needs no scope and reads nothing. It lowers the risk of prompt injection and does not remove it: treat the model's answer as untrusted too.

## Importing documents

For Markdown that ships with your application, use [`ExposeDocs`](/mcp/host-docs/). Use `IImportedDocumentWriter` when the documents come from somewhere else, such as your own database.

```csharp
using Beacon.Core.HostDocs;

var documents = articles
    .Select(x => new ImportedDocumentInput(x.Slug, x.Title, x.Markdown, FrontmatterJson: null))
    .ToList();

var result = await writer.WriteAsync(
    projectId,
    [new ImportedDocumentSet("acme-help-center", documents, ImportedDocumentRemoval.PartialSet)],
    cancellationToken);
```

`WriteAsync(projectId, sets, cancellationToken)` adds and updates the documents, makes them searchable and returns counts (`Added`, `Updated`, `Unchanged`, `Removed`, `ChunksWritten`).

**It does not check access**: a host that passes a `projectId` writes into that project, in any scope.

**Every write that changes something is recorded** as one `knowledge_sources.documents_imported` event in the [security audit trail](/security/audit-trail/), saved in the same transaction as the documents. It holds the project's id, the counts `sets`, `added`, `updated`, `unchanged`, `removed` and `overChunkLimit`, `knowledgeSourceIds`, and `fromExposeDocs` (whether the write was the `ExposeDocs` sync). It never holds a source key, path, title or text. The event names the caller of [the scope](#who-the-scope-acts-as):

- In a request it is the signed-in person. In a job, call `RunAs` or `MarkAsSystemWork` first, or the event names nobody and Beacon logs a warning.
- The write resolves the scope's caller, so `RunAs` after it throws.
- Resolve the writer from a scope: the audit recorder it uses is scoped, so a singleton cannot take the writer in its constructor.

- **`CompleteSet` archives.** Every document under the source key that you did not list is archived; an empty complete set archives them all. `PartialSet` archives only the paths in `RemovePaths`.
- **Use a source key of your own**, at most 300 characters. Keys that start with `docs:dir:` or `docs:res:` (in any case) belong to `ExposeDocs`: a write under one throws `ArgumentException`. The `ExposeDocs` sync touches only those keys, so your documents may be in the same project. Keys that start with `confluence:`, `website:`, `push:`, `qa:` or `upload:` belong to [knowledge sources](/mcp/confluence/).
- **`HostAudience` says who a document is for**, `DocumentAudience.Project` unless you set it: `new ImportedDocumentInput(…) { HostAudience = DocumentAudience.Public }`. Set it on every write: one that leaves it out makes the document `Project` again.
- The content becomes readable to everyone who can read the project, AI clients included, and to the readers its audience adds. Nothing is masked and the content size is not limited, so do not import secrets or personal data.
- It saves in its own unit of work, not in your `DbContext`'s transaction. An invalid set throws `ArgumentException`. The project is not looked up first: an unknown id fails on the database's foreign key.
- `IndexingPending` means the documents are saved and found by keyword, and a background job embeds them (on a host whose scheduler [indexes in the background](/integrate/background-jobs/#the-contract)). With `ReindexFailed` too, embedding failed and the recurring re-index will do it.

## Not supported in-process

These are left out on purpose. Some are `public` because Beacon's own packages share them; they can change in any release.

| You want to | Why not in-process | Use instead |
|---|---|---|
| Run a saved query | `ISavedQueryRunner` is internal. `ISavedQueryToolExecutor` is public and re-checks the caller's `Run` access, but it trusts that the definition it is given is approved, and it writes no MCP audit row. It is planned to become internal ([issue #361](https://github.com/moberghr/beacon/issues/361)) | [Saved query tools](/mcp/saved-query-tools/) over MCP, or [embedding](/integrate/embedding/) |
| Run your own SQL on a data source | The checks (read-only, row cap, masking, audit) are separate steps around the data-source providers; calling a provider directly skips them | The `query` tool over MCP |
| Ask a question in natural language | The access check, budgets, masking and audit of `ask` are in the MCP layer around the pipeline | The `ask` tool over MCP |
| Read or write `BeaconContext` yourself | The schema is Beacon's own, and nothing filters by project for you | The services above, or the REST API under `/beacon/api` |
| Change the LLM configuration (`LlmProviderManager`) | It skips the Admin check, the approval and the settings history | Admin settings, or `Beacon:LLM` |

`IJobService`, which your job runner calls, is supported and described under [Background jobs](/integrate/background-jobs/). Interfaces you **implement** are listed under [Extending Beacon](/integrate/extending/#replaceable-services).
