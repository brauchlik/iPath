import type { MailEffective } from '../api/mail';

type Translate = (key: string, params?: Record<string, unknown>) => string;

// SETSRC1: the lines of the "in use" box of the outgoing mail: server, security, sender, user, password "set" or "not set". Nothing secret is ever passed in.
export function mailLines(t: Translate, e: MailEffective | null | undefined): string[] {
  if (!e || e.source === 'None' || !e.host) return [];
  const security = e.security === 'StartTls' ? 'STARTTLS' : e.security === 'Tls' ? 'TLS' : e.security === 'None' ? t('admin.email.settings.securityNone') : t('admin.email.settings.securityAuto');
  const sender = e.fromName ? `${e.fromName} <${e.fromAddress ?? ''}>` : (e.fromAddress ?? '');
  return [
    `${e.host}${e.port ? `:${e.port}` : ''}`,
    security,
    t('admin.source.sender', { sender }),
    ...(e.userName ? [t('admin.source.user', { user: e.userName })] : []),
    t(e.passwordSet ? 'admin.source.passwordSet' : 'admin.source.passwordNotSet'),
  ];
}
