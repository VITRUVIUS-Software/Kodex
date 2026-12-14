import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Favorite, Hit, Info, Mark, Me, NormDocument, Pack, Page } from '../api';
import { Session, authInterceptor } from '../session';
import { DocumentPage } from './document';
import { PDFJS } from './pdf-view';

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: true, sso: false, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'p1', name: 'Асанов Серик', admin: false };

const TEXT = '6.1 Изгиб < 2 & 3\n  напряжения в сжатом бетоне\nвторой абзац';

const doc = (change: Partial<NormDocument> = {}): NormDocument => ({
  id: 'd1', designation: 'СП РК EN 1992', title: 'Проектирование конструкций', section: 'Строительные конструкции',
  sourceUrl: 'https://egfntd.kz/d/1', fileName: 'sp.pdf', entry: null, format: 'docx', status: 'indexed', reason: null, pageCount: 225,
  validity: 'in-force', replacedBy: null, replacedById: null, validityNote: null, validitySetAt: null, validitySynced: false, ocr: false, ...change,
});

const mark = (id: string, change: Partial<Mark> = {}): Mark => ({
  id, documentId: 'd1', page: 83, quote: 'напряжения в сжатом', note: null, visibility: 'private',
  document: { designation: 'СП РК EN 1992', title: '', status: 'indexed' }, sharedWith: [], owner: { id: 'p1', name: 'Асанов Серик' },
  mine: true, createdAt: '2026-12-02T10:00:00Z', ...change,
});

const pack = (id: string, name: string, change: Partial<Pack> = {}): Pack => ({
  id, name, visibility: 'private', owner: { id: 'p1', name: '' }, mine: true, sharedWith: [], documents: [], ...change,
});
const inPack = [{ id: 'd1', designation: null, title: '', section: '', status: 'indexed' as const, validity: 'in-force' as const, replacedBy: null, validitySynced: false, ocr: false }];

/** What the fake service answers to the GETs; tests change it before a reload. */
interface State {
  doc: NormDocument | { error: string };
  text: string;
  marks: Mark[];
  packs: Pack[];
  favorites: Favorite[];
  hits: Hit[];
}

/** pdf.js as far as the page uses it: «draws» every page at once with the text it is given. */
const opened: { url: string; headers: Record<string, string> }[] = [];
let fileError: unknown = null;
let pdfPages: string[] = [];
let shownPage = 0;
let bus: Record<string, (e: unknown) => void> = {};
const pdfjs = {
  lib: {
    getDocument: ({ url, httpHeaders }: { url: string; httpHeaders: Record<string, string> }) => {
      opened.push({ url, headers: httpHeaders });
      return { promise: fileError ? Promise.reject(fileError) : Promise.resolve({ numPages: pdfPages.length }), destroy: () => Promise.resolve() };
    },
  },
  viewer: {
    LinkTarget: { BLANK: 2 },
    EventBus: class { on(name: string, f: (e: unknown) => void) { bus[name] = f; } },
    PDFLinkService: class { setViewer() {} setDocument() {} },
    PDFViewer: class {
      currentScaleValue = '';
      container: HTMLElement;
      linkService: unknown;
      constructor(o: { container: HTMLElement; linkService: unknown }) {
        this.container = o.container;
        this.linkService = o.linkService;
      }
      setDocument(d: unknown) {
        const box = this.container.querySelector('.pdfViewer')!;
        box.replaceChildren();
        if (!d) return;
        pdfPages.forEach((text, i) => {
          const page = document.createElement('div');
          page.className = 'page';
          page.dataset['pageNumber'] = String(i + 1);
          page.innerHTML = '<div class="textLayer"><span></span></div>';
          page.querySelector('span')!.textContent = text;
          box.append(page);
        });
        bus['pagesinit']({});
      }
      scrollPageIntoView({ pageNumber }: { pageNumber: number }) { shownPage = pageNumber; }
    },
  },
} as never;

