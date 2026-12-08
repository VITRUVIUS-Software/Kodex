import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { MenuItem } from 'primeng/api';
import { Menu } from 'primeng/menu';
import { filter } from 'rxjs';
import { Session } from './session';

/** The shell: a header for reading, a sidebar for the admin part, nothing around the sign-in page. */
@Component({
  selector: 'app-root',
  imports: [NgTemplateOutlet, RouterOutlet, RouterLink, RouterLinkActive, Menu],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  protected readonly session = inject(Session);
  private readonly router = inject(Router);

  private readonly url = signal(this.router.url);
  protected readonly part = computed(() => {
    const path = this.url().split(/[?#]/)[0];
    return path.startsWith('/sign-in') ? 'bare' : path.startsWith('/admin') ? 'admin' : 'reader';
  });
  /** The search box shows the query of the page it is on. */
  protected readonly query = computed(() => this.router.parseUrl(this.url()).queryParams['q'] ?? '');

  /** The start page has the search box itself. */
  protected readonly home = computed(() => {
    const { root, queryParams } = this.router.parseUrl(this.url());
    return root.children['primary']?.toString() === 'search' && !queryParams['q']?.trim() && !queryParams['section'];
  });

  protected readonly initials = computed(() =>
    (this.session.me()?.name ?? '')
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((word) => word[0].toUpperCase())
      .join(''),
  );

  protected readonly menu = computed<MenuItem[]>(() => [
    ...(this.session.me()?.admin ? [{ label: 'Админка', icon: 'pi pi-cog', routerLink: '/admin/state' }] : []),
    { label: 'Выйти', icon: 'pi pi-sign-out', command: () => this.signOut() },
  ]);

  protected readonly adminPages = [
    { path: '/admin/state', label: 'Состояние', icon: 'pi-database' },
    { path: '/admin/people', label: 'Люди и ключи', icon: 'pi-users' },
    { path: '/admin/packs', label: 'Паки для всех', icon: 'pi-box' },
    { path: '/admin/settings', label: 'Настройки', icon: 'pi-cog' },
  ];

  constructor() {
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe((e) => this.url.set(e.urlAfterRedirects));
  }

  protected search(q: string): void {
    q = q.trim();
    if (q) void this.router.navigate(['/search'], { queryParams: { q } });
  }

  private signOut(): void {
    const vitruvius = this.session.byVitruvius();
    this.session.signOut();
    // The service ends the cookie and the VITRUVIUS session, then comes back to the sign-in page.
    if (vitruvius) location.href = '/api/sign-out';
    else void this.router.navigateByUrl('/sign-in');
  }
}
