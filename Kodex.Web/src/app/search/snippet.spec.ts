import { Hit } from '../api';
import { groupHits, nearHit, snippetParts } from './snippet';

const O = '\uE000';
const C = '\uE001';

describe('nearHit', () => {
  it('cuts a long start down to the words before the hit', () => {
    expect(nearHit(`одно два три четыре ${O}слой${C} бетона`, 12)).toEqual([{ text: '…три четыре ', hit: false }, { text: 'слой', hit: true }, { text: ' бетона', hit: false }]);
  });

  it('leaves a short start and a snippet without hits alone', () => {
    expect(nearHit(`про ${O}слой${C}`)[0].text).toBe('про ');
    expect(nearHit('название документа целиком, без найденных слов')[0].text).toBe('название документа целиком, без найденных слов');
  });
});

describe('snippetParts', () => {
  it('splits a text with one hit', () => {
    expect(snippetParts(`a ${O}b${C} c`)).toEqual([
      { text: 'a ', hit: false },
      { text: 'b', hit: true },
      { text: ' c', hit: false },
    ]);
  });

  it('keeps two hits in a row apart', () => {
    expect(snippetParts(`${O}x${C}${O}y${C}`)).toEqual([
      { text: 'x', hit: true },
      { text: 'y', hit: true },
    ]);
  });

  it('leaves < and & as they are', () => {
    expect(snippetParts('x < y & z')).toEqual([{ text: 'x < y & z', hit: false }]);
  });

  it('takes an unclosed tail as a hit', () => {
    expect(snippetParts(`${O}tail`)).toEqual([{ text: 'tail', hit: true }]);
  });

  it('takes an unopened head as plain text', () => {
    expect(snippetParts(`head${C}`)).toEqual([{ text: 'head', hit: false }]);
  });

  it('gives nothing for nothing', () => {
    expect(snippetParts('')).toEqual([]);
  });
});

const hit = (documentId: string, page: number): Hit => ({ documentId, designation: documentId, title: 't' + documentId, section: 's', page, snippet: '', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false });

describe('groupHits', () => {
  it('keeps the order of first appearance and collects later hits under the document', () => {
    const groups = groupHits([hit('b', 1), hit('a', 2), hit('b', 5), hit('c', 1), hit('a', 7)]);
    expect(groups.map((g) => g.documentId)).toEqual(['b', 'a', 'c']);
    expect(groups[0].hits.map((h) => h.page)).toEqual([1, 5]);
    expect(groups[1].hits.map((h) => h.page)).toEqual([2, 7]);
    expect(groups[0]).toMatchObject({ designation: 'b', title: 'tb', section: 's' });
  });
});
