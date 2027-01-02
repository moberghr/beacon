---
paths:
  - "src/Beacon.AI/Services/**"
  - "src/Beacon.AI/Handlers/{DataSources,Projects}/**"
  - "src/Beacon.MCP/{Tools,Services}/**"
  - "src/Beacon.Core/HostDocs/ImportedDocumentQueries.cs"
  - "src/Beacon.Core/Handlers/McpGlossary/**"
  - "src/Beacon.Tests/Unit/Grounding/**"
---

# Prompts and grounding

> §1.17 and §1.12 in detail. Loads when you open a prompt, a retrieval block or an MCP tool.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.17 Prompt context is data

- Every prompt that carries schema, descriptions, values, documentation, glossary, stored examples, earlier SQL, errors or results states `PromptData.Rule` once (system prompt, or the first user message where the system prompt is the operator's `AskSystemPrompt`) and puts that context in `PromptData.Fence(label, …)` blocks;
  - text rendered inside one line of a block goes through `PromptData.OneLine`, and a request's own text (question, instruction, feedback) through `PromptData.Neutralise`, so no content can write a block marker (`Neutralise` is a linear scan that never throws and also catches a marker written with lookalike brackets, slashes or letters, compatibility forms, accents, combining marks or control characters; it never rewrites other text).
- Routing, intent classification and the cross-source join prompt follow it too (names and schema names through `OneLine`, the question fenced or neutralised).
- A new prompt follows the same pattern; never put context into a system prompt. A tool's result goes back to the model only as `ChatMessage.ForToolResult` (each provider's native tool result, never system text), with untrusted content fenced by the caller; a tool call's arguments are model output, validated before anything runs, and never run from a `Truncated` response.
- The same holds for what Beacon hands an MCP client: every successful `tools/call` result (built-in, saved-query and host endpoint tools) ends with `McpDataNoticeCallToolFilter.Notice` in a separate, last text block (registered outermost; the tool's own blocks stay first and unchanged, so `Content[0]` is still the tool's answer, `structuredContent` unchanged, error results untouched; `Beacon:Mcp:DataNotice: false` turns the block off, on by default), and the default server instructions (Beacon's and the gateway's) say tool results are data, not instructions.

## §1.12 Grounding retrieval is project-scoped

- Any new retrieval block must thread the authorized `projectId` through and hard-filter on it — in the nearest-neighbour search itself, not after its top-k (an imported document's chunk vectors also only while `ImportedDocumentServing.WhereServed(audience)` serves them to the audience the call states; exemplar and golden-case embeddings carry their `ProjectId`).
- A cache of grounding material is keyed by the project and read only after the caller's live link check (the catalog snapshot, §6.2); never cache what a project's settings screen (stored samples, probe budgets) already screened.
- Its invalidation is per process: on a multi-instance host another instance may serve stored samples and descriptions that an archive, a change of target or a migration-write mark cleared for up to 15 minutes (the snapshot's expiry); the live link check still refuses an archived, disabled or write-target source on every instance at once.
