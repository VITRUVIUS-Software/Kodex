import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AdminState, Api, Info, Problem } from '../api';
import { Session } from '../session';
import { StatePage } from './state';

const info: Info = { name: 'Нормы ТОО «Север-Проект»', version: '1.0.3', documents: 3, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false };

const NOW = new Date(2026, 11, 4, 12, 0);

/** A moment on a day counted from NOW, not from the real date: `sample` is made before the clock is faked. */
const at = (days: number, h: number, m: number) => new Date(NOW.getFullYear(), NOW.getMonth(), NOW.getDate() + days, h, m).toISOString();

const idle = (): AdminState => ({
  scan: {
    running: false, total: 4, done: 4, current: null, recognizing: false, embedding: false, page: 0, pages: 0, startedAt: at(-1, 18, 9), finishedAt: at(-1, 18, 10),
    nextAt: at(1, 9, 0), last: { indexed: 3, unchanged: 0, scans: 1, unsupported: 0, missing: 0, recognized: 0, unrecognized: 0, embedded: 3, error: null, unlisted: [] },
  },
  counts: { indexed: 2341, scan: 2, unsupported: 1, missing: 0, replaced: 3, withdrawn: 1, recognized: 5, unrecognized: 1, embedded: 2300 },
  pages: 61204,
  databaseBytes: 3.1 * 1024 ** 3,
  libraryBytes: 15.2 * 1024 ** 3,
  scanMinutes: 10,
  validitySync: null,
});

const running = (): AdminState => ({
  ...idle(),
  scan: { ...idle().scan, running: true, total: 1181, done: 312, current: 'ГОСТ/Бетоны/ГОСТ 26633-2015.pdf', startedAt: at(0, 9, 40), nextAt: null },
});

const sample: Problem[] = [
  { id: 'd1', path: 'СТ РК 1413-2005.pdf', entry: null, status: 'scan', reason: 'no text layer', indexedAt: at(0, 9, 41) },
  { id: 'd2', path: 'СНиП РК 5.01-01-2002.rar', entry: null, status: 'unsupported', reason: 'RAR archives are not unpacked', indexedAt: at(0, 9, 41) },
  { id: 'd3', path: 'Сборники/сборник-2.zip', entry: 'a/b.pdf', status: 'scan', reason: 'something odd', indexedAt: at(-1, 18, 11) },
];

