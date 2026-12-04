import { Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Dialog } from 'primeng/dialog';
import { Api, Pack } from '../api';
import { errorText } from '../errors';
import { plural } from '../plural';
import { AdminHead } from './head';

/** The packs «для всех»: made here, filled and renamed in the reader (`/packs/:id`). */
@Component({
  selector: 'kdx-admin-packs',
  imports: [AdminHead, RouterLink, Dialog],
  templateUrl: './packs.html',
  styleUrl: './admin.scss',
})
export class AdminPacks {
  private readonly api = inject(Api);
  private readonly router = inject(Router);

  protected readonly packs = signal<Pack[]>([]);
  protected readonly loaded = signal(false);
  protected readonly problem = signal('');
  protected readonly naming = signal(false);
  protected readonly name = signal('');
  protected readonly dialogProblem = signal('');
  protected readonly busy = signal(false);
  protected readonly plural = plural;

  constructor() {
    this.api.packs().subscribe({
      next: (all) => {
        // `everyone` is the only kind listed here: the other packs belong to their owners.
        this.packs.set(all.filter((p) => p.visibility === 'everyone'));
        this.loaded.set(true);
      },
      error: (e) => this.problem.set(errorText(e)),
    });
  }

  protected start(): void {
    this.name.set('');
    this.dialogProblem.set('');
    this.busy.set(false);
    this.naming.set(true);
  }

  protected create(): void {
    const name = this.name().trim();
    if (!name || this.busy()) return;
    this.dialogProblem.set('');
    this.busy.set(true);
    this.api.addPack({ name, visibility: 'everyone' }).subscribe({
      // Documents are put in a pack in the reader: go there.
      next: (made) => void this.router.navigate(['/packs', made.id]),
      error: (e) => {
        this.busy.set(false);
        this.dialogProblem.set(errorText(e));
      },
    });
  }
}
