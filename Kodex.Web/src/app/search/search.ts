import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, distinctUntilChanged, map, of, switchMap, tap } from 'rxjs';
import { Api, Hit, Pack, Section } from '../api';
import { errorText } from '../errors';
import { plural } from '../plural';
import { Session } from '../session';
import { groupHits, snippetParts } from './snippet';

/** Hits shown per card; the rest is one click away in the document. */
const PER_CARD = 2;
/** Where the address of the last search is kept, for «← К результатам поиска» of a document. */
export const LAST_SEARCH = 'kodex.search';
/** Hits asked for: the most the API gives. */
const LIMIT = 50;

@Component({
  selector: 'kdx-search',
  imports: [RouterLink],
  templateUrl: './search.html',
  styleUrl: './search.scss',
})
export class Search {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);

  protected readonly q = signal('');
  protected readonly pack = signal<string | null>(null);
  protected readonly section = signal<string | null>(null);

  /** Null while nothing was asked (empty box) or the request failed. */
  private readonly hits = signal<Hit[] | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal('');
  protected readonly packs = signal<Pack[]>([]);
  protected readonly sections = signal<Section[]>([]);

  protected readonly onlyMarked = signal(false);
  protected readonly onlyFavorite = signal(false);
  private readonly markedIds = signal(new Set<string>());
  protected readonly favoriteIds = signal(new Set<string>());

  protected readonly PER_CARD = PER_CARD;
  protected readonly LIMIT = LIMIT;
  /** Parts are rendered by interpolation only: nothing of a norm reaches innerHTML. */
  protected readonly snippetParts = snippetParts;
  protected readonly plural = plural;

  /** The loaded hits, narrowed by the two client-side filters. */
  protected readonly groups = computed(() => {
    let hits = this.hits() ?? [];
    if (this.onlyMarked()) hits = hits.filter((h) => this.markedIds().has(h.documentId));
    if (this.onlyFavorite()) hits = hits.filter((h) => this.favoriteIds().has(h.documentId));
    return groupHits(hits);
  });
  protected readonly total = computed(() => this.groups().reduce((n, g) => n + g.hits.length, 0));
  /** The answer is as long as it can be: there may be more places than shown. */
  protected readonly capped = computed(() => (this.hits()?.length ?? 0) >= LIMIT);
  /** False while the box is empty or the request failed: then there is no «nothing found» to say. */
  protected readonly asked = computed(() => this.hits() !== null);

  constructor() {
    const params = inject(ActivatedRoute).queryParamMap;

    params
      .pipe(
        tap((p) => {
          this.q.set(p.get('q') ?? '');
          this.pack.set(p.get('pack'));
          this.section.set(p.get('section'));
          this.problem.set('');
          sessionStorage.setItem(LAST_SEARCH, this.router.url);
        }),
        switchMap((p) => {
          const q = (p.get('q') ?? '').trim();
          if (!q) return of(null);
          this.loading.set(true);
          return this.api.search(q, { limit: LIMIT, pack: p.get('pack') ?? undefined, section: p.get('section') ?? undefined }).pipe(
            catchError((e) => {
              this.problem.set(errorText(e));
              return of(null);
            }),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((hits) => {
        this.hits.set(hits);
        this.loading.set(false);
      });

    params
      .pipe(
        map((p) => p.get('pack') ?? undefined),
        distinctUntilChanged(),
        switchMap((pack) => this.api.sections(pack).pipe(catchError(() => of([] as Section[])))),
        takeUntilDestroyed(),
      )
      // A section with no name is the top of the library; the API cannot be asked for it, so it is not offered.
      .subscribe((sections) => this.sections.set(sections.filter((s) => s.section)));

    this.api.packs().pipe(takeUntilDestroyed()).subscribe({ next: (p) => this.packs.set(p), error: () => undefined });

    if (this.session.signedIn()) {
      this.api.favorites().pipe(takeUntilDestroyed()).subscribe({
        next: (f) => this.favoriteIds.set(new Set(f.map((x) => x.documentId))),
        error: () => undefined,
      });
      this.api.marks().pipe(takeUntilDestroyed()).subscribe({
        next: (m) => this.markedIds.set(new Set(m.filter((x) => x.mine).map((x) => x.documentId))),
        error: () => undefined,
      });
    }
  }

  /** Search finds indexed documents only, so only they count. */
  protected indexed(p: Pack): number {
    return p.documents.filter((d) => d.status === 'indexed').length;
  }

  protected packsOf(documentId: string): Pack[] {
    return this.packs().filter((p) => p.documents.some((d) => d.id === documentId));
  }

  protected choose(change: { pack?: string | null; section?: string | null }): void {
    void this.router.navigate([], { queryParams: change, queryParamsHandling: 'merge' });
  }

  protected toggleFavorite(id: string): void {
    const on = this.favoriteIds().has(id);
    (on ? this.api.removeFavorite(id) : this.api.addFavorite(id)).subscribe({
      next: () =>
        this.favoriteIds.update((set) => {
          const next = new Set(set);
          if (on) next.delete(id);
          else next.add(id);
          return next;
        }),
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
