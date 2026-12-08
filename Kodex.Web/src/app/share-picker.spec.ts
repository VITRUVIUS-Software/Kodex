import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Me } from './api';
import { Session } from './session';
import { Share, SharePicker } from './share-picker';

@Component({
  imports: [SharePicker],
  template: '<kdx-share-picker [(value)]="value" [everyone]="everyone()" />',
})
class Host {
  readonly value = signal<Share>({ visibility: 'private', sharedWith: [] });
  readonly everyone = signal(false);
}

describe('Share picker', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    // jsdom has no media queries; PrimeNG overlays ask one.
    window.matchMedia ??= ((query: string) => ({ matches: false, media: query, addEventListener() {}, removeEventListener() {} })) as never;
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  async function render(everyone = false) {
    const fixture = TestBed.createComponent(Host);
    fixture.componentInstance.everyone.set(everyone);
    fixture.detectChanges();
    http.expectOne('/api/people').flush([{ id: 'p2', name: 'Ержанов Т.' }, { id: 'p3', name: 'Ким А.' }]);
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture;
  }

  const options = () => [...document.body.querySelectorAll('[role=option]')].map((o) => o.textContent?.trim());

  async function open(fixture: { detectChanges(): void; whenStable(): Promise<unknown> }, el: Element) {
    (el as HTMLElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('offers three choices without «для всех», and the people list only for «Конкретные люди»', async () => {
    const fixture = await render();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.textContent).toContain('Только я и мой агент');
    expect(root.querySelector('p-multiselect')).toBeNull();

    await open(fixture, root.querySelector('p-select')!);
    expect(options()).toEqual(['Только я и мой агент', 'Моя организация', 'Конкретные люди']);

    const people = [...document.body.querySelectorAll('[role=option]')].find((o) => o.textContent?.includes('Конкретные люди')) as HTMLElement;
    await open(fixture, people);
    expect(fixture.componentInstance.value()).toEqual({ visibility: 'people', sharedWith: [] });
    expect(root.querySelector('p-multiselect')).not.toBeNull();

    await open(fixture, root.querySelector('p-multiselect')!);
    const kim = [...document.body.querySelectorAll('[role=option]')].find((o) => o.textContent?.includes('Ким А.')) as HTMLElement;
    await open(fixture, kim);
    expect(fixture.componentInstance.value()).toEqual({ visibility: 'people', sharedWith: ['p3'] });
  });

  const signedIn = async (organizations: Me['organizations']) => {
    const done = TestBed.inject(Session).signIn('kdx_1');
    http.expectOne('/api/me').flush({ id: 'p1', name: 'Я', admin: false, organizations });
    await done;
    localStorage.clear();
  };

  it('asks which organization when there are two', async () => {
    await signedIn([{ id: 'o1', name: 'ТОО Альфа' }, { id: 'o2', name: 'ТОО Бета' }]);
    const fixture = await render();
    await open(fixture, (fixture.nativeElement as HTMLElement).querySelector('p-select')!);
    expect(options()).toEqual(['Только я и мой агент', 'ТОО Альфа', 'ТОО Бета', 'Конкретные люди']);
    await open(fixture, [...document.body.querySelectorAll('[role=option]')].find((o) => o.textContent?.includes('Бета'))!);
    expect(fixture.componentInstance.value()).toEqual({ visibility: 'organization', sharedWith: [], organizationId: 'o2' });
  });

  it('offers nobody to a person without an organization, but shows what was shared before', async () => {
    await signedIn([]);
    const fixture = await render();
    fixture.componentInstance.value.set({ visibility: 'organization', sharedWith: [], organizationId: 'o1' });
    fixture.detectChanges();
    await open(fixture, (fixture.nativeElement as HTMLElement).querySelector('p-select')!);
    expect(options()).toEqual(['Только я и мой агент', 'Прежняя организация']);
  });

  it('clears the people when the choice leaves «Конкретные люди»', async () => {
    const fixture = await render();
    fixture.componentInstance.value.set({ visibility: 'people', sharedWith: ['p2'] });
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    await open(fixture, root.querySelector('p-select')!);
    const org = [...document.body.querySelectorAll('[role=option]')].find((o) => o.textContent?.includes('Моя организация')) as HTMLElement;
    await open(fixture, org);
    expect(fixture.componentInstance.value()).toEqual({ visibility: 'organization', sharedWith: [] });
  });

  it('offers «Для всех» when asked to', async () => {
    const fixture = await render(true);
    await open(fixture, (fixture.nativeElement as HTMLElement).querySelector('p-select')!);
    expect(options()).toContain('Для всех');
  });
});
