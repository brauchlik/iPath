<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getApplications, getCommunity, getSettings, grantApplication, type Application } from '../api/dev';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { devErrorKey } from './devErrors';

const { t, locale } = useI18n();

const loading = ref(true);
const community = ref<{ id: string; name: string } | null>(null);
const noDefault = ref(false);
const applications = ref<Application[]>([]);
const refusal = ref('');
const done = ref('');
const busy = ref(false);

async function load() {
  loading.value = true;
  refusal.value = '';
  const settings = await getSettings();
  if (!settings.ok) {
    refusal.value = devErrorKey(settings, 'admin');
    loading.value = false;
    return;
  }

  const id = settings.data.defaultCommunityId;
  noDefault.value = id === null;
  if (id !== null) {
    const [details, list] = await Promise.all([getCommunity(id), getApplications(id)]);
    community.value = details.ok ? details.data : { id, name: id };
    if (list.ok) {
      applications.value = list.data;
    } else {
      refusal.value = devErrorKey(list, 'admin');
    }
  }

  loading.value = false;
}

async function grant(application: Application) {
  if (!community.value) return;
  busy.value = true;
  done.value = '';
  refusal.value = '';
  const result = await grantApplication(community.value.id, application.id);
  busy.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'admin');
    return;
  }

  done.value = t('dev.applications.granted', { user: application.userName });
  await load();
}

onMounted(load);
</script>

<template>
  <section aria-labelledby="dev-applications" data-testid="dev-applications">
    <h2 id="dev-applications">{{ t('dev.applications.title') }}</h2>
    <div class="tools">
      <span v-if="community">{{ t('dev.applications.community', { name: community.name }) }}</span>
      <button type="button" class="sbtn" :disabled="loading" @click="load">{{ t('dev.reload') }}</button>
    </div>
    <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
    <p v-if="done" class="note ok" role="status">{{ done }}</p>
    <p v-if="loading">{{ t('common.loading') }}</p>
    <p v-else-if="noDefault">{{ t('dev.applications.noDefault') }}</p>
    <template v-else-if="!refusal || applications.length > 0">
      <p v-if="applications.length === 0">{{ t('dev.applications.empty') }}</p>
      <table v-else class="devtable">
        <thead>
          <tr>
            <th>{{ t('dev.applications.appliedOn') }}</th>
            <th>{{ t('dev.applications.userName') }}</th>
            <th>{{ t('dev.applications.name') }}</th>
            <th>{{ t('dev.applications.organisation') }}</th>
            <th>{{ t('dev.applications.country') }}</th>
            <th>{{ t('dev.applications.message') }}</th>
            <th>{{ t('dev.applications.action') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="application in applications" :key="application.id" :data-user="application.userName">
            <td class="nowrap-date">{{ formatShortDate(application.appliedOn, locale as Locale) }}</td>
            <td>{{ application.userName }}</td>
            <td>{{ [application.firstName, application.familyName].filter(Boolean).join(' ') }}</td>
            <td>{{ application.organisation }}</td>
            <td>{{ application.country }}</td>
            <td>{{ application.message }}</td>
            <td>
              <button
                v-if="application.canBeGranted" type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.applications.grant'), user: application.userName })"
                @click="grant(application)"
              >
                {{ t('dev.applications.grant') }}
              </button>
              <span v-else>{{ t('dev.applications.cannotGrant') }}</span>
            </td>
          </tr>
        </tbody>
      </table>
    </template>
  </section>
</template>
