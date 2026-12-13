import { Location } from '@angular/common';
import { Component } from '@angular/core';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { Info, Me } from './api';
import { Session, adminGuard, authInterceptor, personGuard, readerGuard } from './session';

@Component({ template: '' })
class Stub {}

const info = (over: Partial<Info> = {}): Info => ({
  name: 'Kodex', version: '1.0.0', documents: 3, anonymousRead: false, sso: false, webSignIn: false, cloudFragments: false, ...over,
});
const person = (admin = false): Me => ({ id: 'p1', name: 'Анна', admin });
const tick = () => new Promise((r) => setTimeout(r));

describe('session', () => {
  let http: HttpTestingController;
  let session: Session;
  let router: Router;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'marks', component: Stub },
          { path: 'sign-in', component: Stub },
          { path: 'search', component: Stub },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
    router = TestBed.inject(Router);
  });

  afterEach(() => http.verify());

  /** The way the app starts: `/api/info`, and `/api/me` when a key is stored. */
  async function boot(i: Info, me?: Me) {
    const loaded = session.load();
    http.expectOne('/api/info').flush(i);
    if (localStorage.getItem('kodex.key')) {
      await tick();
      http.expectOne('/api/me').flush(me ?? person());
    }
    await loaded;
  }

  const run = (guard: typeof readerGuard, url = '/marks') =>
    TestBed.runInInjectionContext(() => guard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot));

  describe('VITRUVIUS sign-in', () => {
    const boots = async (answer: (r: ReturnType<HttpTestingController['expectOne']>) => void) => {
      const loaded = session.load();
      http.expectOne('/api/info').flush(info({ webSignIn: true, anonymousRead: true }));
      await tick();
      const me = http.expectOne('/api/me');
      expect(me.request.headers.get('X-Kodex')).toBe('1');
      expect(me.request.headers.has('Authorization')).toBe(false);
      answer(me);
      await loaded;
    };

    it('asks who came back from VITRUVIUS, with the header the cookie needs', async () => {
      session.startVitruvius();
      await boots((me) => me.flush(person()));
      expect(session.signedIn()).toBe(true);
      expect(session.byVitruvius()).toBe(true);
    });

    it('drops the cookie of a person who waits, so open reading goes on', async () => {
      session.startVitruvius();
      await boots((me) => me.flush({ detail: 'not-admitted' }, { status: 403, statusText: '' }));
      const out = http.expectOne('/api/sign-out');
      expect(out.request.method).toBe('POST');
      out.flush(null);
      expect(session.waitingVitruvius()).toBe(true);
      expect(session.waiting()).toBe(false);
      expect(session.byVitruvius()).toBe(false);
    });

    it('an ended session is forgotten without a call', async () => {
      session.startVitruvius();
      await boots((me) => me.flush(null, { status: 401, statusText: '' }));
      expect(session.byVitruvius()).toBe(false);
      // The refusal sends nobody into a loop: the next start asks nothing.
      const again = session.load();
      http.expectOne('/api/info').flush(info({ webSignIn: true }));
      await again;
    });

    it('a new key for oneself does not change how one is signed in', () => {
      session.startVitruvius();
      session.replaceKey('kdx_new');
      expect(session.key()).toBeNull();
    });

    it('a key replaces the VITRUVIUS session', async () => {
      session.startVitruvius();
      const done = session.signIn('kdx_abc');
      http.expectOne('/api/me').flush(person());
      await done;
      expect(session.byVitruvius()).toBe(false);
    });
  });

  describe('interceptor', () => {
    it('adds the stored key', () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      TestBed.inject(HttpClient).get('/api/marks').subscribe();
      expect(http.expectOne('/api/marks').request.headers.get('Authorization')).toBe('Bearer kdx_abc');
    });

    it('adds no header without a key', () => {
      TestBed.inject(HttpClient).get('/api/norms/search').subscribe();
      expect(http.expectOne('/api/norms/search').request.headers.has('Authorization')).toBe(false);
    });

    it('a 401 clears the key and goes to sign-in with the return url', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await router.navigateByUrl('/marks');
      TestBed.inject(HttpClient).get('/api/marks').subscribe({ error: () => {} });
      http.expectOne('/api/marks').flush(null, { status: 401, statusText: 'Unauthorized' });
      await vi.waitFor(() => expect(router.url).toBe('/sign-in?return=%2Fmarks'));
      expect(localStorage.getItem('kodex.key')).toBeNull();
      expect(session.me()).toBeNull();
    });
  });

  describe('an administrator demoted in an open tab (403 without a code on an admin call)', () => {
    const adminCall = async (from: string) => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info(), person(true));
      await router.navigateByUrl(from);
      TestBed.inject(HttpClient).get('/api/admin/people').subscribe({ error: () => {} });
      http.expectOne('/api/admin/people').flush(null, { status: 403, statusText: 'Forbidden' });
      await tick();
    };

    it('reloads me and goes to search when the person is not an administrator any more', async () => {
      await adminCall('/marks');
      http.expectOne('/api/me').flush(person(false));
      await vi.waitFor(() => expect(session.me()?.admin).toBe(false));
      await vi.waitFor(() => expect(router.url).toBe('/search'));
      expect(localStorage.getItem('kodex.key')).toBe('kdx_abc');
    });

    it('stays where it is when the person is still an administrator', async () => {
      await adminCall('/marks');
      http.expectOne('/api/me').flush(person(true));
      await tick();
      expect(session.me()?.admin).toBe(true);
      expect(router.url).toBe('/marks');
    });
  });

  describe('a person who waits for admission (403 not-admitted)', () => {
    it('in an open tab: the key is dropped and the visitor goes to sign-in with the return url', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await router.navigateByUrl('/marks');
      TestBed.inject(HttpClient).get('/api/marks').subscribe({ error: () => {} });
      http.expectOne('/api/marks').flush({ detail: 'not-admitted' }, { status: 403, statusText: 'Forbidden' });
      await vi.waitFor(() => expect(router.url).toBe('/sign-in?return=%2Fmarks'));
      expect(localStorage.getItem('kodex.key')).toBeNull();
      expect(session.waiting()).toBe(true);
    });

    it('any other 403 leaves the key alone', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      TestBed.inject(HttpClient).get('/api/marks').subscribe({ error: () => {} });
      http.expectOne('/api/marks').flush({ detail: 'not-owner' }, { status: 403, statusText: 'Forbidden' });
      await tick();
      expect(localStorage.getItem('kodex.key')).toBe('kdx_abc');
      expect(session.waiting()).toBe(false);
    });

    it('on a cold start: load() drops the key too, so anonymous reading is not broken by it', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      const loaded = session.load();
      http.expectOne('/api/info').flush(info({ anonymousRead: true }));
      await tick();
      http.expectOne('/api/me').flush({ detail: 'not-admitted' }, { status: 403, statusText: 'Forbidden' });
      await loaded;
      expect(localStorage.getItem('kodex.key')).toBeNull();
      expect(session.me()).toBeNull();
      expect(session.waiting()).toBe(true);
    });
  });

  describe('load() again', () => {
    it('keeps who is signed in when /api/me fails for a reason other than the key', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info());
      const again = session.load();
      http.expectOne('/api/info').flush(info());
      await tick();
      http.expectOne('/api/me').flush(null, { status: 500, statusText: 'Server Error' });
      await again;
      expect(session.me()).toEqual(person());
      expect(localStorage.getItem('kodex.key')).toBe('kdx_abc');
    });
  });

  describe('a revoked key on a cold start', () => {
    it('keeps the deep link as the return url', async () => {
      TestBed.inject(Location).go('/documents/1?page=2');
      localStorage.setItem('kodex.key', 'kdx_revoked');
      const loaded = session.load();
      http.expectOne('/api/info').flush(info());
      await tick();
      http.expectOne('/api/me').flush(null, { status: 401, statusText: 'Unauthorized' });
      await loaded;
      await vi.waitFor(() => expect(router.url).toBe('/sign-in?return=%2Fdocuments%2F1%3Fpage%3D2'));
    });
  });

  describe('guards', () => {
    it('readerGuard sends an anonymous visitor to sign-in when anonymous reading is off', async () => {
      await boot(info({ anonymousRead: false }));
      const result = run(readerGuard, '/documents/1?page=2');
      expect(result).toBeInstanceOf(UrlTree);
      expect(router.serializeUrl(result as UrlTree)).toBe('/sign-in?return=%2Fdocuments%2F1%3Fpage%3D2');
    });

    it('readerGuard lets an anonymous visitor read when anonymous reading is on', async () => {
      await boot(info({ anonymousRead: true }));
      expect(run(readerGuard)).toBe(true);
    });

    it('readerGuard lets a signed-in person in', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info({ anonymousRead: false }));
      expect(run(readerGuard)).toBe(true);
    });

    it('personGuard refuses anonymous', async () => {
      await boot(info({ anonymousRead: true }));
      expect(router.serializeUrl(run(personGuard, '/marks') as UrlTree)).toBe('/sign-in?return=%2Fmarks');
    });

    it('personGuard lets a person in', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info());
      expect(run(personGuard)).toBe(true);
    });

    it('adminGuard refuses a person who is not admin', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info(), person(false));
      expect(router.serializeUrl(run(adminGuard, '/admin/state') as UrlTree)).toBe('/search');
    });

    it('adminGuard lets an administrator in', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info(), person(true));
      expect(run(adminGuard, '/admin/state')).toBe(true);
    });

    it('adminGuard sends an anonymous visitor to sign-in', async () => {
      await boot(info({ anonymousRead: true }));
      expect(router.serializeUrl(run(adminGuard, '/admin/state') as UrlTree)).toBe('/sign-in?return=%2Fadmin%2Fstate');
    });
  });

  describe('load', () => {
    it('reads info only, without a key', async () => {
      await boot(info({ name: 'Нормы' }));
      expect(session.info()?.name).toBe('Нормы');
      expect(session.me()).toBeNull();
      expect(session.signedIn()).toBe(false);
    });

    it('reads me too, with a key; and can be loaded again', async () => {
      localStorage.setItem('kodex.key', 'kdx_abc');
      await boot(info({ name: 'Old' }));
      expect(session.signedIn()).toBe(true);
      await boot(info({ name: 'New' }));
      expect(session.info()?.name).toBe('New');
    });
  });

  describe('signIn', () => {
    const attempt = async (key: string, status: number, body: object | null) => {
      const result = session.signIn(key);
      const req = http.expectOne('/api/me');
      expect(req.request.headers.get('Authorization')).toBe(`Bearer ${key}`);
      req.flush(body, { status, statusText: '' });
      return result;
    };

    it('stores the key on 200', async () => {
      expect(await attempt('kdx_good', 200, person())).toBe('ok');
      expect(localStorage.getItem('kodex.key')).toBe('kdx_good');
      expect(session.me()?.name).toBe('Анна');
      expect(session.signedIn()).toBe(true);
    });

    it('answers bad-key on 401 and stores nothing', async () => {
      expect(await attempt('kdx_bad', 401, null)).toBe('bad-key');
      expect(localStorage.getItem('kodex.key')).toBeNull();
      expect(router.url).toBe('/'); // the sign-in attempt itself does not bounce the page
    });

    it('answers not-admitted on 403 not-admitted and stores nothing', async () => {
      expect(await attempt('kdx_wait', 403, { detail: 'not-admitted' })).toBe('not-admitted');
      expect(localStorage.getItem('kodex.key')).toBeNull();
    });

    it('signOut forgets the key and the person', async () => {
      await attempt('kdx_good', 200, person());
      session.signOut();
      expect(localStorage.getItem('kodex.key')).toBeNull();
      expect(session.me()).toBeNull();
    });
  });
});