describe('Document page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let state: State;
  /** Every GET the page made, by URL with its params. */
  let asked: string[];

  beforeEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    window.getSelection()?.removeAllRanges();
    state = { doc: doc(), text: TEXT, marks: [], packs: [], favorites: [], hits: [] };
    asked = [];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: PDFJS, useValue: async () => pdfjs },
        provideRouter([{ path: 'documents/:id', component: DocumentPage }, { path: 'search', children: [] }, { path: 'packs/:id', children: [] }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    document.body.querySelectorAll('.p-menu, .p-confirmpopup, .p-select-overlay').forEach((e) => e.remove());
    http.verify();
  });

  function respond(r: TestRequest): void {
    const url = r.request.url;
    asked.push(r.request.urlWithParams);
    const pageMatch = /^\/api\/norms\/documents\/([^/]+)\/pages\/(\d+)$/.exec(url);
    if (url === '/api/norms/documents/d1') {
      if ('error' in state.doc) r.flush({ detail: state.doc.error }, { status: 404, statusText: '' });
      else r.flush(state.doc);
    } else if (url === '/api/norms/documents/d2') r.flush(doc({ id: 'd2', designation: 'СП РК 2.02', pageCount: 400 }));
    else if (pageMatch) {
      const n = Number(pageMatch[2]);
      const body: Page = { documentId: 'd1', designation: 'СП РК EN 1992', page: n, pageCount: 225, text: state.text };
      if (localStorage.getItem('kodex.key')) body.marks = state.marks.filter((m) => m.page === n);
      r.flush(body);
    } else if (url === '/api/marks') r.flush(state.marks);
    else if (url === '/api/packs') r.flush(state.packs);
    else if (url === '/api/favorites') r.flush(state.favorites);
    else if (url === '/api/norms/search') r.flush(state.hits);
    else if (url === '/api/people') r.flush([{ id: 'p2', name: 'Ержанов Т.' }]);
    else throw new Error('unexpected ' + url);
  }

  /** Answers the pending GETs until the page asks for nothing more. */
  async function settle() {
    for (let i = 0; i < 6; i++) {
      await new Promise((r) => setTimeout(r));
      http.match((r) => r.method === 'GET').forEach(respond);
      harness.detectChanges();
    }
  }

  async function open(url: string, who: 'anonymous' | Me = me) {
    if (who !== 'anonymous') localStorage.setItem('kodex.key', 'kdx_abc');
    const session = TestBed.inject(Session);
    const loaded = session.load();
    http.expectOne('/api/info').flush(info);
    if (who !== 'anonymous') {
      await new Promise((r) => setTimeout(r));
      http.expectOne('/api/me').flush(who);
    }
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl(url);
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const text = () => page.textContent ?? '';
  const url = () => TestBed.inject(Router).url;
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label || b.getAttribute('aria-label') === label) as HTMLButtonElement | undefined;
  const body = () => page.querySelector('.text') as HTMLElement;

  async function click(el: HTMLElement | undefined) {
    expect(el).toBeTruthy();
    el!.click();
    await settle();
  }

  /** Selects `quote` inside the page text (it must lie in one text node) and lets go of the mouse. */
  async function selectText(quote: string, root: HTMLElement = body()) {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    let node: Node | null;
    while ((node = walker.nextNode())) {
      const at = node.textContent!.indexOf(quote);
      if (at >= 0) {
        const range = document.createRange();
        range.setStart(node, at);
        range.setEnd(node, at + quote.length);
        window.getSelection()!.removeAllRanges();
        window.getSelection()!.addRange(range);
        document.dispatchEvent(new MouseEvent('mouseup', { bubbles: true }));
        await settle();
        return;
      }
    }
    throw new Error('no text ' + quote);
  }

  describe('reading', () => {
    it('loads the card and the asked page, and shows the page text exactly as it is', async () => {
      await open('/documents/d1?page=83');
      expect(asked).toContain('/api/norms/documents/d1');
      expect(asked).toContain('/api/norms/documents/d1/pages/83');
      expect(body().textContent).toBe(TEXT);
      expect(body().querySelector('b, mark')).toBeNull();
    });

    it('opens page 1 when the address has none', async () => {
      await open('/documents/d1');
      expect(asked).toContain('/api/norms/documents/d1/pages/1');
    });

    it('turns pages with the arrows and the number box, within 1…pageCount', async () => {
      await open('/documents/d1?page=83');
      await click(button('Следующая страница'));
      expect(url()).toBe('/documents/d1?page=84');
      await click(button('Предыдущая страница'));
      expect(url()).toBe('/documents/d1?page=83');

      const box = page.querySelector('input[aria-label="Номер страницы"]') as HTMLInputElement;
      box.value = '999';
      box.dispatchEvent(new Event('change'));
      await settle();
      expect(url()).toBe('/documents/d1?page=225');
      expect(box.value).toBe('225');
      box.value = '0';
      box.dispatchEvent(new Event('change'));
      await settle();
      expect(url()).toBe('/documents/d1?page=1');
      expect(button('Предыдущая страница')!.disabled).toBe(true);
    });

    it('clamps a page outside 1…pageCount in the address once the document is loaded, and asks only for the clamped page', async () => {
      await open('/documents/d1?page=9999&q=слой');
      expect(url()).toBe('/documents/d1?page=225&q=%D1%81%D0%BB%D0%BE%D0%B9');
      expect(asked.filter((a) => a.includes('/pages/'))).toEqual(['/api/norms/documents/d1/pages/225']);
      expect(page.querySelector('input[aria-label="Номер страницы"]') as HTMLInputElement).toHaveProperty('value', '225');
      expect(text()).not.toContain('Такой страницы нет');
    });

    it('clamps against the document it moves to, not the one it leaves', async () => {
      await open('/documents/d1?page=83');
      asked.length = 0;
      await harness.navigateByUrl('/documents/d2?page=300');
      await settle();
      expect(url()).toBe('/documents/d2?page=300');
      expect(asked.filter((a) => a.includes('/pages/'))).toEqual(['/api/norms/documents/d2/pages/300']);
      expect(text()).toContain('СП РК 2.02');
      expect(text()).not.toContain('СП РК EN 1992');
    });

    it('puts page 1 into the address for 0, a negative or a non-number', async () => {
      await open('/documents/d1?page=-3');
      expect(url()).toBe('/documents/d1?page=1');
    });

    it('leaves an address without a page alone', async () => {
      await open('/documents/d1');
      expect(url()).toBe('/documents/d1');
    });

    it('shows a scan that is no PDF with its status and the download button instead of the text', async () => {
      state.doc = doc({ format: 'unknown', status: 'scan', pageCount: 0, reason: null });
      await open('/documents/d1');
      expect(asked.some((a) => a.includes('/pages/'))).toBe(false);
      expect(page.querySelector('.text')).toBeNull();
      expect(page.querySelector('.status')?.textContent).toContain('Скан');
      expect(button('Скачать оригинал', page.querySelector('.status')!)).toBeTruthy();
    });

    it('shows why an unsupported file could not be read', async () => {
      state.doc = doc({ status: 'unsupported', pageCount: 0, reason: 'файл защищён паролем' });
      await open('/documents/d1');
      expect(page.querySelector('.status')?.textContent).toContain('файл защищён паролем');
      expect(page.querySelector('.text')).toBeNull();
    });

    it('says when the document is not there', async () => {
      state.doc = { error: 'not-found' };
      await open('/documents/d1');
      expect(text()).toContain('Такого нет, или он вам не виден.');
    });

    it('fills «Найти в документе» from ?q= and lists the pages found, a click jumps there', async () => {
      state.hits = [
        { documentId: 'd1', designation: null, title: '', section: '', page: 47, snippet: 'про слой < бетона', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false },
        { documentId: 'd1', designation: null, title: '', section: '', page: 52, snippet: 'ещё слой', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false },
      ];
      await open('/documents/d1?page=3&q=слой');
      expect((page.querySelector('input[aria-label="Найти в документе"]') as HTMLInputElement).value).toBe('слой');
      expect(asked).toContain('/api/norms/search?q=%D1%81%D0%BB%D0%BE%D0%B9&limit=50&document=d1');
      const found = [...page.querySelectorAll('.found button')];
      expect(found.length).toBe(2);
      expect(found[0].textContent).toContain('47');
      expect(found[0].textContent).toContain('про слой < бетона');
      expect(found[0].querySelector('b')?.textContent).toBe('слой');
      await click(found[1] as HTMLElement);
      expect(url()).toBe('/documents/d1?page=52&q=%D1%81%D0%BB%D0%BE%D0%B9');
    });

    it('searches the document from its box', async () => {
      await open('/documents/d1?page=3');
      const box = page.querySelector('input[aria-label="Найти в документе"]') as HTMLInputElement;
      box.value = 'бетон';
      box.form!.dispatchEvent(new Event('submit'));
      await settle();
      expect(url()).toBe('/documents/d1?page=3&q=%D0%B1%D0%B5%D1%82%D0%BE%D0%BD');
      expect(text()).toContain('В документе не нашлось');
    });
  });

  describe('the pages of a PDF', () => {
    const layer = (n: number) => page.querySelector(`.page[data-page-number="${n}"] .textLayer`) as HTMLElement;

    beforeEach(() => {
      vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} });
      opened.length = 0;
      fileError = null;
      pdfPages = ['первая страница', 'защитный\nслой бетона', 'третья'];
      shownPage = 0;
      bus = {};
      state.doc = doc({ format: 'pdf', pageCount: 3 });
    });

    it('come first, at the asked page and with the key; the stored text is not asked for', async () => {
      await open('/documents/d1?page=2');
      expect(opened).toEqual([{ url: '/api/norms/documents/d1/file', headers: { Authorization: 'Bearer kdx_abc' } }]);
      expect(shownPage).toBe(2);
      expect(asked.some((a) => a.includes('/pages/'))).toBe(false);
      await click(button('Следующая страница'));
      expect(shownPage).toBe(3);
      expect(opened.length).toBe(1);
    });

    it('give way to the text, which says what it lacks', async () => {
      await open('/documents/d1?page=2');
      await click(button('Текст'));
      expect(url()).toBe('/documents/d1?page=2&view=text');
      expect(body().textContent).toBe(TEXT);
      expect(text()).toContain('Здесь только текст.');
      await click(button('Страницы'));
      expect(url()).toBe('/documents/d1?page=2');
      expect(layer(2)).toBeTruthy();
    });

    it('give way to a recognized text, which says it may have errors and leads back to them', async () => {
      state.doc = doc({ format: 'pdf', pageCount: 3, ocr: true });
      await open('/documents/d1?page=2&view=text');
      expect(text()).toContain('Текст распознан автоматически и может содержать ошибки. Сверяйтесь с оригиналом.');
      expect(text()).not.toContain('Здесь только текст.');
      await click(button('Открыть страницы оригинала'));
      expect(url()).toBe('/documents/d1?page=2');
      expect(layer(2)).toBeTruthy();
    });

    it('move the address when scrolled, and are not pulled back by it', async () => {
      await open('/documents/d1?page=1');
      shownPage = 0;
      bus['pagechanging']({ pageNumber: 2 });
      await new Promise((r) => setTimeout(r, 200));
      await settle();
      expect(url()).toBe('/documents/d1?page=2');
      expect(shownPage).toBe(0);
    });

    it('mark a selection under the page it is on, in one line, whatever page the address says', async () => {
      await open('/documents/d1?page=1');
      await selectText('защитный\nслой', layer(2));
      await click(button('Пометить'));
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/marks');
      expect(post.request.body).toEqual({ documentId: 'd1', page: 2, quote: 'защитный слой', visibility: 'private' });
      post.flush({ id: 'm1' });
      await settle();
      expect(text()).toContain('Пометка сохранена');
    });

    it('let a selection over two pages be copied, not marked', async () => {
      await open('/documents/d1');
      const range = document.createRange();
      range.setStart(layer(1).querySelector('span')!.firstChild!, 0);
      range.setEnd(layer(2).querySelector('span')!.firstChild!, 4);
      window.getSelection()!.removeAllRanges();
      window.getSelection()!.addRange(range);
      document.dispatchEvent(new MouseEvent('mouseup', { bubbles: true }));
      await settle();
      expect(button('Пометить')).toBeUndefined();
      expect(button('Копировать с цитатой')).toBeTruthy();
    });

    it('are all a scan has, with the page count of the file', async () => {
      state.doc = doc({ format: 'pdf', status: 'scan', pageCount: 0 });
      await open('/documents/d1');
      expect(text()).toContain('из 3');
      expect(button('Текст')).toBeUndefined();
    });

    it('say when the file does not open, and offer the text', async () => {
      fileError = { status: 404 };
      await open('/documents/d1');
      expect(text()).toContain('Файл сейчас не открывается');
      await click(button('Показать текст'));
      expect(body().textContent).toBe(TEXT);
      fileError = null;
      await click(button('Страницы'));
      expect(layer(1)).toBeTruthy();
    });
  });

  describe('the card', () => {
    it('goes back to the last search', async () => {
      sessionStorage.setItem('kodex.search', '/search?q=%D1%81%D0%BB%D0%BE%D0%B9&pack=k1');
      await open('/documents/d1');
      const back = [...page.querySelectorAll('a')].find((a) => a.textContent?.includes('К результатам поиска'));
      expect(back?.getAttribute('href')).toBe('/search?q=%D1%81%D0%BB%D0%BE%D0%B9&pack=k1');
    });

    it('shows designation, title, section, source and format', async () => {
      await open('/documents/d1');
      const card = page.querySelector('.card') as HTMLElement;
      expect(card.querySelector('.mono')?.textContent).toContain('СП РК EN 1992');
      expect(card.querySelector('h1')?.textContent).toContain('Проектирование конструкций');
      const rows = [...card.querySelectorAll('dt')].map((dt) => `${dt.textContent?.trim()}: ${dt.nextElementSibling?.textContent?.trim()}`);
      expect(rows).toEqual(['Раздел: Строительные конструкции', 'Источник: egfntd.kz', 'Формат: DOCX']);
      expect(card.querySelector('dd a')?.getAttribute('href')).toBe('https://egfntd.kz/d/1');
    });

    it('shows no link when there is no source', async () => {
      state.doc = doc({ sourceUrl: null, format: 'docx' });
      await open('/documents/d1');
      expect(page.querySelector('.card dd a')).toBeNull();
      expect(text()).toContain('DOCX');
    });

    it('toggles the favourite', async () => {
      await open('/documents/d1');
      await click(button('В избранное'));
      http.expectOne((r) => r.method === 'PUT' && r.url === '/api/favorites/d1').flush(null, { status: 204, statusText: '' });
      await settle();
      await click(button('В избранном'));
      http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/favorites/d1').flush(null, { status: 204, statusText: '' });
      await settle();
      expect(button('В избранное')).toBeTruthy();
    });

    it('clears a refusal on the next successful action and on a page turn', async () => {
      await open('/documents/d1?page=83');
      await click(button('В избранное'));
      http.expectOne((r) => r.method === 'PUT').flush({ detail: 'not-found' }, { status: 404, statusText: '' });
      await settle();
      expect(text()).toContain('Такого нет, или он вам не виден.');
      await click(button('В избранное'));
      http.expectOne((r) => r.method === 'PUT').flush(null, { status: 204, statusText: '' });
      await settle();
      expect(text()).not.toContain('Такого нет');

      await click(button('В избранном'));
      http.expectOne((r) => r.method === 'DELETE').flush({ detail: 'not-found' }, { status: 404, statusText: '' });
      await settle();
      expect(text()).toContain('Такого нет');
      await click(button('Следующая страница'));
      expect(text()).not.toContain('Такого нет');
    });

    it('knows a favourite on opening', async () => {
      state.favorites = [{ documentId: 'd1', designation: null, title: '', status: 'indexed', addedAt: '' }];
      await open('/documents/d1');
      expect(button('В избранном')).toBeTruthy();
    });

    it('lists the packs that hold the document', async () => {
      state.packs = [pack('k1', 'Базовый', { documents: inPack }), pack('k2', 'Другой')];
      await open('/documents/d1');
      const chips = [...page.querySelectorAll('.packs a')];
      expect(chips.map((c) => c.textContent?.trim())).toEqual(['Базовый']);
      expect(chips[0].getAttribute('href')).toBe('/packs/k1');
    });

    const menuItems = () => [...document.body.querySelectorAll('.p-menu [role=menuitem]')] as HTMLElement[];

    it('puts the document into my packs and takes it out, a check on the ones holding it', async () => {
      state.packs = [
        pack('k1', 'Мой с ним', { documents: inPack }),
        pack('k2', 'Мой пустой'),
        pack('k3', 'Чужой', { mine: false, owner: { id: 'x', name: 'x' } }),
        pack('k4', 'Для всех', { mine: false, owner: null, visibility: 'everyone' }),
      ];
      await open('/documents/d1');
      await click(button('В пак'));
      expect(menuItems().map((i) => i.textContent?.trim())).toEqual(['Мой с ним', 'Мой пустой']);
      expect(menuItems()[0].querySelector('.pi-check')).not.toBeNull();
      expect(menuItems()[1].querySelector('.pi-check')).toBeNull();

      await click(menuItems()[1].querySelector('a') as HTMLElement);
      http.expectOne((r) => r.method === 'PUT' && r.url === '/api/packs/k2/documents/d1').flush(null, { status: 204, statusText: '' });
      await settle();
      await click(button('В пак'));
      await click(menuItems()[0].querySelector('a') as HTMLElement);
      http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/packs/k1/documents/d1').flush(null, { status: 204, statusText: '' });
      await settle();
      expect(asked.filter((a) => a === '/api/packs').length).toBe(3);
    });

    it('offers the packs for everyone to an administrator', async () => {
      state.packs = [pack('k4', 'Для всех', { mine: false, owner: null, visibility: 'everyone' })];
      await open('/documents/d1', { ...me, admin: true });
      await click(button('В пак'));
      expect(menuItems().map((i) => i.textContent?.trim())).toEqual(['Для всех']);
    });

    it('says a replaced norm under its title, with a link to the replacement', async () => {
      state.doc = doc({ validity: 'replaced', replacedBy: 'СП РК 2', replacedById: 'd2', validityNote: 'Приказ № 1', validitySetAt: '2026-12-01T10:00:00Z' });
      await open('/documents/d1');
      const banner = page.querySelector('.no-force')!;
      expect(banner.textContent).toContain('Заменён');
      expect(banner.textContent).toContain('Приказ № 1');
      expect(banner.querySelector('a')?.getAttribute('href')).toBe('/documents/d2');
      expect(button('Статус действия')).toBeUndefined();
    });

    it('says a status came from Kodex VITRUVIUS beside its date', async () => {
      state.doc = doc({ validity: 'withdrawn', validitySetAt: '2026-12-01T10:00:00Z', validitySynced: true });
      await open('/documents/d1');
      expect(page.querySelector('.no-force small')?.textContent?.replace(/\s+/g, ' ').trim()).toMatch(/^Отмечено .+ по данным Kodex VITRUVIUS$/);
    });

    it('does not name VITRUVIUS for a status set here', async () => {
      state.doc = doc({ validity: 'withdrawn', validitySetAt: '2026-12-01T10:00:00Z' });
      await open('/documents/d1');
      expect(page.querySelector('.no-force small')?.textContent).not.toContain('VITRUVIUS');
    });

    it('tells an administrator that their status wins over VITRUVIUS', async () => {
      state.doc = doc({ validity: 'withdrawn', validitySetAt: '2026-12-01T10:00:00Z', validitySynced: true });
      await open('/documents/d1', { ...me, admin: true });
      await click(button('Статус действия'));
      expect(document.body.querySelector('.validity-form .synced')?.textContent?.trim()).toBe('Ваш статус главнее данных VITRUVIUS: после сохранения сверка этот документ не меняет.');
      (document.body.querySelector('.validity-form button[type=button]') as HTMLButtonElement).click();
      await settle();
    });

    it('says on the card that a recognized text may have errors', async () => {
      state.doc = doc({ ocr: true });
      await open('/documents/d1');
      expect(page.querySelector('aside .ocr')?.textContent).toBe('Текст распознан автоматически и может содержать ошибки. Сверяйтесь с оригиналом.');
    });

    it('says nothing of recognition for a document with a text layer', async () => {
      await open('/documents/d1');
      expect(page.querySelector('.ocr')).toBeNull();
      expect(text()).not.toContain('распознан');
    });

    it('lets an administrator mark the document withdrawn', async () => {
      await open('/documents/d1', { ...me, admin: true });
      expect(page.querySelector('.no-force')).toBeNull();
      await click(button('Статус действия'));
      const dialog = document.body.querySelector('.validity-form') as HTMLFormElement;
      (dialog.querySelectorAll('input[type=radio]')[2] as HTMLInputElement).click();
      await settle();
      dialog.querySelector('button[type=submit]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }));
      await settle();
      const put = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/norms/documents/d1/validity');
      expect(put.request.body).toEqual({ validity: 'withdrawn', replacedBy: '', note: '' });
      put.flush(doc({ validity: 'withdrawn' }));
      await settle();
      expect(page.querySelector('.no-force')?.textContent).toContain('Отменён');
      expect(document.body.querySelector('.validity-form')).toBeNull();
    });
  });

  describe('marking', () => {
    it('shows the toolbar for a selection in the page text and marks it privately', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      const tools = page.querySelector('[role=toolbar]') as HTMLElement;
      expect([...tools.querySelectorAll('button')].map((b) => b.textContent?.trim())).toEqual(['Пометить', 'С заметкой', 'Копировать с цитатой']);
      await click(button('Пометить'));
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/marks');
      expect(post.request.body).toEqual({ documentId: 'd1', page: 83, quote: 'сжатом бетоне', visibility: 'private' });
      state.marks = [mark('m1', { quote: 'сжатом бетоне' })];
      post.flush({ id: 'm1' });
      await settle();
      expect(page.querySelector('[role=toolbar]')).toBeNull();
      expect(body().querySelector('mark')?.textContent).toBe('сжатом бетоне');
      expect(body().textContent).toBe(TEXT);
    });

    it('ignores a selection outside the page text', async () => {
      await open('/documents/d1?page=83');
      await selectText('Проектирование', page.querySelector('.card') as HTMLElement);
      expect(page.querySelector('[role=toolbar]')).toBeNull();
    });

    it('refuses a quote over 2000 characters and posts nothing', async () => {
      state.text = 'а'.repeat(2001);
      await open('/documents/d1?page=83');
      await selectText('а'.repeat(2001));
      expect(text()).toContain('Слишком длинный фрагмент — до 2000 знаков');
      expect(button('Пометить')).toBeUndefined();
      expect(button('С заметкой')).toBeUndefined();
    });

    it('copies the quote with the designation and the page', async () => {
      const writeText = vi.fn().mockResolvedValue(undefined);
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('Копировать с цитатой'));
      expect(writeText).toHaveBeenCalledWith('«сжатом бетоне» (СП РК EN 1992, стр. 83)');
      expect(text()).toContain('Скопировано');
      expect(page.querySelector('[role=toolbar]')).toBeNull();
    });

    it('says so when the browser gives no way to copy (plain http, no clipboard)', async () => {
      Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true });
      document.execCommand = vi.fn(() => false);
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('Копировать с цитатой'));
      expect(document.execCommand).toHaveBeenCalledWith('copy');
      expect(text()).toContain('Не удалось скопировать — выделите и скопируйте вручную');
      expect(text()).not.toContain('Скопировано');
    });

    it('turns the page with the old text gone: a selection made while loading cannot become a mark', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      button('Следующая страница')!.click();
      await new Promise((r) => setTimeout(r));
      harness.detectChanges();
      // The request of page 84 is still open.
      expect(page.querySelector('.text')).toBeNull();
      expect(page.querySelector('[role=toolbar]')).toBeNull();
      document.dispatchEvent(new MouseEvent('mouseup', { bubbles: true }));
      harness.detectChanges();
      expect(page.querySelector('[role=toolbar]')).toBeNull();
      await settle();
      http.expectNone((r) => r.method === 'POST');
      expect(body().textContent).toBe(TEXT);
    });

    it('starts a new mark with an empty note and private, whatever was typed before', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      const note = page.querySelector('.draft textarea') as HTMLTextAreaElement;
      note.value = 'черновик';
      note.dispatchEvent(new Event('input'));
      await click(button('Следующая страница'));
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      expect((page.querySelector('.draft textarea') as HTMLTextAreaElement).value).toBe('');
    });

    it('writes a mark with a note in the side panel', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      const form = page.querySelector('.draft') as HTMLElement;
      expect(form.textContent).toContain('сжатом бетоне');
      expect(form.textContent).toContain('стр. 83');
      const note = form.querySelector('textarea') as HTMLTextAreaElement;
      note.value = 'проверить по 3.1.7';
      note.dispatchEvent(new Event('input'));
      await click(button('Сохранить пометку', form));
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/marks');
      expect(post.request.body).toEqual({
        documentId: 'd1', page: 83, quote: 'сжатом бетоне', note: 'проверить по 3.1.7', visibility: 'private', sharedWith: [],
      });
      post.flush({ id: 'm1' });
      await settle();
      expect(page.querySelector('.draft')).toBeNull();
    });

    it('posts a new mark once however many times «Сохранить пометку» is pressed, and lets a refusal be sent again', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      const save = button('Сохранить пометку', page.querySelector('.draft')!)!;
      save.click();
      save.click();
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/marks');
      http.verify();
      post.flush({ detail: 'mark-invalid' }, { status: 400, statusText: '' });
      await settle();
      await click(button('Сохранить пометку', page.querySelector('.draft')!));
      http.expectOne((r) => r.method === 'POST' && r.url === '/api/marks');
    });

    it('drops the new mark on «Отмена»', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      await click(button('Отмена', page.querySelector('.draft')!));
      expect(page.querySelector('.draft')).toBeNull();
    });

    it('keeps a half-written mark with its own page when the reader moves on', async () => {
      await open('/documents/d1?page=83');
      await selectText('сжатом бетоне');
      await click(button('С заметкой'));
      await click(button('Следующая страница'));
      expect(page.querySelector('.draft')?.textContent).toContain('стр. 83');
    });

    it('highlights own and others’ marks differently, the text whole', async () => {
      state.marks = [mark('m1', { quote: 'Изгиб' }), mark('m2', { quote: 'второй', mine: false, owner: { id: 'x', name: 'Ержанов Т.' } })];
      await open('/documents/d1?page=83');
      const marks = [...body().querySelectorAll('mark')];
      expect(marks.map((m) => [m.textContent, m.classList.contains('mine')])).toEqual([['Изгиб', true], ['второй', false]]);
      expect(body().textContent).toBe(TEXT);
    });
  });

  describe('anonymous', () => {
    it('copies but does not mark; has no side panel, no favourite or pack buttons, and asks for no marks', async () => {
      await open('/documents/d1?page=83', 'anonymous');
      await selectText('сжатом бетоне');
      expect([...page.querySelectorAll('[role=toolbar] button')].map((b) => b.textContent?.trim())).toEqual(['Копировать с цитатой']);
      expect(page.querySelector('kdx-mark-panel')).toBeNull();
      expect(button('В избранное')).toBeUndefined();
      expect(button('В пак')).toBeUndefined();
      expect(asked.some((a) => a.startsWith('/api/marks') || a.startsWith('/api/favorites'))).toBe(false);
      expect(body().textContent).toBe(TEXT);
    });
  });

  describe('the side panel', () => {
    const others = mark('m3', { page: 12, quote: 'чужая', mine: false, visibility: 'organization', owner: { id: 'x', name: 'Ержанов Т.' }, note: 'замечание' });
    const cards = () => [...page.querySelectorAll('kdx-mark-panel article')] as HTMLElement[];
    const tab = (label: string) => [...page.querySelectorAll('kdx-mark-panel [role=tab]')].find((t) => t.textContent?.trim() === label) as HTMLElement;

    beforeEach(() => {
      state.marks = [
        mark('m1', { note: 'для КЖ', visibility: 'private' }),
        mark('m2', { quote: 'нет такого текста' }),
        mark('m4', { page: 90, quote: 'моя дальняя', visibility: 'people', sharedWith: ['p2'] }),
        others,
      ];
    });

    it('shows the marks of this page first, a missing one says so', async () => {
      await open('/documents/d1?page=83');
      expect(tab('Стр. 83').getAttribute('aria-selected')).toBe('true');
      expect(cards().length).toBe(2);
      const first = cards()[0].textContent ?? '';
      expect(first).toContain('стр. 83');
      expect(first).toContain('Только я');
      expect(first).toContain('напряжения в сжатом');
      expect(first).toContain('для КЖ');
      expect(first).toContain('Вы');
      expect(first).toContain('2 дек');
      expect(first).not.toContain('нет на странице');
      expect(cards()[1].textContent).toContain('нет на странице');
    });

    it('lists mine and the others’ of the whole document in their tabs, a card elsewhere jumps there', async () => {
      await open('/documents/d1?page=83');
      await click(tab('Мои'));
      expect(cards().map((c) => c.querySelector('.quote')?.textContent?.trim())).toEqual(['«напряжения в сжатом»', '«нет такого текста»', '«моя дальняя»']);
      expect(cards()[2].textContent).toContain('Конкретные люди');
      await click(tab('Общие'));
      expect(cards().length).toBe(1);
      expect(cards()[0].textContent).toContain('Ержанов Т.');
      expect(cards()[0].textContent).toContain('Организация');
      expect(button('Изменить', cards()[0])).toBeUndefined();
      await click(cards()[0].querySelector('a') as HTMLElement);
      expect(url()).toBe('/documents/d1?page=12');
    });

    it('jumps to the page of a card clicked anywhere, its buttons keep their own action', async () => {
      await open('/documents/d1?page=83');
      await click(tab('Мои'));
      await click(cards()[2].querySelector('.quote') as HTMLElement);
      expect(url()).toBe('/documents/d1?page=90');
      // A card of the page on screen stays; «Изменить» opens the form and does not jump.
      await click(tab('Мои'));
      const here = cards().find((c) => c.textContent?.includes('для КЖ'))!;
      await click(here.querySelector('.quote') as HTMLElement);
      expect(url()).toBe('/documents/d1?page=83');
      await click(tab('Мои'));
      await click(button('Изменить', cards()[2])!);
      expect(url()).toBe('/documents/d1?page=83');
      expect(cards()[2].querySelector('textarea')).not.toBeNull();
    });

    it('lets the owner change the note and who sees it', async () => {
      await open('/documents/d1?page=83');
      await click(button('Изменить', cards()[0]));
      const note = cards()[0].querySelector('textarea') as HTMLTextAreaElement;
      expect(note.value).toBe('для КЖ');
      note.value = '';
      note.dispatchEvent(new Event('input'));
      await click(button('Сохранить', cards()[0]));
      const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/marks/m1');
      expect(patch.request.body).toEqual({ note: '', visibility: 'private', sharedWith: [] });
      state.marks = state.marks.map((m) => (m.id === 'm1' ? { ...m, note: null } : m));
      patch.flush(null, { status: 204, statusText: '' });
      await settle();
      expect(cards()[0].querySelector('textarea')).toBeNull();
      expect(cards()[0].textContent).not.toContain('для КЖ');
    });

    it('patches a mark once however many times «Сохранить» is pressed', async () => {
      await open('/documents/d1?page=83');
      await click(button('Изменить', cards()[0]));
      const save = button('Сохранить', cards()[0])!;
      save.click();
      save.click();
      const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/marks/m1');
      http.verify();
      patch.flush({ detail: 'mark-invalid' }, { status: 400, statusText: '' });
      await settle();
      await click(button('Сохранить', cards()[0]));
      http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/marks/m1');
    });

    it('deletes after a confirmation', async () => {
      await open('/documents/d1?page=83');
      await click(button('Удалить', cards()[0]));
      http.expectNone((r) => r.method === 'DELETE');
      const popup = document.body.querySelector('.p-confirmpopup') as HTMLElement;
      expect(popup.textContent).toContain('Удалить пометку?');
      await click(button('Удалить', popup));
      http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/marks/m1').flush(null, { status: 204, statusText: '' });
      state.marks = state.marks.filter((m) => m.id !== 'm1');
      await settle();
      expect(cards().length).toBe(1);
    });
  });
});
