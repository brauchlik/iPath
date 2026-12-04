import { computed, onBeforeUnmount, ref, watch, type Ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router';

// Pending changes of every membership grid on screen, by grid. Leaving (another route, another tab of a detail page, closing or
// reloading the window) asks first, but only while something is pending.
const pending = ref(new Map<symbol, number>());

export const shouldWarn = (total: number) => total > 0;
export const totalPending = (counts: Iterable<number>) => [...counts].reduce((sum, n) => sum + n, 0);

const total = computed(() => totalPending(pending.value.values()));

export const hasPendingChanges = () => shouldWarn(total.value);

export function confirmLeave(message: (n: number) => string): boolean {
  return !shouldWarn(total.value) || window.confirm(message(total.value));
}

export function useUnsavedGuard(count: Ref<number>) {
  const { t } = useI18n();
  const id = Symbol('grid');
  const beforeUnload = (event: BeforeUnloadEvent) => {
    if (shouldWarn(count.value)) event.preventDefault();
  };
  const message = (n: number) => t('membership.unsaved', n);

  watch(count, (n) => {
    const next = new Map(pending.value);
    if (n > 0) next.set(id, n);
    else next.delete(id);
    pending.value = next;
  }, { immediate: true });
  window.addEventListener('beforeunload', beforeUnload);
  onBeforeRouteLeave(() => confirmLeave(message));
  // The same page at another address (a detail page's tab or person, Back and Forward included). A query change is the grid's own
  // paging and search.
  onBeforeRouteUpdate((to, from) => to.path === from.path || confirmLeave(message));
  onBeforeUnmount(() => {
    window.removeEventListener('beforeunload', beforeUnload);
    const next = new Map(pending.value);
    next.delete(id);
    pending.value = next;
  });
}
