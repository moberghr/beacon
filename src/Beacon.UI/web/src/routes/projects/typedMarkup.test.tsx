import { describe, expect, it } from 'vitest';
import { render } from '@testing-library/react';
import { DocSectionContent } from './DocSectionContent';
import cases from '@/test/fixtures/typed-markup.json';

// What the converter of uploaded Word files really writes (TypedMarkupTests.cs records and pins it): rendered as the page
// does, it may show the block it was put in and links whose text is their address, and nothing the author only typed.
const shapes = {
  paragraph: ['p'],
  heading: ['h1'],
  item: ['ol', 'li'],
  cell: ['table', 'thead', 'tr', 'th'],
} as const;

const oneLine = (text: string) => text.replaceAll('\uFEFF', '').replace(/[\s\u0085]+/g, ' ').trim();

describe('markup typed in an uploaded Word document', () => {
  it.each(Object.keys(shapes) as (keyof typeof shapes)[])('stays text in a %s', shape => {
    const wrong = cases.flatMap(x => {
      const { container } = render(<DocSectionContent content={x[shape]} />);
      const root = container.querySelector('.doc-section-markdown');
      const elements = [...(root?.querySelectorAll('*') ?? [])];
      const links = elements.filter(y => y.tagName === 'A');
      const isWrong =
        elements.some(y => y.tagName !== 'A' && !(shapes[shape] as readonly string[]).includes(y.tagName.toLowerCase())) ||
        shapes[shape].some(y => root?.querySelectorAll(y).length !== 1) ||
        links.some(y => {
          const href = y.getAttribute('href');
          // An address the page does not open (xmpp:) loses its target and goes nowhere.
          if (href == null) {
            return false;
          }
          const address = (text: string) => text.replace(/^(http:\/\/|mailto:)/, '');
          return address(decodeURI(href)) !== address(y.textContent ?? '');
        }) ||
        oneLine(root?.textContent ?? '') !== oneLine(x.typed);
      return isWrong ? [{ typed: x.typed, html: root?.innerHTML }] : [];
    });

    expect(wrong).toEqual([]);
  });
});
