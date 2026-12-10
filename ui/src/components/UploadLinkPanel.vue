<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { createUploadLink, listUploadLinks, revokeUploadLink, type CreatedUploadLink, type UploadLinkRow } from '../api/uploadLinks';
import { errorMessageKey } from '../account/errorMessages';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { useSystemStatus } from '../session/useSystemStatus';
import ConfirmDialog from './ConfirmDialog.vue';
import CopyButton from './CopyButton.vue';
import Icon from './Icon.vue';
import ModalDialog from './ModalDialog.vue';

// UPLINK1: "Upload with slide converter" on the case page. A link is made on request and shown once in a dialog (the address holds the ticket in its
// fragment: paste it into the slide converter). The ticket lives in this component's state only and is dropped when the dialog closes; the list below
// shows the case's active links without it, each with Revoke.
// WSI1: enabled is false while Slide Scan upload is off for the case's group: the button is disabled and the plain reason shown (the server refuses a new link as well).
const props = withDefaults(defineProps<{ caseId: string; enabled?: boolean }>(), { enabled: true });
const { t, locale } = useI18n();
// CONVURL1: the whole block (and its request) exists only when the installation configured the Slide Converter's download page (App:ConverterUrl).
const converterUrl = computed(() => useSystemStatus().value.converterUrl ?? null);
const links = ref<UploadLinkRow[]>([]);
const created = ref<CreatedUploadLink | null>(null);
const creating = ref(false);
const errorKey = ref('');
const revoking = ref<UploadLinkRow | null>(null);
const copiedNote = ref(false);

const when = (value: string) => formatDateTime(value, locale.value as Locale);

async function load() {
  const result = await listUploadLinks(props.caseId);
  if (result.ok) links.value = result.data;
}

// A second press while a call is out is ignored: it would make a second link and lose the first ticket.
async function make() {
  if (creating.value) return;
  creating.value = true;
  errorKey.value = '';
  copiedNote.value = false;
  const result = await createUploadLink(props.caseId);
  creating.value = false;
  if (!result.ok) {
    errorKey.value = errorMessageKey(result);
    return;
  }

  created.value = result.data;
  await load();
}

// The icon button: a new link goes straight to the clipboard, without the dialog. When the browser refuses the clipboard, the dialog shows the link as usual (the ticket is never lost).
async function copyNow() {
  if (creating.value) return;
  creating.value = true;
  errorKey.value = '';
  copiedNote.value = false;
  const result = await createUploadLink(props.caseId);
  creating.value = false;
  if (!result.ok) {
    errorKey.value = errorMessageKey(result);
    return;
  }

  try {
    await navigator.clipboard.writeText(result.data.url);
    copiedNote.value = true;
  } catch {
    created.value = result.data;
  }

  await load();
}

async function confirmRevoke() {
  const link = revoking.value;
  revoking.value = null;
  if (!link) return;
  errorKey.value = '';
  const result = await revokeUploadLink(props.caseId, link.id);
  if (!result.ok && result.status !== 404) {
    errorKey.value = errorMessageKey(result);
    return;
  }

  await load();
}

onMounted(() => { if (converterUrl.value) void load(); });
watch(converterUrl, (value, before) => { if (value && !before) void load(); });
</script>

<template>
  <div v-if="converterUrl" class="ulink" data-testid="upload-links">
    <h3>{{ t('uplink.title') }}</h3>
    <p class="sub">{{ t('uplink.intro') }}</p>
    <p v-if="!enabled" class="note warn" role="status" data-testid="upload-link-off">{{ t('error.Slides.NotEnabled') }}</p>
    <p v-if="errorKey" class="note bad" role="alert" data-testid="upload-link-error">{{ t(errorKey) }}</p>
    <div class="ulact">
      <button type="button" class="sbtn pri" data-testid="upload-link-make" :disabled="creating || !enabled" @click="make">{{ t('uplink.button') }}</button>
      <button type="button" class="sbtn ico" data-testid="upload-link-copy-now" :disabled="creating || !enabled" :title="t('uplink.copyNow')" :aria-label="t('uplink.copyNow')" @click="copyNow"><Icon name="content_copy" size="18" /></button>
      <a class="link" data-testid="upload-link-download" :href="converterUrl" target="_blank" rel="noopener noreferrer">{{ t('uplink.download') }}</a>
    </div>
    <p v-if="copiedNote" class="note ok" role="status" data-testid="upload-link-copied">{{ t('uplink.copiedNote') }}</p>

    <ul v-if="links.length > 0" class="draftlist ulinks" data-testid="upload-link-list">
      <li v-for="link in links" :key="link.id" :data-link="link.id">
        <span>
          <b class="mono">{{ link.displayPrefix }}…</b>
          <small>{{ t('uplink.created', { date: when(link.createdOn), name: link.createdBy.displayName ?? t('uplink.someone') }) }}</small>
          <small>{{ t('uplink.expires', { date: when(link.expiresOn) }) }} · {{ link.lastUsedOn ? t('uplink.lastUsed', { date: when(link.lastUsedOn) }) : t('uplink.neverUsed') }}</small>
        </span>
        <button type="button" class="sbtn dng" data-testid="upload-link-revoke" @click="revoking = link">{{ t('uplink.revoke') }}</button>
      </li>
    </ul>

    <ModalDialog v-if="created" persistent :title="t('uplink.dialogTitle')" @close="created = null">
      <div data-testid="upload-link-dialog">
        <p class="note warn" role="status">{{ t('uplink.shownOnce') }} <span data-testid="upload-link-visibility">{{ t('uplink.visibility') }}</span></p>
        <p>{{ t('uplink.explain') }}</p>
        <label class="lbl" for="upload-link-url">{{ t('uplink.label') }}</label>
        <textarea id="upload-link-url" class="inp mono" rows="3" readonly :value="created.url" data-testid="upload-link-url" @focus="($event.target as HTMLTextAreaElement).select()" />
        <div class="copyrow"><CopyButton :text="created.url" :name="t('uplink.copyName')" data-testid="upload-link-copy" /></div>
        <p class="sub">{{ t('uplink.validUntil', { date: when(created.expiresOn) }) }}</p>
      </div>
      <template #footer="{ close }">
        <button type="button" class="sbtn pri" data-testid="upload-link-done" @click="close()">{{ t('uplink.done') }}</button>
      </template>
    </ModalDialog>

    <ConfirmDialog
      v-if="revoking" :title="t('uplink.revokeTitle')" :message="t('uplink.revokeMessage', { prefix: revoking.displayPrefix })"
      :confirm-label="t('uplink.revoke')" @confirm="confirmRevoke" @cancel="revoking = null"
    />
  </div>
</template>

<style scoped>
.ulink { margin-top: 18px; padding-top: 14px; border-top: 1px solid var(--line); }
.ulink h3 { margin: 0 0 4px; font-size: 14px; font-weight: 600; }
.ulink .sub { margin: 0 0 10px; }
.ulink .sbtn.pri { margin: 0; padding: 6px 14px; font-size: 13px; }
.ulact { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.ulink .sbtn.ico { margin: 0; padding: 6px 8px; display: inline-flex; align-items: center; justify-content: center; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; }
.ulinks { margin-top: 12px; }
.ulinks li { grid-template-columns: minmax(0, 1fr) auto; }
.ulinks small { display: block; color: var(--text-3); margin-top: 2px; }
.ulinks .sbtn { margin: 0; padding: 4px 10px; }
#upload-link-url { width: 100%; box-sizing: border-box; font-size: 13px; resize: none; overflow-wrap: anywhere; word-break: break-all; }
.copyrow { margin-top: 8px; }
</style>
