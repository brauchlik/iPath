import { onBeforeUnmount, onMounted, watch, type Ref } from 'vue';
import { isTypingTarget, levelMove, swipeMove, type LevelMove } from './browse';

export interface LevelKeys {
  move: (move: LevelMove) => void;
  // Further single keys of the level (the image view's i and c), without modifiers. A handler that returns false
  // leaves the key to the move (Escape closes a panel first, then goes up).
  keys?: Record<string, () => boolean | void>;
  // The element a phone swipe is read on.
  swipeOn?: Ref<HTMLElement | null>;
}

// The window listener runs after the focused element's own handler, so a widget that uses the arrows itself (the
// gallery's tiles) calls preventDefault and keeps them.
export function useLevelKeys(options: LevelKeys) {
  function onKey(event: KeyboardEvent) {
    // A modal dialog (the person card) owns the keyboard while it is open: its Esc closes it, nothing else moves.
    if (event.defaultPrevented || event.isComposing || isTypingTarget(event.target) || document.querySelector('dialog[open]')) return;
    const extra = !event.altKey && !event.ctrlKey && !event.metaKey ? options.keys?.[event.key] : undefined;
    if (extra && extra() !== false) {
      event.preventDefault();
      return;
    }

    const move = levelMove(event);
    if (move) {
      event.preventDefault();
      options.move(move);
    }
  }

  let start: { x: number; y: number; t: number } | null = null;
  function onTouchStart(event: TouchEvent) {
    const touch = event.touches[0];
    // A stroke on a picture that is zoomed in pans it, it never pages.
    const zoomedIn = event.target instanceof Element && event.target.closest('[data-zoomed="true"]') !== null;
    start = event.touches.length === 1 && touch && !isTypingTarget(event.target) && !zoomedIn ? { x: touch.clientX, y: touch.clientY, t: event.timeStamp } : null;
  }

  function onTouchEnd(event: TouchEvent) {
    const touch = event.changedTouches[0];
    if (!start || !touch) return;
    const move = swipeMove(touch.clientX - start.x, touch.clientY - start.y, event.timeStamp - start.t);
    start = null;
    if (move) options.move(move);
  }

  function bind(element: HTMLElement | null, previous?: HTMLElement | null) {
    previous?.removeEventListener('touchstart', onTouchStart);
    previous?.removeEventListener('touchend', onTouchEnd);
    element?.addEventListener('touchstart', onTouchStart, { passive: true });
    element?.addEventListener('touchend', onTouchEnd, { passive: true });
  }

  onMounted(() => window.addEventListener('keydown', onKey));
  if (options.swipeOn) {
    watch(options.swipeOn, (element, previous) => bind(element, previous), { immediate: true });
  }

  onBeforeUnmount(() => {
    window.removeEventListener('keydown', onKey);
    bind(null, options.swipeOn?.value);
  });
}
