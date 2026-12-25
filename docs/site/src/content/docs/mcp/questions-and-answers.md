---
title: Questions and Answers
description: Write short questions and answers for a Beacon project so MCP agents can find and read them. Covers turning the feature on, who may write, limits, disabling and removing, the routes and the security rules.
---

Some knowledge fits no document: what a term means here, which table to trust, why a figure looks odd in December. A
project's curators can write it down as **questions and answers**. MCP agents find a pair with `search` and read it with
`get_documentation`, next to the project's [host docs](/mcp/host-docs/), [Confluence pages](/mcp/confluence/) and
[pushed documents](/mcp/push-api/).

## Turn it on

The feature is off by default and is a [deployment lock](/security/deployment-locks/#questions-and-answers-beaconknowledgesourcesquestionanswersenabled-default-false),
separate from the locks for Confluence and push sources.

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "QuestionAnswers": {
        "Enabled": true
      }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:QuestionAnswers:Enabled` | `false` | Maps the routes. While off, nobody can add, change or delete a pair, an Admin included. |
| `Beacon:KnowledgeSources:QuestionAnswers:MaxAnswerLength` | `8000` | The longest answer, in characters. At most 100000. |
| `Beacon:KnowledgeSources:QuestionAnswers:MaxPairsPerProject` | `1000` | The most pairs one project holds. At most 10000. |

## Write a pair

Open the project's **Knowledge** tab and select **Add question**.

| Field | Rule |
|---|---|
| Question | 1 to 500 characters on one line. |
| Answer | Markdown. Required, up to `MaxAnswerLength`. An answer that makes more search chunks than [`MaxChunksPerDocument`](/mcp/push-api/#turn-it-on) allows, or chunks that are too large together, is refused. |
| Link | Optional. An `https` URL to where the answer comes from. Agents get it as the source. |

A change reaches agents as soon as it is saved. Do not write secrets or personal data: every reader of the project, and
every agent connected to it, can read the pairs.

Writing needs **Curate** in the project: a ProjectAdmin of the project, or an Admin. It does not need the DataSourceAdmin
permission. API keys cannot write pairs. Everyone who can read the project can read them.

## Audience

The pairs are for callers who can read the project. A DataSourceAdmin can open the source that holds them, all pairs
together, to signed-in users or to everyone: see [Audience](/mcp/confluence/#audience).

## Delete, disable or remove

- **Delete** a pair and agents and search no longer get it. Its question, answer and link are wiped from Beacon's database
  in the same step. This cannot be undone.
- Neither deleting a pair nor removing the source changes the [MCP audit](/security/data-retention/#purges-that-are-not-retention-targets).
  While the project retains query content, it can hold a question an agent used to select a pair, until the audit's own
  retention deletes the row (by default never).
- The first pair creates a knowledge source named **Questions and answers**, one per project. A DataSourceAdmin with
  Curate can **disable** it in the list of knowledge sources: its pairs are then not listed, not given to agents and
  cannot be changed until it is enabled again.
- **Remove** the source to delete every pair and wipe its text. This cannot be undone. The next
  pair creates a new source.

Disable or remove the source before you turn the feature off: its pairs stay available to agents otherwise.

Remove it also [before you go back to an earlier Beacon version](/mcp/push-api/#before-you-go-back-to-an-earlier-version).

## Routes

| Route | Use |
|---|---|
| `GET /beacon/api/projects/{projectId}/question-answers` | List the pairs, a page at a time. `search` matches question and answer. |
| `POST /beacon/api/projects/{projectId}/question-answers` | Add a pair: `question`, `answer` and optionally `link`. |
| `PUT /beacon/api/projects/{projectId}/question-answers/{documentId}` | Replace a pair. |
| `DELETE /beacon/api/projects/{projectId}/question-answers/{documentId}` | Delete a pair. |

A write answers `400` when a field breaks a rule or the project holds too many pairs, `403` without Curate, `404` when
there is no such pair, and `409` while the source is disabled.

## Security notes

- **The text is data.** Agents get a pair like any other knowledge source document: titles and snippets as single lines, a
  whole pair only inside one marked data block.
- **Audit.** Each change writes one event with ids only, never a question, answer or link:
  `knowledge_sources.pair_created`, `knowledge_sources.pair_updated` and `knowledge_sources.pair_deleted`, each with
  `documentId`. Saving a pair unchanged records nothing. The first pair also records `knowledge_sources.source_created`, in the
  same transaction as the pair: a first pair that is refused or not saved leaves no source and no event.
- **Source keys are reserved.** Pairs are stored under `qa:{sourceId}`, a prefix a host application cannot use for its own
  documents.

## Related pages

- [Document Push API](/mcp/push-api/): documents another system writes into a project.
- [Document Uploads](/mcp/document-uploads/): Markdown and Word files uploaded in Beacon.
- [Confluence Knowledge Sources](/mcp/confluence/): pages Beacon reads from Confluence Cloud.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/#knowledge-sources).
