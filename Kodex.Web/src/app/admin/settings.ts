import { Component, computed, inject, signal } from '@angular/core';
import { Api, Settings } from '../api';
import { errorText } from '../errors';
import { Session } from '../session';
import { AdminHead } from './head';

@Component({
  selector: 'kdx-settings',
  imports: [AdminHead],
  templateUrl: './settings.html',
  styleUrls: ['./admin.scss', './settings.scss'],
})
export class SettingsPage {
  private readonly api = inject(Api);
  private readonly session = inject(Session);

  protected readonly loaded = signal(false);
  protected readonly name = signal('');
  protected readonly anonymousRead = signal(false);
  protected readonly ssoAccess = signal<Settings['ssoAccess']>('list');
  protected readonly scanMinutes = signal(10);
  protected readonly cloudFragments = signal(false);
  protected readonly organizations = signal(false);
  protected readonly problem = signal('');
  protected readonly saved = signal(false);

  // The same limits as the service (docs/API.md); it checks them again.
  protected readonly nameOk = computed(() => this.name().trim().length >= 1 && this.name().trim().length <= 120);
  protected readonly minutesOk = computed(() => Number.isInteger(this.scanMinutes()) && this.scanMinutes() >= 1 && this.scanMinutes() <= 1440);

  constructor() {
    this.api.settings().subscribe({
      next: (s) => {
        this.name.set(s.name);
        this.anonymousRead.set(s.anonymousRead);
        this.ssoAccess.set(s.ssoAccess);
        this.scanMinutes.set(s.scanMinutes);
        this.cloudFragments.set(s.cloudFragments);
        this.organizations.set(!!s.organizations);
        this.loaded.set(true);
      },
      error: (e) => this.problem.set(errorText(e)),
    });
  }

  /** Any edit takes back «Сохранено». */
  protected set<T>(field: { set(value: T): void }, value: T): void {
    field.set(value);
    this.saved.set(false);
  }

  protected save(): void {
    if (!this.nameOk() || !this.minutesOk()) return;
    this.problem.set('');
    this.saved.set(false);
    const body: Settings = { name: this.name().trim(), anonymousRead: this.anonymousRead(), ssoAccess: this.ssoAccess(), scanMinutes: this.scanMinutes(), cloudFragments: this.cloudFragments() };
    this.api.saveSettings(body).subscribe({
      // The name shows in the header of every page: read it again.
      next: async () => {
        await this.session.load();
        this.saved.set(true);
      },
      error: (e) => this.problem.set(errorText(e)),
    });
  }
}
