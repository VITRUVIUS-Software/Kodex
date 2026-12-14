import { Component } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { providePrimeNG } from 'primeng/config';
import { Info, Me } from './api';
import { App } from './app';
import { Session, authInterceptor } from './session';

@Component({ template: '<p>page</p>' })
class Stub {}

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: true, sso: false, webSignIn: false, cloudFragments: false };

describe('App shell', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<App>;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        providePrimeNG(),
        provideRouter([
          { path: 'search', component: Stub },
          { path: 'sign-in', component: Stub },
          { path: 'admin/state', component: Stub },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  async function show(url: string, me: Me | null): Promise<HTMLElement> {
    if (me) localStorage.setItem('kodex.key', 'kdx_abc');
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush(info);
    if (me) {
      await new Promise((r) => setTimeout(r));
      http.expectOne('/api/me').flush(me);
    }
    await loaded;
    fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl(url);
    await fixture.whenStable();
    return fixture.nativeElement;
  }

  it('shows no marks and favourites tabs to an anonymous reader, but a way in', async () => {
    const shell = await show('/search', null);
    const text = shell.textContent ?? '';
    expect(text).toContain('Поиск');
    expect(text).toContain('Паки');
    expect(text).not.toContain('Пометки');
    expect(text).not.toContain('Избранное');
    expect(text).toContain('Войти');
  });

  it('shows the tabs and the initials of a person', async () => {
    const shell = await show('/search', { id: 'p1', name: 'Асанов Серик', admin: false });
    const text = shell.textContent ?? '';
    expect(text).toContain('Пометки');
    expect(text).toContain('Избранное');
    expect(text).toContain('АС');
  });

  it('opens the search page with the words of the header box, and ignores an empty box', async () => {
    const shell = await show('/search?section=x', null);
    const router = TestBed.inject(Router);
    const box = shell.querySelector('header input') as HTMLInputElement;
    const form = shell.querySelector('header form') as HTMLFormElement;
    box.value = '  ';
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(router.url).toBe('/search?section=x');
    box.value = ' защитный слой ';
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();
    expect(router.url).toBe('/search?q=%D0%B7%D0%B0%D1%89%D0%B8%D1%82%D0%BD%D1%8B%D0%B9%20%D1%81%D0%BB%D0%BE%D0%B9');
  });

  it('leaves the search box to the start page, which has its own', async () => {
    expect((await show('/search', null)).querySelector('header input')).toBeNull();
  });

  it('has the sidebar in the admin part, and nothing around the sign-in page', async () => {
    const admin = await show('/admin/state', { id: 'p1', name: 'Нурланов Е.', admin: true });
    expect(admin.textContent).toContain('← В читалку');
    expect(admin.textContent).toContain('администратор · вход по ключу');
    await TestBed.inject(Router).navigateByUrl('/sign-in');
    await fixture.whenStable();
    expect(admin.textContent).toContain('page'); // the routed page survives the change of layout
    expect(admin.textContent).not.toContain('Поиск');
    expect(admin.textContent).not.toContain('← В читалку');
  });
});
