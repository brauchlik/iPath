// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { linkify } from '../../src/content/linkify';
import { purifyLegacyHtml, sanitizeLegacyHtml } from '../../src/content/sanitize';

// The UI's second pass over LegacyHtml, straight (P1d review, items 2 and 7). Synthetic hosts only.
// Each guard is tested on its own: the DOMPurify pass (break check: loosening ALLOWED_URI_REGEXP turns its rows red) and
// the whole second pass with the unwrap of anchors without a web address.
function parse(html: string) {
  const root = document.createElement('div');
  root.innerHTML = sanitizeLegacyHtml(html);
  return root;
}

const hostileHrefs = [
  'javascript:alert(1)', 'JaVaScRiPt:alert(1)', '&#106;avascript:alert(1)', '&#x6A;avascript:alert(1)', 'java&#9;script:alert(1)',
  '&#1;javascript:alert(1)', 'vbscript:msgbox(1)', 'data:text/html;base64,PHNjcmlwdD4=', 'mailto:a@example.org',
];

describe('purifyLegacyHtml', () => {
  it.each(hostileHrefs.map((href) => [href]))('purifyLegacyHtml_HostileHref_Dropped %s', (href) => {
    const fragment = purifyLegacyHtml(`<a href="${href}">x</a>`);

    expect(fragment.querySelector('a')?.hasAttribute('href')).toBe(false);
  });

  it('purifyLegacyHtml_WebAddress_Kept', () => {
    expect(purifyLegacyHtml('<a href="https://example.org/a">x</a>').querySelector('a')?.getAttribute('href')).toBe('https://example.org/a');
  });
});

describe('sanitizeLegacyHtml', () => {
  it.each([
    ['<a href="javascript:alert(1)">x</a>'],
    ['<a href="JaVaScRiPt:alert(1)">x</a>'],
    ['<a href="&#106;avascript:alert(1)">x</a>'],
    ['<a href="&#x6A;avascript:alert(1)">x</a>'],
    ['<a href="java&#9;script:alert(1)">x</a>'],
    ['<a href="&#1;javascript:alert(1)">x</a>'],
    ['<a href="vbscript:msgbox(1)">x</a>'],
    ['<a href="data:text/html;base64,PHNjcmlwdD4=">x</a>'],
    ['<a href="mailto:a@example.org">x</a>'],
    ['<a href="/relative">x</a>'],
    ['<a onclick="alert(1)">x</a>'],
  ])('sanitizeLegacyHtml_AnchorWithoutAWebAddress_OnlyItsText %#', (html) => {
    const root = parse(html);

    expect(root.innerHTML).toBe('x');
  });

  it('sanitizeLegacyHtml_WebLink_OurTargetRelTitleNeverTheInputs', () => {
    const root = parse('<a href="https://example.org/a" target="_self" rel="opener" title="trust me" onclick="x()">x</a>');
    const anchor = root.querySelector('a') as HTMLAnchorElement;

    expect([...anchor.attributes].map((a) => `${a.name}=${a.value}`)).toEqual([
      'href=https://example.org/a', 'target=_blank', 'rel=noopener noreferrer', 'title=example.org',
    ]);
  });

  it('sanitizeLegacyHtml_HrefWithQuotes_StaysOneAttribute', () => {
    const root = parse('<a href=\'https://example.org/?q="x" onmouseover="alert(1)\'>x</a>');
    const anchor = root.querySelector('a') as HTMLAnchorElement;

    expect(anchor.getAttribute('onmouseover')).toBeNull();
    expect(anchor.getAttribute('href')).toBe('https://example.org/?q=%22x%22%20onmouseover=%22alert(1)');
  });

  it('sanitizeLegacyHtml_ScriptStyleImageHandler_Removed', () => {
    const root = parse('<p onclick="x()" style="color:red">kept</p><script>alert(1)</script><img src="https://example.org/i.png"><style>p{}</style>');

    expect(root.innerHTML).toBe('<p>kept</p>');
  });

  // Item 7: bare addresses become links only in text outside an anchor, by the plain-text rules.
  it('sanitizeLegacyHtml_BareAddressInText_LinkedLikePlainText', () => {
    const root = parse('<p>see https://example.org/s1. and (https://example.com/s2)</p>');
    const links = [...root.querySelectorAll('a')];

    expect(links.map((a) => [a.getAttribute('href'), a.textContent, a.getAttribute('target'), a.getAttribute('rel')])).toEqual([
      ['https://example.org/s1', 'example.org', '_blank', 'noopener noreferrer'],
      ['https://example.com/s2', 'example.com', '_blank', 'noopener noreferrer'],
    ]);
    expect(root.textContent).toBe('see example.org. and (example.com)');
  });

  it('sanitizeLegacyHtml_AddressInsideAnExistingLink_NotLinkedAgain', () => {
    const root = parse('<a href="https://example.org/a">https://example.com/b</a>');

    expect(root.querySelectorAll('a')).toHaveLength(1);
    expect(root.querySelector('a')?.textContent).toBe('https://example.com/b');
  });

  it('sanitizeLegacyHtml_AddressInsideAnUnwrappedAnchor_LinkedAsText', () => {
    const root = parse('<a href="javascript:x">see https://example.org/s</a>');

    expect([...root.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual(['https://example.org/s']);
  });

  it('sanitizeLegacyHtml_HtmlLookingText_StaysText', () => {
    const root = parse('<p>&lt;script&gt;alert(1)&lt;/script&gt; javascript:alert(1) www.example.org</p>');

    expect(root.querySelectorAll('script, a')).toHaveLength(0);
    expect(root.textContent).toBe('<script>alert(1)</script> javascript:alert(1) www.example.org');
  });
});

describe('linkify time', () => {
  it('linkify_LongRunsOfClosingParenthesesAndDots_Linear', () => {
    const text = `https://example.org/${')'.repeat(50_000)}${'.'.repeat(50_000)} https://example.com/(${')'.repeat(50_000)}`;
    const started = performance.now();

    const segments = linkify(text);

    expect(performance.now() - started).toBeLessThan(500);
    expect(segments.filter((s) => s.kind === 'link').map((s) => (s.kind === 'link' ? s.href : ''))).toEqual([
      'https://example.org/', 'https://example.com/()',
    ]);
  });
});
