import { Component, computed, inject, input, output, signal } from '@angular/core';
import { Dialog } from 'primeng/dialog';
import { Api, Pack } from '../api';
import { errorText } from '../errors';
import { HitGroup, groupHits, snippetParts } from '../search/snippet';

/** Hits asked for: one row per document, so a few more than the rows wanted. */
const LIMIT = 20;

/** «Добавить документ»: search the library, one row per document, «Добавить» puts it into the pack. */
@Component({
  selector: 'kdx-add-document',
  imports: [Dialog],
  template: `
    <p-dialog header="Добавить документ" [visible]="true" (visibleChange)="$event || closed.emit()" [modal]="true" [draggable]="false" appendTo="body" [style]="{ width: '42rem' }">
      <form class="search" role="search" (submit)="$event.preventDefault(); search()">
        <input type="search" aria-label="Что искать" placeholder="Обозначение или слова" maxlength="200" [value]="q()" (input)="q.set($any($event.target).value)" />
        <button type="submit" class="primary">Найти</button>
      </form>
      @if (problem()) {
        <p class="bad" role="alert">{{ problem() }}</p>
      }
      @if (groups(); as found) {
        <ul class="found">
          @for (g of found; track g.documentId) {
            <li>
              <div class="what">
                <span class="mono">{{ g.designation }}</span>
                <b class="title">{{ g.title }}</b>
                <span class="snippet">стр. {{ g.hits[0].page }} · <!-- one line: whitespace around an interpolation would show as spaces in the norm's text -->
                  @for (part of snippetParts(g.hits[0].snippet); track $index) {@if (part.hit) {<b>{{ part.text }}</b>} @else {{{ part.text }}}}
                </span>
              </div>
              @if (inPack().has(g.documentId)) {
                <span class="in">в паке</span>
              } @else {
                <button type="button" (click)="add(g)">Добавить</button>
              }
            </li>
          } @empty {
            <li class="none">Ничего не нашлось. Попробуйте обозначение без года или другие слова.</li>
          }
        </ul>
      }
    </p-dialog>
  `,
  styles: `
    .search { display: flex; gap: 8px; margin-bottom: 12px; }
    input { flex: 1; min-width: 0; padding: 8px 10px; border: 1px solid var(--kdx-line); font: inherit; }
    button { padding: 6px 12px; border: 1px solid var(--kdx-ink); background: var(--kdx-surface); font: inherit; cursor: pointer; }
    .primary { border-color: var(--kdx-accent); background: var(--kdx-accent); color: #fff; }
    .found { max-height: 50vh; overflow-y: auto; margin: 0; padding: 0; list-style: none; border: 1px solid var(--kdx-line); }
    li { display: flex; align-items: center; gap: 12px; padding: 10px 12px; border-bottom: 1px solid var(--kdx-line-subtle); &:last-child { border-bottom: 0; } }
    .what { display: flex; flex-direction: column; flex: 1; min-width: 0; font-size: 14px; }
    .mono { font-size: 13px; }
    .snippet { color: var(--kdx-muted); font-size: 13px; b { color: var(--kdx-ink); } }
    .in { color: var(--kdx-muted); font-size: 13px; }
    .none { color: var(--kdx-muted); }
    .bad { color: var(--kdx-overdue); }
  `,
})
export class AddDocument {
  private readonly api = inject(Api);

  readonly pack = input.required<Pack>();
  /** The dialog was closed. */
  readonly closed = output();
  /** A document went into the pack. */
  readonly added = output();

  protected readonly q = signal('');
  /** Null until something was searched. */
  protected readonly groups = signal<HitGroup[] | null>(null);
  protected readonly problem = signal('');
  protected readonly inPack = computed(() => new Set(this.pack().documents.map((d) => d.id)));
  /** Parts are rendered by interpolation only: nothing of a norm reaches innerHTML. */
  protected readonly snippetParts = snippetParts;

  protected search(): void {
    const q = this.q().trim();
    if (!q) return;
    this.problem.set('');
    this.api.search(q, { limit: LIMIT }).subscribe({
      next: (hits) => this.groups.set(groupHits(hits)),
      error: (e) => this.problem.set(errorText(e)),
    });
  }

  protected add(g: HitGroup): void {
    this.problem.set('');
    this.api.addToPack(this.pack().id, g.documentId).subscribe({
      next: () => this.added.emit(),
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
