// Moves the item at `from` to `to` (both in range), returning a new array; the rest keep their order.
export function moveItem<T>(items: readonly T[], from: number, to: number): T[] {
  const copy = [...items];
  if (from === to || from < 0 || to < 0 || from >= copy.length || to >= copy.length) {
    return copy;
  }

  const [moved] = copy.splice(from, 1) as [T];
  copy.splice(to, 0, moved);
  return copy;
}

// What the server is asked to store: the finished files in the order shown. Placeholders of running uploads are never
// part of it; files whose delete is still waiting out its undo window are still on the server, so they go last.
export function orderIds(shown: readonly string[], waitingDeletes: readonly string[]): string[] {
  return [...shown.filter((id) => !waitingDeletes.includes(id)), ...waitingDeletes];
}

// Puts `items` back in the order `keys` names (the last order the server confirmed); keys it does not know keep their relative place at the end.
export function applyOrder<T extends { key: string }>(items: readonly T[], keys: readonly string[]): T[] {
  const rank = (item: T) => {
    const at = keys.indexOf(item.key);
    return at < 0 ? keys.length : at;
  };
  return items.map((item, index) => ({ item, index })).sort((a, b) => rank(a.item) - rank(b.item) || a.index - b.index).map((entry) => entry.item);
}
