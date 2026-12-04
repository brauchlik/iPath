// WIZ4b (R26, R24): what the header of the wizard's last page says about the case. The title is click-to-edit; under it the clinical information, or when that is
// empty the questionnaire's Summary text (the text the case page shows), cut to a few lines; with neither, no second line.
export const headerLines = 5;

export interface HeaderText {
  kind: 'clinical' | 'summary' | 'none';
  text: string;
}

// The clinical information (the case's free text) when it says anything, else the readable text of the questionnaire, else nothing.
export function headerText(clinical: string, summary: string): HeaderText {
  if (clinical.trim()) return { kind: 'clinical', text: clinical.trim() };
  if (summary.trim()) return { kind: 'summary', text: summary.trim() };
  return { kind: 'none', text: '' };
}

// At most `max` non-blank lines of the text (blank lines are not shown, so they never count); what is cut ends the last line with an ellipsis. Lines that wrap on
// screen are cut by the page's own style (line clamp).
export function cutLines(text: string, max: number = headerLines): { text: string; cut: boolean } {
  const lines = text.split(/\r\n|\r|\n/).filter((line) => line.trim() !== '');
  if (lines.length <= max) return { text: lines.join('\n'), cut: false };
  return { text: `${lines.slice(0, max).join('\n').trimEnd()}…`, cut: true };
}

// The title suggested while the title is still empty: for now the display name of the chosen body site (none without one). Later the one-line summary template.
export function suggestedTitle(siteName: string | null | undefined): string {
  return (siteName ?? '').trim();
}
