/** «Свод правил Республики Казахстан (СП РК)» as people call it, «СП РК», and the rest; a name without a short form stays whole. */
export function sectionName(section: string): { short: string; rest: string } {
  const m = /^(.+?)\s*\(([^()]{2,20})\)\s*$/.exec(section);
  return m ? { short: m[2], rest: m[1] } : { short: section, rest: '' };
}
