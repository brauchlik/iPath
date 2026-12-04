import { describe, expect, it } from 'vitest';
import { createSSRApp, h } from 'vue';
import { renderToString } from 'vue/server-renderer';
import { createI18n } from 'vue-i18n';
import PendingComments from '../../src/components/PendingComments.vue';
import en from '../../src/locales/en.json';
import type { OutboxItem } from '../../src/offline/types';

// VIEW1-APP: a comment waiting to be sent shows the small picture it was written with, or the words "With the saved view" when it has none yet.
const item = (extra: Partial<OutboxItem>): OutboxItem => ({ id: 'g1', caseId: 'c1', text: 'a waiting note', documentId: 'slide', commentType: null, createdOn: '2026-11-22T10:00:00Z', status: 'waiting', error: null, attempts: 0, ...extra });

async function render(items: OutboxItem[], props: Record<string, unknown> = {}): Promise<string> {
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en } });
  const app = createSSRApp({ render: () => h(PendingComments, { items, ...props }) });
  app.use(i18n);
  return renderToString(app);
}

describe('the waiting comments', () => {
  it('pending_aViewWithAPicture_showsThePictureAndTheChipTextForAScreenReader', async () => {
    const html = await render([item({ viewRegion: { x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: '/9j/QUJD' } })]);

    expect(html).toContain('data-testid="pending-crop"');
    expect(html).toContain('src="data:image/jpeg;base64,/9j/QUJD"');
    expect(html).toContain('data-testid="pending-view"');
    expect(html).toContain('With the saved view');
    expect(html).toContain('a waiting note');
  });

  it('pending_aViewWithoutAPicture_showsTheViewChipText', async () => {
    const html = await render([item({ viewRegion: { x: 0.1, y: 0.1, width: 0.2, height: 0.2 } })]);

    expect(html).toContain('data-testid="pending-view"');
    expect(html).toContain('With the saved view');
    expect(html).not.toContain('pending-crop');
  });

  // Review M4: the list that is read without the pictures (the settings screen) still says that the comment has a view.
  it('pending_aRowReadWithoutItsPicture_ButWithAViewFlag_showsTheChipText', async () => {
    const html = await render([item({ hasView: true })]);

    expect(html).toContain('With the saved view');
    expect(html).not.toContain('pending-crop');
  });

  it.each([['no view', null], ['a row from before the upgrade', undefined]])('pending_%s_showsNeitherPictureNorChip', async (_name, viewRegion) => {
    const html = await render([item({ viewRegion })]);

    expect(html).not.toContain('pending-crop');
    expect(html).not.toContain('pending-view');
    expect(html).toContain('Waiting for a connection');
  });
});

describe('a refused waiting comment', () => {
  const failed = (error: string | null) => item({ status: 'failed', error });

  it.each([
    ['Comment.TextRequired', 'the text was refused'],
    ['Comment.TextLength', 'the text was refused'],
    ['Case.NotFound', 'the case is no longer available'],
    ['HTTP 404', 'the case is no longer available'],
    ['HTTP 403', 'you may not comment on this case any more'],
    ['Comment.ViewThumbnailInvalid', 'the view could not be saved'],
    ['HTTP 500', 'the server could not take it'],
    ['Some.Unknown.Code', 'the server refused it'],
    [null, 'the server refused it'],
  ])('failed_%s_SaysAShortReason_NotTheRawCode', async (error, words) => {
    const html = await render([failed(error)], { showCode: false });

    expect(html).toContain(`Not sent (${words})`);
    if (error) expect(html).not.toContain(error);
  });

  it('failed_inADebugBuild_AlsoShowsTheRawCode', async () => {
    const html = await render([failed('Comment.TextRequired')], { showCode: true });

    expect(html).toContain('the text was refused');
    expect(html).toContain('Comment.TextRequired');
  });
});
