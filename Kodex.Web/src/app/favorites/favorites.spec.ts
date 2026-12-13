import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Favorite, Info, Me } from '../api';
import { Session, authInterceptor } from '../session';
import { Favorites } from './favorites';

const info: Info = { name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false };
const me: Me = { id: 'p1', name: 'Асанов Серик', admin: false };

const fav = (documentId: string, change: Partial<Favorite> = {}): Favorite => ({
  documentId, designation: `СП ${documentId}`, title: `Название ${documentId}`, status: 'indexed', addedAt: '2026-12-02T10:00:00Z', ...change,
});

describe('Favourites page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;
  let favorites: Favorite[];

  beforeEach(() => {
    localStorage.clear();
    favorites = [fav('1'), fav('2', { status: 'missing', title: 'a < b' }), fav('3')];
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([{ path: 'favorites', component: Favorites }, { path: 'documents/:id', children: [] }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  function respond(r: TestRequest): void {
    if (r.request.url === '/api/favorites') r.flush(favorites);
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
    http.expectOne('/api/info').flush(info);
    await new Promise((r) => setTimeout(r));
    http.expectOne('/api/me').flush(me);
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl('/favorites');
    await settle();
    await shown;
    page = harness.routeNativeElement as HTMLElement;
    await settle();
  }

  const rows = () => [...page.querySelectorAll('tbody tr')] as HTMLElement[];
  const button = (label: string, root: ParentNode = page) =>
    [...root.querySelectorAll('button')].find((b) => b.textContent?.trim() === label) as HTMLButtonElement | undefined;

  it('lists designation and title, a missing document greyed with no link', async () => {
    await open();
    expect([...page.querySelectorAll('thead th')].map((h) => h.textContent?.trim())).toEqual(['Обозначение', 'Название', '']);
    expect(rows().length).toBe(3);
    expect([...rows()[0].querySelectorAll('td')].slice(0, 2).map((c) => c.textContent?.trim())).toEqual(['СП 1', 'Название 1']);
    expect(rows()[1].classList.contains('gone')).toBe(true);
    expect(rows()[1].textContent).toContain('a < b');
    expect(rows()[1].textContent).toContain('нет в папке');
    expect(rows()[1].querySelector('a')).toBeNull();
  });

  it('opens a document from its row', async () => {
    await open();
    (rows()[2].querySelector('a') as HTMLElement).click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/documents/3');
  });

  it('removes a favourite with «Убрать»', async () => {
    await open();
    button('Убрать', rows()[0])!.click();
    await settle();
    http.expectOne((r) => r.method === 'DELETE' && r.url === '/api/favorites/1').flush(null, { status: 204, statusText: '' });
    await settle();
    expect(rows().length).toBe(2);
    expect(rows()[0].textContent).toContain('СП 2');
  });

  it('says so when there are none', async () => {
    favorites = [];
    await open();
    expect(page.textContent).toContain('В избранном пока ничего нет');
  });
});
