import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Info, Settings } from '../api';
import { Session } from '../session';
import { SettingsPage } from './settings';

const info: Info = { name: 'Нормы', version: '1.0.3', documents: 3, anonymousRead: false, sso: true, webSignIn: false, cloudFragments: false };
const stored: Settings = { name: 'Нормы', anonymousRead: false, ssoAccess: 'list', scanMinutes: 10, cloudFragments: false };

describe('Settings page', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let page: HTMLElement;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/settings', component: SettingsPage }])],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  async function open(settings: Settings = stored) {
    const loaded = TestBed.inject(Session).load();
    http.expectOne('/api/info').flush(info);
    await loaded;
    harness = await RouterTestingHarness.create();
    const shown = harness.navigateByUrl('/admin/settings');
    await new Promise((r) => setTimeout(r));
    http.expectOne('/api/admin/settings').flush(settings);
    await shown;
    harness.detectChanges();
    page = harness.routeNativeElement as HTMLElement;
  }

  const text = () => page.textContent?.replace(/\s+/g, ' ') ?? '';
  const field = (label: string) => page.querySelector(`[aria-label="${label}"]`) as HTMLInputElement;
  const save = () => [...page.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Сохранить') as HTMLButtonElement;

  async function type(input: HTMLInputElement, value: string) {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    harness.detectChanges();
  }

  async function saved(next: Settings = stored) {
    save().click();
    const put = http.expectOne((r) => r.method === 'PUT' && r.url === '/api/admin/settings');
    return { put, finish: async () => {
      put.flush(null, { status: 204, statusText: '' });
      await new Promise((r) => setTimeout(r));
      http.expectOne('/api/info').flush({ ...info, name: next.name });
      await new Promise((r) => setTimeout(r));
      harness.detectChanges();
    } };
  }

  it('has the title and shows what is set', async () => {
    await open();
    expect(page.querySelector('h1')?.textContent).toBe('Настройки');
    expect(text()).toContain('Нормы · Kodex 1.0.3');
    expect(field('Название').value).toBe('Нормы');
    expect(field('Чтение без входа').checked).toBe(false);
    expect(text()).toContain('Запрещено');
    expect(field('Только по списку в «Люди и ключи»').checked).toBe(true);
    expect(field('Всех с аккаунтом').checked).toBe(false);
    expect(field('Минут между обходами').value).toBe('10');
    expect(field('Разрешить отправлять фрагменты документов облачным моделям ИИ').checked).toBe(false);
    expect(text()).toContain('Документы целиком не передаются никогда');
  });

  it('shows cloud fragments allowed when they are', async () => {
    await open({ ...stored, cloudFragments: true });
    expect(field('Разрешить отправлять фрагменты документов облачным моделям ИИ').checked).toBe(true);
  });

  it('shows the library as read-only text, not a field to change', async () => {
    await open();
    const folder = field('Папка с документами');
    expect(folder.value).toBe('/library · только чтение');
    expect(folder.readOnly).toBe(true);
    expect(folder.classList).toContain('mono');
  });

  it('saves the whole object, and the header name follows', async () => {
    await open();
    await type(field('Название'), '  Нормы ТОО «Север-Проект»  ');
    field('Чтение без входа').click();
    field('Всех с аккаунтом').click();
    await type(field('Минут между обходами'), '30');
    field('Разрешить отправлять фрагменты документов облачным моделям ИИ').click();
    const { put, finish } = await saved({ ...stored, name: 'Нормы ТОО «Север-Проект»' });
    expect(put.request.body).toEqual({ name: 'Нормы ТОО «Север-Проект»', anonymousRead: true, ssoAccess: 'all', scanMinutes: 30, cloudFragments: true });
    await finish();
    expect(TestBed.inject(Session).info()?.name).toBe('Нормы ТОО «Север-Проект»');
    expect(text()).toContain('Сохранено');
  });

  describe('checks before saving', () => {
    it('wants a name of 1–120 characters', async () => {
      await open();
      await type(field('Название'), '   ');
      expect(save().disabled).toBe(true);
      expect(text()).toContain('Название — от 1 до 120 знаков');
      await type(field('Название'), 'x'.repeat(121));
      expect(save().disabled).toBe(true);
      await type(field('Название'), 'x'.repeat(120));
      expect(save().disabled).toBe(false);
      expect(text()).not.toContain('Название — от 1');
    });

    it('wants 1–1440 minutes', async () => {
      await open();
      for (const bad of ['0', '1441', '', '2.5']) {
        await type(field('Минут между обходами'), bad);
        expect(save().disabled, bad).toBe(true);
        expect(text()).toContain('Обход — от 1 до 1440 минут');
      }
      for (const good of ['1', '1440']) {
        await type(field('Минут между обходами'), good);
        expect(save().disabled, good).toBe(false);
      }
    });
  });

  it('shows what the service says when it refuses', async () => {
    await open();
    save().click();
    http.expectOne((r) => r.method === 'PUT').flush({ detail: 'settings-invalid' }, { status: 400, statusText: '' });
    await new Promise((r) => setTimeout(r));
    harness.detectChanges();
    expect(page.querySelector('[role=alert]')?.textContent).toContain('Настройки не подошли');
    expect(text()).not.toContain('Сохранено');
  });
});
