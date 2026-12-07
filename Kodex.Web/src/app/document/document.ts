import { Component, DestroyRef, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { DomSanitizer } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MenuItem } from 'primeng/api';
import { Menu } from 'primeng/menu';
import { EMPTY, Observable, Subject, catchError, combineLatest, distinctUntilChanged, exhaustMap, filter, map, of, shareReplay, startWith, switchMap, tap } from 'rxjs';
import { Api, Hit, Mark, NormDocument, Pack, Page } from '../api';
import { copyText } from '../clipboard';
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
  private readonly sanitizer = inject(DomSanitizer);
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
  /** A refusal of the last action; the next action or a page turn clears it. */
  protected readonly problem = signal('');
  /** A quiet word that the last action worked («Скопировано»). */
  protected readonly notice = signal('');
  protected readonly pageProblem = signal('');

  /** The selected quote and where its toolbar stands; null when nothing is selected in the page text. */
  protected readonly selection = signal<{ quote: string; top: number; left: number } | null>(null);
  /** The quote of a new mark with a note, being written in the panel. */
  protected readonly draft = signal<string | null>(null);
  protected readonly QUOTE_MAX = QUOTE_MAX;

  private readonly view = toSignal(inject(ActivatedRoute).queryParamMap.pipe(map((p) => p.get('view'))));
  /** The browser can show the file itself: a PDF, and the browser has a viewer (phones often have none). */
  protected readonly viewable = computed(() => this.doc()?.format === 'pdf' && navigator.pdfViewerEnabled !== false);
  /** The file is on screen, not its text. A scan has no text, so it is always the file. */
  protected readonly original = computed(() => this.viewable() && (this.view() === 'original' || this.doc()?.status === 'scan'));
  /** The blob URL of the file; kept until the next document, so going between text and original loads it once. */
  private readonly file = signal<string | null>(null);
  protected readonly fileProblem = signal('');
  /** Opened without the viewer's thumbnails, to the width of the column. One frame per page: a new frame opens at its page and, unlike a changed `src`, leaves the browser's history alone. */
  protected readonly frames = computed(() => {
    const file = this.file();
    return file ? [{ n: this.n(), src: this.sanitizer.bypassSecurityTrustResourceUrl(`${file}#page=${this.n()}&navpanes=0&pagemode=none&view=FitH`) }] : [];
  });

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
    const n$ = query.pipe(
      map((p) => Math.max(1, Number.parseInt(p.get('page') ?? '', 10) || 1)),
      distinctUntilChanged(),
      tap(() => this.say('')),
    );

    const loaded$ = id$.pipe(
      tap(() => {
        // Nothing of the previous document stays on screen while the next one loads.
        this.problem.set('');
        this.doc.set(null);
        this.page.set(null);
      }),
      switchMap((id) =>
        this.api.document(id).pipe(
          catchError((e) => {
            this.problem.set(errorText(e));
            return of(null);
          }),
          map((d) => ({ id, d })),
        ),
      ),
      shareReplay({ bufferSize: 1, refCount: true }),
    );
    loaded$.pipe(takeUntilDestroyed()).subscribe(({ d }) => this.doc.set(d));

    const shown$ = toObservable(computed(() => (this.original() ? this.doc()!.id : null)));
    loaded$
      .pipe(
        tap(() => this.dropFile()),
        // Asked for once the original is opened; opening it again after a failure tries again.
        switchMap(({ id }) =>
          shown$.pipe(
            filter((shown) => shown === id && !this.file()),
            tap(() => this.fileProblem.set('')),
            exhaustMap(() =>
              this.api.file(id).pipe(
                catchError((e) => {
                  this.fileProblem.set(errorText(e));
                  return EMPTY;
                }),
              ),
            ),
          ),
        ),
        takeUntilDestroyed(),
      )
      // Always as a PDF: a blob of this origin shown as HTML could run scripts with the reader's key.
      .subscribe((blob) => this.file.set(URL.createObjectURL(new Blob([blob], { type: 'application/pdf' }))));
    inject(DestroyRef).onDestroy(() => this.dropFile());

    // The query of a new address arrives before its id: until its document is loaded, the one held is the previous document's.
    const current = (id: string) => id === route.snapshot.paramMap.get('id');

    // A page outside 1…pageCount (or not a number) is put right in the address, in place, so back does not return to it.
    combineLatest([loaded$, query.pipe(map((p) => p.get('page')), distinctUntilChanged())])
      .pipe(filter(([l]) => current(l.id)), takeUntilDestroyed())
      .subscribe(([{ d }, raw]) => {
        if (raw === null || d?.status !== 'indexed' || !d.pageCount) return;
        const page = Math.min(d.pageCount, Math.max(1, Number.parseInt(raw, 10) || 1));
        if (String(page) !== raw) void this.router.navigate([], { queryParams: { page }, queryParamsHandling: 'merge', replaceUrl: true });
      });

    combineLatest([loaded$, n$])
      .pipe(
        filter(([l]) => current(l.id)),
        // Never ask for a page the document does not have; the address is put right above.
        map(([{ d }, n]) => [d, d?.status === 'indexed' && d.pageCount ? Math.min(n, d.pageCount) : n] as const),
        distinctUntilChanged((a, b) => a[0] === b[0] && a[1] === b[1]),
        tap(([, n]) => {
          this.n.set(n);
          // The old text goes at once: while the new page loads nothing of the old one can be selected and marked under the new number.
          this.page.set(null);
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

  protected show(view: 'text' | 'original'): void {
    this.unselect();
    void this.router.navigate([], { queryParams: { view: view === 'original' ? view : null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected search(q: string): void {
    void this.router.navigate([], { queryParams: { q: q.trim() || null }, queryParamsHandling: 'merge' });
  }

  protected download(): void {
    const d = this.doc();
    if (!d) return;
    this.say('');
    this.api.downloadFile(d.id).catch((e) => this.problem.set(errorText(e)));
  }

  protected toggleFavorite(): void {
    const d = this.doc();
    if (!d) return;
    const on = this.favorite();
    this.act(on ? this.api.removeFavorite(d.id) : this.api.addFavorite(d.id), () => this.favorite.set(!on));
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
    this.act(this.api.addMark({ documentId: p.documentId, page: p.page, quote, visibility: 'private' }), () => {
      this.unselect();
      this.reload.next();
    });
  }

  protected withNote(quote: string): void {
    this.draft.set(quote);
    this.unselect();
  }

  protected async copy(quote: string): Promise<void> {
    const d = this.doc();
    this.say('');
    if (await copyText(`«${quote}» (${d?.designation ?? d?.title}, стр. ${this.page()?.page})`)) {
      this.unselect();
      this.notice.set('Скопировано');
    } else this.problem.set('Не удалось скопировать — выделите и скопируйте вручную');
  }

  protected changed(): void {
    this.reload.next();
  }

  /** Clears the word of the last action and runs the next one; a refusal is shown in its place. */
  private act(request: Observable<unknown>, done: () => void): void {
    this.say('');
    request.subscribe({ next: done, error: (e) => this.problem.set(errorText(e)) });
  }

  private say(notice: string): void {
    this.problem.set('');
    this.notice.set(notice);
  }

  private dropFile(): void {
    const file = this.file();
    if (file) URL.revokeObjectURL(file);
    this.file.set(null);
    this.fileProblem.set('');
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
    this.act(has ? this.api.removeFromPack(p.id, id) : this.api.addToPack(p.id, id), () => this.loadPacks());
  }
}
