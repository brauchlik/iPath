<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import en from '../locales/en.json';
import { loaders } from '../i18n';
import { localeNames, supportedLocales, type Locale } from '../i18n/locale';
import { saveSystemSettings, type SystemSettings } from '../api/system';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from './failText';
import SwitchControl from './SwitchControl.vue';

// Mockup 18, Languages tab: the languages the app ships, each with its code, the share translated and an "active" switch; English is the
// source and always on. Active languages are offered to users; no translating in iPath (it happens in Weblate). The share is counted from
// the language files: keys that exist in the language over the keys of English. The save is the same one request as the Settings tab's.
const props = defineProps<{ settings: SystemSettings }>();
const emit = defineEmits<{ saved: [settings: SystemSettings] }>();
const { t } = useI18n();

const activeOf = (settings: SystemSettings) => new Set(settings.activeLanguages ?? supportedLocales);
const active = ref(activeOf(props.settings));
const shares = ref<Partial<Record<Locale, number>>>({ en: 100 });
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const dirty = () => [...supportedLocales].some((code) => active.value.has(code) !== activeOf(props.settings).has(code));
const weblateUrl = 'https://hosted.weblate.org/';

function toggle(code: Locale, on: boolean) {
  const next = new Set(active.value);
  if (on) next.add(code);
  else next.delete(code);
  active.value = next;
}

async function save() {
  saving.value = true;
  message.value = '';
  const result = await saveSystemSettings({ ...props.settings, activeLanguages: supportedLocales.filter((code) => code === 'en' || active.value.has(code)) });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = result.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : failText(t, result);
    return;
  }

  message.value = t('shell.settings.saved');
  emit('saved', result.data);
}

function cancel() {
  active.value = activeOf(props.settings);
  message.value = '';
}

onMounted(async () => {
  const total = Object.keys(en).length;
  for (const code of supportedLocales) {
    if (code === 'en') continue;
    try {
      const messages = (await loaders[code]()).default;
      shares.value = { ...shares.value, [code]: Math.round((Object.keys(messages).filter((key) => key in en).length / total) * 100) };
    } catch {
      // A language file that cannot be read shows no share.
    }
  }
});
</script>

<template>
  <section class="gcard" data-testid="system-languages">
    <div class="lhead">
      <h2>{{ t('admin.system.languages') }}</h2>
      <span class="grow" />
      <a class="link" :href="weblateUrl" target="_blank" rel="noopener" data-testid="system-weblate">{{ t('admin.system.weblate') }} ↗</a>
    </div>
    <div v-for="code in supportedLocales" :key="code" class="lrow" :data-testid="`language-${code}`">
      <div class="slab">
        <b>{{ localeNames[code] }}</b>
        <small>{{ code }}<template v-if="code === 'en'"> · {{ t('admin.system.sourceLanguage') }}</template></small>
      </div>
      <span class="pct" :data-testid="`language-share-${code}`">{{ shares[code] === undefined ? '' : `${shares[code]} %` }}</span>
      <SwitchControl
        :model-value="code === 'en' || active.has(code)" :locked="code === 'en'" :label="t('admin.system.activeLanguage', { language: localeNames[code] })"
        :testid="`language-switch-${code}`" @update:model-value="toggle(code, $event)"
      />
    </div>
    <p class="hint pad">{{ t('admin.system.languagesNote') }}</p>
    <StickySaveBar
      :dirty="dirty()" :saving="saving" :message="message" :failed="bad" save-testid="languages-save" cancel-testid="languages-cancel" message-testid="languages-message"
      @save="save" @cancel="cancel"
    />
  </section>
</template>

<style scoped>
.lhead { display: flex; align-items: center; gap: 10px; padding: 10px 14px; border-bottom: 1px solid var(--line); }
.lhead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.lrow { display: flex; align-items: center; gap: 24px; padding: 11px 18px; border-bottom: 1px solid var(--line); }
.lrow .slab { flex: 1; min-width: 0; }
.lrow .slab b { display: block; font-weight: 600; }
.lrow .slab small { display: block; color: var(--text-3); font-size: 12.5px; margin-top: 2px; line-height: 1.45; }
.hint { color: var(--text-3); font-size: 12.5px; }
.pct { color: var(--text-2); font-size: 13px; min-width: 48px; text-align: right; }
</style>