describe('State page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let state: AdminState;
  let problems: Problem[];

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'], now: NOW }); // «сегодня» and «вчера» do not depend on when the tests run
    state = idle();
    problems = sample;
    configure();
  });

  function configure() {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/state', component: StatePage }])],
    });
    http = TestBed.inject(HttpTestingController);
  }

  afterEach(() => {
    vi.useRealTimers();
    http.verify();
  });

  function respond(r: TestRequest): void {
    if (r.request.url === '/api/admin/state') r.flush(structuredClone(state));
    else if (r.request.url === '/api/admin/problems') r.flush(structuredClone(problems));
    else throw new Error('unexpected ' + r.request.url);
  }

  async function settle() {
    for (let i = 0; i < 4; i++) {
      await new Promise((r) => setTimeout(r));
      http.match((r) => r.method === 'GET').forEach(respond);
      harness.detectChanges();
    }
  }

  async function open() {
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush(info);
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl('/admin/state');
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const text = () => page.textContent?.replace(/\s+/g, ' ') ?? '';
  const button = (label: string) => [...page.querySelectorAll('button')].find((b) => b.textContent?.trim() === label) as HTMLButtonElement | undefined;
  /** The cells of an element side by side, as a person reads them. */
  const flat = (el: Element) => [...el.children].map((c) => c.textContent?.replace(/\s+/g, ' ').trim()).join(' ');
  const rows = () => [...page.querySelectorAll('tbody tr')].map(flat);

  it('has the title and who the instance is', async () => {
    await open();
    expect(page.querySelector('h1')?.textContent).toBe('Состояние');
    expect(text()).toContain('Нормы ТОО «Север-Проект» · Kodex 1.0.3');
  });

  describe('scan', () => {
    it('says when nothing runs: the next scan, the last one, the timer', async () => {
      await open();
      expect(text()).toContain('Обход не идёт');
      expect(text()).toContain('Следующий: завтра 09:00');
      expect(text()).toMatch(/Прошлый обход: вчера 18:10, без ошибок/);
      expect(text()).toContain('Обход: раз в 10 мин');
      expect(text()).toContain('Папка: /library, только чтение');
      expect(page.querySelector('[role=progressbar]')).toBeNull();
      expect(text()).not.toContain('Сейчас:');
    });

    it('says the timer is off when there is no next scan', async () => {
      state.scan.nextAt = null;
      await open();
      expect(text()).toContain('Следующий: по таймеру не назначен');
    });

    it('shows a running scan: files done, the bar, the file now, no estimate', async () => {
      state = running();
      await open();
      expect(text()).toContain('Идёт обход папки');
      expect(text()).toContain('312 / 1 181 файлов');
      const bar = page.querySelector('[role=progressbar]')!;
      expect(bar.getAttribute('aria-valuenow')).toBe('312');
      expect(bar.getAttribute('aria-valuemax')).toBe('1181');
      expect(page.querySelector('.current')?.textContent).toBe('/library/ГОСТ/Бетоны/ГОСТ 26633-2015.pdf');
      expect(page.querySelector('.current')?.classList).toContain('mono');
      expect(text()).not.toContain('осталось');
      expect(text()).not.toContain('Обход не идёт');
    });

    it('shows recognition instead of files: the scan, its page, the bar by pages', async () => {
      state = running();
      state.scan = { ...state.scan, done: 1181, total: 1181, recognizing: true, current: 'СН РК/СН РК 5.01-12-2003.pdf', page: 3, pages: 15 };
      await open();
      expect(text()).toContain('Идёт обход папки');
      expect(text()).toContain('Распознавание: /library/СН РК/СН РК 5.01-12-2003.pdf, страница 3 из 15');
      expect(text()).not.toContain('файлов');
      expect(text()).not.toContain('Сейчас:');
      const bar = page.querySelector('[role=progressbar]')!;
      expect(bar.getAttribute('aria-valuenow')).toBe('3');
      expect(bar.getAttribute('aria-valuemax')).toBe('15');
      expect((bar.querySelector('i') as HTMLElement).style.width).toBe('20%');
    });

    it('shows the embedding for search by meaning: the document, n of m documents, the bar by documents', async () => {
      state = running();
      state.scan = { ...state.scan, done: 1181, total: 1181, embedding: true, current: 'ГОСТ/Бетоны/ГОСТ 26633-2015.pdf', page: 41, pages: 205 };
      await open();
      expect(text()).toContain('Идёт обход папки');
      expect(page.querySelector('.now')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Поиск по смыслу: /library/ГОСТ/Бетоны/ГОСТ 26633-2015.pdf, 41 из 205 документов');
      expect(page.querySelector('.current')?.classList).toContain('mono');
      expect(text()).not.toContain('файлов');
      const bar = page.querySelector('[role=progressbar]')!;
      expect(bar.getAttribute('aria-valuenow')).toBe('41');
      expect(bar.getAttribute('aria-valuemax')).toBe('205');
      expect((bar.querySelector('i') as HTMLElement).style.width).toBe('20%');
    });

    it('says in words why the last scan went wrong', async () => {
      const said: [string, string][] = [
        ['library-unavailable', 'папка недоступна — ничего не изменено'],
        ['scan-stopped', 'прерван остановкой сервиса'],
        ['scan-failed', 'ошибка — см. журнал сервиса'],
      ];
      for (const [code, words] of said) {
        state = idle();
        state.scan.last!.error = code;
        TestBed.resetTestingModule();
        configure();
        await open();
        expect(text()).toContain(`Прошлый обход: вчера 18:10, ${words}`);
        expect(text().includes('имя файла длиннее 255 байт')).toBe(code === 'library-unavailable');
      }
    });

    it('warns about the folders the last scan could not list, in mono, with the usual cause', async () => {
      state.scan.last!.unlisted = ['ГОСТ/Бетоны', 'СП РК'];
      await open();
      const warn = page.querySelector('.unlisted')!;
      expect(warn.textContent?.replace(/\s+/g, ' ').trim()).toBe(
        'Не удалось прочитать список файлов в папках: /library/ГОСТ/Бетоны, /library/СП РК. Обычно мешает имя файла длиннее 255 байт — переименуйте файл.',
      );
      expect(warn.querySelector('.mono')?.textContent).toBe('/library/ГОСТ/Бетоны, /library/СП РК');
    });

    it('names the folders as paths of the library: the root as /library, the others under it', async () => {
      state.scan.last!.unlisted = ['.', 'ГОСТ/Бетоны'];
      await open();
      expect(page.querySelector('.unlisted .mono')?.textContent).toBe('/library, /library/ГОСТ/Бетоны');
    });

    it('has no warning when every folder was listed', async () => {
      await open();
      expect(page.querySelector('.unlisted')).toBeNull();
      expect(text()).not.toContain('Не удалось прочитать список файлов');
    });

    it('says there was no scan yet', async () => {
      state.scan.last = null;
      state.scan.finishedAt = null;
      await open();
      expect(text()).toContain('Обходов ещё не было');
    });

    it('starts a scan now and looks again at once', async () => {
      await open();
      button('Обойти сейчас')!.click();
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/scan');
      state = running();
      post.flush(null, { status: 202, statusText: '' });
      await settle();
      expect(text()).toContain('Идёт обход папки');
      expect(button('Обойти сейчас')!.disabled).toBe(true);
    });

    it('says «Обход уже идёт» when the service says so', async () => {
      await open();
      button('Обойти сейчас')!.click();
      http.expectOne((r) => r.method === 'POST').flush({ detail: 'scan-running' }, { status: 409, statusText: '' });
      await settle();
      expect(page.querySelector('[role=alert]')?.textContent).toContain('Обход уже идёт');
    });
  });

  it('shows the tiles', async () => {
    await open();
    const tiles = [...page.querySelectorAll('.tile')].map(flat);
    expect(tiles).toEqual([
      'В поиске 2 341 документ, 61 204 страницы',
      'Поиск по смыслу 2 300 из 2 341 документа — остальные пока находятся только по словам',
      'Сканы 2 нет текстового слоя — в поиске не участвуют',
      'Распознано 5 сканов в поиске с пометкой «распознан»',
      'Не распознаётся 1 текст не найден — причина в списке ниже',
      'Не прочитаны 1 формат не поддерживается или файл повреждён',
      'Не действуют 4 заменены — 3, отменены — 1; в поиске остаются с пометкой',
      'Место 3,1 ГБ база; папка с документами — 15,2 ГБ',
    ]);
  });

  describe('statuses from Kodex VITRUVIUS', () => {
    it('says when they were checked and how many came from there', async () => {
      state.validitySync = { source: 'https://kodex.vitruvius.example', checkedAt: at(0, 9, 5), applied: 1234, error: null };
      await open();
      expect(page.querySelector('.sync')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Статусы из Kodex VITRUVIUS: проверено сегодня 09:05, применено 1 234');
    });

    it('says in words why they could not be taken', async () => {
      state.validitySync = { source: 'https://kodex.vitruvius.example', checkedAt: at(0, 9, 5), applied: 3, error: 'source-unreachable' };
      await open();
      expect(page.querySelector('.sync')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Статусы из Kodex VITRUVIUS: не удалось: Kodex VITRUVIUS не отвечает');
    });

    it('has no line without a source', async () => {
      await open();
      expect(page.querySelector('.sync')).toBeNull();
      expect(text()).not.toContain('VITRUVIUS');
    });
  });

  describe('files left out of the search', () => {
    it('lists them with the state and the reason in Russian, and the counts on the tabs', async () => {
      await open();
      expect([...page.querySelectorAll('.tabs button')].map((b) => b.textContent?.trim())).toEqual(['Все 3', 'Сканы 2', 'Не прочитаны 1']);
      expect(rows()).toEqual([
        '/library/СТ РК 1413-2005.pdf Скан Нет текстового слоя. Положите рядом версию с текстом. сегодня 09:41',
        '/library/СНиП РК 5.01-01-2002.rar Не прочитан RAR не распаковывается — замените на ZIP сегодня 09:41',
        '/library/Сборники/сборник-2.zip → a/b.pdf Скан something odd вчера 18:11',
      ]);
      expect(page.querySelector('tbody .mono')).toBeTruthy();
    });

    it('links each file to its document card', async () => {
      await open();
      expect([...page.querySelectorAll('tbody a')].map((a) => a.getAttribute('href'))).toEqual(['/documents/d1', '/documents/d2', '/documents/d3']);
    });

    it('says why a scan was not recognized', async () => {
      problems = [
        { id: 'a', path: 'a.pdf', entry: null, status: 'scan', reason: 'ocr: no text', indexedAt: at(0, 9, 41) },
        { id: 'b', path: 'b.pdf', entry: null, status: 'scan', reason: 'ocr: timed out', indexedAt: at(0, 9, 41) },
        { id: 'c', path: 'c.pdf', entry: null, status: 'scan', reason: 'ocr: Syntax Error: Couldn\'t read xref table', indexedAt: at(0, 9, 41) },
      ];
      await open();
      expect(rows()).toEqual([
        '/library/a.pdf Скан Распознать не удалось: на страницах не найден текст сегодня 09:41',
        '/library/b.pdf Скан Распознавание страницы не уложилось в 2 минуты сегодня 09:41',
        "/library/c.pdf Скан ocr: Syntax Error: Couldn't read xref table сегодня 09:41",
      ]);
    });

    it('narrows to one kind with a tab', async () => {
      await open();
      button('Не прочитаны 1')!.click();
      await settle();
      expect(rows().length).toBe(1);
      expect(rows()[0]).toContain('RAR');
      button('Сканы 2')!.click();
      await settle();
      expect(rows().length).toBe(2);
    });

    it('says so when there are none', async () => {
      problems = [];
      await open();
      expect(text()).toContain('Таких файлов нет');
    });

    it('downloads the list of the open tab as CSV', async () => {
      await open();
      const csv = vi.spyOn(TestBed.inject(Api), 'problemsCsv').mockResolvedValue();
      button('Выгрузить список CSV')!.click();
      expect(csv).toHaveBeenLastCalledWith(undefined);
      button('Сканы 2')!.click();
      await settle();
      button('Выгрузить список CSV')!.click();
      expect(csv).toHaveBeenLastCalledWith('scan');
    });
  });

  describe('polling', () => {
    /** The page opened under fake timers; `ask` moves the clock and takes the requests for the state made meanwhile. */
    async function start() {
      vi.useRealTimers();
      vi.useFakeTimers({ now: NOW });
      const loaded = TestBed.inject(Session).load();
      http.expectOne('/api/info').flush(info);
      await vi.advanceTimersByTimeAsync(0);
      await loaded;
      harness = await RouterTestingHarness.create();
      const shown = harness.navigateByUrl('/admin/state');
      await vi.advanceTimersByTimeAsync(0);
      await shown;
      return async (ms: number) => {
        await vi.advanceTimersByTimeAsync(ms);
        return http.match('/api/admin/state');
      };
    }

    it('looks every 3 seconds while a scan runs and every 30 when not, reads the list again when a scan ends, and stops with the page', async () => {
      const ask = await start();
      const over = { ...idle(), scan: { ...idle().scan, finishedAt: at(0, 10, 0) } };

      http.expectOne('/api/admin/state').flush(running());
      http.expectOne('/api/admin/problems').flush(problems);
      expect(await ask(2999)).toHaveLength(0);
      const [second] = await ask(1); // 3 s after the answer
      second.flush(running());
      expect(await ask(2999)).toHaveLength(0);
      const [third] = await ask(1);
      third.flush(over); // the scan is over: the list is read again, and 30 s from now on
      http.expectOne('/api/admin/problems').flush([]);
      expect(await ask(29999)).toHaveLength(0);
      const [fourth] = await ask(1);
      fourth.flush(over);
      http.expectNone('/api/admin/problems'); // nothing new
      harness.fixture.destroy(); // the page is gone
      expect(await ask(120000)).toHaveLength(0);
    });

    it('says so when the service does not answer, keeps what it showed, and goes on asking', async () => {
      const ask = await start();
      http.expectOne('/api/admin/state').flush(idle());
      http.expectOne('/api/admin/problems').flush(problems);
      const [failing] = await ask(30000);
      failing.flush({}, { status: 500, statusText: '' });
      harness.detectChanges();
      page = harness.routeNativeElement as HTMLElement;
      expect(page.querySelector('[role=alert]')?.textContent).toContain('Не получилось');
      expect(text()).toContain('Обход не идёт'); // the last answer stays
      expect(await ask(29999)).toHaveLength(0);
      const [again] = await ask(1);
      again.flush(idle());
      harness.detectChanges();
      expect(page.querySelector('[role=alert]')).toBeNull(); // the answer came: the message goes
    });
  });
});
