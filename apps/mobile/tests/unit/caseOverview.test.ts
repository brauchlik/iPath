// @vitest-environment jsdom
import { beforeEach, describe, expect, it } from 'vitest';
import { createRouter, createWebHashHistory, type Router } from 'vue-router';
import { currentMark, markState, stampEntry, stepsToOverview } from '../../src/screens/caseOverview';

// MOB7 fix round (S3): the overview's place in the history lives in the history entries, so it survives a remount of the case screen and a reload.
const page = { template: '<div />' };
const makeRouter = (): Router => createRouter({
  history: createWebHashHistory(),
  routes: [{ path: '/list', component: page }, { path: '/cases/:caseId', component: page }, { path: '/cases/:caseId/images/:imageId', component: page }],
});
let router: Router;
const overviewMark = () => ({ caseId: 'c1', position: Number((router.options.history.state as { position: number }).position) });

beforeEach(async () => {
  window.history.replaceState(null, '', '#/');
  router = makeRouter();
  await router.push('/list');
  await router.push('/cases/c1');
});

describe('the overview mark in the history entries', () => {
  it('stepsToOverview_AfterATileOpenedTheFile_GoesBackToTheOverviewEntry', async () => {
    const overview = overviewMark();
    await router.push('/cases/c1/images/f1');
    stampEntry(router, overview);
    expect(currentMark(router)).toEqual(overview);
    expect(stepsToOverview(router, 'c1')).toBe(-1);
  });

  it('stepsToOverview_PagingAndFullScreen_KeepTheMark_OnTheSameAndOnTheFollowingEntry', async () => {
    const overview = overviewMark();
    await router.push('/cases/c1/images/f1');
    stampEntry(router, overview);
    await router.push({ path: '/cases/c1/images/f1', query: { focus: '1' }, state: markState(router) });
    await router.replace('/cases/c1/images/f2?focus=1');
    await router.replace('/cases/c1/images/f3?focus=1');
    expect(stepsToOverview(router, 'c1'), 'overview, file, full screen: two steps').toBe(-2);
  });

  it('stepsToOverview_AfterTheScreenIsMountedAgain_NeedsNoMemory', async () => {
    const overview = overviewMark();
    await router.push('/cases/c1/images/f1');
    stampEntry(router, overview);
    // The case screen's own variable is gone (lock curtain, remount): the entry still says where the overview is.
    stampEntry(router, null);
    expect(stepsToOverview(router, 'c1')).toBe(-1);
  });

  it('stepsToOverview_AfterAReload_ASecondRouterOverTheSameHistoryStillKnows', async () => {
    const overview = overviewMark();
    await router.push('/cases/c1/images/f1');
    stampEntry(router, overview);
    const reloaded = makeRouter();
    await reloaded.push(window.location.hash.slice(1));
    expect(stepsToOverview(reloaded, 'c1')).toBe(-1);
  });

  it('stepsToOverview_NoMarkOrAnotherCase_FallsBack', async () => {
    await router.push('/cases/c1/images/f1');
    expect(stepsToOverview(router, 'c1'), 'opened by a link: no overview entry known').toBeNull();
    stampEntry(router, overviewMark());
    expect(stepsToOverview(router, 'other')).toBeNull();
  });

  it('stampEntry_NotDirectlyAfterTheOverview_StampsNothing', async () => {
    const overview = overviewMark();
    await router.push('/cases/c1/images/f1');
    await router.push('/cases/c1/images/f2');
    stampEntry(router, overview);
    expect(currentMark(router)).toBeNull();
  });
});
