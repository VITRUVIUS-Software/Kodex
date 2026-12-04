import { reloadOnStaleChunk } from './stale-chunk';

const failure = (message: string, url = '/packs/p1') => ({ url, error: new Error(message) });

describe('reloadOnStaleChunk', () => {
  let reload: ReturnType<typeof vi.fn<(url: string) => void>>;

  beforeEach(() => {
    sessionStorage.clear();
    reload = vi.fn();
  });

  it.each([
    'Failed to fetch dynamically imported module: http://x/chunk-ABC.js',
    'error loading dynamically imported module',
    'Importing a module script failed.',
  ])('reloads the target page when a chunk is gone: %s', (message) => {
    reloadOnStaleChunk(failure(message), reload);
    expect(reload).toHaveBeenCalledExactlyOnceWith('/packs/p1');
  });

  it('reloads on a ChunkLoadError', () => {
    reloadOnStaleChunk({ url: '/marks', error: Object.assign(new Error('Loading chunk 3 failed'), { name: 'ChunkLoadError' }) }, reload);
    expect(reload).toHaveBeenCalledExactlyOnceWith('/marks');
  });

  it('leaves any other navigation error alone', () => {
    reloadOnStaleChunk(failure('Cannot match any routes'), reload);
    reloadOnStaleChunk({ url: '/x', error: 'plain text' }, reload);
    expect(reload).not.toHaveBeenCalled();
  });

  it('reloads once for a target: the same failure right after the reload is not a reason to loop', () => {
    reloadOnStaleChunk(failure('Failed to fetch dynamically imported module'), reload);
    reloadOnStaleChunk(failure('Failed to fetch dynamically imported module'), reload);
    expect(reload).toHaveBeenCalledTimes(1);
  });

  it('reloads for another target', () => {
    reloadOnStaleChunk(failure('Failed to fetch dynamically imported module', '/packs/p1'), reload);
    reloadOnStaleChunk(failure('Failed to fetch dynamically imported module', '/marks'), reload);
    expect(reload).toHaveBeenCalledTimes(2);
  });

  it('reloads again for the same target after a later upgrade', () => {
    sessionStorage.setItem('kodex.chunk-reload', JSON.stringify({ url: '/packs/p1', at: Date.now() - 10 * 60_000 }));
    reloadOnStaleChunk(failure('Failed to fetch dynamically imported module'), reload);
    expect(reload).toHaveBeenCalledTimes(1);
  });
});
