import { Injectable, signal } from '@angular/core';

export interface Recent { id: string; designation: string | null; title: string; page: number }

const KEY = 'kodex.recent';
const MAX = 6;

/** The documents opened last in this browser, with the page each was left on. Kept here, not on the service: what a person reads is theirs. */
@Injectable({ providedIn: 'root' })
export class RecentDocuments {
  private readonly _list = signal(read());
  readonly list = this._list.asReadonly();

  add(document: Recent): void {
    this.set([document, ...this._list().filter((d) => d.id !== document.id)].slice(0, MAX));
  }

  clear(): void {
    this.set([]);
  }

  private set(list: Recent[]): void {
    this._list.set(list);
    localStorage.setItem(KEY, JSON.stringify(list));
  }
}

function read(): Recent[] {
  try {
    const list = JSON.parse(localStorage.getItem(KEY) ?? '[]');
    return Array.isArray(list) ? list.filter((d) => typeof d?.id === 'string') : [];
  } catch {
    return [];
  }
}
