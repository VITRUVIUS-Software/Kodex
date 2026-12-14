import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Hit, Info, Me, Pack, PackDocument } from '../api';
import { Session, authInterceptor } from '../session';
import { Packs } from './packs';

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: true, sso: false, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'p1', name: 'Асанов Серик', admin: false };
const admin: Me = { ...me, admin: true };

const d = (id: string, change: Partial<PackDocument> = {}): PackDocument => ({
  id, designation: `СП ${id}`, title: `Название ${id}`, section: 'Строительные конструкции', status: 'indexed', validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false, ...change,
});

const pack = (id: string, name: string, change: Partial<Pack> = {}): Pack => ({
  id, name, visibility: 'private', owner: { id: 'p1', name: 'Асанов Серик' }, mine: true, sharedWith: [], documents: [], ...change,
});

const noContent = { status: 204, statusText: '' };

describe('Packs page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let packs: Pack[];
  let hits: Hit[];
  let asked: string[];

  beforeEach(() => {
    localStorage.clear();
    // jsdom has no media queries; PrimeNG overlays ask one.
    window.matchMedia ??= ((query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} })) as never;
    Element.prototype.scrollIntoView ??= () => undefined;
    packs = [
      pack('m1', 'ЖК Нурлы', { documents: [d('1'), d('2', { status: 'missing' }), d('3', { ocr: true })] }),
      pack('m2', 'Фундаменты'),
      pack('s1', 'Сейсмика', { mine: false, visibility: 'people', owner: { id: 'p2', name: 'Ержанов Т.' }, documents: [d('4')] }),
      pack('o1', 'Внутренние СТО', { mine: false, visibility: 'organization', owner: { id: 'p3', name: 'Ким А.' }, documents: [d('5'), d('6')] }),
      pack('e1', 'СП РК EN базовый', { visibility: 'everyone', owner: null, mine: false, documents: [d('7')] }),
    ];
    hits = [];
    asked = [];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'packs', component: Packs },
          { path: 'packs/:id', component: Packs },
          { path: 'documents/:id', children: [] },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    document.body.querySelectorAll('.p-dialog-mask, .p-confirmpopup, .p-select-overlay').forEach((e) => e.remove());
    http.verify();
  });

  function respond(r: TestRequest): void {
    const url = r.request.url;
    asked.push(r.request.urlWithParams);
    if (url === '/api/packs') r.flush(structuredClone(packs)); // a copy, as over the wire: the page must see a new array
    else if (url === '/api/people') r.flush([{ id: 'p2', name: 'Ержанов Т.' }, { id: 'p3', name: 'Ким А.' }]);
    else if (url === '/api/norms/search') r.flush(hits);
    else throw new Error('unexpected ' + url);
  }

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
    http.expectOne('/api/info').flush(who === 'anonymous' ? info : { ...info, anonymousRead: false });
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

  const url = () => TestBed.inject(Router).url;
  const text = () => page.textContent?.replace(/\s+/g, ' ') ?? '';
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label || b.getAttribute('aria-label') === label) as HTMLButtonElement | undefined;
  const dialog = () => document.body.querySelector('.p-dialog') as HTMLElement;
  const rows = () => [...page.querySelectorAll('tbody tr')] as HTMLElement[];
  const cells = (row: HTMLElement) => [...row.querySelectorAll('td')].map((c) => c.textContent?.trim());

  async function click(el: HTMLElement | undefined) {
    expect(el).toBeTruthy();
    el!.click();
    await settle();
  }

  function type(input: HTMLInputElement, value: string) {
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  describe('sidebar', () => {
    it('groups the packs, with document counts, and opens the first one', async () => {
      await open('/packs');
      expect(url()).toBe('/packs/m1');
      const groups = [...page.querySelectorAll('.group')].map((g) => ({
        title: g.querySelector('h2')?.textContent?.trim(),
        packs: [...g.querySelectorAll('a')].map((a) => `${a.querySelector('.name')?.textContent} ${a.querySelector('.n')?.textContent}`),
      }));
      expect(groups).toEqual([
        { title: 'Мои', packs: ['ЖК Нурлы 3', 'Фундаменты 0'] },
        { title: 'Поделились со мной', packs: ['Сейсмика 1'] },
        { title: 'Организация', packs: ['Внутренние СТО 2'] },
        { title: 'Для всех', packs: ['СП РК EN базовый 1'] },
      ]);
    });

    it('opens a pack from the list', async () => {
      await open('/packs/m1');
      await click(page.querySelector('.group a[href="/packs/s1"]') as HTMLElement);
      expect(url()).toBe('/packs/s1');
      expect(page.querySelector('h1')?.textContent).toContain('Сейсмика');
    });

    it('says so when there are no packs', async () => {
      packs = [];
      await open('/packs');
      expect(url()).toBe('/packs');
      page = harness.routeNativeElement as HTMLElement; // `/packs` is another route: a new page
      expect(text()).toContain('Паков пока нет');
    });

    it('says so when the pack is gone', async () => {
      await open('/packs/nope');
      expect(text()).toContain('Такого пака нет');
    });

    it('shows an anonymous reader the packs «для всех» only, with no way to make one', async () => {
      packs = packs.filter((p) => p.visibility === 'everyone');
      await open('/packs', 'anonymous');
      expect(url()).toBe('/packs/e1');
      expect(button('Новый пак')).toBeUndefined();
      expect(button('Поделиться')).toBeUndefined();
    });
  });

  describe('new pack', () => {
    it('asks for the name, posts it and opens the new pack', async () => {
      await open('/packs/m1');
      await click(button('Новый пак'));
      expect(dialog()).toBeTruthy();
      expect(button('Создать', dialog())!.disabled).toBe(true);
      type(dialog().querySelector('input')!, '  Новый пак  ');
      await settle();
      await click(button('Создать', dialog()));
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/packs');
      expect(post.request.body).toEqual({ name: 'Новый пак' });
      packs = [...packs, pack('n1', 'Новый пак')];
      post.flush({ id: 'n1' }, { status: 201, statusText: '' });
      await settle();
      expect(url()).toBe('/packs/n1');
      expect(page.querySelector('h1')?.textContent).toContain('Новый пак');
    });

    it('posts once however many times «Создать» is pressed, and lets a refused name be sent again', async () => {
      await open('/packs/m1');
      await click(button('Новый пак'));
      type(dialog().querySelector('input')!, 'x');
      await settle();
      const create = button('Создать', dialog())!;
      create.click();
      create.click();
      const post = http.expectOne((r) => r.method === 'POST');
      http.verify();
      post.flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
      await settle();
      await click(button('Создать', dialog()));
      http.expectOne((r) => r.method === 'POST');
    });

    it('shows the problem of a refused name and keeps the dialog', async () => {
      await open('/packs/m1');
      await click(button('Новый пак'));
      type(dialog().querySelector('input')!, 'x');
      await settle();
      await click(button('Создать', dialog()));
      http.expectOne((r) => r.method === 'POST').flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
      await settle();
      expect(dialog().textContent).toContain('название от 1 до 120 знаков');
    });
  });

  describe('who can change', () => {
    const controls = () => ['Поделиться', 'Добавить документ', 'Переименовать', 'Удалить пак', 'Убрать из пака'].filter((l) => button(l));

    it('the owner has all of them', async () => {
      await open('/packs/m1');
      expect(controls()).toEqual(['Поделиться', 'Добавить документ', 'Переименовать', 'Удалить пак', 'Убрать из пака']);
    });

    for (const [id, what] of [['s1', 'shared with them'], ['o1', 'of the organization'], ['e1', '«для всех»']]) {
      it(`others have none for a pack ${what}`, async () => {
        await open('/packs/' + id);
        expect(controls()).toEqual([]);
      });
    }

    it('an administrator has them for a pack «для всех», but not for someone else\'s', async () => {
      await open('/packs/e1', admin);
      expect(controls()).toEqual(['Поделиться', 'Добавить документ', 'Переименовать', 'Удалить пак', 'Убрать из пака']);
      await click(page.querySelector('.group a[href="/packs/o1"]') as HTMLElement);
      expect(controls()).toEqual([]);
    });
  });

  describe('«Видят»', () => {
    const sees = async (id: string, who: Me = me) => {
      await open('/packs/' + id, who);
      return [...page.querySelectorAll('.sees > b, .sees > .chip')].map((e) => e.textContent?.trim()).join(' ');
    };

    it('the owner of a private pack', async () => expect(await sees('m1')).toBe('Видят: Вы — владелец'));

    it('the owner, and the people the pack is shared with', async () => {
      packs[0] = { ...packs[0], visibility: 'people', sharedWith: [{ id: 'p2', name: 'Ержанов Т.' }, { id: 'p3', name: 'Ким А.' }] };
      expect(await sees('m1')).toBe('Видят: Вы — владелец Ержанов Т. Ким А.');
    });

    it('the owner of an organization pack', async () => {
      packs[0] = { ...packs[0], visibility: 'organization' };
      expect(await sees('m1')).toBe('Видят: Вы — владелец Организация');
    });

    it('which organization, when they come from VITRUVIUS', async () => {
      packs[0] = { ...packs[0], visibility: 'organization', organizationId: 'b' };
      expect(await sees('m1', { ...me, organizations: [{ id: 'a', name: 'Альфа' }, { id: 'b', name: 'Бета' }] })).toBe('Видят: Вы — владелец Бета');
    });

    it('everyone', async () => expect(await sees('e1')).toBe('Видят: Все'));

    it('the owner of someone else\'s pack', async () => expect(await sees('s1')).toBe('Видят: Ержанов Т.'));
  });

  describe('documents', () => {
    it('lists designation, title and section; a document gone from the folder is greyed', async () => {
      await open('/packs/m1');
      expect([...page.querySelectorAll('thead th')].map((h) => h.textContent?.trim())).toEqual(['Обозначение', 'Название', 'Раздел', '']);
      expect(rows().length).toBe(3);
      expect(cells(rows()[0]).slice(0, 3)).toEqual(['СП 1', 'Название 1', 'Строительные конструкции']);
      expect(rows()[0].classList.contains('gone')).toBe(false);
      expect(rows()[1].classList.contains('gone')).toBe(true);
      expect(rows()[1].textContent).toContain('нет в папке');
      expect(rows()[1].querySelector('a')).toBeNull();
    });

    it('tags a recognized document «распознан»', async () => {
      await open('/packs/m1');
      expect(rows()[2].querySelector('.ocr-tag')?.textContent).toBe('распознан');
      expect(rows()[0].querySelector('.ocr-tag')).toBeNull();
    });

    it('opens a document from its row', async () => {
      await open('/packs/m1');
      await click(rows()[2].querySelector('a') as HTMLElement);
      expect(url()).toBe('/documents/3');
    });

    it('says so when the pack is empty', async () => {
      await open('/packs/m2');
      expect(text()).toContain('В паке пока нет документов');
    });

    it('takes a document out of the pack with the cross', async () => {
      await open('/packs/m1');
      await click(button('Убрать из пака', rows()[0]));
      const del = http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/packs/m1/documents/1');
      packs[0] = { ...packs[0], documents: packs[0].documents.slice(1) };
      del.flush(null, noContent);
      await settle();
      expect(rows().length).toBe(2);
    });
  });

  describe('rename and delete', () => {
    for (const [id, what] of [['m2', 'one of mine'], ['s1', 'one I cannot change']]) {
      it(`closes the rename form when another pack is opened (${what}), and renames nothing`, async () => {
        await open('/packs/m1');
        await click(button('Переименовать'));
        expect(page.querySelector('.title input')).not.toBeNull();
        await click(page.querySelector(`.group a[href="/packs/${id}"]`) as HTMLElement);
        expect(page.querySelector('.title input')).toBeNull();
        expect(page.querySelector('h1')).not.toBeNull();
        http.expectNone((r) => r.method === 'PATCH');
      });
    }

    it('renames in place', async () => {
      await open('/packs/m1');
      await click(button('Переименовать'));
      const field = page.querySelector('.title input') as HTMLInputElement;
      expect(field.value).toBe('ЖК Нурлы');
      type(field, ' ЖК Нурлы 2 ');
      await click(button('Сохранить'));
      const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/packs/m1');
      expect(patch.request.body).toEqual({ name: 'ЖК Нурлы 2' });
      packs[0] = { ...packs[0], name: 'ЖК Нурлы 2' };
      patch.flush(null, noContent);
      await settle();
      expect(page.querySelector('h1')?.textContent).toContain('ЖК Нурлы 2');
      expect(page.querySelector('.title input')).toBeNull();
    });

    it('deletes after a confirmation, then opens the first pack left', async () => {
      await open('/packs/m2');
      await click(button('Удалить пак'));
      http.expectNone((r) => r.method === 'DELETE');
      const popup = document.body.querySelector('.p-confirmpopup') as HTMLElement;
      expect(popup.textContent).toContain('Удалить пак «Фундаменты»?');
      await click(button('Удалить', popup));
      const del = http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/packs/m2');
      packs = packs.filter((p) => p.id !== 'm2');
      del.flush(null, noContent);
      await settle();
      expect(url()).toBe('/packs/m1');
      // Straight to the pack left: no fetch by a fresh page, no «Такого пака нет» on the way.
      expect(asked.filter((u) => u === '/api/packs').length).toBe(2);
      expect(text()).not.toContain('Такого пака нет');
    });

    it('says «Паков пока нет» after the last one is deleted', async () => {
      packs = [packs[1]];
      await open('/packs/m2');
      await click(button('Удалить пак'));
      await click(button('Удалить', document.body.querySelector('.p-confirmpopup') as HTMLElement));
      const del = http.expectOne((r) => r.method === 'DELETE');
      packs = [];
      del.flush(null, noContent);
      await settle();
      expect(url()).toBe('/packs');
      page = harness.routeNativeElement as HTMLElement; // `/packs` is another route: a new page
      expect(text()).toContain('Паков пока нет');
    });
  });

  describe('errors', () => {
    it('keeps a refusal of the share dialog inside it: not on the page, not in the next opening', async () => {
      await open('/packs/m1');
      await click(button('Поделиться'));
      await click(button('Сохранить', dialog()));
      http.expectOne((r) => r.method === 'PATCH').flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
      await settle();
      expect(dialog().textContent).toContain('Пак не подошёл');
      expect(page.querySelector('[role=alert]')).toBeNull();
      await click(button('Отмена', dialog()));
      await click(button('Поделиться'));
      expect(dialog().querySelector('[role=alert]')).toBeNull();
    });

    it('keeps a page error out of a new dialog, and drops it when another pack is opened', async () => {
      await open('/packs/m1');
      await click(button('Убрать из пака', rows()[0]));
      http.expectOne((r) => r.method === 'DELETE').flush({ detail: 'not-found' }, { status: 404, statusText: '' });
      await settle();
      expect(page.querySelector('[role=alert]')).not.toBeNull();
      await click(button('Новый пак'));
      expect(dialog().querySelector('[role=alert]')).toBeNull();
      await click(button('Отмена', dialog()));
      await click(page.querySelector('.group a[href="/packs/m2"]') as HTMLElement);
      expect(page.querySelector('[role=alert]')).toBeNull();
    });

    it('does not carry a refusal of the new-pack dialog into its next opening', async () => {
      await open('/packs/m1');
      await click(button('Новый пак'));
      type(dialog().querySelector('input')!, 'x');
      await settle();
      await click(button('Создать', dialog()));
      http.expectOne((r) => r.method === 'POST').flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
      await settle();
      expect(dialog().querySelector('[role=alert]')).not.toBeNull();
      await click(button('Отмена', dialog()));
      await click(button('Новый пак'));
      expect(dialog().querySelector('[role=alert]')).toBeNull();
    });
  });

  describe('share dialog', () => {
    const option = (label: string) => [...document.body.querySelectorAll('[role=option]')].find((o) => o.textContent?.includes(label)) as HTMLElement;

    it('starts from the pack\'s sharing, with the people as ids, and saves the change', async () => {
      packs[0] = { ...packs[0], visibility: 'people', sharedWith: [{ id: 'p2', name: 'Ержанов Т.' }] };
      await open('/packs/m1');
      await click(button('Поделиться'));
      expect(dialog().querySelector('kdx-share-picker')).toBeTruthy();
      expect(dialog().textContent).toContain('Конкретные люди');
      expect(dialog().textContent).toContain('Ержанов Т.');
      await click(dialog().querySelector('p-select') as HTMLElement);
      expect(document.body.querySelectorAll('[role=option]').length).toBe(3);
      await click(option('Моя организация'));
      await click(button('Сохранить', dialog()));
      const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/packs/m1');
      expect(patch.request.body).toEqual({ visibility: 'organization', sharedWith: [] });
      packs[0] = { ...packs[0], visibility: 'organization', sharedWith: [] };
      patch.flush(null, noContent);
      await settle();
      expect(dialog()).toBeFalsy();
      expect(text()).toContain('Организация');
    });

    it('keeps the ids of the people when nothing was changed', async () => {
      packs[0] = { ...packs[0], visibility: 'people', sharedWith: [{ id: 'p2', name: 'Ержанов Т.' }] };
      await open('/packs/m1');
      await click(button('Поделиться'));
      await click(button('Сохранить', dialog()));
      expect(http.expectOne((r) => r.method === 'PATCH').request.body).toEqual({ visibility: 'people', sharedWith: ['p2'] });
    });

    it('shows a refusal inside the dialog and keeps it open', async () => {
      await open('/packs/m1');
      await click(button('Поделиться'));
      await click(button('Сохранить', dialog()));
      http.expectOne((r) => r.method === 'PATCH').flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
      await settle();
      expect(dialog().textContent).toContain('Пак не подошёл');
    });

    it('shows no picker for a pack «для всех»: it stays so', async () => {
      await open('/packs/e1', admin);
      await click(button('Поделиться'));
      expect(dialog().querySelector('kdx-share-picker')).toBeNull();
      expect(dialog().textContent).toContain('Этот пак виден всем');
      expect(button('Сохранить', dialog())).toBeUndefined();
      http.expectNone((r) => r.method === 'PATCH');
    });

    it('never offers «для всех» for another pack', async () => {
      await open('/packs/m1');
      await click(button('Поделиться'));
      await click(dialog().querySelector('p-select') as HTMLElement);
      expect([...document.body.querySelectorAll('[role=option]')].map((o) => o.textContent?.trim())).not.toContain('Для всех');
    });
  });

  describe('add a document', () => {
    const search = async (q: string) => {
      type(dialog().querySelector('input[type=search]') as HTMLInputElement, q);
      await settle();
      dialog().querySelector('form')!.dispatchEvent(new Event('submit'));
      await settle();
    };
    const hit = (documentId: string, page: number, snippet: string): Hit => ({
      documentId, designation: `ГОСТ ${documentId}`, title: `Документ ${documentId}`, section: 'Материалы', page, snippet, validity: 'in-force', replacedBy: null, validitySynced: false, ocr: false,
    });

    it('searches 20 at most, one row per document, and adds the one chosen', async () => {
      hits = [hit('9', 3, 'защитный слой бетона'), hit('9', 5, 'ещё слой'), hit('8', 1, 'a < b & c')];
      await open('/packs/m1');
      await click(button('Добавить документ'));
      await search('слой');
      expect(asked).toContain('/api/norms/search?q=%D1%81%D0%BB%D0%BE%D0%B9&limit=20');
      expect(dialog().querySelectorAll('.found li').length).toBe(2);
      expect(dialog().querySelector('.found li')!.textContent).toContain('ГОСТ 9');
      expect(dialog().querySelector('.found li')!.textContent).toContain('Документ 9');
      expect(dialog().querySelector('.found li .snippet b')!.textContent).toBe('слой');
      expect(dialog().querySelectorAll('.found li')[1].textContent).toContain('a < b & c');
      await click(button('Добавить', dialog().querySelector('.found li') as HTMLElement));
      const put = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/packs/m1/documents/9');
      packs[0] = { ...packs[0], documents: [...packs[0].documents, d('9')] };
      put.flush(null, noContent);
      await settle();
      expect(rows().length).toBe(4);
      expect(dialog().querySelector('.found li')!.textContent).toContain('в паке');
      expect(button('Добавить', dialog().querySelector('.found li') as HTMLElement)).toBeUndefined();
    });

    it('marks the documents already in the pack', async () => {
      hits = [hit('1', 3, 'слой')];
      await open('/packs/m1');
      await click(button('Добавить документ'));
      await search('слой');
      expect(dialog().querySelector('.found li')!.textContent).toContain('в паке');
    });

    it('says when nothing was found', async () => {
      await open('/packs/m1');
      await click(button('Добавить документ'));
      await search('слой');
      expect(dialog().textContent).toContain('Ничего не нашлось');
    });
  });
});
