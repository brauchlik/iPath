<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue';
import { fetchPicture, forgetPicture, pictureDiagnostics, pictureProblemOf, serverPath, transport, type PictureProblem } from '../api/transport';

// A picture of the API: a plain <img> in the web UI (the session cookie goes with it), and in the app an image fetched with the device
// token and shown from an object URL that is revoked when it is replaced or the component goes (no token in an address, ever). The server's addresses
// are absolute (docs/api-for-ui.md 7.5); the app asks for the path only, and only when the address is the paired server's own (MOB7).
const props = defineProps<{ src: string; alt?: string; loading?: 'lazy' | 'eager' }>();
// `error` carries why (a class and a status code, see PictureProblem); a handler that does not care ignores it.
const emit = defineEmits<{ error: [problem: PictureProblem] }>();
const shown = ref<string | null>(null);
const bearer = transport().bearer;
let run = 0;
let held: string | null = null;
let abort: AbortController | null = null;
let fromCache = false;
let shownPath = '';

function fail(problem: PictureProblem) {
  pictureDiagnostics()?.record(problem);
  emit('error', problem);
}

function release() {
  abort?.abort();
  abort = null;
  if (held) URL.revokeObjectURL(held);
  held = null;
  shown.value = null;
}

async function load(path: string, skipCache = false) {
  release();
  const mine = ++run;
  abort = new AbortController();
  // An address that is not the paired server's own is never requested: the placeholder shows (see serverPath).
  const own = serverPath(path);
  if (own === null) {
    fail({ reason: typeof path === 'string' && path !== '' ? 'address' : 'noAddress', status: null });
    return;
  }

  try {
    const picture = await fetchPicture(own, abort.signal, true, skipCache);
    if (mine !== run) {
      URL.revokeObjectURL(picture.objectUrl);
      return;
    }

    held = picture.objectUrl;
    fromCache = picture.cached;
    shownPath = own;
    shown.value = picture.objectUrl;
  } catch (error) {
    if (mine === run) fail(pictureProblemOf(error));
  }
}

// The picture's bytes arrived but cannot be decoded. A stored one is dropped from the copy and asked for from the network, once (it would otherwise be read again,
// and fail again, for as long as the case is kept); bytes that came from the network are "not a picture" (a proxy's page that passed as an answer, a damaged file).
async function cannotDecode() {
  if (fromCache) {
    pictureDiagnostics()?.record({ reason: 'cache', status: null });
    const mine = run;
    await forgetPicture(shownPath);
    if (mine === run) void load(props.src, true);
    return;
  }

  fail({ reason: 'notAPicture', status: null });
}

watch(() => props.src, (path) => { if (bearer) void load(path); }, { immediate: true });
onBeforeUnmount(() => {
  run++;
  release();
});
</script>

<template>
  <img v-if="!bearer" :src="src" :alt="alt ?? ''" :loading="loading" @error="emit('error', { reason: 'network', status: null })">
  <img v-else-if="shown" :src="shown" :alt="alt ?? ''" @error="void cannotDecode()">
  <span v-else class="media-wait" aria-hidden="true" />
</template>
