import { createApp } from 'vue';
import App from './App.vue';
import { i18n, startLocale } from './i18n';
import { createAppRouter } from './router';
import { startServices } from './services';
import '@ui/styles/tokens.css';
import '@ui/styles/main.css';
import '@ui/styles/tasks.css';
import './styles/app.css';

await startLocale();
const router = createAppRouter();
createApp(App).use(i18n).use(router).mount('#app');
void startServices(router);
