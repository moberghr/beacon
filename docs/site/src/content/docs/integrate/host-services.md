---
title: Use Beacon's services from your host
description: "The Beacon services your own .NET code may call in-process: LLM calls, project knowledge, document import, prompt fencing, the security audit trail and the run-as scope. What each needs from its scope, and which of them check project access (most do not)."
---

Your host runs in the same process as Beacon, so your own endpoints and jobs can inject Beacon's services: make an LLM call through Beacon's queue, retrieve a project's documentation for a prompt, or write documents into a project. This page lists the types that are supported for that, and what each one does **not** do for you.

:::caution[A projectId is trusted, not checked]
`IKnowledgeGraphService` and `IImportedDocumentWriter` never ask who the caller is. Whatever `projectId` you pass, they read or write that project, in any scope. Beacon's REST API and MCP tools check access **before** they call them; your code must do the same. See [Check access first](#check-access-first).
:::

## What you may call

| Type | Package, namespace | Lifetime | Checks project access? |
|---|---|---|---|
| [`ILlmProvider`](#llm-calls) | `Moberg.Beacon.AI`, `Beacon.AI.Services.LlmProviders` | Singleton | No. It takes no project and does not look at the caller |
| [`LlmRequestQueue`](#llm-calls) | `Moberg.Beacon.AI`, `Beacon.AI.Services.LlmProviders` | Singleton | No, as `ILlmProvider` |
| [`IKnowledgeGraphService`](#project-knowledge) | `Moberg.Beacon.AI`, `Beacon.AI.Services.Knowledge` | Transient | **No. It returns the data of any `projectId` it is given** |
| [`IImportedDocumentWriter`](#importing-documents) | `Moberg.Beacon.Core`, `Beacon.Core.HostDocs` | Transient | **No. It writes to, and archives in, any `projectId` it is given** |
| [`PromptData`](#prompt-context) | `Moberg.Beacon.AI`, `Beacon.AI.Services` | Static | Not applicable: it only formats text |
| [`ISecurityAuditRecorder`](#security-audit-events) | `Moberg.Beacon.Core`, `Beacon.Core.SecurityAudit` | Scoped | No. It returns no data; the project on an event is recorded as you state it |
| [`IRunAsScope`](#who-the-scope-acts-as) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | No. It sets who the scope acts as and **trusts the user id you name** |
| [`ISystemWorkScope`](#who-the-scope-acts-as) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | No. A marked scope has access to every project |
| [`IProjectAccessEvaluator`](#check-access-first) | `Moberg.Beacon.Core`, `Beacon.Core.Authorization` | Scoped | **Yes. This is the check** |

`AddBeaconServices` registers the Core types and `AddBeaconAI` the AI ones. Resolve the scoped ones from the request's or the job's scope, never from the root provider.

A test in Beacon's repository (`HostServiceSurfaceTests`) pins these types and the members listed on this page as public, with their signatures, so changing one is a deliberate step and not an accident. Members can still be added. Anything else in Beacon that happens to be `public` is not covered: see [Not supported in-process](#not-supported-in-process).

## Rules your code keeps

1. **Every model call goes through the queue.** Inject `ILlmProvider`; it already does. Never call a provider's HTTP API or SDK with Beacon's credentials.
2. **Retrieval always takes a `projectId` you have authorized.** Never pass on an id from a request body, a route or a model's answer without the check below.
3. **Stored text enters a prompt only as data**, through `PromptData`. Never put it into the system prompt.
4. **No question, SQL, prompt, answer, row or token in your logs.** Log ids and counts.

## Check access first

```csharp
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Authorization;

public sealed class ProjectDocs(IProjectAccessEvaluator projectAccess, IKnowledgeGraphService knowledge)
{
    public async Task<IReadOnlyList<DocChunkHit>?> FindAsync(int projectId, string question, CancellationToken cancellationToken)
    {
        var access = await projectAccess.GetScopeAsync(cancellationToken);
        if (!access.Allows(projectId, ProjectAction.Read))
        {
            return null;   // answer 404: do not tell the caller that the project exists
        }

        return await knowledge.GetRelevantDocChunksAsync(projectId, question, topK: 5, cancellationToken);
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

## Who the scope acts as

`IProjectAccessEvaluator` and `ISecurityAuditRecorder` work out the caller from the DI scope. The other services on this page do not read it.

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
- It throws `InvalidOperationException` inside a request, on a second call, and after something in the scope has already resolved the caller, which the evaluator and the audit recorder both do.
- It takes precedence over a system mark. `IsSet` and `OwnerUserId` tell what was set.

**As the system.** `MarkAsSystemWork()` is for work no person asked for (`IsSystemWork` tells whether it was called). It removes every project limit, so do not use it for work done on someone's behalf. See [The system-work rule](/integrate/background-jobs/#the-system-work-rule).

## LLM calls

Inject `ILlmProvider`. The registered instance follows the provider chosen in Admin settings and sends every completion through the [request queue](/integrate/ai/#the-request-queue), with its concurrency limit, rate limits and retries.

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
| `LlmRequestQueue.EnqueueRequestAsync(provider, request, cancellationToken)` | Runs a completion of a provider **you built yourself** within Beacon's limits |

- **Scope:** none needed. It works the same in a request, a job or an unmarked scope.
- **Access:** none checked. Beacon does not record who made the call or inspect the prompt. Whoever reaches your endpoint spends your model budget, so authorize and rate-limit it yourself.
- **Failures:** `InvalidOperationException` when no provider is configured, `LlmQueueSaturatedException` when the queue is full or the wait was too long, `LlmTransientException` after the last retry, otherwise `AiServiceException` or `HttpRequestException`.
- **Row data:** Beacon logs its own prompts that carry values read from a data source. A prompt you send is not logged, and `Beacon:Mcp:ForbidRowDataToLlm` does not inspect it.

:::caution[Do not pass the injected provider to the queue]
`queue.EnqueueRequestAsync(llm, request)` with the injected `ILlmProvider` queues the call twice: the outer call holds a slot while the inner one waits for another, so a low concurrency limit can block both, and retries multiply. Use one or the other. Do not create an `LlmRequestQueue` of your own or call `UpdateLimits` either: a second queue has its own limits, and Admin settings overwrite yours.
:::

## Project knowledge

`IKnowledgeGraphService` reads what Beacon knows about a project: catalog metadata, documentation, glossary and learned patterns.

**It does not check access.** It reads no caller, no run-as user and no system mark, and gives the same answer in every scope, an unmarked one included. A host that passes a `projectId` gets that project's data. What it does enforce is the project's boundary: only data of that project, and only data sources linked to it that are neither disabled nor migration targets.

| Member | Returns | When the project does not link the data source |
|---|---|---|
| `GetRelevantDocChunksAsync(projectId, question, topK)` | The documentation chunks nearest to the question (`DocChunkHit`) | Takes no data source |
| `SearchProjectAsync(query, projectId, maxResults)` | Matches across the project | Takes no data source |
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

- **An empty list from `GetRelevantDocChunksAsync` has many causes:** no [embedder](/integrate/ai/) is registered, semantic retrieval is off, nothing is indexed, the project does not exist, or retrieval failed (logged). Fall back to `SearchProjectAsync`, which also matches keywords.
- **`liveValueProbes: true` runs read-only SQL on the data source.** The service does not check that the caller may query it. Pass `true` only after `ProjectAction.Query` was allowed.
- Do not count on the returned text being fenced. Wrap it with `PromptData` before you send it to a model.

Of the return types, only the properties of `DocChunkHit` (`ChunkText`, `ContextualBlurb`, `ChunkId`, `SectionType`, `FromSection`) are pinned.

## Prompt context

Documentation, descriptions and stored examples are written by people and imported from other systems. `PromptData` marks them as data, so that text inside them is not taken for an instruction.

```csharp
var documentation = string.Join(
    "\n\n",
    chunks.Select(x => x.ContextualBlurb == null ? x.ChunkText : x.ContextualBlurb + "\n" + x.ChunkText));

var prompt = PromptData.Fence("project documentation", documentation)
    + "\n\nQuestion: " + PromptData.Neutralise(question);
```

| Member | Use |
|---|---|
| `PromptData.Rule` | State it once per prompt, in the system prompt |
| `PromptData.Fence(label, content)` | A labelled data block. The label is lowercase words, otherwise `ArgumentException` |
| `PromptData.OneLine(text)` | A name or title inside one line of a block |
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

**It does not check access**, and it needs nothing from the scope: a host that passes a `projectId` writes into that project. It also records **no security audit event**, so keep your own record of who changed what.

- **`CompleteSet` archives.** Every document under the source key that you did not list is archived; an empty complete set archives them all. `PartialSet` archives only the paths in `RemovePaths`.
- **Use a source key of your own**, at most 300 characters, and **not in the project `ExposeDocs` uses**: its sync at startup archives every source key it does not know in that project. The writer reserves no keys, so writing under a key of `ExposeDocs` overwrites its documents. Keys that start with `confluence:` belong to [knowledge sources](/mcp/confluence/).
- The content becomes readable to everyone who can read the project, AI clients included. Nothing is masked and the content size is not limited, so do not import secrets or personal data.
- It saves in its own unit of work, not in your `DbContext`'s transaction. An invalid set throws `ArgumentException`. The project is not looked up first: an unknown id fails on the database's foreign key.
- `ReindexFailed` means the documents are saved and found by keyword, and the recurring re-index will embed them.

## Security audit events

`ISecurityAuditRecorder` writes to Beacon's [security audit trail](/security/audit-trail/). Use it when your host does something Beacon already has an action for, such as signing a user out through your own endpoint.

```csharp
using Beacon.Core.SecurityAudit;

await audit.RecordAsync(
    new SecurityAuditEntry(SecurityAuditActions.SignedOut).On(SecurityAuditResources.User, userId),
    cancellationToken);
```

| Member | Use |
|---|---|
| `RecordAsync(entry, cancellationToken)` | An event on its own. Never throws; an event that cannot be stored is logged instead |
| `RecordRequiredAsync(entry, cancellationToken)` | As above, but throws `SecurityAuditUnavailableException` when `Beacon:Audit:Required` is on and the event cannot be stored |
| `RecordExemptAsync(entry, cancellationToken)` | As `RecordAsync`, for an action that goes ahead even then |
| `StageAsync(context, entry, cancellationToken)` | Adds the event to a `BeaconContext` that is about to be saved |
| `SaveWithEventsAsync(context, events, cancellationToken)`, `SaveWithEventsAsync(context, change, events, cancellationToken)` | Saves a `BeaconContext` and its events in one transaction |
| `CallerHashOf(tenantOrIssuer, subject)` | The keyed hash that names a caller without a Beacon user |

- **Only Beacon's own actions are accepted.** `new SecurityAuditEntry("acme.invoice_approved")` throws `ArgumentException`: the trail is not a general audit log for your application.
- **Actor:** the scope's caller. In a marked scope that is `system`; with `RunAs` it is `system` with the user's id. **In an unmarked scope without a request the event is still written, as `anonymous`**, so mark job scopes first. `entry.By(actor)` names another actor and is believed.
- **Access:** none is checked. `InProject(projectId)` is stored as given.
- `StageAsync` and `SaveWithEventsAsync` take Beacon's context: an event cannot join a transaction of your own `DbContext`.
- Details hold ids, counts, flags and short codes only (`SecurityAuditDetails`); other text is stored as `[withheld]`.

## Not supported in-process

These are left out on purpose. Some are `public` because Beacon's own packages share them; they can change in any release.

| You want to | Why not in-process | Use instead |
|---|---|---|
| Run a saved query | `ISavedQueryRunner` is internal. `ISavedQueryToolExecutor` is public and re-checks the caller's `Run` access, but it trusts that the definition it is given is approved, and it writes no MCP audit row | [Saved query tools](/mcp/saved-query-tools/) over MCP, or [embedding](/integrate/embedding/) |
| Run your own SQL on a data source | The checks (read-only, row cap, masking, audit) are separate steps around the data-source providers; calling a provider directly skips them | The `query` tool over MCP |
| Ask a question in natural language | The access check, budgets, masking and audit of `ask` are in the MCP layer around the pipeline | The `ask` tool over MCP |
| Read or write `BeaconContext` yourself | The schema is Beacon's own, and nothing filters by project for you | The services above, or the REST API under `/beacon/api` |
| Change the LLM configuration (`LlmProviderManager`) | It skips the Admin check, the approval and the settings history | Admin settings, or `Beacon:LLM` |

`IJobService`, which your job runner calls, is supported and described under [Background jobs](/integrate/background-jobs/). Interfaces you **implement** are listed under [Extending Beacon](/integrate/extending/#replaceable-services).
