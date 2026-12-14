import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Info } from '../api';
import { Session, authInterceptor } from '../session';
import { SignIn } from './sign-in';

@Component({ template: '' })
class Stub {}

const info = (over: Partial<Info> = {}): Info => ({
  name: 'Нормы ТОО «Север-Проект»', version: '1.0.3+abc1234', documents: 2418, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false, ...over,
});

describe('SignIn', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'sign-in', component: SignIn },
          { path: 'search', component: Stub },
          { path: 'marks', component: Stub },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('offers VITRUVIUS only where it is set up, and says when it failed', async () => {
    await open(info({ webSignIn: true }), '/sign-in?return=%2Fmarks&failed=1');
    const link = page.querySelector<HTMLAnchorElement>('a.vitruvius')!;
    expect(link.getAttribute('href')).toBe('/api/sign-in?return=%2Fmarks');
    expect(page.textContent).toContain('Войти через VITRUVIUS не получилось');
  });

  it('has no VITRUVIUS link without it', async () => {
    await open(info());
    expect(page.querySelector('a.vitruvius')).toBeNull();
  });

  async function open(i: Info, url = '/sign-in') {
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush(i);
    await loaded;
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, SignIn);
    page = harness.routeNativeElement as HTMLElement;
  }

  async function submit(key: string, status: number, body: object | null) {
    const input = page.querySelector('input') as HTMLInputElement;
    input.value = key;
    input.dispatchEvent(new Event('input'));
    (page.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    http.expectOne('/api/me').flush(body, { status, statusText: '' });
  }

  /** Waits until the page, after the answer has been handled, shows `text`. */
  const shows = (text: string) =>
    vi.waitFor(() => {
      harness.detectChanges();
      expect(page.textContent).toContain(text);
    });

  it('shows the name, the number of documents and the version without the commit', async () => {
    await open(info());
    const text = page.textContent ?? '';
    expect(text).toContain('Нормы ТОО «Север-Проект»');
    expect(text).toContain(`${(2418).toLocaleString('ru-RU')} документов`);
    expect(text).toContain('Kodex 1.0.3 · открытый код, AGPL-3.0');
    expect(text).not.toContain('abc1234');
  });

  it('declines «документ» by the number', async () => {
    await open(info({ documents: 1 }));
    expect(page.textContent).toContain('1 документ');
    expect(page.textContent).not.toContain('1 документов');
  });

  it('offers to continue without signing in only when anonymous reading is on', async () => {
    await open(info({ anonymousRead: false }));
    expect(page.textContent).not.toContain('Продолжить без входа');
  });

  it('offers to continue without signing in when anonymous reading is on', async () => {
    await open(info({ anonymousRead: true }));
    expect(page.textContent).toContain('Продолжить без входа');
  });

  it('has no VITRUVIUS button', async () => {
    await open(info({ sso: true, webSignIn: false }));
    expect(page.textContent).not.toContain('Войти через VITRUVIUS');
  });

  it('says so when the key does not fit', async () => {
    await open(info());
    await submit('kdx_bad', 401, null);
    await shows('Ключ не подошёл');
    expect(localStorage.getItem('kodex.key')).toBeNull();
  });

  it('says so when the person waits for the administrator', async () => {
    await open(info());
    await submit('kdx_wait', 403, { detail: 'not-admitted' });
    await shows('Ждёт допуска администратора');
  });

  it('says so when the stored key was dropped because its person waits for the administrator', async () => {
    await open(info());
    TestBed.inject(Session).expire(true);
    await shows('Ждёт допуска администратора');
  });

  it('goes to the return url after signing in', async () => {
    await open(info(), '/sign-in?return=%2Fmarks');
    await submit('kdx_good', 200, { id: 'p1', name: 'Анна', admin: false });
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/marks'));
    expect(localStorage.getItem('kodex.key')).toBe('kdx_good');
  });

  it('goes to search without a return url, and ignores one that leaves the site', async () => {
    await open(info(), '/sign-in?return=%2F%2Fevil.example');
    await submit('kdx_good', 200, { id: 'p1', name: 'Анна', admin: false });
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/search'));
  });
});
