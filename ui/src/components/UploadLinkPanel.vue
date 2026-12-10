<script lang="ts">
import type { CreatedUploadLink } from '../api/uploadLinks';

// UPLINK3: links made in this browser tab stay in memory (never stored), per case, so the copy icon can hand out a link that still works instead of making a new one each time.
const held = new Map<string, CreatedUploadLink>();
const stillWorks = (link: CreatedUploadLink | undefined) => !!link && Date.parse(link.expiresOn) - Date.now() > 60_000;
</script>

<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { createUploadLink, listUploadLinks } from '../api/uploadLinks';
import { errorMessageKey } from '../account/errorMessages';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { useSystemStatus } from '../session/useSystemStatus';
import { isWindowsBrowser, launchConverter } from '../content/converterLaunch';
import CopyButton from './CopyButton.vue';
import Icon from './Icon.vue';
import ModalDialog from './ModalDialog.vue';

// UPLINK1: "Upload with slide converter" on the case page. A link is made on request and shown once in a dialog (the address holds the ticket in its
// fragment: paste it into the slide converter). The ticket lives in this component's state only and is dropped when the dialog closes.
// UPLINK3: no list of earlier links on the page (they expire by themselves); a small line points to the manual page about the converter and its download.
// R47 (was WSI1): enabled is false while Slide Scan upload is off for the case's group: then nothing about the Slide Converter is shown, not even inactive (the server refuses a new link as well).
const props = withDefaults(defineProps<{ caseId: string; enabled?: boolean }>(), { enabled: true });
const { t, locale } = useI18n();
// CONVURL1: the whole block (and its request) exists only when the installation configured the Slide Converter's download page (App:ConverterUrl).
const converterUrl = computed(() => useSystemStatus().value.converterUrl ?? null);
// SCHEME1: on Windows (and unless the installation switched it off) the main button opens the Slide Converter straight from the browser; the copy icon and the dialog stay for the rest.
const canOpen = computed(() => !!useSystemStatus().value.converterOpen && isWindowsBrowser());
// SCHEME1b: the browser cannot tell whether the Slide Converter is installed (Windows then shows its own "get an app" box). But when the converter opens the link, it uses the
// ticket and the server notes it ("last used"). So after opening, the page asks for that for a few seconds; when it did not happen, the dialog with the link, the explanation and the download page shows.
const waiting = ref(false);
const notOpened = ref(false);
let gone = false;
onBeforeUnmount(() => { gone = true; });
const sleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

async function watchOpened(link: CreatedUploadLink) {
  waiting.value = true;
  const until = Date.now() + 12_000;
  while (!gone && Date.now() < until) {
    await sleep(1_500);
    if (gone) return;
    const rows = await listUploadLinks(props.caseId);
    if (rows.ok && rows.data.some((row) => row.id === link.id && row.lastUsedOn)) {
      waiting.value = false;
      return;
    }
  }

  if (gone) return;
  waiting.value = false;
  notOpened.value = true;
  created.value = link;
}
const created = ref<CreatedUploadLink | null>(null);
const creating = ref(false);
const errorKey = ref('');
const copiedNote = ref(false);


const when = (value: string) => formatDateTime(value, locale.value as Locale);

// A second press while a call is out is ignored: it would make a second link and lose the first ticket.
async function make() {
  if (creating.value) return;
  creating.value = true;
  errorKey.value = '';
  copiedNote.value = false;
  waiting.value = false;
  notOpened.value = false;
  const result = await createUploadLink(props.caseId);
  creating.value = false;
  if (!result.ok) {
    errorKey.value = errorMessageKey(result);
    return;
  }

  held.set(props.caseId, result.data);
  if (canOpen.value) {
    launchConverter(result.data.url);
    void watchOpened(result.data);
    return;
  }

  created.value = result.data;
}

