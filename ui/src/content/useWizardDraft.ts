import { onBeforeUnmount, watch, type Ref } from 'vue';
import { useRouter } from 'vue-router';
import { discardCase, getCase } from '../api/content';
import type { CaseImage } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { draftNotice } from './draftNotice';
import { filesChanged, livePause } from './liveUpdates';

export interface WizardDraftState {
  caseId: Ref<string | null>;
  version: Ref<number>;
  images: Ref<CaseImage[]>;
  failureKey: Ref<string>;
  groupId: () => string;
}

// What both case wizards do with the draft once it exists: keep its version in step with the image changes (the server counts every
// upload), leave to where the user came from, and discard it.
export function useWizardDraft(state: WizardDraftState) {
  const router = useRouter();
  let refreshing: Promise<void> = Promise.resolve();

  function imagesChanged(changed: CaseImage[]) {
    state.images.value = changed;
    const id = state.caseId.value;
    if (!id) return;
    refreshing = refreshing.then(async () => {
      const result = await getCase(id);
      if (result.ok) state.version.value = result.data.version;
    });
  }

  // UPLOAD2: files were stored in or removed from the draft from elsewhere (an upload link, another session): the upload step shows what the server holds now, and the version follows. A burst is one read.
  let filesTimer: ReturnType<typeof setTimeout> | null = null;
  watch(filesChanged, (change) => {
    const id = state.caseId.value;
    if (!change || !id || change.caseId !== id) return;
    if (filesTimer !== null) clearTimeout(filesTimer);
    filesTimer = setTimeout(() => {
      filesTimer = null;
      refreshing = refreshing.then(async () => {
        const result = await getCase(id);
        if (!result.ok || state.caseId.value !== id) return;
        state.images.value = result.data.images;
        state.version.value = result.data.version;
      });
    }, livePause);
  });
  onBeforeUnmount(() => {
    if (filesTimer !== null) clearTimeout(filesTimer);
  });

  async function leave() {
    const previous = router.options.history.state.back;
    if (typeof previous === 'string' && !previous.endsWith('/new') && !previous.endsWith('/wizard')) await router.push(previous);
    else await router.push(`/groups/${state.groupId()}`);
  }

  async function discard() {
    if (!state.caseId.value) return;
    const result = await discardCase(state.caseId.value);
    if (!result.ok && result.status !== 404) {
      state.failureKey.value = errorMessageKey(result);
      return;
    }

    draftNotice.value = null;
    await router.push(`/groups/${state.groupId()}`);
  }

  return { imagesChanged, settled: () => refreshing, leave, discard };
}

export function withTemplate(description: string, template: string | null): string {
  if (!template) return description;
  return description.trim() ? `${description.trimEnd()}\n\n${template}` : template;
}
