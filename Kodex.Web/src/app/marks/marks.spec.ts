import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Info, Mark, Me } from '../api';
import { Session, authInterceptor } from '../session';
import { Marks } from './marks';

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'p1', name: 'Асанов Серик', admin: false };

const mark = (id: string, change: Partial<Mark> = {}): Mark => ({
  id, documentId: 'd1', page: 83, quote: 'напряжения в сжатом', note: null, visibility: 'private',
  document: { designation: 'СП РК EN 1992', title: 'Проектирование конструкций', status: 'indexed' },
  sharedWith: [], owner: me, mine: true, createdAt: '2026-12-02T10:00:00Z', ...change,
});

describe('Marks page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let marks: Mark[];
  let failing = false;

  beforeEach(() => {
    localStorage.clear();
    window.matchMedia ??= ((query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} })) as never;
    marks = [
      mark('m1', { note: 'для КЖ', quote: 'a < b & c' }),
      mark('m2', { documentId: 'd2', page: 5, document: { designation: 'ГОСТ 10060', title: 'Бетоны', status: 'indexed' }, visibility: 'organization' }),
      mark('m3', { documentId: 'd3', mine: false, owner: { id: 'p2', name: 'Ержанов Т.' }, note: 'проверить', document: { designation: 'СТО-КЖ-04', title: 'Армирование', status: 'indexed' } }),
      mark('m4', { documentId: 'd4', document: { designation: 'СП 1', title: 'Старый', status: 'missing' } }),
    ];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([{ path: 'marks', component: Marks }, { path: 'documents/:id', children: [] }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    document.body.querySelectorAll('.p-confirmpopup, .p-select-overlay').forEach((e) => e.remove());
    http.verify();
  });

  function respond(r: TestRequest): void {
    if (r.request.url === '/api/marks' && failing) r.flush({ detail: 'x' }, { status: 500, statusText: '' });
    else if (r.request.url === '/api/marks') r.flush(structuredClone(marks));
    else if (r.request.url === '/api/people') r.flush([]);
    else throw new Error('unexpected ' + r.request.url);
  }

  async function settle() {
    for (let i = 0; i < 6; i++) {
      await new Promise((r) => setTimeout(r));
      http.match((r) => r.method === 'GET').forEach(respond);
      harness.detectChanges();
    }
  }

  async function open() {
    localStorage.setItem('kodex.key', 'kdx_abc');
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush(info);
    await new Promise((r) => setTimeout(r));
    http.expectOne('/api/me').flush(me);
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl('/marks');
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const cards = () => [...page.querySelectorAll('article')] as HTMLElement[];
  const tab = (label: string) => [...page.querySelectorAll('[role=tab]')].find((t) => t.textContent?.includes(label)) as HTMLElement;
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label || b.getAttribute('aria-label') === label) as HTMLButtonElement | undefined;

  async function click(el: HTMLElement | undefined) {
    expect(el).toBeTruthy();
    el!.click();
    await settle();
  }

  it('lists my marks in the order given, with document, quote, note and visibility', async () => {
    await open();
    expect(cards().length).toBe(3);
    const first = cards()[0];
    expect(first.querySelector('.doc')!.textContent!.replace(/\s+/g, ' ').trim()).toBe('СП РК EN 1992 Проектирование конструкций');
    expect(first.querySelector('.quote')!.textContent).toBe('«a < b & c»');
    expect(first.textContent).toContain('для КЖ');
    expect(first.textContent).toContain('Только я');
    expect(first.textContent).toContain('стр. 83');
    expect(cards()[1].textContent).toContain('Организация');
    expect(first.textContent).toContain('Вы');
  });

  it('links to the document page of the mark', async () => {
    await open();
    expect(cards()[1].querySelector('.doc a')!.getAttribute('href')).toBe('/documents/d2?page=5');
    await click(cards()[1].querySelector('.doc a') as HTMLElement);
    expect(TestBed.inject(Router).url).toBe('/documents/d2?page=5');
  });

  it('greys a mark whose document is gone from the folder, without a link', async () => {
    await open();
    expect(cards()[2].textContent).toContain('нет в папке');
    expect(cards()[2].querySelector('.doc a')).toBeNull();
  });

  it('has the tab «Поделились со мной» with the others\' marks and their authors', async () => {
    await open();
    await click(tab('Поделились со мной'));
    expect(cards().length).toBe(1);
    expect(cards()[0].textContent).toContain('Ержанов Т.');
    expect(cards()[0].textContent).toContain('проверить');
    expect(button('Изменить', cards()[0])).toBeUndefined();
    expect(button('Удалить', cards()[0])).toBeUndefined();
  });

  it('shows a hundred at a time and counts them all', async () => {
    marks = Array.from({ length: 250 }, (_, i) => mark('x' + i));
    await open();
    expect(tab('Мои').textContent).toContain('250');
    expect(cards().length).toBe(100);
    await click(button('Показать ещё (осталось 150)'));
    await click(button('Показать ещё (осталось 50)'));
    expect(cards().length).toBe(250);
    expect(page.textContent).not.toContain('Показать ещё');
  });

  it('says so when there are none', async () => {
    marks = [];
    await open();
    expect(page.textContent).toContain('Пометок нет');
  });

  it('lets the owner change a mark in place', async () => {
    await open();
    await click(button('Изменить', cards()[0]));
    const note = cards()[0].querySelector('textarea') as HTMLTextAreaElement;
    note.value = 'новая';
    note.dispatchEvent(new Event('input'));
    await click(button('Сохранить', cards()[0]));
    const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/marks/m1');
    expect(patch.request.body).toEqual({ note: 'новая', visibility: 'private', sharedWith: [] });
    marks[0] = { ...marks[0], note: 'новая' };
    patch.flush(null, { status: 204, statusText: '' });
    await settle();
    expect(cards()[0].textContent).toContain('новая');
    expect(cards()[0].querySelector('textarea')).toBeNull();
  });

  it('deletes after a confirmation and drops the card', async () => {
    await open();
    await click(button('Удалить', cards()[0]));
    http.expectNone((r) => r.method === 'DELETE');
    const popup = document.body.querySelector('.p-confirmpopup') as HTMLElement;
    await click(button('Удалить', popup));
    const del = http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/marks/m1');
    marks = marks.filter((m) => m.id !== 'm1');
    del.flush(null, { status: 204, statusText: '' });
    await settle();
    expect(cards().length).toBe(2);
  });

  it('drops the error of a failed reload once a reload succeeds', async () => {
    await open();
    await click(button('Удалить', cards()[0]));
    await click(button('Удалить', document.body.querySelector('.p-confirmpopup') as HTMLElement));
    failing = true;
    http.expectOne((r) => r.method === 'DELETE').flush(null, { status: 204, statusText: '' });
    await settle();
    expect(page.querySelector('h1 ~ [role=alert]')).not.toBeNull();
    failing = false;
    await click(button('Изменить', cards()[0]));
    await click(button('Сохранить', cards()[0]));
    http.expectOne((r) => r.method === 'PATCH').flush(null, { status: 204, statusText: '' });
    await settle();
    expect(page.querySelector('h1 ~ [role=alert]')).toBeNull();
  });
});
