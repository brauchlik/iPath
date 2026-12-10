<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { PublicPage } from '../api/news';
import ContentBody from './ContentBody.vue';
import BuildLine from './BuildLine.vue';
import OpenSourceSection from './OpenSourceSection.vue';
import { SOURCE_CODE_URL } from '../content/sourceCode';
import { useSystemStatus } from '../session/useSystemStatus';

// The inside of About and Help (ABOUT1): the admin page of that name when there is one (the same Markdown body as /p/<name>), else a short default text.
// About ends with the fixed open-source credits; Help ends with the contact address.
const props = defineProps<{ kind: 'about' | 'help'; status: 'loading' | 'ready' | 'missing' | 'error'; page: PublicPage | null; contact: string | null }>();
const { t } = useI18n();
// MANLINK1: About points to the user manual unless the installation switched the link off. The project's source code, discussions and issues are linked from the repository address in one place (content/sourceCode.ts).
const manualUrl = computed(() => useSystemStatus().value.manualUrl ?? null);
// CONVURL1: the download page of the Slide Converter, only when the installation configured it (App:ConverterUrl).
const converterUrl = computed(() => useSystemStatus().value.converterUrl ?? null);
</script>

<template>
  <div class="cpage" data-testid="info-page">
    <ContentBody v-if="status === 'ready' && page" status="ready" :page="page" />
    <template v-else>
      <h1 tabindex="-1">{{ props.kind === 'help' ? t('shell.info.help.title') : t('shell.info.about.title') }}</h1>
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else class="sub" data-testid="info-default">{{ props.kind === 'help' ? t('shell.info.later') : t('shell.info.about.default') }}</p>
    </template>
    <p v-if="contact" data-testid="help-contact">{{ t('shell.info.contact') }} <a class="link" :href="`mailto:${encodeURIComponent(contact)}`">{{ contact }}</a></p>
    <section v-if="props.kind === 'about'" class="oss about-links" data-testid="about-links" aria-labelledby="about-links-title">
      <h2 id="about-links-title">{{ t('shell.info.links.title') }}</h2>
      <ul>
        <li><a class="link" :href="SOURCE_CODE_URL" target="_blank" rel="noopener noreferrer">{{ t('shell.info.links.code') }}</a></li>
        <li><a class="link" :href="`${SOURCE_CODE_URL}/discussions`" target="_blank" rel="noopener noreferrer">{{ t('shell.info.links.discussions') }}</a></li>
        <li><a class="link" :href="`${SOURCE_CODE_URL}/issues`" target="_blank" rel="noopener noreferrer">{{ t('shell.info.links.issues') }}</a></li>
        <li v-if="manualUrl" data-testid="about-manual"><a class="link" :href="manualUrl" target="_blank" rel="noopener" :title="t('shell.nav.manualTip')">{{ t('shell.info.manual') }}</a></li>
        <li v-if="converterUrl" data-testid="about-converter"><a class="link" :href="converterUrl" target="_blank" rel="noopener noreferrer">{{ t('shell.info.converter') }}</a></li>
      </ul>
    </section>
    <OpenSourceSection v-if="props.kind === 'about'" />
    <BuildLine v-if="props.kind === 'about'" />
  </div>
</template>
