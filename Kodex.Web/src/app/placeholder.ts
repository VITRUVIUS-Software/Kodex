import { Component, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';

/** Stands in for a page until its task replaces the route's component. */
@Component({ selector: 'kdx-placeholder', template: '<h1>{{ title }}</h1>' })
export class Placeholder {
  protected readonly title = inject(ActivatedRoute).snapshot.title;
}
