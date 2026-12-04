/** «1 документ», «2 документа», «5 документов»: forms for 1, 2–4 and the rest. */
export function plural(n: number, [one, few, many]: [string, string, string]): string {
  const last = n % 10;
  const tens = n % 100;
  if (tens >= 11 && tens <= 14) return many;
  return last === 1 ? one : last >= 2 && last <= 4 ? few : many;
}
