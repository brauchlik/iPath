// The server reports the oldest app version it accepts (Mobile:MinimumAppVersion, "0" = no limit). Dotted numbers; a missing part is 0.
const parts = (version: string) => version.split('.').map((part) => Number.parseInt(part, 10)).map((n) => (Number.isFinite(n) ? n : 0));

export function compareVersions(a: string, b: string): number {
  const left = parts(a);
  const right = parts(b);
  for (let i = 0; i < Math.max(left.length, right.length); i++) {
    const difference = (left[i] ?? 0) - (right[i] ?? 0);
    if (difference !== 0) return Math.sign(difference);
  }

  return 0;
}

export const isTooOld = (appVersion: string, minimum: string | null | undefined): boolean =>
  !!minimum && compareVersions(appVersion, minimum) < 0;
