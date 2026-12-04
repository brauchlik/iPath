import { describe, expect, it } from 'vitest';
import { browserCanShow, fileSize, step } from '../../src/content/gallery';
import { groupColour, initials } from '../../src/content/initials';
import { loadOutcome } from '../../src/content/loadOutcome';
import { pageFromQuery, pageRange } from '../../src/content/paging';
import { markdownToHtml } from '../../src/content/sanitize';

describe('pageFromQuery', () => {
  it.each([
    [undefined, 1],
    ['3', 3],
    [['4', '5'], 4],
    ['0', 1],
    ['-2', 1],
    ['2.5', 1],
    ['abc', 1],
    ['', 1],
    ['9999999', 1],
  ])('pageFromQuery_%j_%i', (value, expected) => {
    expect(pageFromQuery(value)).toBe(expected);
  });
});

describe('pageRange', () => {
  it.each([
    [1, 25, 0, { from: 0, to: 0, pages: 1 }],
    [1, 25, 12, { from: 1, to: 12, pages: 1 }],
    [1, 25, 25, { from: 1, to: 25, pages: 1 }],
    [2, 25, 26, { from: 26, to: 26, pages: 2 }],
    [3, 25, 80, { from: 51, to: 75, pages: 4 }],
  ])('pageRange_page%i_size%i_total%i_FromToPages', (page, size, total, expected) => {
    expect(pageRange(page, size, total)).toEqual(expected);
  });
});

describe('initials', () => {
  it.each([
    ['Sample reference panel', 'SR'],
    ['Sample consultations', 'SC'],
    ['dev-admin', 'DA'],
    ['Bone & soft tissue', 'BS'],
    ['iPath', 'I'],
    ['  ', ''],
    ['élodie_martin', 'ÉM'],
  ])('initials_%s_%s', (name, expected) => {
    expect(initials(name)).toBe(expected);
  });

  it('groupColour_SameId_SameColour', () => {
    const id = '0199a2b4-0000-7000-8000-000000000001';
    expect(groupColour(id)).toBe(groupColour(id));
    expect(groupColour(id)).toMatch(/^#[0-9a-f]{6}$/);
  });
});

describe('gallery', () => {
  it.each([
    [0, 1, 3, 1],
    [2, 1, 3, 0],
    [0, -1, 3, 2],
    [1, -1, 3, 0],
    [0, 1, 1, 0],
    [0, 1, 0, 0],
  ])('step_index%i_delta%i_count%i_%i', (index, delta, count, expected) => {
    expect(step(index, delta, count)).toBe(expected);
  });

  it.each([
    ['image/jpeg', true],
    ['image/PNG', true],
    ['image/webp', true],
    ['image/tiff', false],
    ['image/bmp', false],
  ])('browserCanShow_%s_%s', (type, expected) => {
    expect(browserCanShow(type)).toBe(expected);
  });

  it.each([
    [512, 'en', '512 B'],
    [1536, 'en', '1.5 KB'],
    [20 * 1024 * 1024, 'en', '20 MB'],
    [1536, 'de', '1,5 KB'],
  ])('fileSize_%i_%s_%s', (bytes, locale, expected) => {
    expect(fileSize(bytes, locale)).toBe(expected);
  });
});

describe('loadOutcome', () => {
  it.each([
    [404, 'Case.NotFound', { kind: 'notFound' }],
    [404, 'Group.NotFound', { kind: 'notFound' }],
    [401, null, { kind: 'signedOut' }],
    [403, 'Account.Banned', { kind: 'error', messageKey: 'error.Account.Banned' }],
    [500, null, { kind: 'error', messageKey: 'common.error.generic' }],
    [0, null, { kind: 'error', messageKey: 'common.error.network' }],
  ])('loadOutcome_%i_%s', (status, code, expected) => {
    expect(loadOutcome({ status, code })).toEqual(expected);
  });
});

describe('markdownToHtml', () => {
  it('markdownToHtml_HeadingAndList_RenderedAsMarkup', () => {
    expect(markdownToHtml('# Terms\n\n- one\n- `two`')).toBe('<h1>Terms</h1>\n<ul>\n<li>one</li>\n<li><code>two</code></li>\n</ul>\n');
  });

  it('markdownToHtml_HeadingOffset_MovesHeadingsDownAndStopsAtH6', () => {
    expect(markdownToHtml('# A\n\n##### B', 2)).toBe('<h3>A</h3>\n<h6>B</h6>\n');
  });

  it('markdownToHtml_RawHtml_ShownAsText', () => {
    const html = markdownToHtml('<img src=x onerror="alert(1)"> and <script>alert(2)</script>');
    expect(html).not.toContain('<img');
    expect(html).not.toContain('<script');
    expect(html).toContain('&lt;img');
  });

  it('markdownToHtml_JavascriptLink_NotALink', () => {
    expect(markdownToHtml('[click](javascript:alert(1))')).not.toContain('href');
  });
});
