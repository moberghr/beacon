// Numbered procedures in the rendered pages (the .md and llms*.txt outputs come from the source and never see this):
// a page whose H2s count up from 1 ("Step 1: Start PostgreSQL", "1. Add the packages") reads as one sequence. Each
// numbered heading and everything up to the next H2 becomes <section class="bx-step" data-step="1">, which docs.css
// hangs on a rail with the number in it. The words are untouched: the prefix stays in the heading, in a span that is
// only hidden visually, so anchors, the table of contents, search and screen readers keep "Step 1: …".

/** @typedef {import('./rehype-tables.mjs').Node} Node */

const PREFIX = /^((?:Step )?(\d+)[.:]\s+)(?=\S)/;

/** The number an H2 starts with, and the text that carries it. @param {Node} node */
function stepOf(node) {
  const first = node.tagName === 'h2' ? node.children?.[0] : undefined;
  const match = first?.type === 'text' ? PREFIX.exec(first.value ?? '') : null;
  return match ? { prefix: match[1], number: Number(match[2]) } : undefined;
}

/** @param {Node[]} nodes */
function countsUpFromOne(nodes) {
  const numbers = nodes.flatMap((node) => stepOf(node)?.number ?? []);
  return numbers.length > 1 && numbers.every((number, index) => number === index + 1);
}

/** @param {Node} heading @param {string} prefix */
function hidePrefix(heading, prefix) {
  const [first, ...rest] = heading.children ?? [];
  heading.children = [
    { type: 'element', tagName: 'span', properties: { className: ['bx-step__prefix'] }, children: [{ type: 'text', value: prefix }] },
    { type: 'text', value: (first.value ?? '').slice(prefix.length) },
    ...rest,
  ];
}

export function rehypeSteps() {
  return (/** @type {Node} */ tree) => {
    const nodes = tree.children ?? [];
    if (!countsUpFromOne(nodes)) {
      return;
    }
    /** @type {Node[]} */
    const output = [];
    /** @type {Node | undefined} */
    let section;
    for (const node of nodes) {
      const step = stepOf(node);
      if (step) {
        hidePrefix(node, step.prefix);
        section = { type: 'element', tagName: 'section', properties: { className: ['bx-step'], dataStep: String(step.number) }, children: [node] };
        output.push(section);
      } else if (section && node.tagName !== 'h2') {
        section.children?.push(node);
      } else {
        section = undefined;
        output.push(node);
      }
    }
    tree.children = output;
  };
}
