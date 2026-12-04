import { Component, inject, input } from '@angular/core';
import { Session } from '../session';

/** The head of an admin page: its title, the instance and version under it, the page's main button (projected) on the right. */
@Component({
  selector: 'kdx-admin-head',
  template: `
    <div>
      <h1>{{ title() }}</h1>
      @if (session.info(); as info) {
        <p>{{ info.name }} · Kodex {{ info.version }}</p>
      }
    </div>
    <ng-content />
  `,
  styles: `
    :host { display: flex; justify-content: space-between; align-items: flex-start; gap: 16px; margin-bottom: 24px; }
    h1 { margin: 0; font-size: 28px; line-height: 1.3; font-weight: 600; }
    p { margin: 4px 0 0; color: var(--kdx-muted); font-size: 14px; }
  `,
})
export class AdminHead {
  protected readonly session = inject(Session);
  readonly title = input.required<string>();
}
