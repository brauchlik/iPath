import { ref } from 'vue';
import type { LiveEvent } from '@ui/notifications/liveStream';

// The banner a live event shows while the app is open: ids only (the stream never carries content), so it names the group and offers to open it.
export interface Banner {
  seq: number;
  kind: 'case' | 'comment';
  groupId: string;
  caseId: string;
}

export const banner = ref<Banner | null>(null);
let seq = 0;

export function showBanner(event: LiveEvent): void {
  if (event.type === 'case-posted') banner.value = { seq: ++seq, kind: 'case', groupId: event.groupId, caseId: event.caseId };
  else if (event.type === 'comment-posted') banner.value = { seq: ++seq, kind: 'comment', groupId: event.groupId, caseId: event.caseId };
}

export const dismissBanner = (): void => {
  banner.value = null;
};
