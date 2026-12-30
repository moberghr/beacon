# Word files other programs saved

`SavedWordFileTests` reads these. None was written or changed by hand; none was saved by Microsoft Word, which was not
available. The text is made up, and text named `SECRET…` is in the file but not on its pages.

| File | Made with | Holds |
|---|---|---|
| `hidden-text.docx` | LibreOffice | Text hidden directly, by a paragraph style, by a style based on it, by a character style, and shown again by its own format |
| `tracked-text.docx` | LibreOffice, changes recorded | An insertion, two deletions and a moved paragraph |
| `tracked-table.docx` | LibreOffice, changes recorded | A deleted row and a deleted column |
| `merged-cells.docx` | LibreOffice | A cell over two columns and one over two rows |
| `fields.docx` | LibreOffice | `SET`, `ASK` with the `REF` that shows its answer, `PAGE`, and a link |
| `content-controls.docx` | LibreOffice | A control showing its prompt, and one filled in |
| `notes-and-boxes.docx` | LibreOffice | A footnote, an endnote, a comment, a shape with text and a text frame (each also as a fallback) |
| `headings-and-lists.docx` | LibreOffice | A title, headings, a bulleted and a numbered list |
| `building-blocks.docx` | LibreOffice | A glossary whose `Normal` style hides text. LibreOffice cannot make one: `make.py` builds a small document with it, LibreOffice opens that, adds a sentence and saves it with the glossary |
| `open-xml-sdk.docx` | Open XML SDK 3.3.0 | A heading, a paragraph, one hidden by its style, and a table. The package names the document's type only as the default of `.xml` |

The LibreOffice files were made with version 26.8.3 by `make.py`, in a throwaway container:

```sh
apt-get install --no-install-recommends libreoffice-writer python3-uno
soffice --headless --accept="socket,host=localhost,port=2002;urp;" &
python3 make.py <output folder>
```

The Open XML SDK file: `WordprocessingDocument.Create`, `AddMainDocumentPart`, `AddNewPart<StyleDefinitionsPart>`, with one
`Paragraph` or `Table` for each thing listed.

When a file is made again, its dates change and nothing else should; the tests check that each still holds what it is for.
