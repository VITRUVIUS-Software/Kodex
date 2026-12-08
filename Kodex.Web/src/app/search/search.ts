import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, distinctUntilChanged, map, of, switchMap, tap } from 'rxjs';
import { Api, Hit, ListedDocument, Pack, Section } from '../api';
import { errorText } from '../errors';
import { plural } from '../plural';
import { RecentDocuments } from '../recent';
import { Session } from '../session';
import { sectionName } from './sections';
import { groupHits, snippetParts } from './snippet';
import { ValidityTag } from '../validity';

/** Hits shown per card; the rest is one click away in the document. */
const PER_CARD = 2;
/** Where the address of the last search is kept, for «← К результатам поиска» of a document. */
export const LAST_SEARCH = 'kodex.search';
/** Hits asked for: the most the API gives. */
const LIMIT = 50;
const EXAMPLES = ['СП РК EN 1992-1-1', '2.04-01', 'защитный слой бетона', 'ширина эвакуационного выхода'];

@Component({
  selector: 'kdx-search',
  imports: [RouterLink, ValidityTag],
  templateUrl: './search.html',
  styleUrl: './search.scss',
})
export class Search {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);

  protected readonly recent = inject(RecentDocuments).list;
  protected readonly EXAMPLES = EXAMPLES;
  protected readonly sectionName = sectionName;

  protected readonly q = signal('');
  protected readonly pack = signal<string | null>(null);
  protected readonly section = signal<string | null>(null);

  /** Null while nothing was asked (empty box) or the request failed. */
  private readonly hits = signal<Hit[] | null>(null);
  protected readonly loading = signal(false);
  protected readonly problem = signal('');
  protected readonly packs = signal<Pack[]>([]);
  private readonly counted = signal<Section[]>([]);
  /** The largest first; a section with no name is the top of the library, which the API cannot be asked for. */
  protected readonly sections = computed(() =>
    this.counted().filter((s) => s.section).sort((a, b) => b.count - a.count).map((s) => ({ ...s, ...sectionName(s.section) })),
  );

  /** Nothing asked: the start page. A section without a query is its list of documents. */
  protected readonly home = computed(() => !this.q().trim() && !this.section());
  protected readonly listing = computed(() => !this.q().trim() && !!this.section());
  protected readonly documents = signal<ListedDocument[] | null>(null);
  protected readonly narrow = signal('');
  protected readonly listed = computed(() => {
    const words = this.narrow().toLowerCase().split(/\s+/).filter(Boolean);
    return (this.documents() ?? []).filter((d) => {
      const name = `${d.designation ?? ''} ${d.title}`.toLowerCase();
      return words.every((w) => name.includes(w));
    });
  });
  /** The hits have only some of the words: all of them together were nowhere. */
  protected readonly loose = signal(false);

  protected readonly onlyMarked = signal(false);
  protected readonly onlyFavorite = signal(false);
  protected readonly markedIds = signal(new Set<string>());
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
          this.loose.set(false);
          this.loading.set(false);
          if (!q) return of(null);
          this.loading.set(true);
          const options = { limit: LIMIT, pack: p.get('pack') ?? undefined, section: p.get('section') ?? undefined };
          return this.api.searchAny(q, options).pipe(
            map(({ hits, loose }) => {
              this.loose.set(loose);
              return hits;
            }),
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
        map((p) => ({ q: (p.get('q') ?? '').trim(), pack: p.get('pack') ?? undefined })),
        distinctUntilChanged((a, b) => a.q === b.q && a.pack === b.pack),
        switchMap((options) => this.api.sectionsAny(options).pipe(catchError(() => of([] as Section[])))),
        takeUntilDestroyed(),
      )
      .subscribe((sections) => this.counted.set(sections));

    params
      .pipe(
        map((p) => ((p.get('q') ?? '').trim() ? null : p.get('section'))),
        distinctUntilChanged(),
        tap(() => {
          this.documents.set(null);
          this.narrow.set('');
        }),
        switchMap((section) => {
          if (!section) return of(null);
          this.loading.set(true);
          return this.api.documents(section).pipe(
            catchError((e) => {
              this.problem.set(errorText(e));
              return of(null);
            }),
            tap(() => this.loading.set(false)),
          );
        }),
        takeUntilDestroyed(),
      )
      .subscribe((documents) => this.documents.set(documents));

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

  protected find(q: string): void {
    q = q.trim();
    if (q) void this.router.navigate(['/search'], { queryParams: { q } });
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
