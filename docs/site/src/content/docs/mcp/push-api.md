---
title: Document Push API
description: Let another system write documents into a Beacon project over HTTP, so MCP agents can find and read them. Covers turning the feature on, creating a push source, choosing the API keys that may write, pushing and deleting documents, limits and the security rules.
---

Some documentation lives in a system Beacon has no import for: a CRM, a wiki of your own, a build that generates
reference pages. With a **push source**, that system writes its documents into a Beacon project over HTTP. MCP agents
then find them with `search`, read them with `get_documentation` and see them listed by `get_context`, next to the
[host docs](/mcp/host-docs/) and [Confluence pages](/mcp/confluence/).

This page is for the operator who turns the feature on, the DataSourceAdmin who creates the source, and the developer
who writes the client.

## Turn it on

The feature is off by default and is a [deployment lock](/security/deployment-locks/#document-push-api-beaconknowledgesourcespushenabled-default-false).
It is separate from the lock for Confluence sources: each works without the other.

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "Push": {
        "Enabled": true
      }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:Push:Enabled` | `false` | Maps the push routes. While off, nobody can create a push source or push a document, an Admin included. |
| `Beacon:KnowledgeSources:Push:MaxDocumentBytes` | `524288` (512 KiB) | The largest content of one document, in UTF-8 bytes. At most 1 MiB. |
| `Beacon:KnowledgeSources:Push:MaxChunksPerDocument` | `2000` | The most search chunks one document may make. Beacon indexes a document in groups of sentences (5 by default, each overlapping the last by one), so the default allows about 8,000 sentences. At most 50000. |
| `Beacon:KnowledgeSources:Push:MaxDocumentsPerSource` | `2000` | The most documents one source holds. At most 100000. |
| `Beacon:KnowledgeSources:Push:MaxSourceBytes` | `52428800` (50 MiB) | The most content one source holds, in UTF-8 bytes. At most 1 GiB. |

## Create a source

1. Create an [API key](/security/api-keys/) for the pushing system. It needs the **Execute** scope and must be
   limited to **this project only**. Note its id: the API keys page shows it next to the key's prefix.
2. Open the project's **Knowledge** tab and select **Add push source**. Enter a name, a key and the API key id.

The **key** is part of the address documents are pushed to, for example `crm-handbook`. It is 1 to 100 lower-case
letters, digits, dots, hyphens and underscores, and cannot be changed later.

Only the API keys the source names may write to it. No other key can, whatever its scope or projects, and no signed-in
person can, an Admin included. A key that is revoked, expired, without the Execute scope, [served documents only](/security/api-keys/#keys-that-are-served-documents-only), or not limited to exactly this
project cannot be named. To stop a key from writing, take it off the source or revoke it. A key can also do no more than its owner:
when the owner may only read, in Beacon or in this project (a Viewer member), pushing and deleting are refused with `403`. A source may name up to 20 keys,
or none, and then nothing can write to it.

Creating and changing a source needs the **DataSourceAdmin** permission and **Curate** in the project (a ProjectAdmin of
the project, or an Admin). Reading the list needs only read access to the project; it shows each
source's key and the ids of its API keys.

## Push a document

```bash
curl -X PUT "https://beacon.example.com/beacon/api/projects/5/documents/crm-handbook/loans/arrears.md" \
  -H "Authorization: Bearer $BEACON_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
        "title": "Arrears",
        "content": "# Arrears\n\nA loan is in arrears after 30 days.",
        "link": "https://crm.example.com/handbook/arrears"
      }'
