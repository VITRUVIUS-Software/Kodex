import { Mark } from '../api';
import { markRanges, missingMarks } from './marks';

const m = (quote: string, id = quote): Mark => ({
  id, documentId: 'd', page: 1, quote, note: null, visibility: 'private',
  document: { designation: null, title: '', status: 'indexed' }, sharedWith: [], owner: { id: 'p', name: 'p' }, mine: true, createdAt: '',
});

/** Segments as `text` or `text(ids)` for short expectations. */
const show = (text: string, marks: Mark[]) =>
  markRanges(text, marks).map((s) => (s.marks.length ? `${s.text}(${s.marks.map((x) => x.id).join(',')})` : s.text));

describe('markRanges', () => {
  it('cuts the text around a mark', () => {
    expect(show('abc def ghi', [m('def')])).toEqual(['abc ', 'def(def)', ' ghi']);
  });

  it('gives the whole text as one segment without marks', () => {
    expect(show('abc', [])).toEqual(['abc']);
  });

  it('highlights only the first occurrence of a quote', () => {
    expect(show('ab ab', [m('ab')])).toEqual(['ab(ab)', ' ab']);
  });

  it('leaves the text whole when the quote is not on the page', () => {
    expect(show('abc def', [m('xyz')])).toEqual(['abc def']);
  });

  it('cuts overlapping marks so every character is there once', () => {
    const text = 'abc def ghi';
    const marks = [m('abc de', 'x'), m('c def', 'y')];
    expect(show(text, marks)).toEqual(['ab(x)', 'c de(x,y)', 'f(y)', ' ghi']);
    expect(markRanges(text, marks).map((s) => s.text).join('')).toBe(text);
  });

  it('matches a quote whose whitespace differs from the text, and keeps the text as it is', () => {
    const text = 'один  два\nтри четыре';
    expect(show(text, [m('два три', 'x')])).toEqual(['один  ', 'два\nтри(x)', ' четыре']);
    expect(show(text, [m(' один\n два ', 'y')])).toEqual(['один  два(y)', '\nтри четыре']);
  });

  it('keeps < and & as plain text', () => {
    expect(show('a < b & c', [m('<')])).toEqual(['a ', '<(<)', ' b & c']);
  });
});

describe('missingMarks', () => {
  it('lists the marks whose quote is not on the page', () => {
    const gone = m('xyz');
    expect(missingMarks('abc def', [m('abc'), gone, m('abc\n def')])).toEqual([gone]);
  });

  it('counts an empty quote as missing', () => {
    const blank = m('  ');
    expect(missingMarks('abc', [blank])).toEqual([blank]);
  });
});
