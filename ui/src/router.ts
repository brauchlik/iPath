import { defineAsyncComponent } from 'vue';
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router';
import { currentLegacyStep } from './account/legacyStep';
import { adminHome, isAnyAdmin, isSystemAdmin, seesFeedback, seesQuestionnaires, seesSystem } from './session/adminRoles';
import { isDeveloper } from './session/roles';
import { useSession } from './session/useSession';
import HomePage from './pages/HomePage.vue';
import QuestionnaireGate from './admin/QuestionnaireGate.vue';

// The paths the backend's mail links use (api-for-ui.md §2) must stay as they are.
const routes: RouteRecordRaw[] = [
  { path: '/', component: HomePage, meta: { titleKey: 'common.pageTitle.home' } },
  { path: '/login', component: () => import('./pages/LoginPage.vue'), meta: { titleKey: 'account.login.title', guestOnly: true } },
  {
    path: '/account/register',
    component: () => import('./pages/RegisterPage.vue'),
    meta: { titleKey: 'account.register.title', guestOnly: true },
  },
  // An external sign-in whose email matches no account: the user name and the names, then the completion signs in.
  {
    path: '/account/register/:provider(google|oidc)',
    component: () => import('./pages/ExternalRegisterPage.vue'),
    meta: { titleKey: 'account.external.title', guestOnly: true },
  },
  // The weak legacy password step: reachable only with the proof in memory (a reload goes back to sign-in).
  {
    path: '/account/new-password',
    component: () => import('./pages/LegacyPasswordPage.vue'),
    meta: { titleKey: 'account.legacy.pageTitle', guestOnly: true, legacyStep: true },
  },
  {
    path: '/account/forgot-password',
    component: () => import('./pages/ForgotPasswordPage.vue'),
    meta: { titleKey: 'account.forgot.pageTitle', guestOnly: true },
  },
  {
    path: '/account/reset-password',
    component: () => import('./pages/ResetPasswordPage.vue'),
    meta: { titleKey: 'account.reset.pageTitle' },
  },
  { path: '/account/check-mail', component: () => import('./pages/CheckMailPage.vue'), meta: { titleKey: 'account.checkMail.title' } },
  {
    path: '/account/confirm-email',
    component: () => import('./pages/ConfirmEmailPage.vue'),
    meta: { titleKey: 'account.confirm.pageTitle' },
  },
  {
    path: '/groups/:groupId',
    component: () => import('./pages/GroupCasesPage.vue'),
    meta: { titleKey: 'shell.caseList.pageTitle', signedIn: true, focusOnQueryChange: false },
  },
  // TASK1c: the group's task desk (moderators and system admins; the server answers 403 to everyone else, the page then says so).
  {
    path: '/groups/:groupId/tasks',
    component: () => import('./pages/GroupTasksPage.vue'),
    meta: { titleKey: 'shell.tasks.groupTitle', signedIn: true },
  },
  // The case wizard (CE1): a new case in a group, or a draft continued.
  {
    path: '/groups/:groupId/new',
    component: () => import('./pages/CaseWizardPage.vue'),
    meta: { titleKey: 'shell.wizard.pageTitle', signedIn: true },
  },
  {
    path: '/cases/:caseId/wizard',
    component: () => import('./pages/CaseWizardPage.vue'),
    meta: { titleKey: 'shell.wizard.pageTitle', signedIn: true },
  },
  // An image open in the case page (UI P3, the address of UI P2's image view): the image in the address, so a reload and
  // a link keep it; stepping keeps the focus where it is.
  {
    path: '/cases/:caseId/images/:imageId',
    component: () => import('./pages/CaseViewPage.vue'),
    meta: { titleKey: 'shell.case.pageTitle', signedIn: true, focusOnStep: false },
  },
  {
    path: '/cases/:caseId',
    component: () => import('./pages/CaseViewPage.vue'),
    meta: { titleKey: 'shell.case.pageTitle', signedIn: true, focusOnQueryChange: false },
  },
  // The case room (CR1): the invitation link and the room itself; neither needs a sign-in, the server decides.
  { path: '/rooms/join', component: () => import('./pages/RoomJoinPage.vue'), meta: { titleKey: 'shell.room.join.title' } },
  { path: '/rooms/:roomId', component: () => import('./pages/RoomPage.vue'), meta: { titleKey: 'shell.room.title' } },
  { path: '/drafts', component: () => import('./pages/MyDraftsPage.vue'), meta: { titleKey: 'shell.drafts.title', signedIn: true } },
  { path: '/my/groups', component: () => import('./pages/MyGroupsPage.vue'), meta: { titleKey: 'shell.nav.myGroups', signedIn: true } },
  { path: '/my/new-cases', component: () => import('./pages/AcrossGroupsPage.vue'), props: { mode: 'newCases' }, meta: { titleKey: 'shell.nav.newCases', signedIn: true, focusOnQueryChange: false } },
  { path: '/my/new-comments', component: () => import('./pages/AcrossGroupsPage.vue'), props: { mode: 'newComments' }, meta: { titleKey: 'shell.nav.newComments', signedIn: true, focusOnQueryChange: false } },
  { path: '/my/cases', component: () => import('./pages/AcrossGroupsPage.vue'), props: { mode: 'mine' }, meta: { titleKey: 'shell.nav.myCases', signedIn: true, focusOnQueryChange: false } },
  { path: '/my/tasks', component: () => import('./pages/MyTasksPage.vue'), meta: { titleKey: 'shell.tasks.myTasks', signedIn: true } },
  { path: '/profile', component: () => import('./pages/MyProfilePage.vue'), meta: { titleKey: 'shell.nav.myProfile', signedIn: true } },
  { path: '/my/notification-settings', component: () => import('./pages/MyNotificationSettingsPage.vue'), meta: { titleKey: 'notif.page.title', signedIn: true } },
  { path: '/account/security', component: () => import('./pages/SecurityPage.vue'), meta: { titleKey: 'security.title', signedIn: true } },
  { path: '/account/devices', component: () => import('./pages/MyDevicesPage.vue'), meta: { titleKey: 'devices.title', signedIn: true } },
  { path: '/upload', component: () => import('./pages/UploadLinkPage.vue'), meta: { titleKey: 'uplink.page.title' } },
  { path: '/news', component: () => import('./pages/NewsPage.vue'), meta: { titleKey: 'news.title' } },
  { path: '/p/:name', component: () => import('./pages/ContentPage.vue'), meta: { titleKey: 'news.pageTitle' } },
  { path: '/about', component: () => import('./pages/InfoPage.vue'), meta: { titleKey: 'shell.info.about.title' } },
  { path: '/help', component: () => import('./pages/InfoPage.vue'), meta: { titleKey: 'shell.info.help.title' } },
  { path: '/admin/groups/new', component: () => import('./pages/AdminGroupNewPage.vue'), meta: { titleKey: 'admin.group.new', signedIn: true, adminOnly: true } },
  // The admin page of one group; the page itself answers "not found" to anyone who is no community or system admin.
  { path: '/admin/groups/:groupId', component: () => import('./pages/AdminGroupPage.vue'), meta: { titleKey: 'shell.drafts.adminTitle', signedIn: true } },
  // QROLE1: the first entry the account sees (a questionnaire admin goes to the questionnaires).
  { path: '/admin', redirect: () => adminHome(useSession().me.value) },
  { path: '/admin/users', component: () => import('./pages/AdminUsersPage.vue'), meta: { titleKey: 'admin.users', signedIn: true, systemAdminOnly: true } },
  { path: '/admin/users/:id/:tab?', component: () => import('./pages/AdminUserPage.vue'), meta: { titleKey: 'admin.users', signedIn: true, systemAdminOnly: true } },
  { path: '/admin/groups', component: () => import('./pages/AdminGroupsPage.vue'), meta: { titleKey: 'admin.groups', signedIn: true, adminOnly: true } },
  { path: '/admin/communities', component: () => import('./pages/AdminCommunitiesPage.vue'), meta: { titleKey: 'admin.communities', signedIn: true, adminOnly: true } },
  { path: '/admin/communities/:id', component: () => import('./pages/AdminCommunityPage.vue'), meta: { titleKey: 'admin.communities', signedIn: true, adminOnly: true } },
  { path: '/admin/questionnaires', component: QuestionnaireGate, props: { page: defineAsyncComponent(() => import('./pages/AdminQuestionnairesPage.vue')) }, meta: { titleKey: 'admin.questionnaires', signedIn: true, questionnaireAccess: true } },
  { path: '/admin/questionnaires/:id/:tab?', component: QuestionnaireGate, props: { page: defineAsyncComponent(() => import('./pages/AdminQuestionnairePage.vue')) }, meta: { titleKey: 'admin.questionnaires', signedIn: true, questionnaireAccess: true } },
  { path: '/admin/email/:tab?', component: () => import('./pages/AdminEmailPage.vue'), meta: { titleKey: 'admin.email.title', signedIn: true, systemAdminOnly: true } },
  { path: '/admin/system/:tab?', component: () => import('./pages/AdminSystemPage.vue'), meta: { titleKey: 'admin.system.title', signedIn: true, systemAccess: true } },
  { path: '/admin/content/:tab?', component: () => import('./pages/AdminContentPage.vue'), meta: { titleKey: 'content.title', signedIn: true, systemAdminOnly: true } },
  { path: '/admin/feedback', component: () => import('./pages/AdminFeedbackPage.vue'), meta: { titleKey: 'feedback.nav', signedIn: true, feedbackAccess: true } },
  { path: '/dev', component: () => import('./pages/DevToolsPage.vue'), meta: { titleKey: 'dev.title', developerOnly: true } },
  { path: '/dev/errors', component: () => import('./pages/DevErrorsPage.vue'), meta: { titleKey: 'dev.errors.title', developerOnly: true } },
  { path: '/dev/design', component: () => import('./pages/DesignCatalogPage.vue'), meta: { titleKey: 'dev.title', developerOnly: true } },
  {
    path: '/:pathMatch(.*)*',
    name: 'not-found',
    component: () => import('./pages/NotFoundPage.vue'),
    meta: { titleKey: 'common.notFound.title' },
  },
];

