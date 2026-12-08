import { Component, input } from '@angular/core';
import { Validity } from './api';

/** «заменён на …» or «отменён» for a document that is no longer in force; nothing for one in force. */
export function validityText(validity: Validity | undefined, replacedBy: string | null | undefined): string | null {
  if (validity === 'replaced') return replacedBy ? `заменён на ${replacedBy}` : 'заменён';
  if (validity === 'withdrawn') return 'отменён';
  return null;
}

/** The tag beside a designation in lists: short, the replacement in its title. */
@Component({
  selector: 'kdx-validity',
  // The replacement is in the title for the mouse and in the label for everyone else.
  template: `@if (text(validity(), replacedBy()); as t) {<span class="validity" role="note" [title]="t" [attr.aria-label]="t">{{ validity() === 'replaced' ? 'заменён' : 'отменён' }}</span>}`,
  host: { style: 'display: contents' },
})
export class ValidityTag {
  readonly validity = input<Validity | undefined>();
  readonly replacedBy = input<string | null | undefined>();
  protected readonly text = validityText;
}
