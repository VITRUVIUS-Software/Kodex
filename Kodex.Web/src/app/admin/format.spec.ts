import { bytes, when } from './format';

describe('when', () => {
  const now = new Date('2026-12-04T12:00:00');

  it('says «сейчас» for a moment ago', () => {
    expect(when('2026-12-04T11:59:00', now)).toBe('сейчас');
  });

  it('gives the time of today, yesterday and tomorrow', () => {
    expect(when('2026-12-04T10:12:00', now)).toBe('сегодня 10:12');
    expect(when('2026-12-03T18:10:00', now)).toBe('вчера 18:10');
    expect(when('2026-12-05T09:00:00', now)).toBe('завтра 09:00');
  });

  it('gives the day of an older date, and the year when it is not this one', () => {
    expect(when('2026-12-02T09:00:00', now)).toBe('2 дек');
    expect(when('2025-12-02T09:00:00', now)).toBe('2 дек 2025');
  });

  it('says «никогда» for none', () => {
    expect(when(null, now)).toBe('никогда');
  });
});

describe('bytes', () => {
  it('uses ГБ from a gigabyte, МБ below, and says «менее 1 МБ» under a megabyte', () => {
    expect(bytes(3.1 * 1024 ** 3)).toBe('3,1 ГБ');
    expect(bytes(8140467)).toBe('7,8 МБ');
    expect(bytes(300 * 1024 ** 2)).toBe('300 МБ');
    expect(bytes(42962)).toBe('менее 1 МБ');
  });
});
