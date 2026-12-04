<script setup lang="ts" generic="Row extends { id: string }">
import { ref } from 'vue';
import type { GridHandle } from './gridHandle';
import AppShell from '../components/AppShell.vue';
import AdminCrumb from './AdminCrumb.vue';
import AdminGrid, { type ChipCounts, type GridChip, type GridColumn } from './AdminGrid.vue';
import type { GridRequest } from '../api/admin';

// An admin list page: the app frame around the one AdminGrid. Every slot of the grid (actions, filters, above, cell-<key>) passes through.
withDefaults(defineProps<{
  title: string;
  columns: GridColumn[];
  testid: string;
  rowLink?: ((row: Row) => string) | null;
  load: (request: GridRequest) => Promise<{ ok: true; items: Row[]; total: number } | { ok: false }>;
  chips?: GridChip[];
  loadCounts?: (request: GridRequest) => Promise<ChipCounts | null>;
  searchable?: boolean;
  searchPlaceholder?: string;
  defaultSort?: string;
  // Mockup 15 (2): the breadcrumb above the card (Administration › Section).
  crumbs?: { label: string; to?: string }[];
}>(), { searchable: true, chips: () => [], loadCounts: undefined, searchPlaceholder: '', defaultSort: '', rowLink: null, crumbs: () => [] });
const emit = defineEmits<{ loaded: [] }>();
const grid = ref<GridHandle | null>(null);
defineExpose({ setExtra: (extra: string) => grid.value?.setExtra(extra), reload: () => grid.value?.reload() });
</script>

<template>
  <AppShell>
    <main class="page-wide adminpage">
      <p class="deskonly" role="note">{{ $t('admin.desktopOnly') }}</p>
      <AdminCrumb v-if="crumbs.length" :items="crumbs" />
      <AdminGrid
        ref="grid" :title="title" :columns="columns" :testid="testid" :row-link="rowLink" :load="load" :chips="chips" :load-counts="loadCounts"
        :searchable="searchable" :search-placeholder="searchPlaceholder" :default-sort="defaultSort" @loaded="emit('loaded')"
      >
        <template v-for="(_, name) in $slots" #[name]="slotData" :key="name">
          <slot :name="name" v-bind="slotData || {}" />
        </template>
      </AdminGrid>
      <slot />
    </main>
  </AppShell>
</template>
