---
title: Confluence Knowledge Sources
description: Import the pages of a Confluence Cloud site into a Beacon project so MCP agents can find them with search, read them with get_documentation and see them in get_context. Covers turning the feature on, adding a source, what is synced, when syncs run and the security rules.
---

A team's decisions, runbooks and domain rules often live in Confluence, not in the database an agent queries. A
**knowledge source** connects a Confluence Cloud site to a Beacon project. Its pages are imported as the project's
documents, so MCP agents find them with `search`, read them with `get_documentation` and see them listed by
`get_context`, next to the data and the [host docs](/mcp/host-docs/). Each page keeps a link back to Confluence and its
version number.

This page is for the operator who turns the feature on and for the DataSourceAdmin who adds sources. Beacon only reads
from Confluence. It does not write to it.

## Turn it on

The feature is off by default and is a [deployment lock](/security/deployment-locks/#knowledge-sources-beaconknowledgesourcesenabled-default-false):
while `Beacon:KnowledgeSources:Enabled` is `false`, the routes are not mapped and nobody can add, change, test or
sync a source, an Admin included.

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "Enabled": true,
      "AllowedHosts": [ "example.atlassian.net" ],
      "MaxPagesPerSync": 5000
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:Enabled` | `false` | Maps the routes and allows sources to connect and sync. |
| `Beacon:KnowledgeSources:AllowedHosts` | empty | The hosts a site URL may name: exact names, or `*.example.com` for any host below `example.com` (not `example.com` itself). Empty leaves hosts unrestricted. |
| `Beacon:KnowledgeSources:MaxPagesPerSync` | `5000` | The most pages one sync reads, from 1 to 100000. |

Set `AllowedHosts`. While the feature is on and the list is empty, Beacon logs one Warning at startup (event 9125), because a source may then reach any `https` Confluence host. An entry must be an ASCII host name, without scheme, port, path or IP address; a bad entry
fails startup and the message names its position, not its value. Under the
[regulated profile](/security/regulated-profile/), a deployment with the feature on and an empty `AllowedHosts` fails
the profile check. See the [settings reference](/security/settings-reference/#knowledge-sources) for all keys.

The sample host schedules the nightly sync (see [When syncs run](#when-syncs-run)). A host of your own schedules
`IKnowledgeSourceScheduledSync` itself.

## Add a source

Adding or changing a source needs two things:

- the **DataSourceAdmin** permission (an Admin holds it), and
- **Curate** in the project: a ProjectAdmin of the project, or an Admin. Curate is for signed-in people only; an API
  key cannot add a source.

Reading the list of a project's sources and the state of a sync needs only read access to the project.

A source takes these values:

| Field | Meaning |
|---|---|
| Name | Unique among the project's sources that have not been removed. Two people saving the same name at once get the same "name taken" answer (`400`). |
| Site URL | The Confluence Cloud site, for example `https://example.atlassian.net`. It must be an `https` URL on the default port, without user name, password, query or fragment, and its host must be on `AllowedHosts` when that list is set. |
| Space keys | The spaces to import, up to 50. At least one. |
| Labels (optional) | Up to 20. A page is imported when it carries any of them. A label cannot contain a comma. |
| Root page id (optional) | Imports only this page and the pages below it. |
| E-mail and API token | The Atlassian account and API token Beacon signs in with. Both are required. |

Only Confluence Cloud is supported. Create the token for an account that can read the spaces you list: Beacon sees
what that account sees, and skips what is restricted (see below).

The API:

| Route | Use |
|---|---|
| `GET /beacon/api/projects/{projectId}/knowledge-sources` | List a project's sources. |
| `POST /beacon/api/projects/{projectId}/knowledge-sources` | Create one. |
| `PUT /beacon/api/knowledge-sources/{id}` | Change name, site, scope or credentials. |
| `PUT /beacon/api/knowledge-sources/{id}/enabled` | Disable or enable a source. |
| `PUT /beacon/api/knowledge-sources/{id}/audience` | Change who may read a source's documents (see [Audience](#audience)). |
| `DELETE /beacon/api/knowledge-sources/{id}` | Remove a source and its documents. |
| `POST /beacon/api/knowledge-sources/{id}/test` | One authenticated call to the site. Saves nothing and answers a status code. |
| `POST /beacon/api/knowledge-sources/{id}/syncs` | Start a sync. Answers `202` with the task. |
| `GET /beacon/api/knowledge-sources/{id}/syncs/{taskId}` | Read the state of a sync. |

When you change a source:

- Leave both e-mail and token empty to keep the stored credentials. Sending only one of them is refused.
- Changing the **host** of the site needs the e-mail and token again, so stored credentials never go to another site.
- Changing the site or the scope clears the sync cursors. The next sync reads every page of the new scope and runs the
  full pass.

Disable a source to stop its syncs. Agents no longer get the pages of a disabled source: `search`,
`get_documentation`, `get_context`, the project brief, the context Beacon gives `ask` and the imported-documents list
leave them out. The pages stay stored, and enabling the source serves them again. Host documents are not affected.
The Knowledge tab shows each source's last sync: its state, when it ran and, for a failed or skipped sync, the code
that says why (see [When a sync fails](#when-a-sync-fails)).

## Remove a source

Remove a source when you no longer want its pages in the project. The person needs the same access as for changing a
source: DataSourceAdmin and Curate in the project. In one step Beacon:

- archives the source and replaces its stored e-mail and API token with a placeholder that cannot be decrypted,
- archives every page the source imported and wipes the page's title, text, front matter and link, and
- deletes the page's search chunks and embeddings.

Removing cannot be undone. A removed source is gone from the list and its pages cannot be brought back; add the source
again and sync to import them anew. Confluence itself is not changed. The name of a removed source can be used again.

Removing does not change the [MCP audit](/security/data-retention/#purges-that-are-not-retention-targets). While the project
retains query content, it can hold a page title or id an agent used to select a page, until the audit's own retention
deletes the row (by default never).

Removing is refused with `409` while a sync of the source is queued or running; try again when it has finished. A sync
that ends after the removal writes nothing.

## Audience

A source's documents are for callers who can read the project. You can open them to readers outside it, one audience per
source, for sources of every kind (Confluence, [websites](/mcp/website/), [push](/mcp/push-api/), [uploads](/mcp/document-uploads/), [questions and answers](/mcp/questions-and-answers/)):

| Audience | Who reads the documents |
|---|---|
| `Project` (default) | Callers who can read the project |
| `SignedIn` | Also callers whose credential is limited to signed-in users' documents |
| `Public` | Also callers whose credential is limited to public documents, such as an assistant on your website |

Such a credential is an [API key](/security/api-keys/#keys-that-are-served-documents-only) or an
[Entra caller](/mcp/entra-callers/#callers-that-are-served-documents-only). It is still limited to its projects.

Change it with **Change audience** on the project's **Knowledge** tab. It needs the same rights as adding a source: the
`DataSourceAdmin` permission and project admin of the project. Opening a source asks for a confirmation that says who will be
able to read it. Over the API it is `PUT /beacon/api/knowledge-sources/{id}/audience` with
`{"audience": 0, "expectedAudience": 2}` (`0` `Project`, `1` `SignedIn`, `2` `Public`), which asks nothing.
`expectedAudience` is the audience the source has now: when someone else has changed it since, the answer is `409` and
nothing is changed.

- The change covers **every** document of the source, also those added later, and holds from the next search or read on.
- **Opening a push source to the public means that any API key named on it publishes at once:** whatever such a key pushes
  from then on is served to public callers, and nobody confirms it. Check the source's keys before you open it.
- **Opening a Confluence source publishes every page it imports: every page in its scope that the sync account can read and
  that has no page restriction, including pages in spaces only some groups may read.** Beacon checks the restrictions of a
  page and of the pages above it, not the permissions of its space. Before you make a source public, check its spaces and
  labels, or make a separate source for the public ones with an account that reads only those.
- A search for signed-in or public documents compares every chunk it may return, so none is left out. Its time grows with
  the size of the project: see [Metadata database](/integrate/database/#pgvector-on-postgresql) for measured times.
- An audience stays in force when the kind of source is turned off on the server, and cannot be changed until it is on again.
  Take a source back to `Project` first.

## What is synced

Each page of the scope becomes one document of the project. Its path is the Confluence page id and its source key is
`confluence:{sourceId}`. A host application cannot register its own documents under a source key that starts with `confluence:`, in any letter case; Beacon refuses that at startup. Beacon converts the page body to Markdown: headings, paragraphs, lists, tables, links, code
blocks and info, note, warning and tip panels. Any other macro keeps only its body text. Attachments, comments, user
mentions and emoticons are not imported, and an image keeps only its alt text. Beacon stores the space key, the titles
of the page's ancestors and the labels with the page. A page whose markup cannot be converted is kept as plain text,
and the sync counts it.

**Pages Beacon counts.** Each sync counts the pages it did not import as normal, and says what happened to them:

| Count | Meaning | What happens |
|---|---|---|
| Restricted | The page has a read restriction, or an ancestor has. | Not imported. If a document of it is stored, the sync archives it. |
| Unverified | Beacon could not check the page's restrictions. | Not imported in this run. A stored document is kept. A later sync tries again. |
| Oversized | The site's answer for the page, even alone, was larger than the 8 MiB response limit. | Not imported in this run. |
| Over the chunk limit | The new or changed page would make more than 20,000 search chunks, or its chunks would hold more than 32 MiB of characters together (very many short sentences, or a chunk overlap close to the window). | Not imported. A stored document is kept as it was. The page is tried again when it changes, or at the next full pass when no document of it is stored. |
| Plain text | The page's markup could not be converted. | Imported as plain text. |
| Re-imported | The full pass found a readable page that has no live document. | Imported by the full pass. |

**Page cap.** One sync reads at most `MaxPagesPerSync` pages. When a scope is larger, the sync stops, and the next one
continues from where it stopped.

**Incremental sync.** A sync reads the pages changed since the last complete sync. The first sync reads every page.

**Full pass.** A sync runs a full pass when none has completed yet or the last complete one is 23 hours old, so the
nightly sync is normally a full pass. It lists every page id of the scope, then:

- archives the documents whose page Confluence no longer lists, or lists as restricted,
- imports the readable listed pages that have no live document, as far as `MaxPagesPerSync` allows, and
- does not import a changed page that the listing no longer holds as readable.

The full pass archives nothing when its listing is incomplete, for example when it hit a page limit or the site stopped
answering. It also archives and imports nothing when the listing looks wrong: it is empty while documents are stored
(`page_listing_empty`), or it would archive more than half of the stored documents when more than 10 are stored
(`page_listing_shrunk`). In each case the full pass runs again at the next sync. A sync that fails moves no cursor.

**Partial runs.** A sync can end `synced_partial`: it wrote what it read, but part of the work did not finish. That
happens when the changed-pages listing or the full pass stopped early, the full pass left pages to import
(`reimport_budget_reached`, `reimport_stopped`), the cursor was not written because the source changed or another sync
moved it (`cursor_conflict`), or pages were unverified, oversized, over the chunk limit or kept as plain text. The sync's status then shows a
notice count above zero. The next sync continues. The security event of the sync holds the counts and codes. A
changed-pages listing that stopped where the cursor cannot move past it ends the task as failed with `listing_stalled`:
raise `MaxPagesPerSync`. A sync that runs longer than one hour is stopped and fails with `sync_timeout`.

## When a sync fails

A failed sync moves no cursor and records its code on the task and in the audit event.

| Code | Meaning | What to do |
|---|---|---|
| `site_unauthorized` | The site refused the stored e-mail and API token (HTTP 401). | Replace the credentials. |
| `site_forbidden` | The site refused the account the request (HTTP 403). | Check that the account can read the listed spaces. |
| `site_unreachable` | The site could not be reached or did not answer in time. | Check the site URL and the network, then sync again. |
| `site_rate_limited` | The site kept limiting requests (HTTP 429 or 503) after Beacon's retries. | Sync again later. |
| `site_malformed` | The site's answer was not in the expected form, or too large or too slow to read. | Check that the URL is a Confluence Cloud site, then sync again. |
| `site_error` | The site answered with another error status. | Sync again. The server log has the status code. |
| `host_not_allowed` | Beacon's outbound rules refused the site, or the stored source holds a value the client refuses. | Check `AllowedHosts` and the outbound rules. |
| `credentials_unreadable` | The stored credentials cannot be decrypted. | Enter the e-mail and token again. |
| `listing_stalled` | The listing stopped and the cursor cannot move. | Raise `MaxPagesPerSync`. |
| `sync_timeout` | The sync ran longer than one hour. | Sync again; it continues. |
| `cursor_conflict` | See partial runs above. | None; the next sync continues. |

## When syncs run

- **Manual.** Start a sync with `POST /beacon/api/knowledge-sources/{id}/syncs`. It runs in the background as the
  person who started it. A second request while one is queued or running is refused with `429`. A disabled source is
  refused with `400`.
- **Nightly.** The sample host runs a job at 01:30 that starts one sync for every source that is not disabled, in a
  project that is not archived.

A sync never runs as the system. A manual sync runs as the person who started it, the nightly one as the source's
creator. Just before the work starts, Beacon checks again that this person still has access to the project and still
holds DataSourceAdmin (or is an Admin). When they do not, the sync is skipped and recorded as
`knowledge_sources.sync_skipped`.

The nightly sync is skipped in these cases:

- The creator no longer has access to the project, or no longer holds DataSourceAdmin. The skipped sync shows on the
  source's row in the Knowledge tab and is recorded in the audit.
- The creator holds DataSourceAdmin only through an identity-provider role. Beacon does not store that role, and a
  nightly job has no sign-in to read it from, so the sync is skipped. The same row and audit record apply.
- The source has no stored creator, for example because the host has no [user management](/security/user-management/).
  No sync is started; the skip is recorded in the audit only.

A manual sync by a signed-in person still works in these cases. If DataSourceAdmin comes from an identity-provider
role, it counts only shortly after the person starts the sync. One sync runs per source at a time; several sources,
also of one site, can sync at the same time.

## How pages show up for agents

- **`search`** returns a page as an imported document with its title, a matching snippet, a `Source:` link to the page
  and its version. Both keyword search and, where embeddings are on, semantic search find pages. The embedded text of
  a page starts with its space and ancestor titles, then the title.
- **`get_documentation`** lists a project's pages with their links. Reading one page gives its Markdown with a `Source:`
  line: the link, the version and when Confluence last modified it.
- **`get_context`** lists the project's imported documents, a page with its link. The project brief lists them too.

The link is shown only when it is an `https` link. Retrieval stays inside the project: a page is returned only to
callers of the project the source belongs to.

## Security notes

- **Credentials.** The e-mail and API token are stored encrypted with `Beacon:EncryptionKey`. No route returns them,
  and Beacon does not log them or print them in a request's text form. When you replace the encryption key, the
  [re-encryption run](/security/secrets-and-keys/) moves them to the new key.
- **Page text is data.** The text of a page comes from outside Beacon. Before a page reaches an agent, its title,
  path and snippet are reduced to one line each, and a stored link is shown only when it is `https`. When
  `get_documentation` returns a whole page, its body is neutralised and placed inside one marked data block. The
  header lines stay outside the block. Tool results already tell the client to treat their content as data.
- **Outbound connections.** Beacon reaches the site only through its own HTTP client for Confluence. The client
  does not follow redirects, does not log request addresses, limits a response to 8 MiB and a call to 60 seconds, and
  connects only to addresses the outbound rules of `Beacon:DataSources:Outbound` allow. Loopback is refused unless
  `AllowLoopback` is on, private networks follow `AllowPrivateNetworks`, and link-local and cloud metadata addresses
  are never reached. A refusal names the rule, never the host or address.
- **Audit.** Each action writes one event with ids, counts and codes only, never a name, URL, e-mail or token:

| Action | When |
|---|---|
| `knowledge_sources.source_created` | A source is added. |
| `knowledge_sources.source_updated` | A source is changed. Records which parts changed, not their values. |
| `knowledge_sources.source_disabled` | A source is disabled. |
| `knowledge_sources.source_enabled` | A source is enabled again. |
| `knowledge_sources.audience_changed` | A source's audience is changed. Details: `previousAudience`, `audience`. |
| `knowledge_sources.source_removed` | A source is removed. Details: `knowledgeSourceId`, `projectId`, `documents` (how many pages were wiped). |
| `knowledge_sources.connection_tested` | A connection test ran, with a status code. |
| `knowledge_sources.sync_requested` | A sync was started by a person or by the nightly job. |
| `knowledge_sources.documents_imported` | A sync stored, changed or archived documents. Saved with them. Details: `knowledgeSourceIds`, `added`, `updated`, `unchanged`, `removed`, `overChunkLimit`. A sync that changes nothing records none. |
| `knowledge_sources.source_synced` | A sync ended. Details: `taskId`, `result` (`synced`, `synced_partial`, `listing_stalled` or a failure code), `added`, `updated`, `unchanged`, `removed`, `skippedRestricted`, `unverified`, `oversized`, `overChunkLimit`, `plainFallback`, `reimported`, `listingComplete`, `listingStop`, `fullPass`, `fullPassReason`, `reimportStop`, `cursorMoved`, `cursorCode`, `reindexFailed`. `reindexFailed` is true when the pages were saved but their search index could not be rebuilt in that run; the pages stay searchable by keyword, and the recurring index run adds their embeddings later. A failed sync records only `taskId` and its failure code. |
| `knowledge_sources.sync_skipped` | A sync was skipped, with the reason. |

## Known limits

- Confluence Cloud only. Data Center and Server sites are not supported.
- Beacon reads each page's title, body, labels and ancestors. There are no attachments, comments or webhooks, and
  Beacon never writes to Confluence.
- A removed source and its pages cannot be restored.
- A page that was restricted and later opens up is imported by the next full pass, which imports listed pages that have
  no live document, or when it is edited again.
- The nightly sync needs a stored creator, so it needs Beacon user management, and the creator must hold DataSourceAdmin as a stored role or be an Admin.
- The nightly sync runs only where the host schedules it. The sample host does.
- A scope larger than `MaxPagesPerSync` pages takes several syncs to read.

## Related pages

- [Website Knowledge Sources](/mcp/website/): the public pages of one website.
- [Host Docs](/mcp/host-docs/): documents a host application ships with its code.
- [Document push API](/mcp/push-api/): documents another system writes into a project.
- [Document Uploads](/mcp/document-uploads/): Markdown and Word files uploaded in Beacon.
- [Questions and Answers](/mcp/questions-and-answers/): short answers curators write in Beacon.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/).
- [Data-source connections](/security/data-source-connections/): the outbound address rules.
