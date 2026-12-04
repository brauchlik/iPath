<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { openSourceEntries } from '../content/openSource';
import OpenSourceIcon from './OpenSourceIcon.vue';

// The fixed "Open-source software" credits (ABOUT1, boxes since ABOUT2): the list is src/content/openSource.ts, the full licence texts are the static
// file the UI build copies from THIRD-PARTY-NOTICES.md. Not editable by an admin. The app screen "Open-source licences" can show this component as well.
// No link to the notices in the repository: the repository has no public address in the configuration yet.
const { t } = useI18n();
// ABOUT3: the logos are bundled files (no network at runtime); a box without `logo` shows its icon.
const logoUrls = import.meta.glob<string>('../assets/oss/*.{svg,png}', { eager: true, query: '?url', import: 'default' });
const logoUrl = (file: string): string => logoUrls[`../assets/oss/${file}`] ?? '';
const noticesUrl = `${import.meta.env.BASE_URL}third-party-notices.txt`;
</script>

<template>
  <section class="oss" data-testid="oss-section" aria-labelledby="oss-title">
    <h2 id="oss-title">{{ t('shell.about.oss.title') }}</h2>
    <p class="oss-thanks">{{ t('shell.about.oss.thanks') }}</p>
    <ul class="oss-grid">
      <li v-for="entry in openSourceEntries" :key="entry.name">
        <a class="oss-box" data-testid="oss-entry" :href="entry.url" target="_blank" rel="noopener noreferrer">
          <span class="oss-mark" :class="{ 'oss-mark-logo': entry.logo }" data-testid="oss-mark">
            <img v-if="entry.logo" class="oss-logo" :class="{ 'oss-logo-natural': entry.logoNatural }" :src="logoUrl(entry.logo)" alt="" />
            <OpenSourceIcon v-else :name="entry.icon" />
          </span>
          <span class="oss-name">{{ entry.name }}<span class="sr-only"> {{ t('shell.about.oss.opensNewTab') }}</span></span>
          <span class="oss-use">{{ t(entry.use) }}</span>
          <span class="oss-licence" lang="en">{{ entry.licence }}</span>
        </a>
      </li>
    </ul>
    <p class="oss-full">{{ t('shell.about.oss.more') }} <a class="link" data-testid="oss-notices" :href="noticesUrl" target="_blank" rel="noopener noreferrer">{{ t('shell.about.oss.fullNotices') }}<span class="sr-only"> {{ t('shell.about.oss.opensNewTab') }}</span></a>.</p>
  </section>
</template>
