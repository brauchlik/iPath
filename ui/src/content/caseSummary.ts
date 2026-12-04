export interface SummaryParts {
  title: string;
  siteName: string;
  caseType: string;
}

// WIZ3: the line on top of the last wizard page, from what the sender gave. The title; without one the body site and the case type; without
// those nothing. The one place to replace when the text is later generated from the body site and the questionnaire's answers.
export function caseSummary({ title, siteName, caseType }: SummaryParts): string {
  const own = title.trim();
  if (own) return own;
  return [siteName.trim(), caseType.trim()].filter((part) => part !== '').join(' · ');
}

export interface TitledCase {
  title?: string | null;
  state?: string;
  bodySiteTitle?: string | null;
  caseType?: string | null;
}

// The title to show wherever a case is named and its title may be empty (lists, case page, tab, viewer, switcher, bell, app): the same
// summary as the wizard's last page; else a neutral text, "(untitled draft)" only for a draft. Places whose data lacks the body site name
// or the type pass what they have.
export function caseDisplayTitle(c: TitledCase, t: (key: string) => string): string {
  const summary = caseSummary({ title: c.title ?? '', siteName: c.bodySiteTitle ?? '', caseType: c.caseType ?? '' });
  return summary || t(c.state === 'Draft' ? 'shell.wizard.untitled' : 'shell.case.untitledPublished');
}
