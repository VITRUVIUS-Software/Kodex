/**
 * Puts the text on the clipboard; true when it worked. On plain http (the default install) the browser has no
 * `navigator.clipboard`, so the old way is tried: a hidden field holding the text, copied. The visitor's
 * selection is put back afterwards.
 */
export async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // refused: try the old way
  }
  const selection = window.getSelection();
  const ranges = selection ? Array.from({ length: selection.rangeCount }, (_, i) => selection.getRangeAt(i)) : [];
  const field = document.createElement('textarea');
  field.value = text;
  field.setAttribute('readonly', '');
  field.style.position = 'fixed';
  field.style.opacity = '0';
  document.body.append(field);
  field.focus();
  field.select();
  try {
    return document.execCommand('copy');
  } catch {
    return false;
  } finally {
    field.remove();
    selection?.removeAllRanges();
    ranges.forEach((r) => selection?.addRange(r));
  }
}
