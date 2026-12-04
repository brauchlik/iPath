<script setup lang="ts">
import { useI18n } from 'vue-i18n';

// R45: the one loading state of every table and list (AdminGrid, the membership grid on it, CaseList). The host (the table's container)
// gets the class `busy-host` and `:aria-busy="loading"`; this component goes inside it. While `loading` there is a thin indeterminate line
// along the host's top edge and a polite, visually hidden "Loading" status. With `skeleton` (the first load: no rows yet) it also draws
// calm placeholder rows of the final row height, so nothing jumps when the rows arrive. The caller decides when each applies and never
// shows an empty state while a first answer is still outstanding. No spinner; with prefers-reduced-motion the line and the rows stand still.
withDefaults(defineProps<{
  loading: boolean;
  skeleton?: boolean;
  // 'table': rows of `cells` bars (an admin grid); 'list': the case list's rows (icon, title and subtitle, meta, date).
  variant?: 'table' | 'list';
  rows?: number;
  cells?: number;
  testid?: string;
}>(), { skeleton: false, variant: 'table', rows: 6, cells: 3, testid: 'busy' });
const { t } = useI18n();
const widths = ['62%', '38%', '50%', '28%', '44%', '34%'];
const barWidth = (row: number, cell: number) => widths[(row * 2 + cell) % widths.length];
</script>

<template>
  <div class="busy-status sr-only" role="status" aria-live="polite" :data-testid="`${testid}-status`">{{ loading ? t('common.loading') : '' }}</div>
  <div v-if="loading" class="busy-line" aria-hidden="true" :data-testid="`${testid}-line`"><span /></div>
  <div v-if="loading && skeleton" class="skel" :class="variant" aria-hidden="true" :data-testid="`${testid}-skeleton`">
    <template v-if="variant === 'table'">
      <div v-for="row in rows" :key="row" class="skel-row" :style="{ gridTemplateColumns: `repeat(${cells}, minmax(0, 1fr))` }" data-skeleton-row>
        <span v-for="cell in cells" :key="cell" class="sk" :style="{ width: barWidth(row, cell) }" />
      </div>
    </template>
    <ul v-else class="caselist">
      <li v-for="row in rows" :key="row" class="crow skel-crow" data-skeleton-row>
        <span class="icons"><span class="sk sk-dot" /></span>
        <span class="t"><span class="sk sk-title" :style="{ width: barWidth(row, 0) }" /><span class="sk sk-sub" :style="{ width: barWidth(row, 1) }" /></span>
        <span class="c2"><span class="sk sk-meta" /></span>
        <span class="c3"><span class="sk sk-meta" /></span>
      </li>
    </ul>
  </div>
</template>

<style>
/* Global on purpose: the host and the placeholder rows reuse the case list's own row grid (main.css), and the host class is set by the callers. */
.busy-host { position: relative; }
.busy-line { position: absolute; z-index: 3; top: 0; left: 0; right: 0; height: 2px; overflow: hidden; border-radius: var(--radius) var(--radius) 0 0; background: var(--accent-soft); pointer-events: none; }
.busy-line span { display: block; height: 100%; width: 40%; background: var(--accent); }
.skel { padding: 0; }
.skel-row { display: grid; align-items: center; gap: 14px; padding: 0 14px; height: var(--skel-row-h, 36px); box-sizing: border-box; border-bottom: 1px solid var(--line); }
.sk { display: block; height: 10px; border-radius: 5px; background-color: color-mix(in srgb, var(--line) 55%, var(--surface)); background-image: linear-gradient(90deg, transparent, color-mix(in srgb, var(--surface) 55%, transparent), transparent); background-size: 200% 100%; background-repeat: no-repeat; }
.sk.sk-filters { height: 36px; flex: 1; border-radius: 6px; }
.sk.sk-dot { width: 10px; height: 10px; border-radius: 50%; }
.skel-crow .sk-title { height: 12px; margin: 4px 0; }
.skel-crow .sk-sub { height: 10px; margin: 4px 0; opacity: .7; }
.skel-crow .sk-meta { width: 70%; height: 10px; margin: 3px 0; }
.skel-crow .c3 .sk-meta { width: 56px; }
.skel-crow .c2, .skel-crow .c3 { gap: 4px; }
@media (prefers-reduced-motion: no-preference) {
  .busy-line span { animation: busy-slide 1.3s ease-in-out infinite; }
  .sk { animation: busy-shimmer 1.6s ease-in-out infinite; }
}
@media (prefers-reduced-motion: reduce) {
  .busy-line span { width: 100%; opacity: .55; }
}
@keyframes busy-slide { from { transform: translateX(-100%); } to { transform: translateX(250%); } }
@keyframes busy-shimmer { from { background-position: 200% 0; } to { background-position: -200% 0; } }
</style>
