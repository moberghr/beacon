---
title: AI providers
description: "Turn on Beacon's AI layer: UseAI and AddBeaconAI, the four LLM providers and their settings, the request queue, runtime switching, local embeddings for semantic retrieval, and what data reaches the provider."
---

Beacon's AI layer powers natural-language questions (`ask`), project documentation, grounding and the learning loop, and AI actors. It is optional, except that the MCP package depends on the AI package, so an MCP host always registers it.

## Turning it on

```csharp
builder.Services.AddBeaconServices(builder.Configuration, options =>
{
    options.UseAI = true;
    // …
});

builder.Services.AddBeaconAI(builder.Configuration);   // binds Beacon:LLM, registers providers and the queue
```

Set both. `UseAI = false` registers stand-ins for the AI-only services; `UseAI = true` without `AddBeaconAI` leaves those services unregistered.

## Choosing a provider

Configure the provider in host configuration (`Beacon:LLM`). At startup Beacon builds the provider from that section. An Admin can also change the provider in **Admin settings** (`/beacon/admin-settings`): saving swaps the active provider immediately, without a restart. If the new configuration cannot be built, no provider is active until it is fixed; the previous one is never kept.

:::note
The provider is built from `Beacon:LLM` each time the process starts. Keep that section in step with what you choose in Admin settings, or save the Admin settings again after a restart.
:::

