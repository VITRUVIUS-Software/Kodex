import { Component, computed, inject, signal } from '@angular/core';
import { ConfirmationService } from 'primeng/api';
import { ConfirmPopup } from 'primeng/confirmpopup';
import { Dialog } from 'primeng/dialog';
import { Observable, switchMap, tap } from 'rxjs';
import { AdminPerson, Api, PersonChange, Settings } from '../api';
import { copyText } from '../clipboard';
import { errorText } from '../errors';
import { Session } from '../session';
import { when } from './format';
import { AdminHead } from './head';

/** A key just made: shown in the page and nowhere else, until the page is left. */
interface NewKey { name: string; key: string; replaced: boolean }

@Component({
  selector: 'kdx-people',
  imports: [AdminHead, ConfirmPopup, Dialog],
  providers: [ConfirmationService],
  templateUrl: './people.html',
  styleUrls: ['./admin.scss', './people.scss'],
})
export class People {
  private readonly api = inject(Api);
  private readonly confirmation = inject(ConfirmationService);
  protected readonly session = inject(Session);

  private readonly all = signal<AdminPerson[]>([]);
  protected readonly settings = signal<Settings | null>(null);
  protected readonly problem = signal('');
  protected readonly newKey = signal<NewKey | null>(null);
  /** `null` until «Копировать» is pressed. */
  protected readonly copied = signal<boolean | null>(null);

  /** Those who wait for admission first; the rest as the service gave them. */
  protected readonly people = computed(() => [...this.all()].sort((a, b) => Number(a.admitted) - Number(b.admitted)));

  protected readonly adding = signal(false);
  protected readonly name = signal('');
  protected readonly note = signal('');
  protected readonly dialogProblem = signal('');
  protected readonly busy = signal(false);

  protected readonly when = when;

  constructor() {
    this.fetch().subscribe({ error: (e) => this.problem.set(errorText(e)) });
    // Only the card of VITRUVIUS sign-in wants the settings; without them it just shows less.
    this.api.settings().subscribe({ next: (s) => this.settings.set(s), error: () => undefined });
  }

  private fetch(): Observable<AdminPerson[]> {
    return this.api.adminPeople().pipe(tap((p) => this.all.set(p)));
  }

  /** Runs a change, then shows the people as they are now. */
  private change(request: Observable<unknown>, done: () => void = () => undefined): void {
    this.problem.set('');
    request.pipe(switchMap(() => this.fetch())).subscribe({ next: done, error: (e) => this.problem.set(errorText(e)) });
  }

  protected update(p: AdminPerson, body: PersonChange): void {
    this.change(this.api.changePerson(p.id, body));
  }

  /** A key is shown as soon as the service gives it: the old one is already dead, so a failed refresh of the list must not lose it. */
  protected add(): void {
    const name = this.name().trim();
    if (!name || this.busy()) return;
    this.dialogProblem.set('');
    this.busy.set(true);
    const note = this.note().trim();
    this.api.addPerson(note ? { name, note } : { name }).subscribe({
      next: (made) => {
        this.busy.set(false);
        this.adding.set(false);
        this.show({ name, key: made.key, replaced: false });
        this.refresh();
      },
      error: (e) => {
        this.busy.set(false);
        this.dialogProblem.set(errorText(e));
      },
    });
  }

  protected renew(p: AdminPerson, event: Event): void {
    this.ask(
      event,
      `Выдать новый ключ «${p.name}»? Старый ключ перестанет работать сразу — и в браузере, и в Kaska Studio.`,
      'Выдать',
      () => {
        this.problem.set('');
        this.api.newKey(p.id).subscribe({
          next: (made) => {
            // One's own old key is dead too: keep the session on the new one, or the next request signs the admin out.
            if (this.isMe(p)) this.session.replaceKey(made.key);
            this.show({ name: p.name, key: made.key, replaced: true });
            this.refresh();
          },
          error: (e) => this.problem.set(errorText(e)),
        });
      },
    );
  }

  protected isMe(p: AdminPerson): boolean {
    return p.id === this.session.me()?.id;
  }

  private refresh(): void {
    this.fetch().subscribe({ error: (e) => this.problem.set(errorText(e)) });
  }

  private show(key: NewKey): void {
    this.copied.set(null);
    this.newKey.set(key);
  }

  protected async copy(key: string): Promise<void> {
    this.copied.set(await copyText(key));
  }

  protected startAdding(): void {
    this.name.set('');
    this.note.set('');
    this.dialogProblem.set('');
    this.adding.set(true);
  }

  protected revoke(p: AdminPerson, event: Event): void {
    this.ask(event, `Отозвать ключ «${p.name}»? Он перестанет работать сразу.`, 'Отозвать', () => this.change(this.api.revokeKey(p.id)));
  }

  protected remove(p: AdminPerson, event: Event): void {
    this.ask(event, `Убрать «${p.name}»? Ключ перестанет работать; пометки и паки останутся, но их никто не увидит.`, 'Убрать', () =>
      this.change(this.api.removePerson(p.id)),
    );
  }

  private ask(event: Event, message: string, acceptLabel: string, accept: () => void): void {
    this.confirmation.confirm({
      target: event.currentTarget as EventTarget,
      message,
      acceptLabel,
      rejectLabel: 'Отмена',
      rejectButtonProps: { outlined: true },
      accept,
    });
  }
}
