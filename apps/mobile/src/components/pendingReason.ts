// What a refused waiting comment says to the person: a short class of reason, never the server's raw code (VIEW1-APP review S1). The outbox keeps the code, or "HTTP <status>"
// when the answer had none; only a debug build shows it as well (PendingComments' showCode).
export type PendingReason = 'text' | 'gone' | 'notAllowed' | 'view' | 'server' | 'other';

export function pendingReason(error: string | null): PendingReason {
  const code = error ?? '';
  const status = /^HTTP (\d{3})$/.exec(code)?.[1];
  if (code === 'Comment.TextRequired' || code === 'Comment.TextLength') return 'text';
  if (code.startsWith('Comment.View')) return 'view';
  if (code === 'Case.NotFound' || status === '404') return 'gone';
  if (status === '403' || status === '409' || code === 'Case.NotPublished' || code.startsWith('Comment.NotAllowed') || code === 'Forbidden') return 'notAllowed';
  if (status !== undefined && Number(status) >= 500) return 'server';
  return 'other';
}

export const reasonKeys: Record<PendingReason, string> = {
  text: 'mobile.pending.reason.text',
  gone: 'mobile.pending.reason.gone',
  notAllowed: 'mobile.pending.reason.notAllowed',
  view: 'mobile.pending.reason.view',
  server: 'mobile.pending.reason.server',
  other: 'mobile.pending.reason.other',
};
