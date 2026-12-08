import { Component, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { codeText, errorText } from '../errors';
import { plural } from '../plural';
import { Session } from '../session';

/** Where to go after signing in: the page the visitor came from, never another site. */
function localUrl(url: string | null): string {
  const local = url !== null && url.startsWith('/') && !url.startsWith('//') && !url.startsWith('/\\');
  return local ? url : '/search';
}

@Component({
  selector: 'kdx-sign-in',
  imports: [RouterLink],
  templateUrl: './sign-in.html',
  styleUrl: './sign-in.scss',
})
export class SignIn {
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;
  private readonly returnUrl = localUrl(this.query.get('return'));
  protected readonly vitruviusUrl = `/api/sign-in?return=${encodeURIComponent(this.returnUrl)}`;

  protected readonly info = this.session.info;
  protected readonly documents = computed(() => {
    const n = this.info()?.documents ?? 0;
    return `${n.toLocaleString('ru-RU')} ${plural(n, ['документ', 'документа', 'документов'])}`;
  });
  /** The build's version without the `+commit` suffix. */
  protected readonly version = computed(() => (this.info()?.version ?? '').split('+')[0]);

  protected readonly key = signal('');
  protected readonly problem = signal('');
  /** The service brought the visitor back from VITRUVIUS without a sign-in. */
  protected readonly failed = signal(this.query.has('failed'));
  /** A refusal of the last attempt, or the notice that the stored key was dropped for a person who waits. */
  protected readonly notice = computed(() => this.problem() || (this.session.waiting() ? codeText('not-admitted') : ''));
  protected readonly busy = signal(false);

  protected readonly waitingVitruvius = this.session.waitingVitruvius;

  protected toVitruvius(): void {
    this.session.startVitruvius();
  }

  protected async submit(): Promise<void> {
    const key = this.key().trim();
    if (!key || this.busy()) return;
    this.busy.set(true);
    this.problem.set('');
    try {
      const result = await this.session.signIn(key);
      if (result === 'ok') await this.router.navigateByUrl(this.returnUrl);
      else if (result === 'bad-key') this.problem.set('Ключ не подошёл.');
    } catch (e) {
      this.problem.set(errorText(e));
    } finally {
      this.busy.set(false);
    }
  }
}
