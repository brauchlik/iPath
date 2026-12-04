import { i18n } from '../i18n';
import type { NoticeClass } from './localNotices';

// The words of a local notification: a kind and a count, nothing else. The keys are written out so the key check sees each one.
const keys: Record<NoticeClass, string> = {
  task: 'mobile.localNotice.task',
  taskUpdate: 'mobile.localNotice.taskUpdate',
  comment: 'mobile.localNotice.comment',
  case: 'mobile.localNotice.case',
  message: 'mobile.localNotice.message',
};

export function noticeWords(cls: NoticeClass, count: number): { title: string; body: string } {
  const { t } = i18n.global;
  return { title: 'iPath', body: t(keys[cls], { n: count }, count) };
}

export const noticeChannelName = (): string => i18n.global.t('mobile.localNotice.channel');
