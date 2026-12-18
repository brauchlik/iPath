// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file -- a stub for LhcForm next to the mounted list */
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import CommunityFormsList from '../../src/admin/CommunityFormsList.vue';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { unflatten } from '../../src/i18n/locale';

// QCOMM1: the community admin's list of all questionnaires and the preview with the community's own text, against a small fake server.
// LhcForm is replaced by a stub whose response() gives fixed sample answers (the real form needs the LHC-Forms bundle).
vi.mock('../../src/components/LhcForm.vue', () => ({
  default: defineComponent({
    setup(_, { expose }) {
      expose({
        response: () => ({ resourceType: 'QuestionnaireResponse', status: 'in-progress', item: [{ linkId: 'q1', answer: [{ valueString: 'small' }] }] }),
      });
      return () => h('div', { 'data-testid': 'lhc-stub' });
    },
  }),
}));

const fhir = JSON.stringify({ resourceType: 'Questionnaire', id: 'skin', item: [{ linkId: 'q1', text: 'Size', type: 'string' }] });
interface Row {
  id: string; name: string; usage: string; alsoUsages: string[]; currentVersion: number; language: string | null; bodySites: string[];
  textMode: string; templates: { language: string; text: string }[]; ownTextMode: string | null; ownTemplates: { language: string; text: string }[] | null;
  effectiveTextMode: string; linkedFor: string[];
}
const row = (over: Partial<Row> = {}): Row => ({
  id: 'q-skin', name: 'Skin form', usage: 'CaseDescription', alsoUsages: [], currentVersion: 2, language: 'en', bodySites: ['C44'],
  textMode: 'Summary', templates: [{ language: 'en', text: 'Global: {q1}' }], ownTextMode: null, ownTemplates: null, effectiveTextMode: 'Summary', linkedFor: ['CaseDescription'],
  ...over,
});

let server: { version: number; row: Row };
const calls: { method: string; url: string; body: Record<string, unknown> | null }[] = [];

vi.stubGlobal('fetch', (input: string, init?: RequestInit) => {
  const call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null };
  calls.push(call);
  const json = (status: number, body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
  const detail = () => ({ version: server.version, questionnaire: server.row, effectiveTemplates: server.row.ownTemplates ?? server.row.templates, fhir });
  if (call.url.endsWith('/questionnaires')) return json(200, { version: server.version, items: [server.row] });
  if (call.url.endsWith('/text') && call.method === 'PUT') {
    const body = call.body as { textMode: string | null; templates: { language: string; text: string }[] };
    server.version += 1;
    server.row = { ...server.row, ownTextMode: body.textMode, ownTemplates: body.templates.length ? body.templates : null, effectiveTextMode: body.textMode ?? server.row.textMode };
    return json(200, detail());
  }

  if (call.url.includes('/questionnaires/')) return json(200, detail());
  return json(404, {});
});

const mounted: { app: App; root: HTMLElement }[] = [];
const flush = async () => {
  for (let i = 0; i < 10; i++) await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 10; i++) await nextTick();
};

async function mount(emitted: unknown[][] = []) {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(CommunityFormsList, { communityId: 'c1', onSaved: (...args: unknown[]) => emitted.push(args) }) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: unflatten(en) } }));
  app.mount(root);
  mounted.push({ app, root });
  await flush();
  return root;
}

const byTestId = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-testid="${id}"]`);
async function click(el: Element | null) {
  (el as HTMLElement).click();
  await flush();
}

beforeEach(() => {
  server = { version: 7, row: row() };
});

afterEach(() => {
  mounted.splice(0).forEach(({ app, root }) => {
    app.unmount();
    root.remove();
  });
  calls.length = 0;
});

describe('community questionnaires', () => {
  it('list_ShowsTheFactsAndTheTextSummary_NoGlobalControls', async () => {
    const root = await mount();

    const list = byTestId(root, 'community-forms-list')!;
    expect(list.textContent).toContain('Skin form');
    expect(list.textContent).toContain('version 2');
    expect(list.textContent).toContain('C44');
    expect(byTestId(root, 'community-form-text')!.textContent).toContain('(global)');
    expect(root.textContent).not.toMatch(/Upload|Download|Active/);
    expect(root.querySelector('input[type="file"]')).toBeNull();
  });

  it('preview_UsesTheCommunitysOwnTemplate_AndSaveSendsIt', async () => {
    const emitted: unknown[][] = [];
    const root = await mount(emitted);
    await click(byTestId(root, 'community-form-open'));

    const mode = byTestId(root, 'community-form-mode') as HTMLSelectElement;
    mode.value = 'Template';
    mode.dispatchEvent(new Event('change'));
    const own = byTestId(root, 'community-form-own-templates') as HTMLInputElement;
    own.click();
    await flush();
    const area = byTestId(root, 'template-text') as HTMLTextAreaElement;
    area.value = 'Ours: {q1}';
    area.dispatchEvent(new Event('input'));
    await flush();
    await click(byTestId(root, 'community-form-preview-text'));

    expect(byTestId(root, 'community-form-generated')!.textContent).toContain('Ours: small');

    await click(byTestId(root, 'community-form-save'));

    const put = calls.find((c) => c.method === 'PUT')!;
    expect(put.url).toBe('/api/communities/c1/questionnaire-links/q-skin/text');
    expect(put.body).toEqual({ version: 7, textMode: 'Template', templates: [{ language: 'en', text: 'Ours: {q1}' }] });
    expect(emitted).toEqual([[8]]);
    expect(byTestId(root, 'community-forms-message')!.textContent).toContain('saved');
  });

  it('preview_WithoutOwnValues_ReadsWithTheGlobalSetting_NotLinkedCannotSave', async () => {
    server.row = row({ linkedFor: [], textMode: 'Template' });
    const root = await mount();
    await click(byTestId(root, 'community-form-open'));
    await click(byTestId(root, 'community-form-preview-text'));

    expect(byTestId(root, 'community-form-generated')!.textContent).toContain('Global: small');
    expect(byTestId(root, 'community-form-save')).toBeNull();
    expect(byTestId(root, 'community-form-not-linked')).not.toBeNull();
    expect((byTestId(root, 'community-form-mode') as HTMLSelectElement).disabled).toBe(true);
  });

  it('ownTemplate_WithAPlaceholderTheVersionLacks_ShowsTheWarning', async () => {
    server.row = row({ ownTextMode: 'Template', ownTemplates: [{ language: 'en', text: 'Old: {gone}' }], effectiveTextMode: 'Template' });
    const root = await mount();
    await click(byTestId(root, 'community-form-open'));

    expect(byTestId(root, 'template-warning')!.textContent).toContain('{gone}');
  });

  it('locales_HaveTheCommunityKeysInEnDeFr', () => {
    const keys = (messages: Record<string, string>) => Object.keys(messages).filter((k) => k.startsWith('questionnaire.community.')).sort();
    expect(keys(en)).toHaveLength(12);
    expect(keys(de)).toEqual(keys(en));
    expect(keys(fr)).toEqual(keys(en));
  });
});
