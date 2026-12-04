// The case type chips of the wizard (mockup 07, variant 1). Stored as these codes; the label is translated. A code that
// is not in the list (an imported case's free text) is shown as it is.
export const caseTypes = ['biopsy', 'cytology', 'resection', 'secondOpinion'] as const;

export type CaseTypeCode = (typeof caseTypes)[number];

// Written out, so the key check sees every key.
export const caseTypeKeys: Readonly<Record<CaseTypeCode, string>> = {
  biopsy: 'shell.caseType.biopsy',
  cytology: 'shell.caseType.cytology',
  resection: 'shell.caseType.resection',
  secondOpinion: 'shell.caseType.secondOpinion',
};

export function caseTypeKey(code: string | null): string | null {
  return code !== null && Object.hasOwn(caseTypeKeys, code) ? caseTypeKeys[code as CaseTypeCode] : null;
}
