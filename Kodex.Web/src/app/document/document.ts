import { Component, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MenuItem } from 'primeng/api';
import { Menu } from 'primeng/menu';
import { Subject, catchError, combineLatest, distinctUntilChanged, map, of, shareReplay, startWith, switchMap, tap } from 'rxjs';
import { Api, Hit, Mark, NormDocument, Pack, Page } from '../api';
import { errorText } from '../errors';
import { LAST_SEARCH } from '../search/search';
import { snippetParts } from '../search/snippet';
import { Session } from '../session';
import { MarkPanel } from './mark-panel';
import { markRanges, missingMarks } from './marks';

/** The longest quote a mark takes (docs/API.md). */
const QUOTE_MAX = 2000;

const formats: Record<NormDocument['format'], string> = {
  pdf: 'PDF', docx: 'DOCX', doc: 'DOC', html: 'HTML', zip: 'ZIP', rar: 'RAR', unknown: 'неизвестный',
};

@Component({
  selector: 'kdx-document',
  imports: [RouterLink, Menu, MarkPanel],
  templateUrl: './document.html',
  styleUrl: './document.scss',
  host: { '(document:mouseup)': 'pick()', '(document:keyup)': 'pick()' },
})
export class DocumentPage {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);

  protected readonly back = this.router.parseUrl(sessionStorage.getItem(LAST_SEARCH) ?? '/search');
  protected readonly doc = signal<NormDocument | null>(null);
  /** The page number of the address. */
  protected readonly n = signal(1);
  protected readonly page = signal<Page | null>(null);
  protected readonly marks = signal<Mark[]>([]);
  protected readonly packs = signal<Pack[]>([]);
  protected readonly favorite = signal(false);
  protected readonly find = signal('');
  /** Null while nothing is asked inside the document. */
  protected readonly found = signal<Hit[] | null>(null);
  protected readonly problem = signal('');
  protected readonly pageProblem = signal('');

  /** The selected quote and where its toolbar stands; null when nothing is selected in the page text. */
  protected readonly selection = signal<{ quote: string; top: number; left: number } | null>(null);
  /** The quote of a new mark with a note, being written in the panel. */
  protected readonly draft = signal<string | null>(null);
  protected readonly QUOTE_MAX = QUOTE_MAX;

  private readonly textBox = viewChild<ElementRef<HTMLElement>>('text');
  private readonly reload = new Subject<void>();

  protected readonly snippetParts = snippetParts;
  protected readonly format = computed(() => {
    const d = this.doc();
    if (!d) return '';
    return formats[d.format] + (d.status === 'scan' ? ', скан' : d.format === 'pdf' && d.status === 'indexed' ? ', текстовый слой' : '');
  });
  protected readonly sourceHost = computed(() => {
    const url = this.doc()?.sourceUrl;
    try {
      return url ? new URL(url).host : null;
    } catch {
      return url ?? null;
    }
  });
  protected readonly holding = computed(() => this.packs().filter((p) => this.holds(p)));
  /** The packs this person can change: their own, and for an administrator those for everyone. */
  protected readonly packMenu = computed<MenuItem[]>(() => {
    const admin = this.session.me()?.admin ?? false;
    const items = this.packs()
      .filter((p) => p.mine || (admin && p.visibility === 'everyone'))
      .map((p) => {
        const has = this.holds(p);
        return { label: p.name, icon: has ? 'pi pi-check' : 'pi pi-fw', command: () => this.togglePack(p, has) };
      });
    return items.length ? items : [{ label: 'Нет паков, которые вы можете менять', disabled: true }];
  });

  /** Marks of the page on screen. */
  private readonly pageMarks = computed(() => this.marks().filter((m) => m.page === this.page()?.page));
  /** A part is highlighted as mine when any of its marks is mine. */
  protected readonly segments = computed(() =>
    markRanges(this.page()?.text ?? '', this.pageMarks()).map((s) => ({ ...s, mine: s.marks.some((m) => m.mine) })),
  );
  protected readonly missing = computed(() => new Set(missingMarks(this.page()?.text ?? '', this.pageMarks()).map((m) => m.id)));

  constructor() {
    const route = inject(ActivatedRoute);
    const id$ = route.paramMap.pipe(map((p) => p.get('id') ?? ''), distinctUntilChanged());
    const query = route.queryParamMap;
    const n$ = query.pipe(map((p) => Math.max(1, Number.parseInt(p.get('page') ?? '', 10) || 1)), distinctUntilChanged());

    const doc$ = id$.pipe(
      tap(() => this.problem.set('')),
      switchMap((id) =>
        this.api.document(id).pipe(
          catchError((e) => {
            this.problem.set(errorText(e));
            return of(null);
          }),
        ),
      ),
      shareReplay({ bufferSize: 1, refCount: true }),
    );
    doc$.pipe(takeUntilDestroyed()).subscribe((d) => this.doc.set(d));

    combineLatest([doc$, n$])
      .pipe(
        tap(([, n]) => {
          this.n.set(n);
          this.pageProblem.set('');
          this.selection.set(null);
          // A quote belongs to its page: a half-written mark does not move with the reader.
          this.draft.set(null);
        }),
        // A scan or an unsupported file has no pages to ask for.
        switchMap(([d, n]) =>
          d?.status !== 'indexed'
            ? of(null)
            : this.api.page(d.id, n).pipe(
                catchError((e) => {
                  this.pageProblem.set(errorText(e));
                  return of(null);
                }),
              ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((p) => this.page.set(p));

    combineLatest([id$, query.pipe(map((p) => (p.get('q') ?? '').trim()), distinctUntilChanged())])
      .pipe(
        tap(([, q]) => this.find.set(q)),
        switchMap(([id, q]) => (q ? this.api.search(q, { limit: 50, document: id }).pipe(catchError(() => of([]))) : of(null))),
        takeUntilDestroyed(),
      )
      .subscribe((hits) => this.found.set(hits));

    this.loadPacks();
    if (this.session.signedIn()) {
      combineLatest([id$, this.reload.pipe(startWith(undefined))])
        .pipe(
          switchMap(([id]) => this.api.marks(id).pipe(catchError(() => of([] as Mark[])))),
          takeUntilDestroyed(),
        )
        .subscribe((m) => this.marks.set(m));
      id$
        .pipe(
          switchMap((id) => this.api.favorites().pipe(map((f) => f.some((x) => x.documentId === id)), catchError(() => of(false)))),
          takeUntilDestroyed(),
        )
        .subscribe((on) => this.favorite.set(on));
    }
  }

  protected go(n: number, box?: HTMLInputElement): void {
    const last = Math.max(1, this.doc()?.pageCount ?? 1);
    n = Math.min(last, Math.max(1, Math.trunc(n) || 1));
    if (box) box.value = String(n);
    void this.router.navigate([], { queryParams: { page: n }, queryParamsHandling: 'merge' });
  }

  protected search(q: string): void {
    void this.router.navigate([], { queryParams: { q: q.trim() || null }, queryParamsHandling: 'merge' });
  }

  protected download(): void {
    const d = this.doc();
    if (d) this.api.downloadFile(d.id).catch((e) => this.problem.set(errorText(e)));
  }

  protected toggleFavorite(): void {
    const d = this.doc();
    if (!d) return;
    const on = this.favorite();
    (on ? this.api.removeFavorite(d.id) : this.api.addFavorite(d.id)).subscribe({
      next: () => this.favorite.set(!on),
      error: (e) => this.problem.set(errorText(e)),
    });
  }

  /** Takes the quote from a selection inside the page text; any other selection hides the toolbar. */
  protected pick(): void {
    const box = this.textBox()?.nativeElement;
    const s = window.getSelection();
    const inside = box && s && !s.isCollapsed && box.contains(s.anchorNode) && box.contains(s.focusNode);
    const quote = inside && this.session.signedIn() ? s.toString().trim() : '';
    if (!quote) {
      this.selection.set(null);
      return;
    }
    // Under the selection, within the sheet; jsdom has no layout, hence the guard.
    const rect = s!.getRangeAt(0).getBoundingClientRect?.();
    const sheet = box!.parentElement!.getBoundingClientRect();
    this.selection.set({ quote, top: rect ? rect.bottom - sheet.top + 8 : 0, left: rect ? Math.max(0, rect.left - sheet.left) : 0 });
  }

  protected mark(quote: string): void {
    const p = this.page();
    if (!p) return;
    this.api.addMark({ documentId: p.documentId, page: p.page, quote, visibility: 'private' }).subscribe({
      next: () => {
        this.unselect();
        this.reload.next();
      },
      error: (e) => this.problem.set(errorText(e)),
    });
  }

  protected withNote(quote: string): void {
    this.draft.set(quote);
    this.unselect();
  }

  protected copy(quote: string): void {
    const d = this.doc();
    const text = `«${quote}» (${d?.designation ?? d?.title}, стр. ${this.page()?.page})`;
    navigator.clipboard.writeText(text).then(
      () => this.unselect(),
      () => this.problem.set('Не получилось скопировать: браузер не дал доступ к буферу обмена.'),
    );
  }

  protected changed(): void {
    this.reload.next();
  }

  private unselect(): void {
    window.getSelection()?.removeAllRanges();
    this.selection.set(null);
  }

  private holds(p: Pack): boolean {
    return p.documents.some((d) => d.id === this.doc()?.id);
  }

  private loadPacks(): void {
    this.api.packs().subscribe({ next: (p) => this.packs.set(p), error: () => undefined });
  }

  private togglePack(p: Pack, has: boolean): void {
    const id = this.doc()!.id;
    (has ? this.api.removeFromPack(p.id, id) : this.api.addToPack(p.id, id)).subscribe({
      next: () => this.loadPacks(),
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
