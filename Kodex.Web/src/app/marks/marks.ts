import { Component, computed, inject, signal } from '@angular/core';
import { Api, Mark } from '../api';
import { MarkCard } from '../document/mark-card';
import { errorText } from '../errors';

/** «Пометки»: the marks the caller sees, mine or shared with me; each is edited and deleted in place. */
@Component({
  selector: 'kdx-marks',
  imports: [MarkCard],
  templateUrl: './marks.html',
  styleUrl: './marks.scss',
})
export class Marks {
  private readonly api = inject(Api);

  /** The API gives them newest first (at most 200). */
  private readonly all = signal<Mark[]>([]);
  protected readonly tab = signal<'mine' | 'shared'>('mine');
  protected readonly mine = computed(() => this.all().filter((m) => m.mine));
  protected readonly shared = computed(() => this.all().filter((m) => !m.mine));
  protected readonly shown = computed(() => (this.tab() === 'mine' ? this.mine() : this.shared()));
  protected readonly problem = signal('');

  constructor() {
    this.load();
  }

  protected load(): void {
    this.api.marks().subscribe({ next: (m) => {
        this.all.set(m);
        this.problem.set('');
      }, error: (e) => this.problem.set(errorText(e)) });
  }
}
