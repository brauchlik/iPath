export interface I18nCheckResult {
  errors: string[];
  listed: string[];
  missing: Record<string, string[]>;
  unused: string[];
  usedCount: number;
}

export function checkI18n(root: string): I18nCheckResult;
