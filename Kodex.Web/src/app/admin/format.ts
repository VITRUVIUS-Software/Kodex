const clock = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });
const dayMonth = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short' });

const startOfDay = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();

/** «сейчас», «сегодня 10:12», «вчера 18:10», «завтра 09:00», «2 дек», «2 дек 2025»; local time. */
export function when(iso: string | null, now = new Date()): string {
  if (!iso) return 'никогда';
  const d = new Date(iso);
  if (Math.abs(now.getTime() - d.getTime()) < 2 * 60_000) return 'сейчас';
  const days = Math.round((startOfDay(d) - startOfDay(now)) / 86_400_000);
  const at = clock.format(d);
  if (days === 0) return `сегодня ${at}`;
  if (days === -1) return `вчера ${at}`;
  if (days === 1) return `завтра ${at}`;
  const date = dayMonth.format(d).replace('.', '');
  return d.getFullYear() === now.getFullYear() ? date : `${date} ${d.getFullYear()}`;
}

/** «3,1 ГБ», «300 МБ», «менее 1 МБ». */
export function bytes(n: number): string {
  const mb = n / 1024 ** 2;
  if (mb < 1) return 'менее 1 МБ';
  const gb = mb / 1024;
  const fmt = (x: number) => x.toLocaleString('ru-RU', { maximumFractionDigits: 1 });
  return gb >= 1 ? `${fmt(gb)} ГБ` : `${fmt(mb)} МБ`;
}
