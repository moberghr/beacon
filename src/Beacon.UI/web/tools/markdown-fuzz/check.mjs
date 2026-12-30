// Renders random markup "typed in a Word document" with the viewer's Markdown library and reports what did not stay text.
// By hand, after a change of MarkdownText.cs or a new version of marked; not part of the build. From the repository root:
//
//   BEACON_MARKDOWN_FUZZ=/tmp/cases.jsonl BEACON_MARKDOWN_FUZZ_SEED=1 \
//     dotnet test src/Beacon.Tests --framework net10.0 --filter "FullyQualifiedName~TypedMarkupTests.WriteFuzzCases"
//   node src/Beacon.UI/web/tools/markdown-fuzz/check.mjs /tmp/cases.jsonl
//
// Exits 1 when a tag, image, link to elsewhere or other block came to life. Text that differs is only counted and shown.
import fs from 'node:fs';
import readline from 'node:readline';
import { JSDOM } from 'jsdom';
import { marked } from 'marked';

const { document } = new JSDOM('').window;
const blocks = { paragraph: [], heading: ['H1'], item: ['UL', 'LI'], cell: ['TABLE', 'THEAD', 'TBODY', 'TR', 'TH', 'TD'] };
const oneLine = text => text.replace(/\s+/g, ' ').trim();
const found = { element: [], link: [], text: [] };
let count = 0;

for await (const line of readline.createInterface({ input: fs.createReadStream(process.argv[2]) })) {
  const { shape, text, markdown } = JSON.parse(line);
  count++;
  const template = document.createElement('template');
  template.innerHTML = marked.parse(markdown, { async: false });
  const elements = [...template.content.querySelectorAll('*')];
  const links = elements.filter(x => x.tagName === 'A');
  const allowed = ['P', 'BR', 'A', ...blocks[shape]];
  for (const lineBreak of elements.filter(x => x.tagName === 'BR')) {
    lineBreak.replaceWith(' ');
  }

  let shown = oneLine(template.content.textContent);
  if (shape === 'paragraph') {
    shown = shown.replace(/^before ?/, '').replace(/ ?after$/, '');
  } else if (shape === 'cell') {
    shown = shown.replace(/^h ?/, '');
  }

  const isAddress = x => {
    const target = decodeURI(x.getAttribute('href')).replace(/^(http:\/\/|mailto:)/, '');
    return target === x.textContent.replace(/^(http:\/\/|mailto:)/i, '');
  };
  let kind = null;
  if (elements.some(x => !allowed.includes(x.tagName)) || blocks[shape].some(x => x !== 'TR' && elements.filter(y => y.tagName === x).length !== 1)) {
    kind = 'element';
  } else if (!links.every(isAddress)) {
    kind = 'link';
  } else if (shown !== oneLine(text)) {
    kind = 'text';
  }

  if (kind) {
    found[kind].push({ shape, text, markdown, shown });
  }
}

console.log(`${count} cases: ${Object.entries(found).map(([kind, cases]) => `${cases.length} ${kind}`).join(', ')}`);
for (const [kind, cases] of Object.entries(found)) {
  for (const example of cases.toSorted((a, b) => a.text.length - b.text.length).slice(0, 8)) {
    console.log(kind, JSON.stringify(example));
  }
}

process.exitCode = found.element.length + found.link.length > 0 ? 1 : 0;
