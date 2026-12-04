import { Component, computed, inject, input, linkedSignal, model, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ConfirmPopup } from 'primeng/confirmpopup';
import { Observable } from 'rxjs';
import { Api, Mark, Visibility } from '../api';
import { errorText } from '../errors';
import { Share, SharePicker } from '../share-picker';

const visibilities: Record<Visibility, { label: string; icon: string }> = {
  private: { label: 'Только я', icon: 'pi-lock' },
  organization: { label: 'Организация', icon: 'pi-building' },
  people: { label: 'Конкретные люди', icon: 'pi-users' },
  everyone: { label: 'Для всех', icon: 'pi-globe' },
};

const day = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short' });
const privately = (): Share => ({ visibility: 'private', sharedWith: [] });

/** «Пометки» beside the page: the new-mark form, and the marks of this page, mine or the others' of the document. */
@Component({
  selector: 'kdx-mark-panel',
  imports: [RouterLink, ConfirmPopup, SharePicker],
  providers: [ConfirmationService],
  templateUrl: './mark-panel.html',
  styleUrl: './mark-panel.scss',
})
export class MarkPanel {
  private readonly api = inject(Api);
  private readonly confirmation = inject(ConfirmationService);

  readonly documentId = input.required<string>();
  readonly page = input.required<number>();
  /** All visible marks of the document. */
  readonly marks = input.required<Mark[]>();
  /** Ids of the marks of this page whose quote is not in its text. */
  readonly missing = input.required<ReadonlySet<string>>();
  /** The quote of a new mark being written; null when there is none. */
  readonly draft = model<string | null>(null);
  /** A mark was added, changed or deleted. */
  readonly changed = output();

  protected readonly tab = signal<'page' | 'mine' | 'others'>('page');
  protected readonly shown = computed(() => {
    const tab = this.tab();
    return this.marks().filter((m) => (tab === 'page' ? m.page === this.page() : m.mine === (tab === 'mine')));
  });

  /** The note and visibility of the new mark start empty and private with every new draft. */
  protected readonly note = linkedSignal({ source: this.draft, computation: () => '' });
  protected readonly share = linkedSignal<string | null, Share>({ source: this.draft, computation: privately });
  /** The id of the mark whose note and visibility are being changed, and their new values. */
  protected readonly editing = signal<string | null>(null);
  protected readonly editNote = signal('');
  protected readonly editShare = signal<Share>(privately());
  protected readonly problem = signal('');
  protected readonly visibilities = visibilities;

  protected date(iso: string): string {
    return day.format(new Date(iso)).replace('.', '');
  }

  protected add(quote: string): void {
    const note = this.note().trim();
    this.run(this.api.addMark({ documentId: this.documentId(), page: this.page(), quote, ...(note ? { note } : {}), ...this.share() }), () =>
      this.close(),
    );
  }

  protected close(): void {
    this.draft.set(null);
  }

  protected edit(m: Mark): void {
    this.editing.set(m.id);
    this.editNote.set(m.note ?? '');
    this.editShare.set({ visibility: m.visibility, sharedWith: m.sharedWith });
  }

  protected save(m: Mark): void {
    this.run(this.api.changeMark(m.id, { note: this.editNote().trim(), ...this.editShare() }), () => this.editing.set(null));
  }

  protected remove(m: Mark, event: Event): void {
    this.confirmation.confirm({
      target: event.currentTarget as EventTarget,
      message: 'Удалить пометку?',
      acceptLabel: 'Удалить',
      rejectLabel: 'Отмена',
      rejectButtonProps: { outlined: true },
      accept: () => this.run(this.api.deleteMark(m.id), () => undefined),
    });
  }

  private run(request: Observable<unknown>, done: () => void): void {
    this.problem.set('');
    request.subscribe({
      next: () => {
        done();
        this.changed.emit();
      },
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
