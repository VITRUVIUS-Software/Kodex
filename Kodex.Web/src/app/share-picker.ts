import { Component, computed, inject, input, model, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MultiSelect } from 'primeng/multiselect';
import { Select } from 'primeng/select';
import { Api, PersonRef, Visibility } from './api';
import { Session } from './session';

/** Who sees a mark or a pack. `sharedWith` (person ids) matters for `people` only and is empty otherwise; `organizationId` for `organization`, where people work in different ones. */
export interface Share { visibility: Visibility; sharedWith: string[]; organizationId?: string }

/** One line of the list: an organization is a line of its own. */
const line = (visibility: Visibility, organizationId?: string) => (organizationId ? `${visibility}:${organizationId}` : visibility);

/** «Кто видит»: a visibility, and the people for «Конкретные люди». Marks never offer «Для всех»; a pack form may. */
@Component({
  selector: 'kdx-share-picker',
  imports: [FormsModule, Select, MultiSelect],
  template: `
    <p-select
      [options]="options()" optionLabel="label" optionValue="value" ariaLabel="Кто видит" appendTo="body"
      [ngModel]="chosen()" (ngModelChange)="choose($event)" />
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

  private readonly session = inject(Session);
  protected readonly chosen = computed(() => line(this.value().visibility, this.value().organizationId));
  protected readonly options = computed(() => {
    const mine = this.session.me()?.organizations;
    const options = [
      { value: line('private'), label: 'Только я и мой агент' },
      ...(mine?.map((o) => ({ value: line('organization', o.id), label: mine.length === 1 ? 'Моя организация' : o.name })) ?? [
        { value: line('organization'), label: 'Моя организация' },
      ]),
      // Without an organization there is nobody to choose from.
      ...(mine?.length === 0 ? [] : [{ value: line('people'), label: 'Конкретные люди' }]),
      ...(this.everyone() ? [{ value: line('everyone'), label: 'Для всех' }] : []),
    ];
    // Shared earlier with what is not offered any more: shown as it is, until the owner changes it.
    const { visibility, organizationId } = this.value();
    if (!options.some((o) => o.value === this.chosen())) {
      options.push({
        value: this.chosen(),
        label: visibility === 'people' ? 'Конкретные люди' : organizationId ? 'Прежняя организация' : 'Организация не выбрана',
      });
    }
    return options;
  });
  /** Everyone who can be named but the one choosing: the owner always sees their own. */
  protected readonly people = signal<PersonRef[]>([]);

  constructor() {
    const me = this.session.me()?.id;
    inject(Api)
      .people()
      .subscribe({ next: (p) => this.people.set(p.filter((x) => x.id !== me)), error: () => undefined });
  }

  protected choose(chosen: string): void {
    const [visibility, organizationId] = chosen.split(':') as [Visibility, string?];
    this.value.set({ visibility, sharedWith: visibility === 'people' ? this.value().sharedWith : [], ...(organizationId ? { organizationId } : {}) });
  }
}
