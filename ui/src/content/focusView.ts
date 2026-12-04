import { shallowRef } from 'vue';

// The hook for the focus view (UI P4): the image's ⛶ button and the key f call this once something is registered here,
// and are neither shown nor bound while nothing is.
export const focusViewHandler = shallowRef<(() => void) | null>(null);
