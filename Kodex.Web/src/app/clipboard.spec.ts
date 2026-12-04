import { copyText } from './clipboard';

describe('copyText', () => {
  afterEach(() => Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true }));

  it('uses the clipboard of the browser when there is one', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    expect(await copyText('kdx_abc')).toBe(true);
    expect(writeText).toHaveBeenCalledWith('kdx_abc');
  });

  describe('without it (plain http)', () => {
    beforeEach(() => Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true }));

    it('copies a hidden field holding the text, and takes the field away', async () => {
      let copied = '';
      document.execCommand = vi.fn(() => {
        copied = (document.activeElement as HTMLTextAreaElement).value;
        return true;
      });
      expect(await copyText('«цитата» (СП, стр. 3)')).toBe(true);
      expect(copied).toBe('«цитата» (СП, стр. 3)');
      expect(document.querySelector('textarea')).toBeNull();
    });

    it('answers false when the browser refuses', async () => {
      document.execCommand = vi.fn(() => false);
      expect(await copyText('x')).toBe(false);
    });

    it('answers false when the browser throws', async () => {
      document.execCommand = vi.fn(() => {
        throw new Error('no');
      });
      expect(await copyText('x')).toBe(false);
    });
  });

  it('falls back when the clipboard refuses', async () => {
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: vi.fn().mockRejectedValue(new Error('denied')) }, configurable: true });
    document.execCommand = vi.fn(() => true);
    expect(await copyText('x')).toBe(true);
    expect(document.execCommand).toHaveBeenCalledWith('copy');
  });
});
