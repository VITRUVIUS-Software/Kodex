import { Location } from '@angular/common';
import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, throwError } from 'rxjs';
import { Api, Info, Me } from './api';
import { RecentDocuments } from './recent';

const KEY = 'kodex.key';
/** Set while the sign-in is the service's cookie, which the page itself cannot see. */
const VITRUVIUS = 'kodex.vitruvius';

/** Who is looking: the instance's public facts, and the person behind the stored key or the VITRUVIUS cookie (null = anonymous). */
@Injectable({ providedIn: 'root' })
export class Session {
  private readonly api = inject(Api);
  private readonly recent = inject(RecentDocuments);
  private readonly _info = signal<Info | null>(null);
  private readonly _me = signal<Me | null>(null);
  private readonly _waiting = signal(false);
  private readonly _waitingVitruvius = signal(false);

  readonly info = this._info.asReadonly();
  readonly me = this._me.asReadonly();
  readonly signedIn = computed(() => this._me() !== null);
  /** The stored key was dropped because its person waits for an administrator (`403 not-admitted`); the sign-in page says so. */
  readonly waiting = this._waiting.asReadonly();
  /** The same for a person who came through VITRUVIUS. */
  readonly waitingVitruvius = this._waitingVitruvius.asReadonly();

  /** What to call the organization something is shared with; the person may have left it, and an organization's own Kodex has none. */
  organizationName(id?: string | null): string {
    return this._me()?.organizations?.find((o) => o.id === id)?.name ?? 'Организация';
  }

  /** The stored key; storage is the one place it lives. */
  key(): string | null {
    return localStorage.getItem(KEY);
  }

  byVitruvius(): boolean {
    return localStorage.getItem(VITRUVIUS) !== null;
  }

  /** The visitor leaves for VITRUVIUS; when the page loads again, the cookie says who it is. */
  startVitruvius(): void {
    localStorage.removeItem(KEY);
    localStorage.setItem(VITRUVIUS, '1');
  }

  /** What signs a request in: the key, or the header without which the service ignores the cookie. */
  headers(): Record<string, string> {
    const key = this.key();
    if (key) return { Authorization: `Bearer ${key}` };
    return this.byVitruvius() ? { 'X-Kodex': '1' } : {};
  }

  /** Reads `/api/info`, then `/api/me` when a key is stored or the sign-in is VITRUVIUS. Call again to refresh (e.g. after the settings change). */
  async load(): Promise<void> {
    try {
      this._info.set(await firstValueFrom(this.api.info()));
    } catch {
      // The service is not reachable; the guards then treat the instance as closed.
    }
    if (!this.key() && !this.byVitruvius()) {
      this._me.set(null);
      return;
    }
    try {
      this._me.set(await firstValueFrom(this.api.me()));
    } catch {
      // A 401 or a 403 not-admitted has already cleared the key and `me` (see authInterceptor); after any other failure both stay.
    }
  }

  /** Asks who the key belongs to again (the person may have lost the administrator's rights meanwhile). */
  async reloadMe(): Promise<void> {
    try {
      this._me.set(await firstValueFrom(this.api.me()));
    } catch {
      // A 401 has already sent the visitor to sign-in (see authInterceptor); any other failure keeps what is known.
    }
  }

  async signIn(key: string): Promise<'ok' | 'bad-key' | 'not-admitted'> {
    this._waiting.set(false);
    try {
      this._me.set(await firstValueFrom(this.api.me(key)));
    } catch (e) {
      if (e instanceof HttpErrorResponse) {
        if (e.status === 401) return 'bad-key';
        if (isNotAdmitted(e)) {
          this._waiting.set(true);
          return 'not-admitted';
        }
      }
      throw e;
    }
    localStorage.setItem(KEY, key);
    localStorage.removeItem(VITRUVIUS);
    return 'ok';
  }

  /** The stored key was replaced on the service (an administrator got a new one for themselves): the old one no longer works. */
  replaceKey(key: string): void {
    // Signed in through VITRUVIUS: the key is for elsewhere (Studio).
    if (this.key()) localStorage.setItem(KEY, key);
  }

  signOut(): void {
    localStorage.removeItem(KEY);
    localStorage.removeItem(VITRUVIUS);
    // The next person at this computer does not see what was read.
    this.recent.clear();
    this._me.set(null);
    this._waiting.set(false);
  }

  /** The sign-in stopped working: drop it; `waiting` says whether the person waits for admission. */
  expire(waiting: boolean): void {
    // The cookie of a person who waits would refuse even open reading.
    const vitruvius = waiting && this.byVitruvius();
    if (vitruvius) this.api.dropCookie().subscribe({ error: () => undefined });
    this.signOut();
    this._waiting.set(waiting && !vitruvius);
    this._waitingVitruvius.set(vitruvius);
  }
}

const isNotAdmitted = (e: HttpErrorResponse) => e.status === 403 && e.error?.detail === 'not-admitted';

/** Adds the sign-in (a key or the cookie's header) to every request. One that no longer works (401, or 403 not-admitted) is dropped and the visitor goes to sign-in. */
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const session = inject(Session);
  const router = inject(Router);
  const location = inject(Location);
  // A request that brings its own Authorization is a sign-in attempt: its 401 is an answer, not a revoked key.
  const own = req.headers.has('Authorization');
  if (!own) req = req.clone({ setHeaders: session.headers() });
  return next(req).pipe(
    catchError((e) => {
      if (e instanceof HttpErrorResponse && !own && (e.status === 401 || isNotAdmitted(e))) {
        session.expire(e.status === 403);
        // Before the first navigation (a cold start) the address bar holds the deep link, not the router.
        const url = router.navigated ? router.url : location.path(true) || '/';
        if (!url.startsWith('/sign-in')) void router.navigate(['/sign-in'], { queryParams: { return: url } });
      }
      // An admin call refused without a code: the person is not an administrator (any more); the admin layout was built on a stale `me`.
      if (e instanceof HttpErrorResponse && e.status === 403 && !e.error?.detail && req.url.startsWith('/api/admin/')) {
        void session.reloadMe().then(() => {
          if (session.signedIn() && !session.me()?.admin) void router.navigateByUrl('/search');
        });
      }
      return throwError(() => e);
    }),
  );
};

const toSignIn = (router: Router, url: string) => router.createUrlTree(['/sign-in'], { queryParams: { return: url } });

/** Reading: anyone while anonymous reading is on, otherwise a signed-in person. */
export const readerGuard: CanActivateFn = (_route, state) => {
  const session = inject(Session);
  return session.info()?.anonymousRead || session.signedIn() || toSignIn(inject(Router), state.url);
};

export const personGuard: CanActivateFn = (_route, state) =>
  inject(Session).signedIn() || toSignIn(inject(Router), state.url);

export const adminGuard: CanActivateFn = (_route, state) => {
  const session = inject(Session);
  const router = inject(Router);
  if (!session.signedIn()) return toSignIn(router, state.url);
  return session.me()?.admin || router.createUrlTree(['/search']);
};
