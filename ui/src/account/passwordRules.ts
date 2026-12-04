import type { PasswordRule } from '../api/types';

// The rules come from the server (GET /api/account/password-rules, or the PasswordChangeRequired answer); this only
// checks them while typing, the way Identity does: ASCII upper and lower case and digits, anything else a symbol,
// lengths in UTF-16 units. The server stays the judge. A rule this code does not know is shown but never blocks.
const labelKeys: Readonly<Record<string, string>> = {
  length: 'account.password.rule.length',
  upper: 'account.password.rule.upper',
  lower: 'account.password.rule.lower',
  digit: 'account.password.rule.digit',
  symbol: 'account.password.rule.symbol',
  uniqueChars: 'account.password.rule.uniqueChars',
};

export function ruleLabelKey(rule: PasswordRule): string {
  return labelKeys[rule.rule] ?? 'account.password.rule.other';
}

export function ruleMet(rule: PasswordRule, password: string): boolean {
  const min = rule.min ?? 0;
  switch (rule.rule) {
    case 'length':
      return password.length >= min;
    case 'upper':
      return /[A-Z]/.test(password);
    case 'lower':
      return /[a-z]/.test(password);
    case 'digit':
      return /[0-9]/.test(password);
    case 'symbol':
      return /[^A-Za-z0-9]/.test(password);
    case 'uniqueChars':
      return new Set(password.split('')).size >= min;
    default:
      return true;
  }
}

export function brokenRules(rules: readonly PasswordRule[], password: string): string[] {
  return rules.filter((r) => !ruleMet(r, password)).map((r) => r.rule);
}

// A rule list from an answer the UI did not write: only well-formed entries count.
export function parseRules(value: unknown): PasswordRule[] | null {
  if (!Array.isArray(value)) return null;
  const rules: PasswordRule[] = [];
  for (const item of value) {
    if (typeof item !== 'object' || item === null || typeof (item as { rule?: unknown }).rule !== 'string') return null;
    const { rule, min } = item as { rule: string; min?: unknown };
    rules.push({ rule, min: typeof min === 'number' ? min : null });
  }

  return rules;
}
