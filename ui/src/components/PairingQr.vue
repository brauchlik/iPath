<script setup lang="ts">
import { computed } from 'vue';
import qrcode from 'qrcode-generator';

// The pairing QR code, drawn as one SVG path from the library's module matrix: no markup from the library is inserted into the page and
// nothing is fetched. Black modules on white with a four-module quiet zone, so it scans in both themes.
const props = defineProps<{ text: string; label: string }>();
const quiet = 4;

const drawing = computed(() => {
  const qr = qrcode(0, 'M');
  qr.addData(props.text);
  qr.make();
  const count = qr.getModuleCount();
  let path = '';
  for (let row = 0; row < count; row++) {
    for (let column = 0; column < count; column++) {
      if (qr.isDark(row, column)) path += `M${column + quiet} ${row + quiet}h1v1h-1z`;
    }
  }

  return { size: count + quiet * 2, path };
});
</script>

<template>
  <svg
    class="qr" role="img" :aria-label="label" data-testid="pairing-qr"
    :viewBox="`0 0 ${drawing.size} ${drawing.size}`" shape-rendering="crispEdges"
  >
    <rect :width="drawing.size" :height="drawing.size" class="qr-bg" />
    <path :d="drawing.path" class="qr-fg" />
  </svg>
</template>

<style scoped>
.qr { display: block; width: 220px; height: 220px; border: 1px solid var(--line); border-radius: 8px; }
.qr-bg { fill: #fff; }
.qr-fg { fill: #000; }
</style>
