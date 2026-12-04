// Up to two letters from the first words of a name ("Sample reference panel" → "SR", "dev-admin" → "DA").
export function initials(name: string): string {
  return name
    .split(/[\s\-_.]+/)
    .filter((word) => /\p{L}|\p{N}/u.test(word))
    .slice(0, 2)
    .map((word) => (word.match(/[\p{L}\p{N}]/u)?.[0] ?? '').toUpperCase())
    .join('');
}

// A stable colour per group, from a small palette that keeps white initials readable in light and dark.
const palette = ['#7d4a8c', '#b4690e', '#1f7a4d', '#2f6fde', '#c0392b', '#5d6f94'] as const;

export function groupColour(id: string): string {
  let hash = 0;
  for (const char of id) {
    hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
  }

  return palette[hash % palette.length] as string;
}
