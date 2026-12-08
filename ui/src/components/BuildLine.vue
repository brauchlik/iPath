<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { Locale } from '../i18n/locale';
import { formatDate, formatTime } from '../i18n/formatDate';
import { SOURCE_CODE_URL } from '../content/sourceCode';
import { newVersionAvailable, useSystemStatus } from '../session/useSystemStatus';

// VERSION2: which build runs. "Version 0.1.0 · build e74e608e · built 4 Dec 2026 12:30 UTC" from the server's status answer (the commit and the time are
// left out when the server does not know them), and, only when the server serves another web UI than this page runs (UPD1), a second small line
// with the UI build id and a Reload button. One component: the About page and Admin > System show the same line.
defineProps<{ tight?: boolean }>();
const { t, locale } = useI18n();
const ownBuild = __APP_BUILD__;
const status = useSystemStatus();
const version = computed(() => status.value.version ?? __APP_VERSION__);
const commit = computed(() => (status.value.commit && status.value.commit !== 'unknown' ? status.value.commit : ''));
const builtOn = computed(() => {
  const iso = status.value.builtOn;
  if (!iso || Number.isNaN(new Date(iso).getTime())) return '';
  const lang = locale.value as Locale;
  return `${formatDate(iso, lang)} ${formatTime(iso, lang, 'UTC')} UTC`;
});
const stale = computed(() => newVersionAvailable(status.value.uiBuild, ownBuild));
const reload = () => window.location.reload();
</script>

<template>
  <div class="buildline" :class="{ tight }" data-testid="build-line">
    <p class="appver" data-testid="app-version">
      {{ t('shell.info.version', { version }) }}<template v-if="commit"> · {{ t('shell.info.build', { commit }) }}</template><template v-if="builtOn"> · {{ t('shell.info.built', { when: builtOn }) }}</template>
    </p>
    <p v-if="!tight" class="appver" data-testid="source-code">
      <a class="link" :href="SOURCE_CODE_URL" target="_blank" rel="noopener noreferrer">{{ t('shell.info.sourceCode') }}</a>
    </p>
    <p v-if="stale" class="appver" data-testid="ui-build">
      {{ t('shell.info.uiBuild', { id: ownBuild }) }} · {{ t('shell.info.uiOlder') }}
      <button type="button" class="btn ghost" data-testid="ui-build-reload" @click="reload">{{ t('shell.update.reload') }}</button>
    </p>
  </div>
</template>

<style scoped>
.buildline .appver { margin: 28px 0 0; }
.buildline .appver + .appver { margin-top: 6px; }
.buildline.tight .appver { margin: 0; }
.buildline.tight .appver + .appver { margin-top: 6px; }
.buildline button.btn { width: auto; min-width: 0; padding: 2px 12px; margin-left: 8px; }
</style>
