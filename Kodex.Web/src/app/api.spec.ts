import { fileNameOf } from './api';

describe('fileNameOf', () => {
  it('takes the UTF-8 name first', () => {
    expect(fileNameOf(`attachment; filename=GOST.doc; filename*=UTF-8''%D0%93%D0%9E%D0%A1%D0%A2%2010060.doc`)).toBe('ГОСТ 10060.doc');
  });
  it('takes a quoted name', () => {
    expect(fileNameOf('attachment; filename="kodex-problems.csv"')).toBe('kodex-problems.csv');
  });
  it('gives null when there is none', () => {
    expect(fileNameOf(null)).toBeNull();
    expect(fileNameOf('attachment')).toBeNull();
  });
});
