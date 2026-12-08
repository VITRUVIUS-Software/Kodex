import { Mark } from '../api';

export interface Segment { text: string; marks: Mark[] }

/** The text without whitespace, and for every kept character its offset in the original. */
function collapse(text: string): { flat: string; at: number[] } {
  let flat = '';
  const at: number[] = [];
  for (let i = 0; i < text.length; i++) {
    if (/\s/.test(text[i])) continue;
    flat += text[i];
    at.push(i);
  }
  return { flat, at };
}

/**
 * Where the quote first stands in the text; null when it is not there. Whitespace does not count: the stored text and the page
 * of a PDF put spaces and line ends in different places, and a mark made on one is shown on the other.
 */
function find(flat: string, at: number[], quote: string): [number, number] | null {
  const q = quote.replace(/\s+/g, '');
  const i = q ? flat.indexOf(q) : -1;
  return i < 0 ? null : [at[i], at[i + q.length - 1] + 1];
}

/** Places in a page's text: the first of every quote (null when it is not there), and every place of the words, each a whole word. */
export function findIn(text: string, quotes: string[], words: string[]): { quotes: ([number, number] | null)[]; words: [number, number][] } {
  const { flat, at } = collapse(text);
  const places: [number, number][] = [];
  if (words.length) {
    const any = words.map((w) => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|');
    for (const m of text.matchAll(new RegExp(`(?<![\\p{L}\\p{N}])(?:${any})(?![\\p{L}\\p{N}])`, 'giu'))) places.push([m.index, m.index + m[0].length]);
  }
  return { quotes: quotes.map((q) => find(flat, at, q)), words: places };
}

/** The page text cut at every mark's edges; each segment carries the marks covering it. Every character is in exactly one segment. */
export function markRanges(text: string, marks: Mark[]): Segment[] {
  const { flat, at } = collapse(text);
  const ranges = marks.flatMap((m) => {
    const r = find(flat, at, m.quote);
    return r ? [{ mark: m, start: r[0], end: r[1] }] : [];
  });
  const cuts = [...new Set([0, text.length, ...ranges.flatMap((r) => [r.start, r.end])])].sort((a, b) => a - b);
  const segments: Segment[] = [];
  for (let i = 0; i + 1 < cuts.length; i++) {
    const [start, end] = [cuts[i], cuts[i + 1]];
    segments.push({ text: text.slice(start, end), marks: ranges.filter((r) => r.start <= start && end <= r.end).map((r) => r.mark) });
  }
  return segments;
}

/** The marks whose quote is not on the page (any more). */
export function missingMarks(text: string, marks: Mark[]): Mark[] {
  const { flat, at } = collapse(text);
  return marks.filter((m) => !find(flat, at, m.quote));
}
