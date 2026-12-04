import { describe, expect, it } from 'vitest';
import { createSSRApp, h } from 'vue';
import { renderToString } from 'vue/server-renderer';
import LinkedText from '../../src/components/LinkedText.vue';
import { linkify, safeLink } from '../../src/content/linkify';

// Synthetic hosts only (example.org, example.com).
describe('linkify', () => {
  it.each([
    ['See https://slides.example.org/view?id=1.', 'https://slides.example.org/view?id=1', '.'],
    ['Slides: https://slides.example.org/a, then more', 'https://slides.example.org/a', ', then more'],
    ['End https://example.com/x;', 'https://example.com/x', ';'],
    ['Really https://example.com/x!?', 'https://example.com/x', '!?'],
    ['Port http://example.com:8080/s/2: done', 'http://example.com:8080/s/2', ': done'],
  ])('linkify_TrailingPunctuation_NotPartOfTheAddress %#', (text, href, after) => {
    const segments = linkify(text);
    const link = segments.find((s) => s.kind === 'link');
    expect(link).toEqual({ kind: 'link', href, host: new URL(href).hostname });
    expect(segments.at(-1)).toEqual({ kind: 'text', text: after });
  });

  it('linkify_SeveralAddresses_EachALinkTextBetweenKept', () => {
    expect(linkify('a https://example.org/1 b http://example.com/2 c')).toEqual([
      { kind: 'text', text: 'a ' },
      { kind: 'link', href: 'https://example.org/1', host: 'example.org' },
      { kind: 'text', text: ' b ' },
      { kind: 'link', href: 'http://example.com/2', host: 'example.com' },
      { kind: 'text', text: ' c' },
    ]);
  });

  it('linkify_InParentheses_ClosingParenthesisStaysText', () => {
    expect(linkify('(see https://example.org/slide)')).toEqual([
      { kind: 'text', text: '(see ' },
      { kind: 'link', href: 'https://example.org/slide', host: 'example.org' },
      { kind: 'text', text: ')' },
    ]);
  });

  it('linkify_BalancedParenthesesInsideTheAddress_Kept', () => {
    expect(linkify('(x https://example.org/wiki/A_(b))')).toEqual([
      { kind: 'text', text: '(x ' },
      { kind: 'link', href: 'https://example.org/wiki/A_(b)', host: 'example.org' },
      { kind: 'text', text: ')' },
    ]);
  });

  it.each([
    ['javascript:alert(1)'],
    ['www.example.org/slide'],
    ['ftp://example.org/file'],
    ['data:text/html,<b>x</b>'],
    ['xhttps://example.org/'],
    ['https://'],
    ['<b>bold</b> & <i>it</i>'],
  ])('linkify_NotAWebAddress_PlainText %s', (text) => {
    expect(linkify(text)).toEqual([{ kind: 'text', text }]);
  });

  it.each([['javascript:alert(1)'], ['mailto:a@example.org'], ['/relative'], ['https://']])('safeLink_NotHttp_Null %s', (raw) => {
    expect(safeLink(raw)).toBeNull();
  });
});

// Break check: rendering the text with v-html turns these red.
describe('LinkedText', () => {
  const render = (text: string) => renderToString(createSSRApp({ render: () => h(LinkedText, { text }) }));

  it('LinkedText_HtmlLookingText_StaysEscaped', async () => {
    const html = await render('<b onclick="x()">bold</b> <script>alert(1)</script> &amp;');

    expect(html).not.toContain('<b');
    expect(html).not.toContain('<script');
    expect(html).toContain('&lt;b onclick=&quot;x()&quot;&gt;bold&lt;/b&gt;');
    expect(html).toContain('&amp;amp;');
  });

  it('LinkedText_Address_LinkWithHostNewTabAndFullAddressAsTitle', async () => {
    const html = await render('Slide: https://slides.example.org/view?id=1&z=2.');

    expect(html).toContain(
      '<a class="xlink" href="https://slides.example.org/view?id=1&amp;z=2" target="_blank" rel="noopener noreferrer" title="https://slides.example.org/view?id=1&amp;z=2">slides.example.org</a>',
    );
    expect(html.replace(/<!--[[\]]-->/g, '')).toMatch(/<\/a>\.$/);
  });

  it('LinkedText_JavascriptAndWww_NoLink', async () => {
    const html = await render('javascript:alert(1) www.example.org');

    expect(html).not.toContain('<a');
  });
});