```

| Part | Rule |
|---|---|
| Path (after the source key) | The document's identity in the source. 1 to 400 characters, in segments separated by single slashes. An encoded slash (`%2F`) is read as a slash before the other rules, so a client that sends the whole path as one parameter (`loans%2Farrears.md`) writes the same document as `loans/arrears.md`; a path cannot hold the text `%2F` itself. No `.` or `..` segment, no space at a segment's start or end and no backslash. Upper and lower case count as the same path. |
| `title` | 1 to 500 characters on one line. |
| `content` | Markdown. Required, up to `MaxDocumentBytes` and `MaxChunksPerDocument`. |
| `link` | Optional. An `https` URL, shown to agents as the document's source. |

Agents read a document with `get_documentation`, by its [name](/mcp/host-docs/#document-names) (`push:13#loans/arrears.md`),
or by its path or title while no other document of the project shares it. The exact text always finds it. Text that
differs only in upper and lower case finds it as far as the database folds case: a PostgreSQL database with the `C`
collation folds the letters A to Z only.

The answer:

```json
{ "documentId": 812, "outcome": "added", "reindexFailed": false, "indexingPending": true }
```

`outcome` is `added`, `updated` or `unchanged`. Pushing the same document again changes nothing, so a client may push
everything on each run.

`indexingPending: true` means the document is saved and found by keyword, and its embeddings follow in a background job
(where the host runs one, as the sample does; elsewhere the request embeds the document before it answers). With
`reindexFailed: true` embedding failed in the request, and the recurring index run does it. A person who can read the
project sees which documents are still pending in the project's list of imported documents (`indexing` in
`GET /beacon/api/projects/{id}/imported-documents`: `0` keyword only, `1` pending, `2` indexed).

One request writes one document. There is no bulk route, and Beacon does not delete documents a client stops pushing.

## Delete a document

```bash
curl -X DELETE "https://beacon.example.com/beacon/api/projects/5/documents/crm-handbook/loans/arrears.md" \
  -H "Authorization: Bearer $BEACON_API_KEY"
```

The path follows the rules of a push, an encoded slash included. The answer is `204`. Agents and search no longer get
the document, and its search chunks and embeddings are deleted.
Deleted documents do not count towards the source's limits.

Deleting also wipes the document's title, text and link from Beacon's database in the same step. This cannot be undone:
to bring the document back, push it again with its content. Its path and id stay stored until the source is removed, and
the audit event keeps the id only.

