---
paths:
  - "src/**/*.cs"
---

# Project-Specific

> §9.x — Patterns unique to Beacon that aren't obvious from reading the code. Loads when you open C# code under `src/`.
> The UI rules (§9.1, §9.2, §9.3, §9.6) are in `ui.md`; MCP signal and audit (§9.5) is in `mcp.md`.

## LLM provider swapping

§9.4 **LLM provider is runtime-swappable.** `LlmProviderManager` holds the active provider; `DelegatingLlmProvider` proxies calls. Provider can change at runtime via admin settings — do NOT bake provider-specific assumptions (model names, token limits, response shape) into handlers. Read provider capabilities through the abstraction.

## Result objects and errors

§9.7 **Result-object legacy.** See §2.9 (`architecture.md`): new code throws and does not propagate `BaseResponse` and similar shapes.

§9.8 **Throw `InvalidOperationException` for business-rule violations** (entity not found, duplicate name, invalid state). Throw a `BeaconException` derivative for domain-specific errors. Only an `InvalidOperationException` Beacon's own code throws reaches the caller as a 400 with its message (`BeaconOwnErrors`); a library's is a 500 without it. Do NOT introduce FluentValidation; validate inline in the handler.
