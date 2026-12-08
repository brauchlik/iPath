import type { RouteLocationRaw } from 'vue-router';
import { useRouter } from 'vue-router';
import { followRow, rowAction } from './rowClick';

// UIMOB1: `v-bind="rowLink(to)"` on a row (`<tr>`, `<li>`): the whole row opens `to` (see rowClick.ts), the row gets the `rowlink` class (pointer, hover, press). The row's own link stays.
export function useRowLink() {
  const router = useRouter();
  const handler = (to: RouteLocationRaw) => (event: MouseEvent) => {
    followRow(router, to, rowAction(event, event.currentTarget as Element | null, window.getSelection()?.toString() ?? ''));
  };

  return (to: RouteLocationRaw) => ({ class: 'rowlink', onClick: handler(to), onAuxclick: handler(to) });
}
