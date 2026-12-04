<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getServerInfo, type ServerInfo } from '../api/system';
import BuildLine from '../components/BuildLine.vue';

// Mockup 18, Server tab (developers only), read only: the version, the file size limit, the paths with a mark, the storage profiles and
// all configuration keys behind a fold. The server sends a fixed list of keys and masks every secret; this page shows what it gets.
const { t } = useI18n();
const info = ref<ServerInfo | null>(null);
const failed = ref(false);
const megabytes = (bytes: number) => `${Math.round(bytes / (1024 * 1024))} MB`;

onMounted(async () => {
  const result = await getServerInfo();
  if (result.ok) info.value = result.data;
  else failed.value = true;
});
</script>

<template>
  <section class="gcard" data-testid="system-server">
    <p v-if="failed" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="!info" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-else>
      <div class="shead"><h2>{{ t('admin.system.server.title') }}</h2></div>
      <dl class="kv">
        <dt>{{ t('admin.system.server.version') }}</dt><dd data-testid="server-version"><BuildLine tight /></dd>
        <dt>{{ t('admin.system.server.maxFile') }}</dt><dd data-testid="server-max-file">{{ megabytes(info.maxUploadBytes) }}</dd>
        <template v-for="p in info.paths" :key="p.name">
          <dt>{{ p.name }}</dt><dd class="mono">{{ p.path }} <span :class="p.exists ? 'ok-ic' : 'bad-ic'" :title="p.exists ? t('admin.system.server.exists') : t('admin.system.server.missing')">{{ p.exists ? '✓' : '✕' }}</span></dd>
        </template>
        <dt>{{ t('admin.system.server.profiles') }}</dt>
        <dd>{{ info.storageProfiles.join(', ') }} · {{ t('admin.system.server.defaultProfile', { id: info.defaultStorageProfile }) }}</dd>
      </dl>
      <details class="fold" data-testid="server-config">
        <summary>{{ t('admin.system.server.allKeys') }}</summary>
        <div class="tscroll">
          <table class="admintable">
            <thead><tr><th scope="col">{{ t('admin.system.server.key') }}</th><th scope="col">{{ t('admin.system.server.value') }}</th></tr></thead>
            <tbody>
              <tr v-for="entry in info.config" :key="entry.key" :data-testid="`server-key-${entry.key}`">
                <td class="mono">{{ entry.key }}</td>
                <td class="mono">{{ entry.secret ? (entry.isSet ? entry.value : t('admin.system.server.notSet')) : (entry.value || t('admin.system.server.notSet')) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </details>
    </template>
  </section>
</template>

<style scoped>
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); }
.shead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.kv { display: grid; grid-template-columns: 200px 1fr; gap: 6px 16px; font-size: 13px; padding: 14px; margin: 0; }
.kv dt { color: var(--text-3); }
.kv dd { margin: 0; overflow-wrap: anywhere; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; }
.ok-ic { color: var(--ok); font-weight: 700; }
.bad-ic { color: var(--bad); font-weight: 700; }
.fold { border-top: 1px solid var(--line); padding: 10px 14px; }
.fold summary { cursor: pointer; font-weight: 600; margin-bottom: 8px; }
</style>
