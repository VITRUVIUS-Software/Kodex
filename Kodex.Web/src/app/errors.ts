import { HttpErrorResponse } from '@angular/common/http';

const unknown = 'Не получилось. Попробуйте ещё раз.';

/** Every code of docs/API.md (`detail` of a problem+json), and the results of a scan, as a sentence. */
const sentences: Record<string, string> = {
  'query-invalid': 'Запрос должен быть от 1 до 200 символов.',
  'not-found': 'Такого нет, или он вам не виден.',
  'file-missing': 'Файл сейчас не открывается: его убрали из папки или он занят.',
  'page-not-found': 'Такой страницы нет.',
  'not-admitted': 'Ждёт допуска администратора.',
  'mark-invalid': 'Пометка не подошла: проверьте страницу, цитату (до 2000 знаков), заметку (до 4000) и тех, кому она открыта.',
  'pack-invalid': 'Пак не подошёл: название от 1 до 120 знаков; пак «для всех» нельзя сделать из обычного и наоборот.',
  'not-owner': 'Это может менять только владелец.',
  'person-invalid': 'Имя должно быть от 1 до 120 знаков, заметка — до 500.',
  'self-change': 'Нельзя снять права или убрать себя: попросите другого администратора.',
  'settings-invalid': 'Настройки не подошли: название от 1 до 120 знаков, обход — от 1 до 1440 минут.',
  'scan-running': 'Обход уже идёт.',
  'library-unavailable': 'Папка с документами недоступна.',
  'scan-stopped': 'Обход прервала остановка сервиса.',
  'scan-failed': 'Обход не удался: подробности в журнале сервиса.',
  'validity-invalid': 'Выберите: действует, заменён или отменён.',
  'replaced-by-required': 'Укажите, каким документом заменён.',
  'replaced-by-too-long': 'Обозначение замены — до 200 знаков.',
  'note-too-long': 'Примечание — до 500 знаков.',
};

/** The Russian sentence for a code from `detail`; null when it is not one we know. */
export function codeText(code: unknown): string | null {
  return typeof code === 'string' && Object.hasOwn(sentences, code) ? sentences[code] : null;
}

/** What to show for a failed request: the sentence of its `detail` code, or the general one. */
export function errorText(e: unknown): string {
  const body = e instanceof HttpErrorResponse ? e.error : null;
  return codeText(body?.detail) ?? unknown;
}
