import { createApp } from 'vue';
import PrimeVue from 'primevue/config';
import App from './App.vue';
import { takeLinkFragment } from './account/linkFragment';
import { installClientErrorListeners } from './feedback/recent';
import { i18n, startLocale } from './i18n';
import { createAppRouter } from './router';
import { followAccountLanguage } from './session/accountLanguage';
import { refreshSystemStatus } from './session/useSystemStatus';
import { installUpdateReload } from './session/updateReload';
import { useRegistration } from './account/useRegistration';
import { useSession } from './session/useSession';
import './styles/tokens.css';
import './styles/main.css';
import './styles/admin.css';
import './styles/tasks.css';

installClientErrorListeners(window);

// Before anything else, so the router never sees the token and the address bar loses it at once.
takeLinkFragment(window.location, window.history);
// A mail link opened in a tab already showing the app is only a hash change; reload so the step above runs again.
window.addEventListener('hashchange', () => {
  if (window.location.hash.includes('token=')) {
    window.location.reload();
  }
});

// Loaded before the first paint, so "Create an account" does not pop in a moment later.
await Promise.all([startLocale(), useSession().refresh(), refreshSystemStatus(), useRegistration().ready()]);
// UIMOB2: a signed-in session starts in the account's language (when it has one and the system still offers it).
await followAccountLanguage();

// Unstyled: PrimeVue only brings behaviour; the look is ours (admin.css). Components are imported where they are used.
const router = createAppRouter();
installUpdateReload(window, router);
createApp(App).use(PrimeVue, { unstyled: true }).use(i18n).use(router).mount('#app');
