import { Component, computed, inject, input, linkedSignal, model, output, signal } from '@angular/core';
import { Observable } from 'rxjs';
import { Api, Mark } from '../api';
import { errorText } from '../errors';
import { Share, SharePicker } from '../share-picker';
import { MarkCard } from './mark-card';

/** A new mark being written: its quote, and the page the quote is on. */
export interface Draft { quote: string; page: number }

const privately = (): Share => ({ visibility: 'private', sharedWith: [] });

/** «Пометки» beside the page: the new-mark form, and the marks of this page, mine or the others' of the document. */
@Component({
  selector: 'kdx-mark-panel',
  imports: [MarkCard, SharePicker],
  templateUrl: './mark-panel.html',
  styleUrl: './mark-panel.scss',
})
export class MarkPanel {
  private readonly api = inject(Api);

  readonly documentId = input.required<string>();
  readonly page = input.required<number>();
  /** All visible marks of the document. */
  readonly marks = input.required<Mark[]>();
  /** Ids of the marks of this page whose quote is not in its text. */
  readonly missing = input.required<ReadonlySet<string>>();
  /** A scan and an unread file have no text to select. */
  readonly selectable = input(true);
  readonly draft = model<Draft | null>(null);
  /** A mark was added, changed or deleted. */
  readonly changed = output();

  protected readonly tab = signal<'page' | 'mine' | 'others'>('page');
  protected readonly shown = computed(() => {
    const tab = this.tab();
    return this.marks().filter((m) => (tab === 'page' ? m.page === this.page() : m.mine === (tab === 'mine')));
  });

  /** The note and visibility of the new mark start empty and private with every new draft. */
  protected readonly note = linkedSignal({ source: this.draft, computation: () => '' });
  protected readonly share = linkedSignal<Draft | null, Share>({ source: this.draft, computation: privately });
  protected readonly problem = signal('');
  /** A request is on its way: a second press of «Сохранить пометку» would add the mark twice. */
  protected readonly busy = signal(false);

  protected add({ quote, page }: Draft): void {
    const note = this.note().trim();
    this.run(this.api.addMark({ documentId: this.documentId(), page, quote, ...(note ? { note } : {}), ...this.share() }), () =>
      this.close(),
    );
  }

  protected close(): void {
    this.draft.set(null);
  }

  private run(request: Observable<unknown>, done: () => void): void {
    if (this.busy()) return;
    this.problem.set('');
    this.busy.set(true);
    request.subscribe({
      next: () => {
        this.busy.set(false);
        done();
        this.changed.emit();
      },
      error: (e) => {
        this.busy.set(false);
        this.problem.set(errorText(e));
      },
    });
  }
}
