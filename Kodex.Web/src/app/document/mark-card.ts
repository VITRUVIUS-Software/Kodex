import { Component, inject, input, output, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ConfirmPopup } from 'primeng/confirmpopup';
import { Api, Mark, Visibility } from '../api';
import { errorText } from '../errors';
import { Session } from '../session';
import { Share, SharePicker } from '../share-picker';

const visibilities: Record<Visibility, { label: string; icon: string }> = {
  private: { label: 'Только я', icon: 'pi-lock' },
  organization: { label: 'Организация', icon: 'pi-building' },
  people: { label: 'Конкретные люди', icon: 'pi-users' },
  everyone: { label: 'Для всех', icon: 'pi-globe' },
};

const day = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short' });

/**
 * One mark: quote, note, who sees it; the owner changes the note and visibility in place and deletes it.
 * Beside the page being read (`page` set) it links to other pages of the document; elsewhere (`page` null)
 * it names its document and links there.
 */
@Component({
  selector: 'kdx-mark-card',
  imports: [RouterLink, ConfirmPopup, SharePicker],
  providers: [ConfirmationService],
  templateUrl: './mark-card.html',
  styleUrl: './mark-card.scss',
})
export class MarkCard {
  private readonly api = inject(Api);
  private readonly confirmation = inject(ConfirmationService);
  private readonly router = inject(Router);
  protected readonly session = inject(Session);

  readonly mark = input.required<Mark>();
  /** The page being read; null when the card stands outside a document page. */
  readonly page = input<number | null>(null);
  /** The quote is not on the page any more. */
  readonly missing = input(false);
  /** The mark was changed or deleted. */
  readonly changed = output();

  protected readonly editing = signal(false);
  protected readonly note = signal('');
  protected readonly share = signal<Share>({ visibility: 'private', sharedWith: [] });
  protected readonly problem = signal('');
  /** A request is on its way: a second press of «Сохранить» (or a delete) would send it twice. */
  protected readonly busy = signal(false);
  protected readonly visibilities = visibilities;

  protected date(iso: string): string {
    return day.format(new Date(iso)).replace('.', '');
  }

  /** The card of another page of the document being read turns to its page when it is clicked. */
  protected jumps(): boolean {
    const page = this.page();
    return page !== null && page !== this.mark().page && !this.editing();
  }

  /** A click on the card itself jumps; the links, buttons and form inside keep their own action, and so does selecting its text. */
  protected jump(event: Event): void {
    if (!this.jumps() || (event.target as Element).closest('a, button, form') || window.getSelection()?.toString()) return;
    void this.router.navigate([], { queryParams: { page: this.mark().page }, queryParamsHandling: 'merge' });
  }

  protected edit(): void {
    const m = this.mark();
    this.editing.set(true);
    this.note.set(m.note ?? '');
    this.share.set({ visibility: m.visibility, sharedWith: m.sharedWith, organizationId: m.organizationId ?? undefined });
  }

  protected save(): void {
    this.run(this.api.changeMark(this.mark().id, { note: this.note().trim(), ...this.share() }), () => this.editing.set(false));
  }

  protected remove(event: Event): void {
    this.confirmation.confirm({
      target: event.currentTarget as EventTarget,
      message: 'Удалить пометку?',
      acceptLabel: 'Удалить',
      rejectLabel: 'Отмена',
      rejectButtonProps: { outlined: true },
      accept: () => this.run(this.api.deleteMark(this.mark().id), () => undefined),
    });
  }

  private run(request: ReturnType<Api['deleteMark']>, done: () => void): void {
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
