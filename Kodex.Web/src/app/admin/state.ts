import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { EMPTY, Subject, catchError, merge, repeat, take, tap, timer } from 'rxjs';
import { AdminState, Api, Problem } from '../api';
import { errorText } from '../errors';
import { plural } from '../plural';
import { bytes, when } from './format';
import { AdminHead } from './head';

const FAST = 3_000;
const SLOW = 30_000;

/** What the service says in `last.error`, in words. An unknown code reads as a failure. */
const failures: Record<string, string> = {
  'library-unavailable': 'папка недоступна — ничего не изменено',
  'scan-stopped': 'прерван остановкой сервиса',
};
const failure = (code: string) => failures[code] ?? 'ошибка — см. журнал сервиса';

/** Why statuses could not be taken from Kodex VITRUVIUS (`validitySync.error`). */
const syncFailures: Record<string, string> = {
  'source-unreachable': 'Kodex VITRUVIUS не отвечает',
  'source-invalid': 'ответ Kodex VITRUVIUS не понят',
  'source-too-large': 'ответ Kodex VITRUVIUS больше 5 МБ',
};
const syncFailure = (code: string) => syncFailures[code] ?? 'ошибка — см. журнал сервиса';

/** The reasons the scanner gives (they are English), for the ones that have a fix. Anything else is shown as it came. */
const reasons: Record<string, string> = {
  'no text layer': 'Нет текстового слоя. Положите рядом версию с текстом.',
  'RAR archives are not unpacked': 'RAR не распаковывается — замените на ZIP',
  'archives inside archives are not unpacked': 'Архив внутри архива глубже одного уровня',
  'the file is damaged': 'Файл повреждён — скачайте его у источника заново',
  'soffice could not convert the file': 'LibreOffice не смог открыть файл',
  'the text is too large for the search index': 'Текст слишком большой для поиска',
  'ocr: no text': 'Распознать не удалось: на страницах не найден текст',
  'ocr: timed out': 'Распознавание страницы не уложилось в 2 минуты',
  'ocr: the text is too large for the search index': 'Распознанный текст слишком большой для поиска',
};

type Tab = 'all' | 'scan' | 'unsupported';

@Component({
  selector: 'kdx-state',
  imports: [AdminHead, RouterLink],
  templateUrl: './state.html',
  styleUrls: ['./admin.scss', './state.scss'],
})
export class StatePage {
  private readonly api = inject(Api);
  /** Wakes the polling at once: after «Обойти сейчас», instead of waiting for the next tick. */
  private readonly kick = new Subject<void>();

  protected readonly state = signal<AdminState | null>(null);
  protected readonly problems = signal<Problem[]>([]);
  protected readonly tab = signal<Tab>('all');
  /** A refused action (scan, CSV) stays until the next action; `loadProblem` is the service not answering, gone with the next answer. */
  protected readonly problem = signal('');
  protected readonly loadProblem = signal('');
  private finishedAt: string | null | undefined;

  protected readonly shown = computed(() => this.problems().filter((p) => this.tab() === 'all' || p.status === this.tab()));
  protected readonly counts = computed(() => ({
    all: this.problems().length,
    scan: this.problems().filter((p) => p.status === 'scan').length,
    unsupported: this.problems().filter((p) => p.status === 'unsupported').length,
  }));
  protected readonly percent = computed(() => {
    const s = this.state()?.scan;
    // While scans are recognized, the pages of the one being read; while documents are embedded, the documents.
    const [done, total] = s?.recognizing || s?.embedding ? [s.page, s.pages] : [s?.done ?? 0, s?.total ?? 0];
    return total ? Math.min(100, (done / total) * 100) : 0;
  });
  protected readonly tabs: { id: Tab; label: string }[] = [
    { id: 'all', label: 'Все' },
    { id: 'scan', label: 'Сканы' },
    { id: 'unsupported', label: 'Не прочитаны' },
  ];

  protected readonly plural = plural;
  protected readonly when = when;
  protected readonly bytes = bytes;
  protected readonly failure = failure;
  protected readonly syncFailure = syncFailure;
  /** The folders the scan names ('.' is the root) as the paths the page shows everywhere else. */
  protected readonly unlistedPaths = (folders: string[]) => folders.map((f) => (f === '.' ? '/library' : `/library/${f}`)).join(', ');
  protected readonly reason = (r: string | null) => (r && reasons[r]) ?? r ?? '';
  protected readonly number = (n: number) => n.toLocaleString('ru-RU');

  constructor() {
    // Look again 3 s after an answer while a scan runs, 30 s otherwise; the page leaving ends it.
    this.api
      .state()
      .pipe(
        tap((s) => {
          this.state.set(s);
          this.loadProblem.set('');
          // The list changes when a scan ends (and is read once at the start).
          if (s.scan.finishedAt !== this.finishedAt) {
            this.finishedAt = s.scan.finishedAt;
            this.loadProblems();
          }
        }),
        catchError((e) => {
          this.loadProblem.set(errorText(e));
          return EMPTY;
        }),
        repeat({ delay: () => merge(timer(this.state()?.scan.running ? FAST : SLOW), this.kick).pipe(take(1)) }),
        takeUntilDestroyed(),
      )
      .subscribe();
  }

  private loadProblems(): void {
    this.api.problems().subscribe({ next: (p) => this.problems.set(p), error: (e) => this.loadProblem.set(errorText(e)) });
  }

  protected scan(): void {
    this.problem.set('');
    this.api.scan().subscribe({
      next: () => this.kick.next(),
      error: (e) => {
        this.problem.set(errorText(e));
        this.kick.next();
      },
    });
  }

  protected async csv(): Promise<void> {
    this.problem.set('');
    try {
      const tab = this.tab();
      await this.api.problemsCsv(tab === 'all' ? undefined : tab);
    } catch (e) {
      this.problem.set(errorText(e));
    }
  }
}
