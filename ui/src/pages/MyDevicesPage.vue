<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { createPairingCode, listDevices, removeDevice, type DeviceRow, type PairingCode } from '../api/devices';
import { errorMessageKey } from '../account/errorMessages';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { pageTitle } from '../session/pageTitle';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import PairingCard from '../components/PairingCard.vue';
import Icon from '../components/Icon.vue';

// "My devices" (MOB1): pair a phone (a QR code and the code in plain view, five minutes; the countdown runs on the seconds the server sent,
// so a wrong clock does not matter) and the list of paired devices with Remove. While a code is shown the list is read every few seconds:
// a device that appears ends the pairing. The code lives in this component only; leaving the page, expiry or "Hide code" drops it.
const { t, locale } = useI18n();
const router = useRouter();
const session = useSession();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const errorKey = ref('');
const devices = ref<DeviceRow[]>([]);
const pairing = ref<PairingCode | null>(null);
const secondsLeft = ref(0);
const creating = ref(false);
const createErrorKey = ref('');
const pairedNow = ref<DeviceRow | null>(null);
const removing = ref<DeviceRow | null>(null);
const removeErrorKey = ref('');
let deadline = 0;
let timer: number | undefined;
let known = new Set<string>();
let ticks = 0;
let follow: number | undefined;

function stop() {
  if (timer !== undefined) window.clearInterval(timer);
  timer = undefined;
}

// A new device is listed as "not used yet" until the phone first calls the server, which can come a moment after the list was read: the list is read
// again every few seconds, for at most half a minute, until the device shows a use (or is gone), so the row does not stay stale.
function followUse(id: string) {
  window.clearInterval(follow);
  let reads = 0;
  follow = window.setInterval(() => {
    void load().then((ok) => {
      if (!ok || !devices.value.some((d) => d.id === id && d.lastUsedOn === null) || ++reads >= 10) {
        window.clearInterval(follow);
        follow = undefined;
      }
    });
  }, 3000);
}

function hide() {
  stop();
  pairing.value = null;
}

async function load(): Promise<boolean> {
  const result = await listDevices();
  if (!result.ok) {
    if (result.status === 401) {
      await session.refresh();
      await router.replace('/login');
      return false;
    }

    errorKey.value = errorMessageKey(result);
    status.value = 'error';
    return false;
  }

  devices.value = result.data;
  status.value = 'ready';
  return true;
}

async function tick() {
  secondsLeft.value = Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
  if (secondsLeft.value <= 0) {
    stop();
    return;
  }

  if (++ticks % 3 === 0 && (await load())) {
    const added = devices.value.find((d) => !known.has(d.id));
    if (added && pairing.value) {
      pairedNow.value = added;
      hide();
      if (added.lastUsedOn === null) followUse(added.id);
    }
  }
}

async function pair() {
  creating.value = true;
  createErrorKey.value = '';
  pairedNow.value = null;
  const result = await createPairingCode();
  creating.value = false;
  if (!result.ok) {
    hide();
    createErrorKey.value = errorMessageKey(result);
    return;
  }

  stop();
  known = new Set(devices.value.map((d) => d.id));
  pairing.value = result.data;
  deadline = Date.now() + result.data.expiresInSeconds * 1000;
  secondsLeft.value = result.data.expiresInSeconds;
  ticks = 0;
  timer = window.setInterval(() => void tick(), 1000);
}

async function confirmRemove() {
  const device = removing.value;
  removing.value = null;
  if (!device) return;
  removeErrorKey.value = '';
  const result = await removeDevice(device.id);
  if (!result.ok && result.status !== 404) {
    removeErrorKey.value = errorMessageKey(result);
    return;
  }

  await load();
}

onMounted(async () => {
  pageTitle.value = { key: 'devices.title' };
  await load();
});

onBeforeUnmount(() => {
  hide();
  window.clearInterval(follow);
});
</script>

<template>
  <AppShell>
    <main class="page-wide" data-testid="devices-page">
      <h1 tabindex="-1">{{ t('devices.title') }}</h1>
      <p class="sub">{{ t('devices.intro') }}</p>
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <div v-else-if="status === 'error'" class="note bad" role="alert">{{ t(errorKey) }}</div>
      <template v-else>
        <section class="grp">
          <h2>{{ t('devices.pairTitle') }}</h2>
          <div class="devbody">
            <div v-if="createErrorKey" class="note bad" role="alert" data-testid="pairing-error">{{ t(createErrorKey) }}</div>
            <div v-if="pairedNow" class="note ok" role="status" data-testid="pairing-done">{{ t('devices.paired', { name: pairedNow.name }) }}</div>
            <PairingCard v-if="pairing" :pairing="pairing" :seconds-left="secondsLeft" @again="pair" @close="hide" />
            <div v-else>
              <button type="button" class="sbtn pri" data-testid="devices-pair" :disabled="creating" @click="pair">{{ t('devices.pair') }}</button>
            </div>
          </div>
        </section>
        <section class="grp">
          <h2>{{ t('devices.listTitle') }}</h2>
          <div v-if="removeErrorKey" class="devbody"><div class="note bad" role="alert">{{ t(removeErrorKey) }}</div></div>
          <div v-if="devices.length === 0" class="devbody"><p class="empty" data-testid="devices-empty">{{ t('devices.empty') }}</p></div>
          <ul v-else class="draftlist devlist" data-testid="devices-list">
            <li v-for="device in devices" :key="device.id" :data-device="device.id">
              <Icon class="sti" name="smartphone" size="20" data-testid="device-icon" />
              <span>
                <b>{{ device.name }}</b>
                <span v-if="device.expired" class="badge" data-testid="device-expired">{{ t('devices.expiredBadge') }}</span>
                <small>
                  {{ t('devices.pairedOn', { date: formatDateTime(device.pairedOn, locale as Locale) }) }} ·
                  {{ device.lastUsedOn ? t('devices.lastUsed', { date: formatDateTime(device.lastUsedOn, locale as Locale) }) : t('devices.neverUsed') }}
                </small>
              </span>
              <button type="button" class="sbtn dng" data-testid="device-remove" @click="removing = device">{{ t('devices.remove') }}</button>
            </li>
          </ul>
        </section>
      </template>
      <ConfirmDialog
        v-if="removing" :title="t('devices.removeTitle')" :message="t('devices.removeMessage', { name: removing.name })"
        :confirm-label="t('devices.remove')" @confirm="confirmRemove" @cancel="removing = null"
      />
    </main>
  </AppShell>
</template>

<style scoped>
/* The reading width of the content pages (`.cpage`, 720 px), centred by .page-wide; `.page-wide` comes later in main.css and would win over `.cpage`. */
.page-wide { max-width: 720px; }
.devbody { padding: 14px; display: flex; flex-direction: column; gap: 12px; }
.devbody .note, .devbody .empty { margin: 0; }
.devbody > div > .sbtn { padding: 6px 14px; font-size: 13px; margin: 0; }
.devlist { border: 0; border-radius: 0; background: none; }
.devlist .sbtn { margin: 0; padding: 4px 10px; }
.devlist small { display: block; color: var(--text-3); margin-top: 2px; }
.devlist .sti { justify-self: center; }
</style>
