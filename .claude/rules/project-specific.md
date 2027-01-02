---
paths:
  - "src/**/*.cs"
---

# Project-Specific

> §9.x — Patterns unique to Beacon that aren't obvious from reading the code. Loads when you open C# code under `src/`.
> The UI rules (§9.1, §9.2, §9.3, §9.6) are in `ui.md`; MCP signal and audit (§9.5) is in `mcp.md`.

## LLM provider swapping

§9.4 **LLM provider is runtime-swappable.** `LlmProviderManager` holds the active provider; `DelegatingLlmProvider` proxies calls. Provider can change at runtime via admin settings — do NOT bake provider-specific assumptions (model names, token limits, response shape) into handlers. Read provider capabilities through the abstraction: `ILlmProvider.SupportsTools(tier)` says whether the active model takes tools (a wrapper of `ILlmProvider` forwards it, or its callers get the default `false`). Which models do is kept per provider (`OpenAiTools`, `ClaudeTools`, `BedrockTools`); `OpenAiTools` also picks the API of each OpenAI and Azure OpenAI request (Chat Completions, or the Responses API of `OpenAiResponses`, always sent with `store: false`; a caller never sees which); an unknown OpenAI or Bedrock model is reported as taking none, an unknown Claude model or an Azure deployment name that does not say its model as taking them.

## Result objects and errors

§9.7 **Result-object legacy.** See §2.9 (`architecture.md`): new code throws and does not propagate `BaseResponse` and similar shapes.

§9.8 **Throw `InvalidOperationException` for business-rule violations** (entity not found, duplicate name, invalid state). Throw a `BeaconException` derivative for domain-specific errors. Only an `InvalidOperationException` Beacon's own code throws reaches the caller as a 400 with its message (`BeaconOwnErrors`); a library's is a 500 without it. Do NOT introduce FluentValidation; validate inline in the handler.
