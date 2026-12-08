import { sectionName } from './sections';

describe('sectionName', () => {
  it('takes the short form from the brackets at the end', () => {
    expect(sectionName('Свод правил Республики Казахстан (СП РК EN)')).toEqual({ short: 'СП РК EN', rest: 'Свод правил Республики Казахстан' });
  });

  it('leaves other names whole', () => {
    expect(sectionName('МЧС')).toEqual({ short: 'МЧС', rest: '' });
    expect(sectionName('Бетоны (тяжёлые) и растворы')).toEqual({ short: 'Бетоны (тяжёлые) и растворы', rest: '' });
  });
});
