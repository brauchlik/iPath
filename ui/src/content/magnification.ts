// IMP2A: the old iPath's magnification text as a small label: "40" shows as "40x", "20X" and "100x" stay, "." stays; nothing for none.
export function magnificationLabel(value: string | null | undefined): string | null {
  const text = value?.trim() ?? '';
  if (text === '') return null;
  return text === '.' || /x$/i.test(text) ? text : `${text}x`;
}