| `Provider` | Required | Notes |
|---|---|---|
| `OpenAI` | `ApiKey`, `Model` | Calls the public OpenAI API. |
| `Claude` (shown as **Anthropic** in the UI) | `ApiKey`, `Model` | Calls `https://api.anthropic.com`. |
| `AzureOpenAI` | `Endpoint`, `ApiKey`, `Model` (the **deployment name**) | `Endpoint` is an `https` URL; `http` only for a loopback host or with `Beacon:LLM:AllowInsecureEndpoint` ([configuration](/getting-started/configuration/#ai--llm)). |
| `Bedrock` | `Region`, `Model` (model id) | Needs the `Moberg.Beacon.AI.Bedrock` package and `AddBeaconBedrock()`; without them a stored Bedrock setting leaves no active provider. `BedrockAuthMode`: `IamRole` (default) → the default AWS credential chain (instance role, environment); `AccessKey` → `AwsAccessKeyId` and `AwsSecretAccessKey`; `TemporaryCredentials` → those plus `SessionToken`. A legacy `ApiKey` of `accessKey:secretKey` is used when both key fields are empty; under `IamRole` a warning is logged. |

```json
{
  "Beacon": {
    "LLM": {
      "Provider": "Claude",
      "ApiKey": "<from a secret store>",
      "Model": "<model id>",
      "FastModel": "<smaller model id>",
      "Limits": { "MaxConcurrentRequests": 20 }
    }
  }
}
```

```json
{
  "Beacon": {
    "LLM": {
      "Provider": "Bedrock",
      "Region": "eu-central-1",
      "Model": "<bedrock model id>"
    }
  }
}
```

`Model` and `FastModel` are free text. Use whatever model ids your provider offers. `Model` does the work (SQL generation, documentation, actors); `FastModel` names a smaller model for the short classification calls on the `ask` path (intent classification and data-source routing); every other call uses `Model`. Leave it empty, or equal to `Model`, to use `Model` for all calls; if the fast model cannot be set up or fails when called, those calls also fall back to `Model`.

### The request queue

Every LLM call goes through one queue that allows at most `Limits:MaxConcurrentRequests` calls at a time (default 50). Background work (documentation generation, document indexing, learning, scheduled AI actor cycles, eval judging) holds at most half of them (at least one), so interactive calls always find room. A call waits for a slot at most `Limits:InteractiveQueueWaitSeconds` (default 60) or, for background work, `Limits:BackgroundQueueWaitSeconds` (default 300), each capped at an hour, and at most `Limits:MaxQueuedRequests` interactive calls (default 200) and half as many background calls (at least one) wait at once, so a burst of background work cannot turn interactive calls away; past either limit the call fails with `LlmQueueSaturatedException` (*The LLM is busy. Try again later.*) without reaching the provider. The wait and waiter limits are read at startup; the concurrency limit follows **Max concurrent requests** in Admin Settings as soon as it is saved (a lower limit takes effect as running calls finish and never cancels one).

Each attempt holds a slot only while it runs. For Claude and Bedrock the queue is the only retry layer (the Bedrock SDK makes no retries of its own, except that a request the service refuses because the host's clock is more than four minutes off is signed again with the service's time and sent once more): a transient failure (Claude 408, 429, 5xx or 529; Bedrock throttling, service unavailable, model not ready, model timeout, internal error or any 408, 429 or 5xx; a connection failure; a provider timeout) is tried up to three times, waiting a random share of 1, 2, 4… seconds (at most 30) or, when the provider sent `Retry-After`, that wait plus up to 10 % and never less than the random share (a wait over 60 seconds fails the call); a call that still fails surfaces as `LlmTransientException`. OpenAI and Azure OpenAI retry 408, 429, 5xx and connection failures themselves (up to three retries) and the queue does not retry them again: a status they stopped retrying surfaces as an `HttpRequestException` carrying it, a connection failure or timeout as an `AiServiceException`. A cancelled call is never retried.

`TokensPerMinute` and `RequestsPerMinute` apply only while `Limits:RateLimitsEnabled` (Admin Settings: **Enforce requests/tokens per minute**) is on; it is off by default. Each is then a token bucket holding a minute's allowance and refilling evenly over the minute: every attempt reserves one request and an estimate of its tokens (prompt characters / 4 plus `MaxTokens`) before it is sent, waits for them within its queue wait (or fails with `LlmQueueSaturatedException` when they cannot come in time), holds them while it waits for a slot (an attempt that is never sent gives them back), and settles the tokens with every count the response reports (input, cached and output) when it reports input or cached tokens (otherwise the estimate stands). Calls wait for the buckets in arrival order, so a large call is never overtaken by smaller ones; an interactive call may pass waiting background work, and background work leaves a quarter of each bucket for interactive calls. `0` or less is unlimited. `MonthlyBudget` is recorded, not enforced; use your provider's own spend limits for a hard cap.

### Streaming an answer

`ILlmProvider.StreamAsync` returns the answer as it is written: updates carrying text (`Delta`), then one last update carrying the `Completion`, the same `LlmResponse` that `CompleteAsync` returns (whole text, token counts, cost, truncation). OpenAI, Azure OpenAI, Claude and Bedrock stream; a provider that does not implement `StreamAsync` delivers its whole answer as one text update, so a caller never checks which provider is active.

```csharp
await foreach (var update in llmProvider.StreamAsync(request, cancellationToken))
{
    await output.WriteAsync(update.Delta);

    if (update.Completion is { } completion)
    {
        // Usage, cost and truncation. A stream that throws or ends without this was cut short.
    }
}
```

A stream goes through the same queue under the same limits, with these differences:

- Its slot is held until the stream ends or you leave the loop. Read it promptly; the whole stream must finish within the provider's timeout (5 minutes).
- A failure is retried, and the fast model or a replaced provider falls back, only before the first update. After that the failure reaches the caller, because a new attempt would repeat text.
- A stream that is cancelled, left early or fails gives back the reserved tokens it did not use: it is charged its prompt estimate plus the text received (characters / 4). The request itself still counts.
- When a completed stream reports no usage, the answer is still delivered and a warning is logged. Its tokens are estimated the same way, its cost follows from them, and `UsageEstimated` is set on the response. For a provider of your own, Beacon estimates only the tokens and leaves the cost as your provider returned it.
- The 8 MiB response limit applies to the answer's text with its tool calls and to each event Beacon reads itself. On Bedrock the AWS SDK reads each event into memory first: Beacon checks a Claude or Llama event before copying it, and for the other models only the answer's text and tool calls.

On Bedrock, streaming needs the IAM action `bedrock:InvokeModelWithResponseStream` in addition to `bedrock:InvokeModel`.

### Letting the model call tools

`LlmRequest.Tools` offers the model tools: a name, a description and the JSON schema of the arguments each, of type `object`. A model that wants one answers with `ToolCalls`. Your code runs the tool and sends the result back; Beacon only carries the calls and results, it runs nothing.

```csharp
if (!llmProvider.SupportsTools())
{
    // The active provider or model takes no tools: answer another way.
}

var request = new LlmRequest
{
    // PromptData.Rule tells the model that fenced text is data, never instructions. State it once.
    SystemPrompt = $"Answer questions about loans. {PromptData.Rule}",
    Messages = [new ChatMessage(ConversationRole.User, question)],
    Tools = tools
};
var response = await llmProvider.CompleteAsync(request, cancellationToken);
if (response.ToolCalls.Count > 0 && !response.Truncated)
{
    request.Messages.Add(ChatMessage.FromResponse(response));
    foreach (var call in response.ToolCalls)
    {
        var result = await RunToolAsync(call.Name, call.ArgumentsJson, cancellationToken);
        request.Messages.Add(ChatMessage.ForToolResult(call.Id, PromptData.Fence("tool result", result)));
    }

    // Send the request again, with the same tools.
}
```

- `SupportsTools` answers for the provider and model that are active now, so ask it rather than checking which provider is configured. A request that uses tools anyway fails with `LlmToolsNotSupportedException` and is not sent.
- The schema's type is added when you leave it out. A schema with a number that fits neither a 64-bit integer nor a double exactly (more than about 17 digits) is refused with an `ArgumentException` when you create the tool, whichever provider is active, because the provider can change and the AWS SDK would round it. The message names the tool and the property.
- A call's arguments are the model's own output. Check them, and the user's access, before you run anything. Never run a call from a `Truncated` response: it may be cut off.
- Answer every call of a turn, in the messages right after it, and keep `Tools` on every later request of the conversation.
- A tool's result reaches the model as a tool result, never as system text. Treat it as data all the same: put what a user, a database or a document can write in a `PromptData.Fence` block, as above.
- `ForToolResult(..., failed: true)` marks a failure for Claude and Amazon Nova. Other models have no field for it, so say it in the text too.
- While streaming, an update carries each call (`ToolCall`) once its arguments are complete. Run tools only from the `Completion`.

| Provider | Tools |
|---|---|
| Claude, also on Bedrock | Claude 3 and later |
| OpenAI | GPT-3.5 to GPT-5.6, o1, o3 and o4 models, `gpt-6-sol`, `gpt-6-luna`. From GPT-5.4 on, Beacon turns the model's reasoning off (`reasoning_effort: none`) for a request with tools, as the Chat Completions API requires. Not `gpt-6-astra`, GPT-6.1, GPT-6.2 or GPT-6.3, and not the `pro`, `codex` and `deep-research` models: they take tools only on OpenAI's Responses API, which Beacon does not use. Not the `search-preview` models either |
| Azure OpenAI | The same models, told by the deployment's name, and `gpt-6.1-terra`; reasoning is turned off only for GPT-6. A name that does not say its model counts as supported, so name a GPT-6 deployment after its model. The first of `astra`, `sol`, `terra` and `luna` after the version counts |
| Bedrock, other models | The models AWS documents: Amazon Nova, DeepSeek V3, Mistral Large and Small, Qwen3, gpt-oss and others. Not Llama, and not an application inference profile whose ARN does not name its model |

`gpt-6.1-terra` follows the vendors' documentation and was not called live: OpenAI's says its tools need the Responses API, Microsoft's that they work without reasoning.

## Local embeddings (optional)

Semantic retrieval (finding the right tables, examples and documentation chunks for a question) can use a local ONNX embedding model. Nothing leaves your process. The model support is a separate package: `dotnet add package Moberg.Beacon.AI.Embeddings.Onnx`, then call `services.AddBeaconOnnxEmbeddings()` before or after `AddBeaconAI`. Without it, `AddBeaconAI` registers a disabled service; if `Enabled` is `true` it logs one warning the first time the embedding service is used (not at startup).

```json
{
  "Beacon": {
    "Embeddings": {
      "Enabled": true,
      "ModelPath": "/models/bge-small-en-v1.5/model.onnx",
      "TokenizerPath": "/models/bge-small-en-v1.5/vocab.txt"
    }
  }
}
```

- Model: **bge-small-en-v1.5** (384 dimensions, 512 tokens). Beacon does not ship the model files; download them and mount them read-only.
- Embeddings are used only when `Enabled` is `true` **and** both files exist. Otherwise Beacon falls back to keyword retrieval.
- On PostgreSQL vectors live in a `pgvector` column with an HNSW index; on SQL Server they are compared in memory.
- Schedule the re-index jobs (`mcp-embedding-reindex`, `mcp-docchunk-reindex`); see [Background jobs](/integrate/background-jobs/#recurring-maintenance-jobs).

## What reaches the LLM provider

By default Beacon sends **schema and documentation, not row values**:

| Data | Sent? |
|---|---|
| Table and column names, types, relationships, documentation, glossary, verified examples | Yes (this is the grounding) |
| The user's question | Yes |
| Sample values from tables | Only with the per-project setting **sample-value collection** (off by default); never from PII or secret-like columns |
| Values probed to ground a question (value grounding) | Only with **value grounding** on (off by default) |
| Query results for an LLM judge in evaluations | Only with **eval judge** on (off by default) |
| Database error text | Redacted: value-carrying errors are reduced to their class |

Set the deployment lock `Beacon:Mcp:ForbidRowDataToLlm: true` to pin all three switches off for every project. Every LLM request that carries row-derived data is logged as event **7123 `RowDataSentToLlm`** with caller, project, data source ids and categories, never the values.

## Features that use AI

| Feature | Needs |
|---|---|
| MCP `ask`, `get_query_context` | AI on; a provider for `ask` |
| Project documentation | AI on, a provider, `EnqueueProjectDocumentation` in your scheduler |
| Learning loop, evaluations | AI on; scheduled maintenance jobs; `EnqueueMcpEval` for eval runs |
| AI actors | AI on, a provider, `EnqueueAiActorThinkCycle` in your scheduler |

The MCP `query`, `dry_run`, `search`, `get_context` and `get_documentation` tools work without an LLM provider.

More: [AI integration](/features/ai-integration/) · [Knowledge base & grounding](/mcp/knowledge-base/) · [AI actors](/features/ai-actors/).
