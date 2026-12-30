---
title: Questions and Answers
description: Write short questions and answers for a Beacon project so MCP agents can find and read them. Covers turning the feature on, who may write, limits, reported gaps and suggested answers, disabling and removing, the routes and the security rules.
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

## Report a gap or suggest an answer

A person or an application whose question found no good match can **report the gap**, and anyone who knows an answer can
**suggest a pair**. Agents get neither: each waits in the project until a curator accepts it. The feature has a lock of its
own, off by default, and needs the one above:

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "QuestionAnswers": { "Enabled": true },
      "Suggestions": { "Enabled": true }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:Suggestions:Enabled` | `false` | Maps the routes and turns the service on. Startup fails while `QuestionAnswers:Enabled` is off. |
| `Beacon:KnowledgeSources:Suggestions:MaxWaitingPerProject` | `500` | The most gaps and suggested pairs waiting in one project. At most 2000. |
| `Beacon:KnowledgeSources:Suggestions:MaxPerMinute` | `30` | The most submissions one caller may send in a minute, both kinds together. At most 1000. Counted by each Beacon instance on its own. |

### Send one

Everyone who can read the project may send one, a Viewer included. An API key needs the Execute scope. A caller limited to
[imported documents](/mcp/confluence/#audience) is refused.

```bash
curl -X POST "https://beacon.example.com/beacon/api/projects/5/knowledge-gaps" \
  -H "Authorization: Bearer $BEACON_API_KEY" -H "Content-Type: application/json" \
  -d '{ "question": "How do I export an invoice?" }'
```

A suggested pair goes to `/knowledge-suggestions` with `question`, `answer` and optionally `link`, under the rules of
[a pair](#write-a-pair). Both answer `204` without a body, so the sender learns nothing about what others sent. Beacon never
reports a gap on its own: the application that saw no good match does.

Code in the host application can call `IKnowledgeSuggestionService` instead (`ReportGapAsync`, `SuggestAsync`). The service
applies the lock, the limits and the input rules, but **does not check project access**: call it only for a project your code
has already allowed. Outside a request, all calls share one per-minute limit.

### Similar gaps are one row

A reported question similar to a gap that already waits raises its count instead of adding a row, and the first wording
stays. Beacon compares the words, not the meaning: case, accents, word order, a plural "s" and common English words do not
matter, and a number must be the same. "How do I export an invoice?" and "export invoices" are one gap; "cancel an order" and
"stop a purchase" are two. Suggested pairs are never grouped.

### Review

The project's curators see **Waiting for review** in the **Knowledge** tab, the most reported first. Nobody else sees the
text.

- **Accept** saves the question, answer and link in the form as a pair, and removes the row in the same transaction. A gap
  needs an answer first.
- **Save for later** keeps your edit waiting. The first wording is replaced, and later reports are compared with yours.
- **Dismiss** deletes the row. A later report of the same question starts again at one.

Check the text before you accept it: anyone who reads the project may have written it, and agents read an accepted answer as
written. The list shows it as plain text, and a suggested link is not clickable.

### How long the text is kept

A row waits until a curator decides, or until [data retention](/security/data-retention/) removes it (target
`knowledge-suggestions`; by default never). `ContentDays` empties an older row's text, and the row then leaves the list.
While the project's content lock is on (`RetainQueryContent` off, or `Beacon:Mcp:ForceNoContentRetention`), nothing can be
sent or edited (`409`). Rows that were already waiting stay, and can still be accepted or dismissed.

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

While `Suggestions:Enabled` is on:

| Route | Use |
|---|---|
| `POST /beacon/api/projects/{projectId}/knowledge-gaps` | Report a gap: `question`. |
| `POST /beacon/api/projects/{projectId}/knowledge-suggestions` | Suggest a pair: `question`, `answer` and optionally `link`. |
| `GET /beacon/api/projects/{projectId}/knowledge-suggestions` | List what waits, a page at a time. `kind` is `1` for gaps, `2` for pairs. Needs Curate, as do the next three. |
| `PUT /beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}` | Edit one. It keeps waiting. |
| `POST /beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}/accept` | Make a pair of the `question`, `answer` and `link` sent. |
| `DELETE /beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}` | Dismiss one. |

Sending one also answers `409` when the project's review list is full or its content lock is on, and `429` over the
per-minute limit.

A write answers `400` when a field breaks a rule or the project holds too many pairs, `403` without Curate, `404` when
there is no such pair, and `409` while the source is disabled.

## Security notes

- **The text is data.** Agents get a pair like any other knowledge source document: titles and snippets as single lines, a
  whole pair only inside one marked data block.
- **Audit.** Each change writes one event with ids only, never a question, answer or link:
  `knowledge_sources.pair_created`, `knowledge_sources.pair_updated` and `knowledge_sources.pair_deleted`, each with
  `documentId`. Saving a pair unchanged records nothing. The first pair also records `knowledge_sources.source_created`, in the
  same transaction as the pair: a first pair that is refused or not saved leaves no source and no event.
- **Suggestions.** Submitted text is untrusted and may hold personal data. It is shown to the project's curators only, and no
  MCP tool, search or prompt reads it. The events hold ids and counts only: `knowledge_sources.gap_reported` and
  `knowledge_sources.suggestion_submitted` (`reportCount`), `knowledge_sources.suggestion_updated`,
  `knowledge_sources.suggestion_accepted` (`documentId`, `reportCount`) and `knowledge_sources.suggestion_dismissed`
  (`reportCount`).
- **Source keys are reserved.** Pairs are stored under `qa:{sourceId}`, a prefix a host application cannot use for its own
  documents.

## Related pages

- [Document Push API](/mcp/push-api/): documents another system writes into a project.
- [Document Uploads](/mcp/document-uploads/): Markdown and Word files uploaded in Beacon.
- [Confluence Knowledge Sources](/mcp/confluence/): pages Beacon reads from Confluence Cloud.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/#knowledge-sources).