// The icon button: a new link goes straight to the clipboard, without the dialog. When the browser refuses the clipboard, the dialog shows the link as usual (the ticket is never lost).
async function copyNow() {
  if (creating.value) return;
  creating.value = true;
  errorKey.value = '';
  copiedNote.value = false;
  waiting.value = false;
  let link = held.get(props.caseId);
  if (!stillWorks(link)) {
    const result = await createUploadLink(props.caseId);
    if (!result.ok) {
      creating.value = false;
      errorKey.value = errorMessageKey(result);
      return;
    }

    link = result.data;
    held.set(props.caseId, link);
  }

  creating.value = false;
  try {
    await navigator.clipboard.writeText(link!.url);
    copiedNote.value = true;
  } catch {
    created.value = link!;
  }
}

</script>

<template>
  <div v-if="converterUrl && enabled" class="ulink" data-testid="upload-links">
    <h3>{{ t('uplink.title') }}</h3>
    <p v-if="errorKey" class="note bad" role="alert" data-testid="upload-link-error">{{ t(errorKey) }}</p>
    <div class="ulact">
      <button type="button" class="sbtn pri" data-testid="upload-link-make" :disabled="creating" @click="make">{{ t('uplink.button') }}</button>
      <button type="button" class="sbtn ico" data-testid="upload-link-copy-now" :disabled="creating" :title="t('uplink.copyNow')" :aria-label="t('uplink.copyNow')" @click="copyNow"><Icon name="content_copy" size="18" /></button>
    </div>
    <p class="more" data-testid="upload-link-more">{{ t('uplink.more') }} <a class="link" data-testid="upload-link-download" :href="converterUrl" target="_blank" rel="noopener noreferrer">{{ t('uplink.moreLink') }}</a></p>
    <p v-if="waiting" class="note ok" role="status" data-testid="upload-link-launched">{{ t('uplink.launched') }}</p>
    <p v-if="copiedNote" class="note ok" role="status" data-testid="upload-link-copied">{{ t('uplink.copiedNote') }}</p>

    <ModalDialog v-if="created" persistent :title="t('uplink.dialogTitle')" @close="created = null; notOpened = false">
      <div data-testid="upload-link-dialog">
        <p v-if="notOpened" class="note bad" role="status" data-testid="upload-link-notopened">{{ t('uplink.notOpened') }} <a class="link" :href="converterUrl" target="_blank" rel="noopener noreferrer">{{ t('uplink.downloadPage') }}</a></p>
        <p class="note warn" role="status">{{ t('uplink.shownOnce') }} <span data-testid="upload-link-visibility">{{ t('uplink.visibility') }}</span></p>
        <p>{{ t('uplink.explain') }}</p>
        <label class="lbl" for="upload-link-url">{{ t('uplink.label') }}</label>
        <textarea id="upload-link-url" class="inp mono" rows="3" readonly :value="created.url" data-testid="upload-link-url" @focus="($event.target as HTMLTextAreaElement).select()" />
        <div class="copyrow"><CopyButton :text="created.url" :name="t('uplink.copyName')" data-testid="upload-link-copy" /></div>
        <p class="sub">{{ t('uplink.validUntil', { date: when(created.expiresOn) }) }}</p>
        <p class="sub" data-testid="upload-link-dialog-download">{{ t('uplink.noConverter') }} <a class="link" :href="converterUrl" target="_blank" rel="noopener noreferrer">{{ t('uplink.downloadPage') }}</a></p>
      </div>
      <template #footer="{ close }">
        <button type="button" class="sbtn pri" data-testid="upload-link-done" @click="close()">{{ t('uplink.done') }}</button>
      </template>
    </ModalDialog>
  </div>
</template>

<style scoped>
.ulink { margin-top: 18px; padding-top: 14px; border-top: 1px solid var(--line); }
.ulink h3 { margin: 0 0 4px; font-size: 14px; font-weight: 600; }
.ulink .sub { margin: 0 0 10px; }
.ulink .sbtn.pri { margin: 0; padding: 6px 14px; font-size: 13px; }
.ulact { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.ulink .sbtn.ico { margin: 0; padding: 6px 8px; display: inline-flex; align-items: center; justify-content: center; }
.more { margin: 8px 0 0; font-size: 12.5px; color: var(--text-3); }
#upload-link-url { width: 100%; box-sizing: border-box; font-size: 13px; resize: none; overflow-wrap: anywhere; word-break: break-all; }
.copyrow { margin-top: 8px; }
</style>
