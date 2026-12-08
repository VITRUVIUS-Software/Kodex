import { Component, DestroyRef, ElementRef, InjectionToken, ViewEncapsulation, effect, inject, input, output, untracked, viewChild } from '@angular/core';
import type { PDFDocumentLoadingTask, PDFDocumentProxy } from 'pdfjs-dist';
import type { PDFViewer } from 'pdfjs-dist/legacy/web/pdf_viewer.mjs';
import { Mark } from '../api';
import { Session } from '../session';
import { findIn } from './marks';

/** Loads pdf.js on first use (its legacy build: office browsers are often a few years old). A token, as jsdom cannot draw a PDF. */
export const PDFJS = new InjectionToken('pdf.js', {
  factory: () => async () => {
    const lib = await import('pdfjs-dist/legacy/build/pdf.mjs');
    // The viewer takes the library from the global object.
    (globalThis as { pdfjsLib?: unknown }).pdfjsLib = lib;
    const viewer = await import('pdfjs-dist/legacy/web/pdf_viewer.mjs');
    // The version keeps a worker cached before an upgrade from meeting a newer library.
    lib.GlobalWorkerOptions.workerSrc = `/pdfjs/pdf.worker.min.mjs?v=${lib.version}`;
    return { lib, viewer };
  },
});

/** Pages scrolled past quickly are not reported one by one. */
const REPORT_AFTER = 150;

const highlights = ['kdx-hit', 'kdx-mine', 'kdx-shared'] as const;

/** The pages of a PDF as they are, one under another, their text selectable; marks and found words are coloured over it. */
@Component({
  selector: 'kdx-pdf-view',
  template: `<div #box class="box" tabindex="0" aria-label="Страницы документа" (scroll)="scrolled.emit()"><div class="pdfViewer"></div></div>`,
  styleUrl: './pdf-view.scss',
  encapsulation: ViewEncapsulation.None,
})
export class PdfView {
  private readonly session = inject(Session);
  private readonly load = inject(PDFJS);
  private readonly box = viewChild.required<ElementRef<HTMLDivElement>>('box');

  readonly documentId = input.required<string>();
  readonly page = input.required<number>();
  readonly marks = input.required<Mark[]>();
  /** The words the search found, by page. */
  readonly words = input.required<ReadonlyMap<number, string[]>>();

  readonly pageChange = output<number>();
  readonly opened = output<number>();
  readonly progress = output<number>();
  readonly failed = output<unknown>();
  readonly scrolled = output();
  /** Ids of the marks whose quote is not on its page, for the pages drawn now. */
  readonly missing = output<ReadonlySet<string>>();

  private viewer: PDFViewer | null = null;
  private pdf: PDFDocumentProxy | null = null;
  private task: PDFDocumentLoadingTask | null = null;
  private turn = 0;
  private reported = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;
  /** The page a jump goes to: once its text is there, the first found word or mark on it is brought into view. */
  private target = 0;
  private readonly stop = new AbortController();

  constructor() {
    effect(() => {
      const id = this.documentId();
      const box = this.box().nativeElement;
      untracked(() => void this.open(id, box));
    });
    effect(() => {
      const page = this.page();
      // The page this view reported itself comes back through the address: the reader may have scrolled on since.
      if (page !== this.reported) untracked(() => this.show(page));
    });
    effect(() => {
      this.marks();
      this.words();
      this.paint();
    });
    inject(DestroyRef).onDestroy(() => {
      this.close();
      this.stop.abort();
      for (const name of highlights) globalThis.CSS?.highlights?.delete(name);
    });
  }

  /** Goes to a page, also when it is the one on screen. */
  show(page: number): void {
    if (!this.pdf || !this.viewer) return;
    this.reported = page;
    this.target = page;
    this.viewer.scrollPageIntoView({ pageNumber: Math.min(Math.max(1, page), this.pdf.numPages) });
    this.paint();
  }

  zoom(step: 1 | -1 | 0): void {
    if (!this.viewer) return;
    if (step > 0) this.viewer.increaseScale();
    else if (step < 0) this.viewer.decreaseScale();
    else this.viewer.currentScaleValue = 'page-width';
  }

  private async open(id: string, container: HTMLDivElement): Promise<void> {
    this.close();
    const turn = ++this.turn;
    try {
      const { lib, viewer } = await this.load();
      if (turn !== this.turn) return;
      this.viewer ??= this.build(viewer, container);
      const key = this.session.key();
      const task = lib.getDocument({
        url: `/api/norms/documents/${encodeURIComponent(id)}/file`,
        httpHeaders: key ? { Authorization: `Bearer ${key}` } : {},
        // Only the parts of the file the open pages need: a norm can be hundreds of megabytes on a slow share.
        disableAutoFetch: true,
        disableStream: true,
        standardFontDataUrl: '/pdfjs/standard_fonts/',
        cMapUrl: '/pdfjs/cmaps/',
        wasmUrl: '/pdfjs/wasm/',
      });
      this.task = task;
      task.onProgress = ({ loaded, total }: { loaded: number; total: number }) => {
        if (turn === this.turn && total > 0) this.progress.emit(Math.min(100, Math.round((loaded / total) * 100)));
      };
      const pdf = await task.promise;
      if (turn !== this.turn) return;
      this.pdf = pdf;
      this.viewer.setDocument(pdf);
      (this.viewer.linkService as { setDocument(d: unknown): void }).setDocument(pdf);
      this.opened.emit(pdf.numPages);
    } catch (e) {
      if (turn === this.turn) this.failed.emit(e);
    }
  }

