import { Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, Favorite } from '../api';
import { errorText } from '../errors';

/** «Избранное»: the caller's favourite documents; one gone from the library stays, greyed. */
@Component({
  selector: 'kdx-favorites',
  imports: [RouterLink],
  templateUrl: './favorites.html',
  styleUrl: './favorites.scss',
})
export class Favorites {
  private readonly api = inject(Api);

  protected readonly list = signal<Favorite[] | null>(null);
  protected readonly problem = signal('');

  constructor() {
    this.api.favorites().subscribe({ next: (f) => this.list.set(f), error: (e) => this.problem.set(errorText(e)) });
  }

  protected remove(f: Favorite): void {
    this.problem.set('');
    this.api.removeFavorite(f.documentId).subscribe({
      next: () => this.list.update((all) => all?.filter((x) => x.documentId !== f.documentId) ?? null),
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
