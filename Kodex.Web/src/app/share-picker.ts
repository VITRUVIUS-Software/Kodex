import { Component, computed, inject, input, model, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MultiSelect } from 'primeng/multiselect';
import { Select } from 'primeng/select';
import { Api, PersonRef, Visibility } from './api';
import { Session } from './session';

/** Who sees a mark or a pack. `sharedWith` (person ids) matters for `people` only and is empty otherwise. */
export interface Share { visibility: Visibility; sharedWith: string[] }

const choices: { value: Visibility; label: string }[] = [
  { value: 'private', label: 'Только я и мой агент' },
  { value: 'organization', label: 'Моя организация' },
  { value: 'people', label: 'Конкретные люди' },
];

/** «Кто видит»: a visibility, and the people for «Конкретные люди». Marks never offer «Для всех»; a pack form may. */
@Component({
  selector: 'kdx-share-picker',
  imports: [FormsModule, Select, MultiSelect],
  template: `
    <p-select
      [options]="options()" optionLabel="label" optionValue="value" ariaLabel="Кто видит" appendTo="body"
      [ngModel]="value().visibility" (ngModelChange)="visibility($event)" />
    @if (value().visibility === 'people') {
      <p-multiselect
        [options]="people()" optionLabel="name" optionValue="id" placeholder="Кому открыть" ariaLabel="Кому открыть"
        [filter]="true" appendTo="body" display="chip"
        [ngModel]="value().sharedWith" (ngModelChange)="value.set({ visibility: 'people', sharedWith: $event })" />
    }
  `,
  styles: `
    :host { display: flex; flex-direction: column; gap: 8px; }
    p-select, p-multiselect { width: 100%; }
  `,
})
export class SharePicker {
  readonly value = model<Share>({ visibility: 'private', sharedWith: [] });
  /** Offers «Для всех» (a pack of the administrators). */
  readonly everyone = input(false);

  protected readonly options = computed(() => (this.everyone() ? [...choices, { value: 'everyone' as const, label: 'Для всех' }] : choices));
  /** Everyone admitted but the one choosing: the owner always sees their own. */
  protected readonly people = signal<PersonRef[]>([]);

  constructor() {
    const me = inject(Session).me()?.id;
    inject(Api)
      .people()
      .subscribe({ next: (p) => this.people.set(p.filter((x) => x.id !== me)), error: () => undefined });
  }

  protected visibility(visibility: Visibility): void {
    this.value.set({ visibility, sharedWith: visibility === 'people' ? this.value().sharedWith : [] });
  }
}
