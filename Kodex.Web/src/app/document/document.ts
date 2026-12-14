import { Component, ElementRef, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MenuItem } from 'primeng/api';
import { Dialog } from 'primeng/dialog';
import { Menu } from 'primeng/menu';
import { Observable, Subject, catchError, combineLatest, distinctUntilChanged, filter, map, of, shareReplay, startWith, switchMap, tap } from 'rxjs';
import { Api, Hit, Mark, NormDocument, Pack, Page, Validity } from '../api';
import { copyText } from '../clipboard';
import { codeText, errorText } from '../errors';
import { RecentDocuments } from '../recent';
import { LAST_SEARCH } from '../search/search';
import { nearHit, snippetParts } from '../search/snippet';
import { Session } from '../session';
import { Draft, MarkPanel } from './mark-panel';
import { markRanges, missingMarks } from './marks';
import { PdfView } from './pdf-view';

/** The longest quote a mark takes (docs/API.md). */
const QUOTE_MAX = 2000;

/** A selection inside one page's text; `page` is null when it runs over several: such a quote can be copied, not marked. */
interface Selected { quote: string; page: number | null; from: number; top: number; left: number }

/** The toolbar's size, to keep it inside the window. */
const TOOLS = { width: 420, height: 44 };

const formats: Record<NormDocument['format'], string> = {
  pdf: 'PDF', docx: 'DOCX', doc: 'DOC', html: 'HTML', zip: 'ZIP', rar: 'RAR', unknown: 'неизвестный',
};

