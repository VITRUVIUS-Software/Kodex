import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ConfirmPopup } from 'primeng/confirmpopup';
import { Dialog } from 'primeng/dialog';
import { Observable, map, switchMap, tap } from 'rxjs';
import { Api, Pack } from '../api';
import { errorText } from '../errors';
import { plural } from '../plural';
import { Session } from '../session';
import { Share, SharePicker } from '../share-picker';
import { AddDocument } from './add-document';
import { ValidityTag } from '../validity';

/** The sidebar groups, in the order shown. */
const groups = [
  { title: 'Мои', icon: 'pi-box' },
  { title: 'Поделились со мной', icon: 'pi-users' },
  { title: 'Организация', icon: 'pi-building' },
  { title: 'Для всех', icon: 'pi-globe' },
];

const groupOf = (p: Pack) => (p.visibility === 'everyone' ? 3 : p.mine ? 0 : p.visibility === 'organization' ? 2 : 1);

@Component({
  selector: 'kdx-packs',
  imports: [RouterLink, ConfirmPopup, Dialog, SharePicker, AddDocument, ValidityTag],
  providers: [ConfirmationService],
  templateUrl: './packs.html',
  styleUrl: './packs.scss',
})
export class Packs {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly confirmation = inject(ConfirmationService);
  protected readonly session = inject(Session);

  private readonly all = signal<Pack[]>([]);
  protected readonly loaded = signal(false);
  /** What went wrong on the page; the two form dialogs keep their own, so a refusal shows where it was caused. */
  protected readonly problem = signal('');
  protected readonly dialogProblem = signal('');

  protected readonly id = toSignal(inject(ActivatedRoute).paramMap.pipe(map((p) => p.get('id'))), { initialValue: null });
  protected readonly current = computed(() => this.all().find((p) => p.id === this.id()) ?? null);

  protected readonly grouped = computed(() =>
    groups
      .map((g, i) => ({ ...g, packs: this.all().filter((p) => groupOf(p) === i) }))
      .filter((g) => g.packs.length),
  );

  /** The owner changes a pack; an administrator also the packs «для всех». */
  protected readonly canChange = computed(() => {
    const p = this.current();
    return !!p && (p.mine || (p.visibility === 'everyone' && !!this.session.me()?.admin));
  });

  /** «Видят:» — the chips: the owner and whoever else it is open to. */
  protected readonly sees = computed(() => {
    const p = this.current();
    if (!p) return [];
    if (p.visibility === 'everyone') return ['Все'];
    if (!p.mine) return [p.owner?.name ?? ''];
    return ['Вы — владелец', ...(p.visibility === 'organization' ? [this.session.organizationName(p.organizationId)] : p.sharedWith.map((x) => x.name))];
  });

  protected readonly plural = plural;

  // What the dialogs and the rename field are doing.
  protected readonly naming = signal(false);
  protected readonly newName = signal('');
  /** The new pack is on its way: a second press of «Создать» would make it twice. */
  protected readonly busy = signal(false);
  protected readonly renaming = signal(false);
  protected readonly renameTo = signal('');
  protected readonly sharing = signal(false);
  protected readonly share = signal<Share>({ visibility: 'private', sharedWith: [] });
  protected readonly adding = signal(false);

  constructor() {
    this.fetch().subscribe({ error: (e) => this.problem.set(errorText(e)) });
    // Another pack: the rename form and the page's error belonged to the last one.
    effect(() => {
      this.id();
      untracked(() => {
        this.renaming.set(false);
        this.problem.set('');
      });
    });
    // `/packs` opens the first pack, in the order of the sidebar.
    effect(() => {
      const first = this.grouped()[0]?.packs[0];
      if (this.loaded() && !this.id() && first) void this.router.navigate(['/packs', first.id], { replaceUrl: true });
    });
  }

  private fetch(): Observable<Pack[]> {
    return this.api.packs().pipe(
      tap((p) => {
        this.all.set(p);
        this.loaded.set(true);
      }),
    );
  }

  /** Runs a change, then shows the pack as it is now. */
  private change(request: Observable<unknown>, done: () => void = () => undefined, into = this.problem): void {
    into.set('');
    request.pipe(switchMap(() => this.fetch())).subscribe({
      next: done,
      error: (e) => into.set(errorText(e)),
    });
  }

  protected create(): void {
    const name = this.newName().trim();
    if (!name || this.busy()) return;
    this.dialogProblem.set('');
    this.busy.set(true);
    this.api
      .addPack({ name })
      .pipe(switchMap((made) => this.fetch().pipe(map(() => made.id))))
      .subscribe({
        next: (id) => {
          this.busy.set(false);
          this.naming.set(false);
          void this.router.navigate(['/packs', id]);
        },
        error: (e) => {
          this.busy.set(false);
          this.dialogProblem.set(errorText(e));
        },
      });
  }

  protected rename(p: Pack): void {
    const name = this.renameTo().trim();
    if (!name) return;
    this.change(this.api.changePack(p.id, { name }), () => this.renaming.set(false));
  }

  protected startNaming(): void {
    this.newName.set('');
    this.busy.set(false);
    this.dialogProblem.set('');
    this.naming.set(true);
  }

  protected startRename(p: Pack): void {
    this.renameTo.set(p.name);
    this.renaming.set(true);
  }

  protected startShare(p: Pack): void {
    // `sharedWith` of a pack are people, of a share their ids.
    this.share.set({ visibility: p.visibility, sharedWith: p.sharedWith.map((x) => x.id), organizationId: p.organizationId ?? undefined });
    this.dialogProblem.set('');
    this.sharing.set(true);
  }

  protected saveShare(p: Pack): void {
    this.change(this.api.changePack(p.id, this.share()), () => this.sharing.set(false), this.dialogProblem);
  }

  protected removeDocument(p: Pack, documentId: string): void {
    this.change(this.api.removeFromPack(p.id, documentId));
  }

  protected remove(p: Pack, event: Event): void {
    this.confirmation.confirm({
      target: event.currentTarget as EventTarget,
      message: `Удалить пак «${p.name}»? Документы останутся в библиотеке.`,
      acceptLabel: 'Удалить',
      rejectLabel: 'Отмена',
      rejectButtonProps: { outlined: true },
      // Straight to the pack left (or the empty page), so the deleted one is never asked for again.
      accept: () =>
        this.change(this.api.deletePack(p.id), () => {
          const first = this.grouped()[0]?.packs[0];
          void this.router.navigate(first ? ['/packs', first.id] : ['/packs']);
        }),
    });
  }

  protected refresh(): void {
    this.fetch().subscribe({ error: (e) => this.problem.set(errorText(e)) });
  }
}