Neither deleting a document nor removing its source changes the
[MCP audit](/security/data-retention/#purges-that-are-not-retention-targets). While the project retains query
content, it can hold a path or title an agent used to select the document, until the audit's own retention deletes the
row (by default never).

## Answers

| Status | Meaning |
|---|---|
| `400` | The path, title, content or link breaks a rule, the document makes too many search chunks or they are too large together (more than 16 times `MaxDocumentBytes`), or the source would grow past its limit. The message names the rule. |
| `401` | The API key is missing, revoked or expired. |
| `403` | The key may not write to this source, lacks the Execute scope, or its owner may not write in the project. |
| `404` | The project or source does not exist, the key cannot reach the project, or (on delete) there is no such document. |
| `409` | The source is disabled. |
| `429` | Too many requests. Wait as long as `Retry-After` says. |

## Audience

Pushed documents are for callers who can read the project. A DataSourceAdmin can open a source to signed-in users or to
everyone: see [Audience](/mcp/confluence/#audience). Whatever an API key pushes to a public source is public at once.

## Disable or remove a source

**Disable** a source to refuse further pushes and to keep its documents from agents and search. They stay stored, and
enabling the source serves them again.

**Remove** a source when you no longer want its documents. In one step Beacon archives the source, forgets which API keys
could write to it, wipes the path, title, text and link of every document it ever held, deleted ones included, and deletes
their search chunks and embeddings. This cannot be undone. The API keys themselves are not changed.

Both need the feature to be on. Disable or remove a source before you turn the feature off: its documents stay available
to agents otherwise.

### Before you go back to an earlier version

A Beacon version without the push API cannot read push sources or the
[questions and answers](/mcp/questions-and-answers/) source, whether you keep the database schema or migrate it down.
Remove these sources in every project first, while the newer version still runs with both features on. Their documents and
pairs are deleted, so keep a copy of what you need.

An earlier version also does not know that a credential is
[served documents only](/security/api-keys/#keys-that-are-served-documents-only). It serves an API key or an Entra caller
limited to `SignedIn` or `Public` with its **full scopes in its projects**, data included. Before you go back, revoke those
keys and disable [those callers](/mcp/entra-callers/#callers-that-are-served-documents-only).

## Routes

| Route | Use |
|---|---|
| `GET /beacon/api/projects/{projectId}/knowledge-sources` | List a project's sources, push sources included. |
| `POST /beacon/api/projects/{projectId}/push-sources` | Create a push source. |
| `PUT /beacon/api/push-sources/{id}` | Change its name and the whole list of API keys (`apiKeyIds`). A missing list is refused with `400`; an empty one lets no key write. |
| `PUT /beacon/api/knowledge-sources/{id}/enabled` | Disable or enable it. |
| `PUT /beacon/api/knowledge-sources/{id}/audience` | Change who may read its documents (see [Audience](#audience)). |
| `DELETE /beacon/api/knowledge-sources/{id}` | Remove it and its documents. |
| `PUT /beacon/api/projects/{projectId}/documents/{key}/{path}` | Push a document. |
| `DELETE /beacon/api/projects/{projectId}/documents/{key}/{path}` | Delete a document. |

## Security notes

- **Document text is data.** It comes from outside Beacon. Titles, paths and snippets reach an agent as single lines, and
  a whole document only inside one marked data block. Whoever holds a named API key can still decide what agents read about
  this project, so treat such a key as a write credential.
- **Keep personal data out of paths.** Beacon's own log messages name a push by its route pattern, never with the source
  key or path. The URL can still reach your logs and traces in other ways:
  - **ASP.NET Core's request messages.** At `Information`, the level when you configure none, they contain the full URL.
    Set `Microsoft.AspNetCore` to `Warning`.
  - **Log scopes.** With `IncludeScopes` on, ASP.NET Core adds the full path to every log line of a request. See
    [Request paths in log scopes](/mcp/observability-and-audit/#request-paths-in-log-scopes) for how to keep it out.
  - **HTTP tracing.** Leave these requests out with `PushedDocumentRequests.IsPushedDocumentRequest`
    ([Turning tracing on](/mcp/observability-and-audit/#turning-tracing-on)). They then have no HTTP span.
  - **Proxies.** A proxy's access log records the URL.
- **Source keys are reserved.** Beacon stores pushed documents under `push:{sourceId}`. A host application cannot register
  its own documents under a source key that starts with `push:`.
- **Audit.** Each action writes one event with ids, counts and codes only, never a name, key, path, title or text:

| Action | When |
|---|---|
| `knowledge_sources.push_source_created` | A push source is created. Details: `apiKeysAdded` (API key ids). |
| `knowledge_sources.push_source_updated` | Its name or keys change. Details: `nameChanged`, `apiKeysAdded`, `apiKeysRemoved`. |
| `knowledge_sources.document_pushed` | A document is added or changed. Details: `documentId`, `outcome` (`Added` or `Updated`), `bytes`. An unchanged document records nothing. |
| `knowledge_sources.document_archived` | A document is deleted. Details: `documentId`. |

Disabling, enabling and removing a push source record the same events as for a [Confluence source](/mcp/confluence/#security-notes).
Removing one also records `apiKeysRemoved`.

## Related pages

- [Host Docs](/mcp/host-docs/): documents a host application ships with its code.
- [Confluence Knowledge Sources](/mcp/confluence/): pages Beacon reads from Confluence Cloud.
- [Document Uploads](/mcp/document-uploads/): Markdown and Word files uploaded in Beacon.
- [Questions and Answers](/mcp/questions-and-answers/): short answers curators write in Beacon.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/#knowledge-sources).
