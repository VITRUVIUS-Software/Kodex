import { Mark } from '../api';

export interface Segment { text: string; marks: Mark[] }

/** The text with each run of whitespace as one space, and for every kept character its offset in the original. */
function collapse(text: string): { flat: string; at: number[] } {
  let flat = '';
  const at: number[] = [];
  for (let i = 0; i < text.length; i++) {
    if (/\s/.test(text[i])) {
      if (flat.endsWith(' ')) continue;
      flat += ' ';
    } else flat += text[i];
    at.push(i);
  }
  return { flat, at };
}

/** Where the quote first stands in the text, whitespace runs counted as equal; null when it is not there. */
function find(flat: string, at: number[], quote: string): [number, number] | null {
  const q = quote.replace(/\s+/g, ' ').trim();
  const i = q ? flat.indexOf(q) : -1;
  if (i < 0) return null;
  // The quote ends on a non-space, so its last character is one original character.
  return [at[i], at[i + q.length - 1] + 1];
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