@Component({
  selector: 'kdx-document',
  imports: [RouterLink, Menu, Dialog, MarkPanel, PdfView],
  templateUrl: './document.html',
  styleUrl: './document.scss',
  host: { '(document:mouseup)': 'pick()', '(document:keyup)': 'pick()', '(window:resize)': 'pick()' },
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
  /** A refusal of the last action; the next action or a page turn clears it. */
  protected readonly problem = signal('');
  /** A quiet word that the last action worked («Скопировано»). */
  protected readonly notice = signal('');
  protected readonly pageProblem = signal('');

  /** The administrator's «Статус действия» form; null while it is closed. */
  protected readonly editing = signal<{ validity: Validity; replacedBy: string; note: string } | null>(null);
  protected readonly validityProblem = signal('');
  protected readonly savingValidity = signal(false);
  protected readonly validityOptions: readonly { id: Validity; label: string }[] = [
    { id: 'in-force', label: 'Действует' },
    { id: 'replaced', label: 'Заменён' },
    { id: 'withdrawn', label: 'Отменён' },
  ];

  /** The selected quote and where its toolbar stands; null when nothing is selected in the page text. */
  protected readonly selection = signal<Selected | null>(null);
  /** A new mark with a note, being written in the panel; it keeps its page while the reader moves on. */
  protected readonly draft = signal<Draft | null>(null);
  protected readonly QUOTE_MAX = QUOTE_MAX;

  private readonly view = toSignal(inject(ActivatedRoute).queryParamMap.pipe(map((p) => p.get('view'))));
  /** Said on the card and over the text of a recognized scan. */
  protected readonly ocrNote = 'Текст распознан автоматически и может содержать ошибки. Сверяйтесь с оригиналом.';
  protected readonly viewable = computed(() => this.doc()?.format === 'pdf');
  /** The pages of the file are on screen, not its stored text: formulas, tables and drawings are only there. */
  protected readonly original = computed(() => this.viewable() && (this.view() !== 'text' || this.doc()?.status !== 'indexed'));
  /** The pages the open PDF has; 0 until it is open. */
  protected readonly filePages = signal(0);
  protected readonly fileProgress = signal(0);
  protected readonly fileProblem = signal('');
  /** The pages to turn: a scan has no stored ones, only the file knows. */
  protected readonly pages = computed(() => this.doc()?.pageCount || this.filePages());
  private readonly missingInFile = signal<ReadonlySet<string>>(new Set());
  /** The words the search matched, by page: the same ones are coloured on the page. */
  protected readonly foundWords = computed(() => {
    const words = new Map<number, string[]>();
    for (const h of this.found() ?? []) {
      const hit = snippetParts(h.snippet).filter((p) => p.hit).map((p) => p.text.trim()).filter(Boolean);
      words.set(h.page, [...new Set([...(words.get(h.page) ?? []), ...hit])]);
    }
    return words;
  });

  private readonly pdfView = viewChild(PdfView);
  private readonly textBox = viewChild<ElementRef<HTMLElement>>('text');
  private readonly reload = new Subject<void>();

  protected readonly nearHit = nearHit;
  protected readonly format = computed(() => {
    const d = this.doc();
    if (!d) return '';
    return formats[d.format] + (d.status === 'scan' ? ', скан' : '');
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
  protected readonly missing = computed(() =>
    this.original() ? this.missingInFile() : new Set(missingMarks(this.page()?.text ?? '', this.pageMarks()).map((m) => m.id)),
  );

  constructor() {
    const recent = inject(RecentDocuments);
    effect(() => {
      const d = this.doc();
      const page = this.n();
      if (d) untracked(() => recent.add({ id: d.id, designation: d.designation, title: d.title, page }));
    });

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
        this.draft.set(null);
        this.filePages.set(0);
        this.fileProgress.set(0);
        this.fileProblem.set('');
        this.missingInFile.set(new Set());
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

    // The stored text of a page is asked for only when it is what is shown.
    combineLatest([loaded$, n$, query.pipe(map((p) => p.get('view') === 'text'), distinctUntilChanged())])
      .pipe(
        filter(([l]) => current(l.id)),
        // Never ask for a page the document does not have; the address is put right above.
        map(([{ d }, n, text]) => [d, d?.status === 'indexed' && d.pageCount ? Math.min(n, d.pageCount) : n, text] as const),
        distinctUntilChanged((a, b) => a[0] === b[0] && a[1] === b[1] && a[2] === b[2]),
        tap(([, n]) => {
          this.n.set(n);
          // The old text goes at once: while the new page loads nothing of the old one can be selected and marked under the new number.
          this.page.set(null);
          this.pageProblem.set('');
          if (!this.original()) this.selection.set(null);
        }),
        // A scan or an unsupported file has no pages to ask for.
        switchMap(([d, n, text]) =>
          d?.status !== 'indexed' || (d.format === 'pdf' && !text)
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
        switchMap(([id, q]) => (q ? this.api.searchAny(q, { limit: 50, document: id }).pipe(map(({ hits }) => hits.sort((a, b) => a.page - b.page)), catchError(() => of([]))) : of(null))),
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
    n = Math.min(Math.max(1, this.pages()), Math.max(1, Math.trunc(n) || 1));
    if (box) box.value = String(n);
    // A place found on the page that is on screen already is still scrolled to.
    if (n === this.n()) this.pdfView()?.show(n);
    void this.router.navigate([], { queryParams: { page: n }, queryParamsHandling: 'merge' });
  }

  /** The reader scrolled to another page: the address follows, without a step in the history for each. */
  protected scrolledTo(n: number): void {
    void this.router.navigate([], { queryParams: { page: n }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected zoom(step: 1 | -1 | 0): void {
    this.pdfView()?.zoom(step);
  }

  protected show(view: 'text' | 'original'): void {
    this.unselect();
    this.fileProblem.set('');
    void this.router.navigate([], { queryParams: { view: view === 'text' ? view : null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected fileFailed(e: unknown): void {
    const status = (e as { status?: number } | null)?.status;
    // pdf.js asks for the file itself, past the interceptor: an ordinary request lets it handle a key that stopped working.
    if (status === 401 || status === 403) this.api.document(this.doc()!.id).subscribe({ error: () => undefined });
    this.fileProblem.set(status === 404 ? codeText('file-missing')! : 'Не удалось открыть файл. Скачайте его или попробуйте ещё раз.');
  }

  protected fileMissing(ids: ReadonlySet<string>): void {
    this.missingInFile.set(ids);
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

  /** Takes the quote from a selection inside a page's text; any other selection hides the toolbar. */
  protected pick(): void {
    const s = window.getSelection();
    const start = s && !s.isCollapsed ? this.pageAt(s.anchorNode) : null;
    const end = start && this.pageAt(s!.focusNode);
    // One line: the line ends of a PDF are where its paper ended, and a quote goes into a letter.
    const quote = end ? s!.toString().replace(/\s+/g, ' ').trim() : '';
    if (!start || !end || !quote) {
      if (this.selection()) this.selection.set(null);
      return;
    }
    // Under the selection, inside the window (a whole selected page ends below it); jsdom has no layout, hence the guard.
    const rect = s!.getRangeAt(0).getBoundingClientRect?.();
    const top = rect ? Math.max(0, Math.min(rect.bottom + 8, window.innerHeight - TOOLS.height - 8)) : 0;
    const left = rect ? Math.max(8, Math.min(rect.left, window.innerWidth - TOOLS.width - 8)) : 0;
    this.selection.set({ quote, page: start === end ? start : null, from: Math.min(start, end), top, left });
  }

  /** The page whose text holds the node: a page of the PDF, or the one stored page on screen. */
  private pageAt(node: Node | null): number | null {
    const at = node instanceof Element ? node : (node?.parentElement ?? null);
    if (this.textBox()?.nativeElement.contains(at)) return this.page()?.page ?? null;
    return Number(at?.closest('kdx-pdf-view .textLayer')?.closest<HTMLElement>('.page')?.dataset['pageNumber']) || null;
  }

  protected mark(sel: Selected): void {
    const d = this.doc();
    if (!d || !sel.page) return;
    this.act(this.api.addMark({ documentId: d.id, page: sel.page, quote: sel.quote, visibility: 'private' }), () => {
      this.unselect();
      this.reload.next();
      this.notice.set('Пометка сохранена');
    });
  }

  protected withNote(sel: Selected): void {
    if (sel.page) this.draft.set({ quote: sel.quote, page: sel.page });
    this.unselect();
  }

  protected async copy(sel: Selected): Promise<void> {
    const d = this.doc();
    this.say('');
    if (await copyText(`«${sel.quote}» (${d?.designation ?? d?.title}, стр. ${sel.from})`)) {
      this.unselect();
      this.notice.set('Скопировано');
    } else this.problem.set('Не удалось скопировать — выделите и скопируйте вручную');
  }

  protected openValidity(): void {
    const d = this.doc();
    if (!d) return;
    this.validityProblem.set('');
    this.editing.set({ validity: d.validity, replacedBy: d.replacedBy ?? '', note: d.validityNote ?? '' });
  }

  protected patchValidity(change: Partial<{ validity: Validity; replacedBy: string; note: string }>): void {
    const e = this.editing();
    if (e) this.editing.set({ ...e, ...change });
  }

  protected saveValidity(): void {
    const d = this.doc();
    const e = this.editing();
    if (!d || !e || this.savingValidity()) return;
    this.savingValidity.set(true);
    this.api.setValidity(d.id, { validity: e.validity, replacedBy: e.replacedBy, note: e.note }).subscribe({
      next: (card) => {
        this.savingValidity.set(false);
        this.doc.set(card);
        this.editing.set(null);
      },
      error: (err) => {
        this.savingValidity.set(false);
        this.validityProblem.set(errorText(err));
      },
    });
  }

  protected date(iso: string): string {
    return new Date(iso).toLocaleDateString('ru-RU');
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