  private build(web: typeof import('pdfjs-dist/legacy/web/pdf_viewer.mjs'), container: HTMLDivElement): PDFViewer {
    const eventBus = new web.EventBus();
    const linkService = new web.PDFLinkService({ eventBus, externalLinkTarget: web.LinkTarget.BLANK });
    const viewer = new web.PDFViewer({
      container,
      eventBus,
      linkService,
      // Links work, forms and editing do not: a norm is only read.
      annotationMode: 1,
      annotationEditorMode: -1,
      // Takes the viewer's window listeners away with this component; left out of the package's types.
      ...{ abortSignal: this.stop.signal },
    });
    linkService.setViewer(viewer);
    eventBus.on('pagesinit', () => {
      viewer.currentScaleValue = 'page-width';
      this.show(this.page());
    });
    eventBus.on('pagechanging', ({ pageNumber }: { pageNumber: number }) => {
      clearTimeout(this.timer);
      this.timer = setTimeout(() => {
        if (pageNumber === this.page()) return;
        this.reported = pageNumber;
        this.pageChange.emit(pageNumber);
      }, REPORT_AFTER);
    });
    eventBus.on('textlayerrendered', () => this.paint());
    // The column gets narrower or wider with the window: the page keeps filling it unless the reader zoomed.
    const resize = new ResizeObserver(() => {
      if (viewer.currentScaleValue === 'page-width') viewer.currentScaleValue = 'page-width';
    });
    resize.observe(container);
    this.stop.signal.addEventListener('abort', () => resize.disconnect());
    return viewer;
  }

  private close(): void {
    this.turn++;
    clearTimeout(this.timer);
    this.reported = 0;
    this.target = 0;
    if (this.pdf) this.viewer?.setDocument(null as never);
    this.pdf = null;
    void this.task?.destroy();
    this.task = null;
  }

  /** Colours ranges over the text of the drawn pages (CSS Custom Highlight API: the page's own elements stay untouched). */
  private paint(): void {
    if (!this.pdf || !globalThis.CSS?.highlights) return;
    const ranges: Record<(typeof highlights)[number], Range[]> = { 'kdx-hit': [], 'kdx-mine': [], 'kdx-shared': [] };
    const missing = new Set<string>();
    for (const layer of this.box().nativeElement.querySelectorAll<HTMLElement>('.page .textLayer')) {
      const n = Number(layer.closest<HTMLElement>('.page')!.dataset['pageNumber']);
      const nodes = textNodes(layer);
      if (!nodes.length) continue;
      const marks = this.marks().filter((m) => m.page === n);
      const found = findIn(nodes.map((t) => t.data).join('\n'), marks.map((m) => m.quote), this.words().get(n) ?? []);
      found.quotes.forEach((at, i) => {
        if (at) ranges[marks[i].mine ? 'kdx-mine' : 'kdx-shared'].push(rangeOf(nodes, at));
        else missing.add(marks[i].id);
      });
      const hits = found.words.map((at) => rangeOf(nodes, at));
      ranges['kdx-hit'].push(...hits);
      if (n === this.target) {
        this.target = 0;
        const first = hits[0] ?? (marks.length && found.quotes[0] ? rangeOf(nodes, found.quotes[0]) : null);
        if (first) this.reveal(first);
      }
    }
    for (const name of highlights) CSS.highlights.set(name, new Highlight(...ranges[name]));
    this.missing.emit(missing);
  }

  private reveal(range: Range): void {
    const box = this.box().nativeElement;
    const [at, view] = [range.getBoundingClientRect(), box.getBoundingClientRect()];
    if (at.top < view.top || at.bottom > view.bottom) box.scrollTop += at.top - view.top - view.height / 3;
  }
}

function textNodes(root: Node): Text[] {
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  const nodes: Text[] = [];
  while (walker.nextNode()) nodes.push(walker.currentNode as Text);
  return nodes;
}

/** A place in the text of the nodes joined by line ends, as a range in the document. */
function rangeOf(nodes: Text[], [start, end]: [number, number]): Range {
  const range = document.createRange();
  let from = 0;
  for (const node of nodes) {
    const to = from + node.length;
    if (start >= from && start < to) range.setStart(node, start - from);
    if (end > from && end <= to) {
      range.setEnd(node, end - from);
      break;
    }
    from = to + 1;
  }
  return range;
}
