import type { RouteLocationRaw, Router } from 'vue-router';

// UIMOB1: a row with one clear target opens it on a click anywhere in the row. The name in the row stays a real link (middle click, new tab, Enter, focus ring); this is only the
// rest of the row. Anything interactive in the row keeps its own action: a click on it is not the row's. A click with ctrl, meta or shift, and a middle click, open the target in a
// new tab, as the link would; a click that ends a text selection does nothing.
const own = 'a, button, input, select, textarea, label, summary, [role="button"], [role="switch"], [role="checkbox"], [role="link"], [contenteditable="true"]';

export type RowAction = 'open' | 'tab' | null;

export interface RowEvent {
  type: string;
  button: number;
  target: EventTarget | null;
  defaultPrevented: boolean;
  ctrlKey: boolean;
  metaKey: boolean;
  shiftKey: boolean;
  altKey: boolean;
}

// What a click (or middle click, `auxclick`) in a row does: 'open' (the app's own navigation), 'tab' (a new tab) or null (nothing: the click belongs to something else).
// `row` limits the interactive-element check to the inside of the row; `selection` is the text selected right now.
export function rowAction(event: RowEvent, row: Element | null = null, selection = ''): RowAction {
  if (event.defaultPrevented) return null;
  const target = event.target as Element | null;
  const hit = target && typeof target.closest === 'function' ? target.closest(own) : null;
  if (hit && (!row || row.contains(hit))) return null;
  if (event.type === 'auxclick') return event.button === 1 ? 'tab' : null;
  if (event.button !== 0 || event.altKey) return null;
  if (event.ctrlKey || event.metaKey || event.shiftKey) return 'tab';
  return selection.trim() === '' ? 'open' : null;
}

export function followRow(router: Router, to: RouteLocationRaw, action: RowAction): void {
  if (action === 'open') void router.push(to);
  else if (action === 'tab') window.open(router.resolve(to).href, '_blank', 'noopener');
}
