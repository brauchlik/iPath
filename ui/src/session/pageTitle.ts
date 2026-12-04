import { ref } from 'vue';

// A page that learns its title from the API (a case, a group) or ends up "not found" sets it here; App.vue clears it on
// every route change and otherwise uses the route's titleKey.
export type PageTitle = { key: string } | { text: string };

export const pageTitle = ref<PageTitle | null>(null);
