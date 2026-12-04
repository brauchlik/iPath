// Moves through the images and wraps at both ends.
export function step(index: number, delta: number, count: number): number {
  if (count <= 0) {
    return 0;
  }

  return (((index + delta) % count) + count) % count;
}

// Browsers show these types; TIFF and some BMPs they cannot (api-for-ui.md §7.5), so those are offered as a download.
const viewable = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp']);

export function browserCanShow(contentType: string): boolean {
  return viewable.has(contentType.toLowerCase());
}

export function fileSize(bytes: number, locale: string): string {
  const units = ['B', 'KB', 'MB', 'GB'];
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }

  const digits = unit === 0 || value >= 10 ? 0 : 1;
  return `${new Intl.NumberFormat(locale, { maximumFractionDigits: digits }).format(value)} ${units[unit]}`;
}
