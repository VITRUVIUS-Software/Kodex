import { Hit } from '../api';

const OPEN = '\uE000';
const CLOSE = '\uE001';

/** A snippet as plain parts: a hit sits between U+E000 and U+E001. An unclosed hit runs to the end, a stray close is dropped. */
export function snippetParts(s: string): { text: string; hit: boolean }[] {
  const parts: { text: string; hit: boolean }[] = [];
  let hit = false;
  for (const piece of s.split(/([\uE000\uE001])/)) {
    if (piece === OPEN || piece === CLOSE) hit = piece === OPEN;
    else if (piece) parts.push({ text: piece, hit });
  }
  return parts;
}

/** The parts from a little before the first hit: in a narrow list the start of a long snippet would hide it. */
export function nearHit(s: string, before = 30): { text: string; hit: boolean }[] {
  const parts = snippetParts(s);
  const [first, ...rest] = parts;
  if (!first || first.hit || !rest.length || first.text.length <= before) return parts;
  return [{ text: '…' + first.text.slice(-before).replace(/^\S*\s/, ''), hit: false }, ...rest];
}

export interface HitGroup { documentId: string; designation: string | null; title: string; section: string; hits: Hit[] }

/** The hits of one document together, documents in the order of their first hit. */
export function groupHits(hits: Hit[]): HitGroup[] {
  const groups = new Map<string, HitGroup>();
  for (const h of hits) {
    const group = groups.get(h.documentId);
    if (group) group.hits.push(h);
    else groups.set(h.documentId, { documentId: h.documentId, designation: h.designation, title: h.title, section: h.section, hits: [h] });
  }
  return [...groups.values()];
}
