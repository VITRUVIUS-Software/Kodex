import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AdminPerson, Info, Me, Settings } from '../api';
import { Session, authInterceptor } from '../session';
import { People } from './people';

const info: Info = { name: 'Нормы', version: '1.0.3', documents: 3, anonymousRead: false, sso: true, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'a1', name: 'Нурланов Е.', admin: true };

const person = (id: string, name: string, change: Partial<AdminPerson> = {}): AdminPerson => ({
  id, name, note: '', admin: false, admitted: true, signIn: 'key', keyHint: '91cc', lastSeenAt: '2020-03-02T09:00:00', ...change,
});

const noContent = { status: 204, statusText: '' };

describe('People page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let people: AdminPerson[];
  let settings: Settings;
  let sso: boolean;
  /** The list is refused (the service or the network is down). */
  let listFails: boolean;
  /** The `Authorization` of every request for the list. */
  let auth: (string | null)[];

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date(2026, 11, 4, 12, 0) }); // «сейчас» is the moment of `lastSeenAt`, whatever the real time
    localStorage.clear();
    listFails = false;
    auth = [];
    window.matchMedia ??= ((query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} })) as never;
    people = [
      person('k1', 'Калиева А.', { note: 'отдел КЖ' }),
      person('a1', 'Нурланов Е.', { admin: true, note: 'IT-отдел', keyHint: '7f2a', lastSeenAt: new Date().toISOString() }),
      person('v1', 'Асанов С.', { signIn: 'vitruvius', keyHint: null, note: 'отдел КЖ' }),
      person('w1', 'Ержанов Т.', { signIn: 'vitruvius', keyHint: null, admitted: false, lastSeenAt: null }),
    ];
    settings = { name: 'Нормы', anonymousRead: false, ssoAccess: 'list', scanMinutes: 10, cloudFragments: false };
    sso = true;
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(), provideRouter([{ path: 'admin/people', component: People }, { path: 'elsewhere', children: [] }])],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    vi.useRealTimers();
    document.body.querySelectorAll('.p-dialog-mask, .p-confirmpopup').forEach((e) => e.remove());
    http.verify();
  });

  function respond(r: TestRequest): void {
    if (r.request.url === '/api/admin/people') {
      auth.push(r.request.headers.get('Authorization'));
      if (listFails) r.flush({}, { status: 500, statusText: '' });
      else r.flush(structuredClone(people));
    }
    else if (r.request.url === '/api/admin/settings') r.flush(structuredClone(settings));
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
    localStorage.setItem('kodex.key', 'kdx_abc');
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush({ ...info, sso });
    await new Promise((r) => setTimeout(r));
    http.expectOne('/api/me').flush(me);
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl('/admin/people');
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const text = (root: ParentNode = page) => root.textContent?.replace(/\s+/g, ' ') ?? '';
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label) as HTMLButtonElement | undefined;
  const rows = () => [...page.querySelectorAll('tbody tr')] as HTMLElement[];
  const row = (name: string) => rows().find((r) => r.textContent?.includes(name))!;
  const popup = () => document.body.querySelector('.p-confirmpopup') as HTMLElement;
  const dialog = () => document.body.querySelector('.p-dialog') as HTMLElement;

  /** «Новый ключ» of a person, and the yes to the question. */
  async function renew(name: string) {
    await click(button('Новый ключ', row(name)));
    http.expectNone((r) => r.method === 'POST');
    await click(button('Выдать', popup()));
  }

  async function click(el: HTMLElement | undefined) {
    expect(el).toBeTruthy();
    el!.click();
    await settle();
  }

  function type(input: HTMLInputElement, value: string) {
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  it('has the title and the two cards: keys always on, VITRUVIUS sign-in with who is let in', async () => {
    await open();
    expect(page.querySelector('h1')?.textContent).toBe('Люди и ключи');
    const [keys, vitruvius] = [...page.querySelectorAll('.card')].map((c) => text(c));
    expect(keys).toContain('Ключи доступа');
    expect(keys).toContain('Включён');
    expect(vitruvius).toContain('Вход через VITRUVIUS');
    expect(vitruvius).toContain('Включён');
    expect(vitruvius).toContain('Пускать: только по списку ниже');
  });

  it('says who is let in when everyone with an account is', async () => {
    settings.ssoAccess = 'all';
    await open();
    expect(text(page.querySelectorAll('.card')[1])).toContain('Пускать: всех с аккаунтом');
  });

  it('says the VITRUVIUS sign-in is off', async () => {
    sso = false;
    await open();
    const card = text(page.querySelectorAll('.card')[1]);
    expect(card).toContain('Выключен');
    expect(card).not.toContain('Пускать');
  });

  describe('the table', () => {
    it('puts those who wait first, then the rest in the order given', async () => {
      await open();
      expect(rows().map((r) => r.querySelector('td')?.textContent?.trim().split(' ')[0])).toEqual(['Ержанов', 'Калиева', 'Нурланов', 'Асанов']);
    });

    it('shows name and note, the way in, the role and the last time', async () => {
      await open();
      expect(text(row('Калиева'))).toContain('Калиева А. отдел КЖ');
      expect(text(row('Калиева'))).toContain('Ключ kdx_…91cc');
      expect(row('Калиева').querySelector('.mono')?.textContent).toContain('kdx_…91cc');
      expect(text(row('Калиева'))).toContain('Читатель');
      expect(text(row('Калиева'))).toContain('2 мар 2020');
      expect(text(row('Нурланов'))).toContain('Администратор');
      expect(text(row('Нурланов'))).toContain('сейчас');
      expect(text(row('Асанов'))).toContain('VITRUVIUS');
    });

    it('lets a waiting person in', async () => {
      await open();
      expect(text(row('Ержанов'))).toContain('Ждёт допуска');
      expect(button('Пустить', row('Асанов'))).toBeUndefined();
      await click(button('Пустить', row('Ержанов')));
      const patch = http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/admin/people/w1');
      expect(patch.request.body).toEqual({ admitted: true });
      people[3] = { ...people[3], admitted: true };
      patch.flush(null, noContent);
      await settle();
      expect(text(row('Ержанов'))).not.toContain('Ждёт допуска');
      expect(rows().length).toBe(4);
    });

    it('makes a reader an administrator and takes it away from another', async () => {
      people[0] = { ...people[0], admin: true, id: 'k2', name: 'Ким А.' };
      await open();
      await click(button('Сделать админом', row('Асанов')));
      expect(http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/admin/people/v1').request.body).toEqual({ admin: true });
      await settle();
      await click(button('Снять админа', row('Ким')));
      expect(http.expectOne((r) => r.method === 'PATCH' && r.url === '/api/admin/people/k2').request.body).toEqual({ admin: false });
    });

    it('offers no demoting or removing to oneself', async () => {
      await open();
      expect(button('Снять админа', row('Нурланов'))).toBeUndefined();
      expect(button('Убрать', row('Нурланов'))).toBeUndefined();
    });

    it('says why when the service refuses a change of oneself', async () => {
      people[0] = { ...people[0], admin: true };
      await open();
      await click(button('Снять админа', row('Калиева')));
      http.expectOne((r) => r.method === 'PATCH').flush({ detail: 'self-change' }, { status: 400, statusText: '' });
      await settle();
      expect(page.querySelector('[role=alert]')?.textContent).toContain('Нельзя снять права или убрать себя');
    });

    it('removes after a confirmation', async () => {
      await open();
      await click(button('Убрать', row('Калиева')));
      http.expectNone((r) => r.method === 'DELETE');
      expect(text(popup())).toContain('Убрать «Калиева А.»?');
      await click(button('Убрать', popup()));
      const del = http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/admin/people/k1');
      people = people.filter((p) => p.id !== 'k1');
      del.flush(null, noContent);
      await settle();
      expect(rows().length).toBe(3);
    });

    it('revokes a key after a confirmation, and only a person who has one', async () => {
      await open();
      expect(button('Отозвать', row('Асанов'))).toBeUndefined();
      await click(button('Отозвать', row('Калиева')));
      http.expectNone((r) => r.method === 'DELETE');
      expect(text(popup())).toContain('Отозвать ключ «Калиева А.»?');
      await click(button('Отозвать', popup()));
      const del = http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/admin/people/k1/key');
      people[0] = { ...people[0], keyHint: null };
      del.flush(null, noContent);
      await settle();
      expect(text(row('Калиева'))).not.toContain('kdx_');
      expect(button('Отозвать', row('Калиева'))).toBeUndefined();
    });
  });

  describe('a key shown once', () => {
    let writeText: ReturnType<typeof vi.fn>;
    const key = 'kdx_4Hq9TzP1mW7sV2nK8cR3yL6bF0dJ91cc';

    beforeEach(() => {
      writeText = vi.fn().mockResolvedValue(undefined);
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    });
    afterEach(() => Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true }));

    const banner = () => page.querySelector('.banner') as HTMLElement | null;

    it('adds a person from a dialog and shows their key', async () => {
      await open();
      await click(button('Добавить человека'));
      expect(button('Добавить', dialog())!.disabled).toBe(true);
      const [name, note] = [...dialog().querySelectorAll('input')];
      type(name, '  Омаров Б.  ');
      type(note, 'лаборатория бетонов');
      await settle();
      await click(button('Добавить', dialog()));
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/people');
      expect(post.request.body).toEqual({ name: 'Омаров Б.', note: 'лаборатория бетонов' });
      people = [...people, person('o1', 'Омаров Б.', { keyHint: '91cc' })];
      post.flush({ id: 'o1', key }, { status: 201, statusText: '' });
      await settle();
      expect(dialog()).toBeNull();
      expect(text(banner()!)).toContain('Новый ключ для «Омаров Б.»');
      expect(banner()!.querySelector('.mono')?.textContent).toBe(key);
      expect(text(banner()!)).toContain('Kaska Studio');
      expect(rows().length).toBe(5);
    });

    it('keeps the dialog and says why when the name is refused', async () => {
      await open();
      await click(button('Добавить человека'));
      type(dialog().querySelector('input')!, 'x');
      await settle();
      await click(button('Добавить', dialog()));
      http.expectOne((r) => r.method === 'POST').flush({ detail: 'person-invalid' }, { status: 400, statusText: '' });
      await settle();
      expect(text(dialog())).toContain('Имя должно быть от 1 до 120 знаков');
      expect(banner()).toBeNull();
    });

    it('makes a new key and says the old one is revoked', async () => {
      await open();
      await renew('Калиева');
      const post = http.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/people/k1/key');
      post.flush({ key });
      await settle();
      expect(text(banner()!)).toContain('Новый ключ для «Калиева А.»');
      expect(text(banner()!)).toContain('Старый ключ отозван');
      expect(banner()!.querySelector('.mono')?.textContent).toBe(key);
    });

    it('asks before it replaces a key that works, and does nothing when told not to', async () => {
      await open();
      await click(button('Новый ключ', row('Калиева')));
      expect(text(popup())).toContain('Выдать новый ключ «Калиева А.»?');
      expect(text(popup())).toContain('Старый ключ перестанет работать сразу — и в браузере, и в Kaska Studio.');
      await click(button('Отмена', popup()));
      http.expectNone((r) => r.method === 'POST');
      expect(banner()).toBeNull();
    });

    it('shows a new key even when the list cannot be read afterwards', async () => {
      await open();
      listFails = true;
      await renew('Калиева');
      http.expectOne((r) => r.method === 'POST').flush({ key });
      await settle();
      expect(banner()!.querySelector('.mono')?.textContent).toBe(key);
      expect(page.querySelector('[role=alert]')?.textContent).toContain('Не получилось');
    });

    it('shows the key of a person just added even when the list cannot be read afterwards', async () => {
      await open();
      await click(button('Добавить человека'));
      type(dialog().querySelector('input')!, 'Омаров Б.');
      await settle();
      listFails = true;
      await click(button('Добавить', dialog()));
      http.expectOne((r) => r.method === 'POST').flush({ id: 'o1', key }, { status: 201, statusText: '' });
      await settle();
      expect(dialog()).toBeNull();
      expect(banner()!.querySelector('.mono')?.textContent).toBe(key);
    });

    it('adds once however many times the button is pressed', async () => {
      await open();
      await click(button('Добавить человека'));
      type(dialog().querySelector('input')!, 'Омаров Б.');
      await settle();
      const add = button('Добавить', dialog())!;
      add.click();
      add.click();
      http.expectOne((r) => r.method === 'POST');
      http.verify();
      http.match((r) => r.method === 'POST').forEach((r) => r.flush({ id: 'o1', key }, { status: 201, statusText: '' }));
    });

    it('keeps the admin signed in when the key is their own: the stored key is the new one before the list is read again', async () => {
      await open();
      expect(button('Отозвать', row('Нурланов'))).toBeUndefined(); // it would sign the admin out for good
      auth = [];
      await renew('Нурланов');
      http.expectOne((r) => r.method === 'POST' && r.url === '/api/admin/people/a1/key').flush({ key });
      await settle();
      expect(localStorage.getItem('kodex.key')).toBe(key);
      expect(auth).toEqual([`Bearer ${key}`]);
      expect(banner()!.querySelector('.mono')?.textContent).toBe(key);
    });

    it('copies the key through the clipboard helper and says so', async () => {
      await open();
      await renew('Калиева');
      http.expectOne((r) => r.method === 'POST').flush({ key });
      await settle();
      await click(button('Копировать', banner()!));
      expect(writeText).toHaveBeenCalledWith(key);
      expect(text(banner()!)).toContain('Скопировано');
    });

    it('lives in the page only: not stored, gone when the page is left, not back when it is opened again', async () => {
      await open();
      await renew('Калиева');
      http.expectOne((r) => r.method === 'POST').flush({ key });
      await settle();
      expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain(key);
      await harness.navigateByUrl('/elsewhere');
      expect(document.body.textContent).not.toContain(key);
      const again = harness.navigateByUrl('/admin/people');
      await settle();
      await again;
      page = harness.routeNativeElement as HTMLElement;
      await settle();
      expect(banner()).toBeNull();
      expect(document.body.textContent).not.toContain(key);
    });
  });
});
