---
title: Website Knowledge Sources
description: Import the public pages of one website into a Beacon project, from its sitemap or from a start address, so MCP agents can find and read them. Covers turning the feature on, what is read, robots.txt and request rate, archiving, failures and the security rules.
---

Product documentation and help pages are often published only as a website. A **website source** reads the public pages of
one website and imports their text as the project's documents. MCP agents then find them with `search`, read them with
`get_documentation` and see them listed by `get_context`. Each document links to the page it came from, and is shown
by its [name](/mcp/host-docs/#document-names), such as `website:16#www.example.com/help/refunds`.

Beacon reads public pages only. It does not sign in, send cookies, submit forms or run JavaScript.

## Turn it on

The feature is off by default and has its own
[deployment lock](/security/deployment-locks/#websites-beaconknowledgesourceswebsiteenabled-default-false), separate from
the lock for Confluence sources. While it is off, the routes are not mapped and no website is read.

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "AllowedHosts": [ "docs.example.com" ],
      "MaxPagesPerSync": 5000,
      "Website": {
        "Enabled": true,
        "RequestIntervalMilliseconds": 500
      }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:Website:Enabled` | `false` | Maps the routes and allows websites to be read. |
| `Beacon:KnowledgeSources:Website:RequestIntervalMilliseconds` | `500` | The time between two requests to one host, from 100 to 60000. It is shared by all website sources of one Beacon process. |
| `Beacon:KnowledgeSources:AllowedHosts` | empty | The hosts a source may name, shared with Confluence sources. Empty allows any `https` host. |
| `Beacon:KnowledgeSources:MaxPagesPerSync` | `5000` | The most pages one sync requests, shared with Confluence sources. |

Set `AllowedHosts`. While the feature is on and the list is empty, Beacon logs one Warning at startup (event 9125). Under the
[regulated profile](/security/regulated-profile/), an empty list fails startup.

## Add a website

You need the same rights as for a [Confluence source](/mcp/confluence/#add-a-source): **DataSourceAdmin**, and project admin
of the project (or Admin). Open the project's **Knowledge** tab and choose **Add website**.

| Field | Meaning |
|---|---|
| Name | How the source is listed. Unique among the project's sources. |
| How the pages are found | From a start address, or from a sitemap. |
| Address | The start address or the sitemap. It must be `https` on the default port, without a user name, password, query or fragment. |

- **From a start address**, Beacon follows links and reads the pages below that address. `https://docs.example.com/guide/`
  covers `/guide/install`, not `/blog/`. Links with a query (`?page=2`) are not followed.
- **From a sitemap**, Beacon reads the pages the sitemap lists on the sitemap's own host. A sitemap index is followed on the same
  host. Compressed sitemaps (`.gz`) are not supported. Prefer the sitemap for a large site.

Save the source, then use **Test connection** and **Sync now** on its row. The test requests `robots.txt` and the address, and
saves nothing. It gives up after two minutes, for example when a running sync of the same host keeps a long `Crawl-delay`.

The API has three routes of its own. `mode` is `1` for a start address and `2` for a sitemap:

| Route | Use |
|---|---|
| `POST /beacon/api/projects/{projectId}/website-sources` | Create one: `{"name", "baseUrl", "mode"}`. |
| `PUT /beacon/api/website-sources/{id}` | Change name, address or mode. |
| `POST /beacon/api/website-sources/{id}/test` | Test the stored values, or the `baseUrl` and `mode` sent. |

Listing, syncing, disabling, removing and changing the [audience](/mcp/confluence/#audience) use the same
`/knowledge-sources` routes as a Confluence source.

After you change the address or the mode, the next sync archives the documents the new address no longer covers.

## What is read

Each page becomes one document. Beacon converts its HTML to Markdown: headings, paragraphs, lists, tables, links and code. It
takes the page's `main` element, else its only `article`, else the whole page, and leaves out navigation, the page's header, footer and
sidebars, form controls and scripts. Images are left out. A page without text is not imported.

A site that builds its pages with JavaScript has no text for Beacon to read. A sync that finds no text on any page fails with
`site_no_text`.

### Being polite to the site

- Beacon names itself `BeaconDocs` in its `User-Agent`. Use that name in `robots.txt` to give it rules of its own.
- `robots.txt` is read first and decides what else is requested. A site without the file may be read. When the file cannot be
  read, for example because the server answers with an error, Beacon reads nothing.
- A `Crawl-delay` longer than the configured interval is kept.
- `noindex` and `nofollow` are honoured, in the page and in the `X-Robots-Tag` header.
- Requests to one host are made one at a time. When the site answers 429 or 503, Beacon waits and tries again, three times in all.

### Limits of one sync

| Limit | Value |
|---|---|
| Pages requested | `MaxPagesPerSync` |
| Time spent reading | 45 minutes |
| One response | 8 MiB and 30 seconds; compressed responses are refused |
| Redirects of one request | 5, on the same host only |
| Pages listed or linked | 100,000, and 20,000 links on one page |
| Sitemaps | 500 |
| Failed requests in a row | 10 |

With the default interval, a sync reads at most about 5,400 pages in its 45 minutes; a slow site or a longer `Crawl-delay`
means fewer. From a sitemap, pages that are not stored yet are read first, so a larger site is filled over several syncs. From
a start address every sync begins at that address again: use the sitemap for a site that does not fit into one sync.

## When a page disappears

A website does not say what changed, so every sync reads the whole site. A sync archives the document of a page that:

- is gone (404 or 410), moved to an address the source does not cover, or now asks for a sign-in, `noindex` or is excluded by `robots.txt`, or
- is no longer listed or linked, but only when the sync saw every page of the site.

A page that could not be read this time keeps its document. So does a page that had text before and now gives none, and so do
the documents of ten stored pages in a row that suddenly refuse the request: that looks like a site turning Beacon away, and
the sync stops there.

While a sitemap index names a sitemap on another host, or one that cannot be read, pages that are only no longer listed are not
archived, because that sitemap may still list them.

As for Confluence, Beacon archives nothing of this when the result
looks wrong: no page was read while documents are stored (`page_listing_empty`), or more than half of more than 10 stored
documents would go (`page_listing_shrunk`). The pages that were read are still saved.

A sync that did not finish, or left pages out, ends with notices on its row. The security audit holds the counts and the reason:
`budget_reached`, `time_budget_reached`, `rate_limited`, `site_failing`, `pages_unread`, `sitemap_unread` or `too_many_pages`.

## When syncs run

As for Confluence: when someone starts one, as that person, and every night as the person who created the source. Access is
checked again right before the site is read. See [When syncs run](/mcp/confluence/#when-syncs-run).

## When a sync fails

A failed sync archives nothing.

| Code | Meaning | What to do |
|---|---|---|
| `site_unreachable` | The site could not be reached or did not answer in time. | Check the address and the network. |
| `site_unauthorized`, `site_forbidden` | The address asks for a sign-in or refuses the request. | Only public pages can be read. |
| `site_moved` | The address redirects to one the source does not cover. | Enter the address it leads to. |
| `site_robots_disallowed` | `robots.txt` does not allow the address, or asks for a pause of 45 minutes or more. | Ask the site's owner to allow `BeaconDocs`. |
| `site_robots_unreadable` | `robots.txt` could not be read. | Try again later. |
| `site_no_pages` | The sitemap lists no page on its own host. | Use the sitemap of the host whose pages you want. |
| `site_no_text` | No page had text to import. | The site probably needs JavaScript; it cannot be read. |
| `site_rate_limited` | The site kept limiting requests. | Sync again later, or raise the interval. |
| `site_malformed` | The address is not a web page or a sitemap, or the answer is too large or too slow. | Check the address and how the pages are found. |
| `site_error` | The address answered with another error, such as 404. | Check the address. |
| `host_not_allowed` | The host is not on `AllowedHosts`, or the outbound rules refuse its address. | Check both. |
| `sync_timeout` | The sync ran longer than one hour. | Sync again. |

## Security notes

- **Outbound connections.** Beacon connects only to addresses the outbound rules of `Beacon:DataSources:Outbound` allow, also after
  a redirect. A redirect to another host or away from `https` is refused. Request addresses are not logged.
- **Page text is data.** A page is written by someone outside Beacon. It reaches agents inside a marked data block, as a
  [Confluence page](/mcp/confluence/#security-notes) does. Import only sites whose content you trust.
- **Audience.** The documents start with the audience `Project`, although the pages are public.
- **Audit.** The events are those of a Confluence source, with ids, counts and codes only, never a name or an address.

## Known limits

- One host per source. Add a source per host.
- No pages behind a login, no JavaScript, no PDF or other files.
- Every sync requests every page again.

## Related pages

- [Confluence Knowledge Sources](/mcp/confluence/): pages Beacon reads from Confluence Cloud, and what all sources share.
- [Document push API](/mcp/push-api/): documents another system writes into a project.
- [Document Uploads](/mcp/document-uploads/): Markdown and Word files uploaded in Beacon.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/).
