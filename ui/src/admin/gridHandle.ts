// What a list page may ask of its grid: pick the extra filter (the community) or load again.
export interface GridHandle {
  setExtra: (extra: string) => void;
  reload: () => Promise<void> | void;
}
