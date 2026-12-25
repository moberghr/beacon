---
title: Document Uploads
description: Upload Markdown and Word files to a Beacon project so MCP agents can find and read them. Covers turning the feature on, what is read from a file, limits, why a file is refused, deleting, the routes and the security rules.
---

Some documentation is just a file: a contract, a handbook, an export from another tool. With an **upload source**, you
upload **Markdown** and **Word** (`.docx`) files to a project in Beacon. MCP agents find their text with `search` and read
it with `get_documentation`, next to the project's [host docs](/mcp/host-docs/), [Confluence pages](/mcp/confluence/),
[pushed documents](/mcp/push-api/) and [questions and answers](/mcp/questions-and-answers/).

Beacon keeps the text of a file, not the file. **PDF is not supported yet**: see [Why no PDF](#why-no-pdf).

## Turn it on

The feature is off by default and is a [deployment lock](/security/deployment-locks/#document-uploads-beaconknowledgesourcesuploadenabled-default-false),
separate from the locks for the other kinds of source.

```json
{
  "Beacon": {
    "KnowledgeSources": {
      "Upload": {
        "Enabled": true
      }
    }
  }
}
```

| Key | Default | What it does |
|---|---|---|
| `Beacon:KnowledgeSources:Upload:Enabled` | `false` | Maps the upload routes. While off, nobody can create an upload source, upload a file or delete one, an Admin included. |
| `Beacon:KnowledgeSources:Upload:MaxFileBytes` | `10485760` (10 MiB) | The largest file. At most 20 MiB. |
| `Beacon:KnowledgeSources:Upload:MaxDocumentBytes` | `524288` (512 KiB) | The most text read from one file, in UTF-8 bytes. At most 4 MiB. |
| `Beacon:KnowledgeSources:Upload:MaxChunksPerDocument` | `2000` | The most search chunks one document may make. At most 50000. |
| `Beacon:KnowledgeSources:Upload:MaxDocumentsPerSource` | `2000` | The most documents one source holds. At most 100000. |
| `Beacon:KnowledgeSources:Upload:MaxSourceBytes` | `52428800` (50 MiB) | The most text one source holds, in UTF-8 bytes. At most 1 GiB. |

`MaxFileBytes` also raises the request size limit of the upload route, and of that route only. A lower limit of your web
server or proxy still applies.

## Upload a file

1. Open the project's **Knowledge** tab, select **Add upload source** and give it a name. A project can have several:
   all files of a source have the same [audience](#audience).
2. Select **Files** on the source, choose a file and select **Upload**. The dialog says who will be able to read it.

Beacon reads the file in the background and says when it is done, or why it was refused. One file per source is read at a
time.

The file name identifies the document in its source, whatever its upper and lower case. To upload a new version, upload a
file with the same name: Beacon asks before it replaces the old text. The old text cannot be brought back.

Do not upload secrets or personal data: everyone the source is open to, and every agent connected for them, can read the
text.

Creating a source, uploading and deleting need the **DataSourceAdmin** permission and **Curate** in the project (a
ProjectAdmin of the project, or an Admin). API keys cannot upload; a system that writes documents uses the
[push API](/mcp/push-api/). Everyone who can read the project can see the list of sources.

## What is read

| File | What becomes the document |
|---|---|
| Markdown (`.md`, `.markdown`) | The text as it is, which must be UTF-8. A front matter block gives the title (`title`); its other keys are not kept. |
| Word (`.docx`) | Headings, paragraphs, lists and tables, as Markdown. A numbered list keeps its numbers, where it starts and where it starts again; one counted in letters is written with numbers. The title is the first heading, or the file name when there is none. |

What someone typed in a Word document stays text: characters that mean something in Markdown or HTML, such as `<b>`,
`![...](...)` or `3.` at the start of a paragraph, are stored with a backslash before them (`\<b>`), so they never turn into
formatting, a link or an image.

From a Word document Beacon leaves out images, drawings and text boxes, formulas, comments, footnotes and endnotes,
embedded files, ink, hidden text, the text of cells merged into another one, and text deleted or moved away with tracked
changes, and says how many such parts there were. It also leaves out and counts:

- the prompt of a content control nobody filled in, such as "Click or tap here to enter text";
- what a field that shows nothing stores as its result, such as the value of a `SET` or `ASK` field;
- symbols, and ordinary letters that a symbol font shows as something else: `J` in Wingdings is a face. Beacon knows these
  fonts by name (Symbol, Webdings, Wingdings and other common ones) and looks at the font of the text and of its paragraph
  and character styles. Text in another font of that kind is stored as its letters. So is text whose symbol font is set by
  a table's style, given through the document's theme (`asciiTheme` and the like), or named only as the font for complex
  scripts (`w:cs`, used for text marked `w:cs` or `w:rtl`). Of text in
  the font Symbol the digits and most marks are kept, since they look the same;
- equations and buttons made with a field, and the choice shown by an old
  drop-down or check box form field.

Not counted: page headers and footers, which are not read; the code of a field; and the other versions of a part that Word
stores more than once for older programs, of which Beacon reads the first. Text under a collapsed heading is kept. A
scanned page is an image, so it holds no text.

**Some visible text may be left out too.** Text can be hidden by the run itself, by a paragraph, character or table style,
by a style that one is based on, or by the document's defaults, and one level can undo another. Beacon does not work out
the result: when any of these styles or the defaults hide the text, it is left out and counted, unless the text's own
formatting says it is shown. If the count is higher than you expect, select the missing text in Word, turn **Hidden** off
in the font settings, and upload the file again.

## Why a file is refused

A file is read whole or refused, never in part. A refusal at the upload answers `400` (`409` for a name the source already
holds, or a changed audience) with a `code`; one found while reading is the `failureCode` of the upload's task.

| Code | Meaning |
|---|---|
| `pdf_not_supported` | A PDF, by name or content. |
| `file_type_not_supported` | Neither Markdown nor `.docx`. |
| `file_too_large` | Over `MaxFileBytes`. A request far over it answers `413`. |
| `file_unreadable` | Damaged, not UTF-8, or not what its name says. |
| `file_encrypted` | Password-protected, or in the old `.doc` format. |
| `file_has_macros` | Holds macros. Save it as a plain `.docx`. |
| `no_text` | Nothing to read is left once the text is extracted. |
| `unpacked_too_large` | The Word document unpacks to more than 50 MiB, or is nested too deeply. |
| `text_too_large`, `too_many_chunks` | More text than `MaxDocumentBytes` or `MaxChunksPerDocument` allows. Split the file. |
| `chunks_too_large` | The search chunks together hold more than 16 times `MaxDocumentBytes`. This needs a chunk overlap close to the chunk size: lower the overlap, or split the file. |
| `source_full` | The source is at `MaxDocumentsPerSource` or `MaxSourceBytes`. |
| `document_exists` | The source holds a document with this name and the upload did not ask to replace it. |
| `file_name_conflict` | The database takes the name for that of another document in the source, or of one deleted from it, though they differ: SQL Server ignores more than upper and lower case. Rename the file. |
| `audience_changed` | The source is open to other readers than the upload named. See [Audience](#audience). |
| `source_unavailable` | The source was disabled or removed, or uploads were turned off, before the file was read. |
| `extraction_timeout` | Reading took longer than two minutes. |

## Why no PDF

A PDF is much harder to read safely than Markdown or Word. The .NET library Beacon would use can, in its current stable
release, be made to end the whole process with a damaged or hostile file: the error is one a program cannot catch, so one
upload could stop Beacon for everyone. Beacon therefore refuses every PDF before reading it. Until a stable release has
the fix, save the document as Word or Markdown and upload that.

## Audience

Uploaded documents are for callers who can read the project. A DataSourceAdmin can open a source to signed-in users or to
everyone: see [Audience](/mcp/confluence/#audience). Every file uploaded later to such a source is open to them at once.

The **Files** dialog says who will read the file. If someone changes the audience before the text is stored, Beacon
refuses the file and the dialog asks again. A change made later applies to the stored documents too.

## Delete, disable or remove

- **Delete** a document in the source's **Files**, and agents and search no longer get it. Its title and text are wiped
  from Beacon's database in the same step, and its search chunks and embeddings are deleted. This cannot be undone. Its
  file name stays stored until the source is removed.
- **Disable** the source to refuse uploads and to keep its documents from agents and search. They stay stored.
- **Remove** the source to delete every document and wipe their names and text. This cannot be undone. It is refused with
  `409` while a file is being read.

Neither deleting a document nor removing its source changes the
[MCP audit](/security/data-retention/#purges-that-are-not-retention-targets). While the project retains query content, it
can hold a file name or title an agent used to select the document, until the audit's own retention deletes the row (by
default never).

Disable or remove a source before you turn the feature off: its documents stay available to agents otherwise.

### Before you go back to an earlier version

A Beacon version without document uploads cannot read upload sources, whether you keep the database schema or migrate it
down. Remove them in every project first, while the newer version still runs with uploads on. Their documents are
deleted, so keep the files. See also what to do
[before going back from the push API](/mcp/push-api/#before-you-go-back-to-an-earlier-version).

## Routes

| Route | Use |
|---|---|
| `POST /beacon/api/projects/{projectId}/upload-sources` | Create an upload source: `name`. |
| `POST /beacon/api/upload-sources/{id}/uploads` | Upload a file: a multipart form with `file` and optionally `replace` (`true`) and `expectedAudience` (`0` project, `1` signed-in users, `2` public: refused when the source has another one). Answers `202` with a task. |
| `GET /beacon/api/upload-sources/{id}/uploads/{taskId}` | Read how the upload went. For readers of the project; a caller limited to signed-in or public documents gets `403`. `warningCount` is the number of parts left out. |
| `GET /beacon/api/upload-sources/{id}/documents` | List the source's documents, a page at a time. |
| `DELETE /beacon/api/upload-sources/{id}/documents/{documentId}` | Delete a document. |

An upload answers `429` while another file of the source is being read, or while the Beacon instance is receiving four
other uploads. Disabling, changing the audience and removing use
the [shared knowledge source routes](/mcp/push-api/#routes).

## Security notes

- **A file is untrusted.** Beacon reads only a Word document's body, styles and list numbering, with a limit on the bytes
  unpacked, the number of parts, the nesting and the time. It follows no link, template, linked image or embedded file,
  runs no macro and no other program, and accepts no document type definition in the XML.
- **The text is data.** Agents get file names, titles and snippets as single lines, and a whole document only inside one
  marked data block.
- **The waiting file is encrypted.** From the upload until its task ends, the file is stored in the database encrypted with
  `Beacon:EncryptionKey`. No route returns it and nothing logs it. It is deleted when the task ends, whatever the outcome.
  If a server stops before the task starts, the file stays until someone uploads to the source, reads the upload's state
  or opens the source's **Files** (from five minutes after the upload, and never while its task can still run), until the source is removed, or until the
  scheduled run described below.
- **Schedule the cleanup.** The nightly knowledge source run deletes waiting files older than a day, even while every kind
  of knowledge source is off. The sample host schedules it. A host of your own must schedule
  `IKnowledgeSourceScheduledSync`, also when it uses uploads only; otherwise a file left behind in a source nobody opens
  stays, encrypted, until the source is removed or [content expiry](/security/data-retention/) clears it.
- **Run uploads in the background.** Implement
  [`IBeaconScheduler.EnqueueBackgroundTask`](/integrate/background-jobs/) in a host of your own, as the sample host does.
  Without it Beacon reads the file inside the upload request, as it does for every background task: the limits on size,
  memory and time are the same, but the answer comes only when the file is read, and a request that times out first ends
  the upload.
- **Access is checked three times**: at the upload, before the file is decrypted, and when the text is written. The last
  check happens once no one else can change the source, and a task that was given up meanwhile writes nothing.
- **Refused requests are not read.** Beacon reads an upload's body only after the sign-in, permission, rate limit and
  antiforgery checks, and once the source is known to exist, to be enabled and to be the user's to change. It reads at most
  four at a time on each instance. A file that has not arrived within 5 minutes is given up and the connection closed, also
  when `Beacon:RequestLimits:ApiTimeoutSeconds` is `0`; a shorter request timeout ends it earlier.
- **Audit.** Each step writes one event with ids, counts and codes only, never a file name, title or text:

| Action | When |
|---|---|
| `knowledge_sources.upload_requested` | A file is accepted for reading. Details: `taskId`, `bytes`. |
| `knowledge_sources.document_uploaded` | Its text is stored or changed. Details: `taskId`, `documentId`, `outcome`, `bytes`, `leftOut`. |
| `knowledge_sources.upload_failed` | It was refused or could not be read. Details: `taskId`, `reason` (a code). |
| `knowledge_sources.document_archived` | A document is deleted. Details: `documentId`. |

- **Source keys are reserved.** Beacon stores uploaded documents under `upload:{sourceId}`, a prefix a host application
  cannot use for its own documents.

## Related pages

- [Document Push API](/mcp/push-api/): documents another system writes into a project.
- [Confluence Knowledge Sources](/mcp/confluence/): pages Beacon reads from Confluence Cloud.
- [Questions and Answers](/mcp/questions-and-answers/): short answers curators write in Beacon.
- [Deployment locks](/security/deployment-locks/) and [Settings reference](/security/settings-reference/#knowledge-sources).
