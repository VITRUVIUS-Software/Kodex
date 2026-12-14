import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Favorite, Hit, Info, Mark, Me, Pack, Section } from '../api';
import { Session, authInterceptor } from '../session';
import { Search } from './search';

const O = '\uE000';
const C = '\uE001';

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: true, sso: false, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'p1', name: 'Асанов Серик', admin: false };

const hit = (documentId: string, page: number, snippet = `текст ${O}слой${C} <b>`): Hit => ({
  documentId, designation: 'СП ' + documentId, title: 'Название ' + documentId, section: 'Бетоны', page, snippet, validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false,
});

const pack = (id: string, name: string, docs: string[]): Pack => ({
  id, name, visibility: 'organization', owner: null, mine: false, sharedWith: [],
  // An id with «!» in front is a document gone from the library.
  documents: docs.map((d) => ({ id: d.replace('!', ''), designation: null, title: d, section: '', status: d.startsWith('!') ? ('missing' as const) : ('indexed' as const), validity: 'in-force' as const, replacedBy: null, validitySynced: false, ocr: false })),
});

const sections: Section[] = [{ section: 'Бетоны', count: 5 }, { section: 'Пожарная безопасность', count: 2 }];

describe('Search page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([{ path: 'search', component: Search }, { path: 'documents/:id', component: Search }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const searches = () => http.match((r) => r.url === '/api/norms/search');
  /** The search requests `open` answered. */
  let asked: TestRequest[] = [];
  /** The marks and favourites requests `open` answered. */
  let personal = 0;

  /** Opens the page; answers the requests it makes at once. */
  async function open(url: string, answer: { hits?: Hit[]; packs?: Pack[]; me?: boolean; favorites?: Favorite[]; marks?: Mark[] } = {}) {
    if (answer.me) localStorage.setItem('kodex.key', 'kdx_abc');
    const session = TestBed.inject(Session);
    const loaded = session.load();
    http.expectOne('/api/info').flush(info);
    if (answer.me) {
      await new Promise((r) => setTimeout(r));
      http.expectOne('/api/me').flush(me);
    }
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl(url, Search);
    await new Promise((r) => setTimeout(r));
    http.match('/api/packs').forEach((r) => r.flush(answer.packs ?? []));
    http.match((r) => r.url === '/api/norms/sections').forEach((r) => r.flush(sections));
    const mine = [...http.match('/api/favorites'), ...http.match('/api/marks')];
    personal = mine.length;
    mine.forEach((r) => r.flush(r.request.url === '/api/marks' ? (answer.marks ?? []) : (answer.favorites ?? [])));
    asked = searches();
    asked.forEach((r) => r.flush(answer.hits ?? []));
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  async function settle() {
    await new Promise((r) => setTimeout(r));
    harness.detectChanges();
  }

  const text = () => page.textContent ?? '';

  it('sends nothing for an empty box', async () => {
    await open('/search');
    expect(asked).toEqual([]);
  });

  it('starts with a search box, the documents opened last and the sections, the largest first', async () => {
    localStorage.setItem('kodex.recent', JSON.stringify([{ id: 'r', designation: 'СП 1', title: 'Недавний', page: 7 }]));
    await open('/search?q=%20%20');
    expect(page.querySelector('.home input[type=search]')).not.toBeNull();
    expect(page.querySelector('.docs a')?.getAttribute('href')).toBe('/documents/r?page=7');
    expect([...page.querySelectorAll('.tiles b')].map((b) => b.textContent)).toEqual(['Бетоны', 'Пожарная безопасность']);
    const form = page.querySelector('.home form') as HTMLFormElement;
    form.querySelector('input')!.value = ' 2.04-01 ';
    form.dispatchEvent(new Event('submit'));
    await settle();
    expect(TestBed.inject(Router).url).toBe('/search?q=2.04-01');
    http.match((r) => r.url === '/api/norms/sections').forEach((r) => r.flush([]));
    searches().forEach((r) => r.flush([]));
  });

  it('lists the documents of a section without a query, and narrows them by typing', async () => {
    await open('/search?section=Бетоны');
    expect(asked).toEqual([]);
    const listed = http.expectOne((r) => r.url === '/api/norms/documents');
    expect(listed.request.params.get('section')).toBe('Бетоны');
    const row = (id: string, title: string, status = 'indexed') => ({ id, designation: 'СП ' + id, title, section: 'Бетоны', status });
    listed.flush([row('1', 'Тяжёлые бетоны'), row('2', 'Лёгкие бетоны', 'scan')]);
    await settle();
    expect(page.querySelectorAll('.docs a').length).toBe(2);
    const box = page.querySelector('.narrow input') as HTMLInputElement;
    box.value = 'сп 2';
    box.dispatchEvent(new Event('input'));
    await settle();
    expect([...page.querySelectorAll('.docs .name')].map((n) => n.textContent)).toEqual(['Лёгкие бетоны']);
    expect(page.querySelector('.docs')?.textContent).toContain('скан');
  });

  it('looks for any of the words when all of them together are nowhere, and says so', async () => {
    await open('/search?q=слой бетона');
    const [again] = searches();
    expect(again.request.params.get('q')).toBe('слой or бетона');
    again.flush([hit('a', 1)]);
    await settle();
    expect(page.querySelectorAll('article').length).toBe(1);
    expect(text()).toContain('есть хотя бы часть из них');
  });

  it('sends nothing for a box that is blank after trimming', async () => {
    await open('/search?q=%20%20');
    expect(asked).toEqual([]);
  });

  it('remembers its address for «К результатам поиска» of a document', async () => {
    await open('/search?q=слой&pack=k1', { packs: [pack('k1', 'Базовый', [])] });
    expect(sessionStorage.getItem('kodex.search')).toBe('/search?q=%D1%81%D0%BB%D0%BE%D0%B9&pack=k1');
  });

  it('asks with limit 50 and the chosen pack and section', async () => {
    await open('/search?q=слой&pack=k1&section=Бетоны', { packs: [pack('k1', 'Базовый', [])] });
    expect(asked.length).toBe(1);
    const params = asked[0].request.params;
    expect(params.get('q')).toBe('слой');
    expect(params.get('limit')).toBe('50');
    expect(params.get('pack')).toBe('k1');
    expect(params.get('section')).toBe('Бетоны');
  });

  it('counts the places and the documents', async () => {
    await open('/search?q=слой', { hits: [hit('a', 1), hit('a', 2), hit('b', 3)] });
    expect(page.querySelector('h1')?.textContent).toContain('3 места в 2 документах');
  });

  it('tags a recognized document «распознан» in the hits and in a section’s list', async () => {
    await open('/search?q=слой', { hits: [{ ...hit('a', 1), ocr: true }, hit('b', 1)] });
    const cards = page.querySelectorAll('article');
    expect(cards[0].querySelector('.title .ocr-tag')?.textContent).toBe('распознан');
    expect(cards[1].querySelector('.ocr-tag')).toBeNull();

    await harness.navigateByUrl('/search?section=Бетоны', Search);
    http.match((r) => r.url === '/api/norms/sections').forEach((r) => r.flush(sections));
    http.expectOne((r) => r.url === '/api/norms/documents').flush([
      { id: '1', designation: 'СП 1', title: 'Кладка', section: 'Бетоны', status: 'indexed', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: true },
      { id: '2', designation: 'СП 2', title: 'Бетоны', section: 'Бетоны', status: 'indexed', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false },
    ]);
    await settle();
    expect([...page.querySelectorAll('.docs .name')].map((n) => n.textContent)).toEqual(['Кладкараспознан', 'Бетоны']);
  });

  it('shows a card per document with at most 2 hits and a link to the rest', async () => {
    await open('/search?q=слой', { hits: [hit('a', 1), hit('a', 2), hit('a', 3), hit('a', 4), hit('b', 9)] });
    const cards = page.querySelectorAll('article');
    expect(cards.length).toBe(2);
    const first = cards[0];
    expect(first.querySelector('.des')?.textContent).toContain('СП a');
    expect(first.textContent).toContain('Название a');
    expect(first.querySelectorAll('.hit').length).toBe(2);
    const more = [...first.querySelectorAll('a')].find((a) => a.textContent?.includes('Ещё 2 места в документе'));
    expect(more?.getAttribute('href')).toBe('/documents/a?page=3&q=%D1%81%D0%BB%D0%BE%D0%B9');
    expect(cards[1].textContent).not.toContain('Ещё');
  });

  it('links a hit to its page and renders the snippet as text, the hit bold', async () => {
    await open('/search?q=слой', { hits: [hit('a', 47)] });
    const link = page.querySelector('a.hit') as HTMLAnchorElement;
    expect(link.getAttribute('href')).toBe('/documents/a?page=47&q=%D1%81%D0%BB%D0%BE%D0%B9');
    expect(link.querySelector('b')?.textContent).toBe('слой');
    expect(link.textContent).toContain('<b>');
    expect(link.querySelectorAll('b').length).toBe(1);
  });

  it('shows the text of a snippet as it is, without spaces added around the parts', async () => {
    await open('/search?q=слой', { hits: [hit('a', 1, `слой, ${O}толщина${C} бетона`), hit('b', 1, `${O}бетон${C}ный < & x`)] });
    const links = [...page.querySelectorAll('.hit .snippet')].map((a) => a.textContent);
    expect(links).toEqual(['слой, толщина бетона', 'бетонный < & x']);
  });

  it('asks to narrow the query when the answer is as long as the limit', async () => {
    await open('/search?q=слой', { hits: Array.from({ length: 50 }, (_, i) => hit('d' + i, 1)) });
    expect(text()).toContain('Это 50 самых подходящих мест.');
  });

  it('does not ask for that when the answer is shorter', async () => {
    await open('/search?q=слой', { hits: [hit('a', 1)] });
    expect(text()).not.toContain('самых подходящих');
  });

  it('says so when nothing is found', async () => {
    await open('/search?q=слой');
    expect(text()).toContain('Ничего не нашлось.');
  });

  it('lists the visible packs with their documents and picks one into the address', async () => {
    await open('/search?q=слой', { hits: [hit('a', 1)], packs: [pack('k1', 'Базовый', ['a', 'b', '!gone']), pack('k2', 'СТО', ['c'])] });
    const labels = [...page.querySelectorAll('.filters label')].map((l) => l.textContent?.replace(/\s+/g, ' ').trim());
    expect(labels).toContain('Везде');
    expect(labels).toContain('Базовый');
    expect(labels).toContain('СТО');
    expect(page.querySelector('article .chip')?.textContent).toContain('Базовый');
    expect(page.querySelector('article')?.textContent).not.toContain('СТО');

    const radio = [...page.querySelectorAll<HTMLInputElement>('input[name=pack]')][1];
    radio.click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/search?q=%D1%81%D0%BB%D0%BE%D0%B9&pack=k1');
    http.match((r) => r.url === '/api/norms/sections').forEach((r) => r.flush(sections));
    searches().forEach((r) => r.flush([]));
  });

  it('lists the sections with counts, and drops the section when the pack changes', async () => {
    await open('/search?q=слой&pack=k1&section=Бетоны', { packs: [pack('k1', 'Базовый', []), pack('k2', 'СТО', [])] });
    const labels = [...page.querySelectorAll('.filters label')].map((l) => l.textContent?.replace(/\s+/g, ' ').trim());
    expect(labels).toContain('Бетоны 5');
    expect(labels).toContain('Пожарная безопасность 2');
    [...page.querySelectorAll<HTMLInputElement>('input[name=pack]')][2].click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/search?q=%D1%81%D0%BB%D0%BE%D0%B9&pack=k2');
    http.match((r) => r.url === '/api/norms/sections').forEach((r) => r.flush(sections));
    searches().forEach((r) => r.flush([]));
  });

  describe('anonymous', () => {
    it('has no document filters and no star, and does not ask for marks or favourites', async () => {
      await open('/search?q=слой', { hits: [hit('a', 1)] });
      expect(text()).not.toContain('Только с моими пометками');
      expect(text()).not.toContain('Только избранное');
      expect(page.querySelector('.star')).toBeNull();
      expect(personal).toBe(0);
    });
  });

  describe('signed in', () => {
    const favorite = (id: string): Favorite => ({ documentId: id, designation: null, title: id, status: 'indexed', addedAt: '' });
    const mark = (documentId: string, mine: boolean): Mark => ({
      id: 'm' + documentId, documentId, page: 1, quote: 'q', note: null, visibility: 'organization',
      document: { designation: null, title: '', status: 'indexed' }, sharedWith: [], owner: { id: 'x', name: 'x' }, mine, createdAt: '',
    });
    const hits = [hit('a', 1), hit('b', 1), hit('c', 1)];

    const cards = () => [...page.querySelectorAll('article')].map((c) => c.querySelector('.des')?.textContent?.trim());
    const tick = async (label: string) => {
      const box = [...page.querySelectorAll('.filters label')].find((l) => l.textContent?.includes(label))?.querySelector('input') as HTMLInputElement;
      box.click();
      await settle();
    };

    it('keeps only the documents with my marks', async () => {
      await open('/search?q=слой', { me: true, hits, marks: [mark('b', true), mark('c', false)] });
      expect(cards()).toEqual(['СП a', 'СП b', 'СП c']);
      await tick('Только с моими пометками');
      expect(cards()).toEqual(['СП b']);
    });

    it('keeps only the favourites', async () => {
      await open('/search?q=слой', { me: true, hits, favorites: [favorite('c')] });
      await tick('Только избранное');
      expect(cards()).toEqual(['СП c']);
      expect(page.querySelector('h1')?.textContent).toContain('1 место в 1 документе');
    });

    it('toggles a favourite with the star', async () => {
      await open('/search?q=слой', { me: true, hits: [hit('a', 1)], favorites: [] });
      const star = page.querySelector('.star') as HTMLButtonElement;
      expect(star.getAttribute('aria-pressed')).toBe('false');
      star.click();
      http.expectOne((r) => r.method === 'PUT' && r.url === '/api/favorites/a').flush(null, { status: 204, statusText: '' });
      await settle();
      expect(star.getAttribute('aria-pressed')).toBe('true');
      star.click();
      http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/favorites/a').flush(null, { status: 204, statusText: '' });
      await settle();
      expect(star.getAttribute('aria-pressed')).toBe('false');
    });
  });
});
