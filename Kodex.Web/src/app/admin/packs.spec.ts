import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Info, Pack } from '../api';
import { Session } from '../session';
import { AdminPacks } from './packs';

const info: Info = { name: 'Нормы', version: '1.0.3', documents: 3, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false };

const pack = (id: string, name: string, change: Partial<Pack> = {}): Pack => ({
  id, name, visibility: 'everyone', owner: null, mine: false, sharedWith: [], documents: [], ...change,
});
const doc = (id: string) => ({ id, designation: id, title: id, section: 's', status: 'indexed' as const, validity: 'in-force' as const, replacedBy: null, validitySynced: false, ocr: false });

describe('Admin packs page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let packs: Pack[];

  beforeEach(() => {
    localStorage.clear();
    window.matchMedia ??= ((query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} })) as never;
    packs = [
      pack('e1', 'СП РК EN базовый', { documents: [doc('1'), doc('2'), doc('3')] }),
      pack('m1', 'Мой пак', { visibility: 'private', owner: { id: 'a1', name: 'Я' }, mine: true, documents: [doc('4')] }),
      pack('e2', 'Бетоны', { documents: [doc('5')] }),
    ];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([{ path: 'admin/packs', component: AdminPacks }, { path: 'packs/:id', children: [] }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    document.body.querySelectorAll('.p-dialog-mask').forEach((e) => e.remove());
    http.verify();
  });

  const respond = (r: TestRequest) => r.flush(structuredClone(packs));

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
    const shown = harness.navigateByUrl('/admin/packs');
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const text = () => page.textContent?.replace(/\s+/g, ' ') ?? '';
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label) as HTMLButtonElement | undefined;
  const dialog = () => document.body.querySelector('.p-dialog') as HTMLElement;

  it('lists the packs «для всех» only, with their document counts, each opening in the reader', async () => {
    await open();
    expect(page.querySelector('h1')?.textContent).toBe('Паки для всех');
    expect([...page.querySelectorAll('tbody tr')].map((r) => [...r.children].map((c) => c.textContent?.trim()).join(' '))).toEqual([
      'СП РК EN базовый 3 документа',
      'Бетоны 1 документ',
    ]);
    expect(text()).not.toContain('Мой пак');
    expect(page.querySelector('tbody a')?.getAttribute('href')).toBe('/packs/e1');
  });

  it('says so when there are none', async () => {
    packs = [];
    await open();
    expect(text()).toContain('Паков для всех пока нет');
  });

  it('makes a pack for everyone from a name and opens it in the reader', async () => {
    await open();
    button('Новый пак для всех')!.click();
    await settle();
    expect(button('Создать', dialog())!.disabled).toBe(true);
    const input = dialog().querySelector('input')!;
    input.value = '  Сейсмика  ';
    input.dispatchEvent(new Event('input'));
    await settle();
    button('Создать', dialog())!.click();
    const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/packs');
    expect(post.request.body).toEqual({ name: 'Сейсмика', visibility: 'everyone' });
    packs = [...packs, pack('e3', 'Сейсмика')];
    post.flush({ id: 'e3' }, { status: 201, statusText: '' });
    await settle();
    expect(TestBed.inject(Router).url).toBe('/packs/e3');
  });

  it('keeps the dialog and says why when the name is refused', async () => {
    await open();
    button('Новый пак для всех')!.click();
    await settle();
    const input = dialog().querySelector('input')!;
    input.value = 'x';
    input.dispatchEvent(new Event('input'));
    await settle();
    button('Создать', dialog())!.click();
    http.expectOne((r) => r.method === 'POST').flush({ detail: 'pack-invalid' }, { status: 400, statusText: '' });
    await settle();
    expect(dialog().textContent).toContain('название от 1 до 120 знаков');
  });

  it('makes one pack however many times the button is pressed', async () => {
    await open();
    button('Новый пак для всех')!.click();
    await settle();
    const input = dialog().querySelector('input')!;
    input.value = 'Сейсмика';
    input.dispatchEvent(new Event('input'));
    await settle();
    const create = button('Создать', dialog())!;
    create.click();
    create.click();
    http.expectOne((r) => r.method === 'POST' && r.url === '/api/packs').flush({ id: 'e3' }, { status: 201, statusText: '' });
    await settle();
  });
});
