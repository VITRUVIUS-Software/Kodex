import { Component, computed, inject, signal } from '@angular/core';
import { Api, Mark } from '../api';
import { MarkCard } from '../document/mark-card';
import { errorText } from '../errors';

const PORTION = 100;

/** «Пометки»: the marks the caller sees, mine or shared with me; each is edited and deleted in place. */
@Component({
  selector: 'kdx-marks',
  imports: [MarkCard],
  templateUrl: './marks.html',
  styleUrl: './marks.scss',
})
export class Marks {
  private readonly api = inject(Api);

  /** The API gives them all, newest first. */
  private readonly all = signal<Mark[]>([]);
  protected readonly tab = signal<'mine' | 'shared'>('mine');
  protected readonly mine = computed(() => this.all().filter((m) => m.mine));
  protected readonly shared = computed(() => this.all().filter((m) => !m.mine));
  private readonly current = computed(() => (this.tab() === 'mine' ? this.mine() : this.shared()));
  /** Cards are heavy: drawn by the hundred. */
  private readonly limit = signal(PORTION);
  protected readonly shown = computed(() => this.current().slice(0, this.limit()));
  protected readonly left = computed(() => this.current().length - this.shown().length);
  protected readonly problem = signal('');

  constructor() {
    this.load();
  }

  protected open(tab: 'mine' | 'shared'): void {
    this.tab.set(tab);
    this.limit.set(PORTION);
  }

  protected more(): void {
    this.limit.update((n) => n + PORTION);
  }

  protected load(): void {
    this.api.marks().subscribe({ next: (m) => {
        this.all.set(m);
        this.problem.set('');
      }, error: (e) => this.problem.set(errorText(e)) });
  }
}
