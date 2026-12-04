import { createRouter, createWebHashHistory, type Router } from 'vue-router';
import type { ConnectionKind } from './session/connection';

// Where a connection state sends the person (null: stay). "starting" shows the splash; each status screen has one address.
export function destinationFor(kind: ConnectionKind, path: string): string | null {
  switch (kind) {
    case 'starting':
      return null;
    case 'unpaired':
      return path.startsWith('/pair') ? null : '/pair';
    case 'ready':
      return path === '/' || path.startsWith('/pair') || path.startsWith('/status') || path === '/login' ? '/home' : null;
    default:
      return path === `/status/${kind}` ? null : `/status/${kind}`;
  }
}

export function createAppRouter(): Router {
  return createRouter({
    history: createWebHashHistory(),
    routes: [
      { path: '/', component: () => import('./screens/SplashScreen.vue') },
      { path: '/login', redirect: '/' },
      { path: '/pair', component: () => import('./screens/PairScreen.vue') },
      { path: '/home', component: () => import('./screens/HomeScreen.vue') },
      { path: '/list/new-comments', component: () => import('./screens/ListScreen.vue'), props: { kind: 'newComments' } },
      { path: '/list/new-cases', component: () => import('./screens/ListScreen.vue'), props: { kind: 'newCases' } },
      { path: '/groups/:groupId', component: () => import('./screens/ListScreen.vue'), props: (route) => ({ kind: 'group', groupId: String(route.params.groupId) }) },
      { path: '/cases/:caseId', component: () => import('./screens/CaseScreen.vue') },
      { path: '/cases/:caseId/images/:imageId', component: () => import('./screens/CaseScreen.vue') },
      { path: '/tasks', component: () => import('./screens/TasksScreen.vue') },
      { path: '/notifications', component: () => import('./screens/NotificationsScreen.vue') },
      { path: '/status/:kind', component: () => import('./screens/StatusScreen.vue') },
      { path: '/notices', component: () => import('./screens/NoticesScreen.vue') },
      { path: '/settings', component: () => import('./screens/SettingsScreen.vue') },
      { path: '/:rest(.*)*', redirect: '/home' },
    ],
  });
}
