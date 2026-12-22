// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';

vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  getCommentForms: () => Promise.resolve({ ok: true, data: { site: null, matchedAt: null, forms: [] } }),
  postComment: vi.fn(), editComment: vi.fn(), lockComment: vi.fn(), revealHiddenOpinions: vi.fn(),
}));

const { default: PersonName } = await import('../../src/components/PersonName.vue');
const { default: CaseDiscussion } = await import('../../src/components/CaseDiscussion.vue');
const { shownUserName } = await import('../../src/content/personCard');

const address = 'old.person@old-ipath.localhost';
const mounted: { app: App; root: HTMLElement }[] = [];
const i18n = () => createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { shell: { person: { ipathUser: 'iPath user', open: 'Open {name}' } } } } });

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

const mount = (render: () => ReturnType<typeof h>) => {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render });
  app.use(i18n()).mount(root);
  mounted.push({ app, root });
  return root;
};

const flush = async () => {
  for (let i = 0; i < 5; i++) await nextTick();
};

describe('shownUserName', () => {
  it.each([
    ['jdoe', 'jdoe'],
    [address, null],
    ['a@b', null],
    ['', null],
    [null, null],
    [undefined, null],
  ])('shownUserName_%s_Is_%s', (input, expected) => {
    expect(shownUserName(input as string | null | undefined)).toBe(expected);
  });
});

describe('an address-shaped legacy user name in the lists a member sees', () => {
  it('groupHeaderModerators_AddressShapedName_ShowsIPathUser', () => {
    const moderators = [{ userId: 'm1', userName: address }, { userId: 'm2', userName: null }, { userId: 'm3', userName: 'ada' }];
    const root = mount(() => h('div', moderators.map((m) => h(PersonName, { person: m, key: m.userId }))));
    const names = [...root.querySelectorAll('[data-testid="person-name"]')];

    expect(names.map((n) => n.textContent?.trim())).toEqual(['iPath user', 'iPath user', 'ada']);
    expect(root.innerHTML).not.toContain('@');
  });

  it('caseListOwner_AddressShapedName_ShowsIPathUser', () => {
    const root = mount(() => h(PersonName, { person: { userId: 'o1', userName: address } }));

    expect(root.textContent).toContain('iPath user');
    expect(root.innerHTML).not.toContain('@');
  });

  it('discussionComments_AddressShapedAuthor_NameAndInitialShowIPathUser', async () => {
    const comment = {
      id: 'c1', author: { userId: 'a1', userName: address, city: null }, text: 'Hello', postedOn: '2026-11-01T10:00:00Z', documentId: null,
      locked: false, canEdit: false, editableUntil: null, canLock: false, type: 'Comment' as const, removed: false, removedBy: null, canDelete: false,
    };
    const root = mount(() => h(CaseDiscussion, { caseId: 'case-n1', documentId: null, comments: [comment], commentCount: 1, commentsHidden: false, images: [], canComment: false }));
    await flush();

    expect(root.querySelector('[data-testid="comment"]')?.textContent).toContain('iPath user');
    expect(root.innerHTML).not.toContain('@');
  });
});
