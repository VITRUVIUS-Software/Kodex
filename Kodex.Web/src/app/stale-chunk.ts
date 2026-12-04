const FLAG = 'kodex.chunk-reload';
/** A reload that is followed by the same failure within this time is a loop, not an upgrade. */
const LOOP_MS = 60_000;
const gone = /Failed to fetch dynamically imported module|error loading dynamically imported module|Importing a module script failed/;

/**
 * After an upgrade an open tab asks for page chunks of the old build, which are gone. Reload at the page it wanted,
 * once: sessionStorage remembers the target so a chunk that is really missing does not reload forever.
 * Meant for `withNavigationErrorHandler`.
 */
export function reloadOnStaleChunk(e: { url: string; error: unknown }, reload: (url: string) => void = (url) => location.assign(url)): void {
  const error = e.error as { name?: string; message?: string } | null;
  if (error?.name !== 'ChunkLoadError' && !gone.test(error?.message ?? '')) return;
  try {
    const last = JSON.parse(sessionStorage.getItem(FLAG) ?? 'null') as { url: string; at: number } | null;
    if (last?.url === e.url && Date.now() - last.at < LOOP_MS) return;
    sessionStorage.setItem(FLAG, JSON.stringify({ url: e.url, at: Date.now() }));
  } catch {
    // No sessionStorage (or a broken flag): reloading without the guard could loop, so do not.
    return;
  }
  reload(e.url);
}