// A function, not a module-level router: createWebHistory() reads the address when it is called, and the link
// fragment must be gone by then (see main.ts), or the router writes it back into the address bar.
export function createAppRouter() {
  const router = createRouter({ history: createWebHistory(), routes });
  router.beforeEach((to) => {
    const me = useSession().me.value;
    if (to.meta.guestOnly && me) {
      return '/';
    }

    if (to.meta.legacyStep && !currentLegacyStep()) {
      return { path: '/login', replace: true };
    }

    if (to.meta.signedIn && !me) {
      return '/login';
    }

    // Everyone else, signed out included, gets the ordinary "page not found" at the same address: no hint that the
    // page exists, no redirect to sign-in. The server checks every call the page makes anyway.
    if (to.meta.developerOnly && !isDeveloper(me)) {
      return { name: 'not-found', params: { pathMatch: to.path.slice(1).split('/') }, query: to.query, hash: to.hash, replace: true };
    }

    if ((to.meta.adminOnly && !isAnyAdmin(me)) || (to.meta.systemAdminOnly && !isSystemAdmin(me)) || (to.meta.feedbackAccess && !seesFeedback(me)) || (to.meta.systemAccess && !seesSystem(me))
      || (to.meta.questionnaireAccess && !seesQuestionnaires(me))) {
      return { name: 'not-found', params: { pathMatch: to.path.slice(1).split('/') }, query: to.query, hash: to.hash, replace: true };
    }

    return true;
  });
  return router;
}

declare module 'vue-router' {
  interface RouteMeta {
    titleKey?: string;
    guestOnly?: boolean;
    signedIn?: boolean;
    developerOnly?: boolean;
    adminOnly?: boolean;
    systemAdminOnly?: boolean;
    // System admin or developer.
    feedbackAccess?: boolean;
    // S1: the System page, system admin or developer.
    systemAccess?: boolean;
    // QROLE1: the questionnaires, system admin or questionnaire admin.
    questionnaireAccess?: boolean;
    legacyStep?: boolean;
    // false: the page places the focus itself when only the query changes (the case view's ?folder=).
    focusOnQueryChange?: boolean;
    // false: moving between addresses of this same route (the image view's steps) leaves the focus to the page.
    focusOnStep?: boolean;
  }
}
