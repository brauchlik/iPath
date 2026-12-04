// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { classifyLink, maxRenderedLength, renderMarkdown } from '../../src/content/sanitize';

// CT1: the one Markdown renderer with hostile input (rule table M2 to M5). Break check: turning html on in markdown-it, or loosening
// the tag list or the link pass, turns the rows below red.
const origin = window.location.origin;

function render(source: string): HTMLElement {
  const root = document.createElement('div');
  root.innerHTML = renderMarkdown(source);
  return root;
}

const forbiddenTags = 'script, style, iframe, object, embed, form, input, img, svg, math, video, audio, link, meta, base, button';

function assertInert(root: HTMLElement) {
  expect(root.querySelectorAll(forbiddenTags)).toHaveLength(0);
  for (const element of root.querySelectorAll('*')) {
    for (const attribute of element.attributes) {
      expect(['href', 'target', 'rel']).toContain(attribute.name);
    }
  }

  for (const anchor of root.querySelectorAll('a')) {
    expect(classifyLink(anchor.getAttribute('href') ?? '', origin)).not.toBeNull();
    // Where the browser would really go: a web or mail address, or this very site (a percent-encoded tab is no scheme).
    const target = new URL(anchor.href, origin);
    expect(['http:', 'https:', 'mailto:']).toContain(target.protocol);
    if (target.protocol !== 'mailto:' && !anchor.hasAttribute('target')) expect(target.origin).toBe(origin);
  }
}

describe('renderMarkdown, raw HTML', () => {
  it.each([
    ['<script>alert(1)</script>'],
    ['<img src=x onerror=alert(1)>'],
    ['<a href="javascript:alert(1)" onclick="x()">a</a>'],
    ['<iframe src="https://evil.example"></iframe>'],
    ['<div onmouseover="alert(1)">hover</div>'],
    ['<svg onload=alert(1)></svg>'],
    ['<style>body{display:none}</style>'],
    ['<form action="https://evil.example"><input name=p></form>'],
    ['<details open ontoggle=alert(1)>x</details>'],
    ['<p>\n\n<script>alert(1)</script>\n\n</p>'],
    ['text <b onclick=x()>bold</b> text'],
  ])('renderMarkdown_RawHtml_ShownAsTextNeverAsMarkup %#', (source) => {
    const root = render(source);

    assertInert(root);
    expect(root.textContent).toContain('<');
  });

  it('renderMarkdown_ScriptTag_TextIsEscapedInTheOutput', () => {
    expect(renderMarkdown('<script>alert(1)</script>')).toBe('<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>\n');
  });
});

describe('renderMarkdown, links', () => {
  it.each([
    ['[x](javascript:alert(1))'],
    ['[x](JaVaScRiPt:alert(1))'],
    ['[x](java\tscript:alert(1))'],
    ['[x](java&#9;script:alert(1))'],
    ['[x](&#106;avascript:alert(1))'],
    ['[x](&#x6A;avascript:alert(1))'],
    ['[x](vbscript:msgbox(1))'],
    ['[x](data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==)'],
    ['[x](file:///etc/passwd)'],
    ['[x](ftp://example.org/x)'],
    ['[x](//evil.example/path)'],
    ['[x](\\\\evil.example\\share)'],
    ['[1]: javascript:alert(1)\n\n[x][1]'],
    ['<javascript:alert(1)>'],
    ['<data:text/html;base64,PHNjcmlwdD4=>'],
  ])('renderMarkdown_HostileLinkTarget_UnwrappedToText %#', (source) => {
    const root = render(source);

    assertInert(root);
  });

  it.each([['javascript:alert(1)'], ['JaVaScRiPt:alert(1)'], ['vbscript:msgbox(1)'], ['data:text/html;base64,PHNjcmlwdD4='], ['file:///etc/passwd'], ['//evil.example/path']])(
    'renderMarkdown_DangerousScheme_NoAnchorAtAll %s',
    (target) => {
      expect(render(`[x](${target})`).querySelectorAll('a')).toHaveLength(0);
    },
  );

  it('renderMarkdown_WebLink_OpensInANewTabWithoutOpener', () => {
    const anchor = render('[site](https://example.org/a?b=c)').querySelector('a') as HTMLAnchorElement;

    expect(anchor.getAttribute('href')).toBe('https://example.org/a?b=c');
    expect(anchor.getAttribute('target')).toBe('_blank');
    expect(anchor.getAttribute('rel')).toBe('noopener noreferrer');
  });

  it('renderMarkdown_HttpLink_AlsoExternal', () => {
    expect(render('[site](http://example.org)').querySelector('a')?.getAttribute('rel')).toBe('noopener noreferrer');
  });

  it.each([['/p/about'], ['/news'], ['#section'], ['?page=2'], ['about'], ['./about'], ['../about']])(
    'renderMarkdown_RelativeLink_KeptAndStaysInTheTab %s',
    (target) => {
      const anchor = render(`[x](${target})`).querySelector('a') as HTMLAnchorElement;

      expect(anchor.getAttribute('href')).toBe(target);
      expect(anchor.hasAttribute('target')).toBe(false);
    },
  );

  it('renderMarkdown_SameOriginAddress_StaysInTheTab', () => {
    const anchor = render(`[x](${origin}/p/about)`).querySelector('a') as HTMLAnchorElement;

    expect(anchor.hasAttribute('target')).toBe(false);
  });

  it('renderMarkdown_Mailto_Kept', () => {
    const anchor = render('[mail](mailto:support@example.org)').querySelector('a') as HTMLAnchorElement;

    expect(anchor.getAttribute('href')).toBe('mailto:support@example.org');
    expect(anchor.hasAttribute('target')).toBe(false);
  });

  it('renderMarkdown_ReferenceStyleLink_FollowsTheSameRule', () => {
    const root = render('[ok][1] and [bad][2]\n\n[1]: https://example.org\n[2]: javascript:alert(1)');

    expect([...root.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual(['https://example.org']);
  });
});

describe('renderMarkdown, images', () => {
  it.each([
    ['![pixel](https://tracker.example/p.gif)'],
    ['![x](data:image/png;base64,AAAA)'],
    ['![x](/relative.png)'],
    ['![x][1]\n\n[1]: https://tracker.example/p.gif'],
    ['<img src="https://tracker.example/p.gif">'],
  ])('renderMarkdown_Image_NeverAnImgElement %#', (source) => {
    const root = render(source);

    expect(root.querySelectorAll('img')).toHaveLength(0);
    assertInert(root);
  });

  it('renderMarkdown_ImageSyntax_IsAtMostALink', () => {
    const root = render('![alt](https://tracker.example/p.gif)');

    expect(root.querySelectorAll('img')).toHaveLength(0);
    expect(root.textContent).toContain('alt');
  });
});

describe('renderMarkdown, ordinary Markdown', () => {
  it('renderMarkdown_Basics_Rendered', () => {
    const root = render('# Head\n\nSome **bold** and *emphasis* text.\n\n- one\n- two\n\n1. first\n\n> quote\n\n`code`\n\n---\n');

    expect(root.querySelector('h1')?.textContent).toBe('Head');
    expect(root.querySelector('strong')?.textContent).toBe('bold');
    expect(root.querySelectorAll('li')).toHaveLength(3);
    expect(root.querySelector('blockquote')).not.toBeNull();
    expect(root.querySelector('code')?.textContent).toBe('code');
    expect(root.querySelector('hr')).not.toBeNull();
  });

  it('renderMarkdown_Table_RenderedWithoutStyleAttributes', () => {
    const root = render('| a | b |\n|:--|--:|\n| 1 | 2 |');

    expect(root.querySelectorAll('td')).toHaveLength(2);
    assertInert(root);
  });

  it('renderMarkdown_HeadingOffset_MovesHeadingsDown', () => {
    expect(renderMarkdown('# A', 2)).toBe('<h3>A</h3>\n');
  });
});

describe('renderMarkdown, nested, unterminated and very long input', () => {
  it.each([
    ['> '.repeat(5000)],
    ['['.repeat(20_000)],
    ['(['.repeat(10_000)],
    ['*'.repeat(30_000)],
    ['_'.repeat(30_000)],
    ['`'.repeat(30_000)],
    ['- '.repeat(5000) + 'x'],
    [`[a](${'('.repeat(10_000)}`],
    ['<'.repeat(30_000)],
    ['![' + 'a'.repeat(50_000)],
    ['# '.repeat(10_000)],
    ['\t'.repeat(5000) + 'x'],
  ])('renderMarkdown_NestedOrUnterminated_BoundedTimeAndInert %#', (source) => {
    const started = performance.now();
    const root = render(source);

    expect(performance.now() - started).toBeLessThan(2000);
    assertInert(root);
  });

  it('renderMarkdown_HugeInput_TruncatedToTheRenderCap', () => {
    const root = render('x'.repeat(maxRenderedLength * 5));

    expect(root.textContent?.length).toBeLessThanOrEqual(maxRenderedLength + 1);
  });

  it('renderMarkdown_NulAndBidiAndControlCharacters_NoMarkup', () => {
    const root = render('safe\u0000<script>x</script>‮[x](javascript:alert(1))\u0007');

    assertInert(root);
    expect(root.querySelectorAll('a')).toHaveLength(0);
  });
});

describe('classifyLink', () => {
  it.each([
    ['https://example.org/x', 'external'],
    ['HTTP://example.org', 'external'],
    ['mailto:a@example.org', 'mailto'],
    ['/path', 'relative'],
    ['#x', 'relative'],
    ['page', 'relative'],
    [`${origin}/x`, 'relative'],
  ])('classifyLink_Allowed %s', (href, kind) => {
    expect(classifyLink(href, origin)).toBe(kind);
  });

  it.each([
    ['javascript:alert(1)'], ['jav\tascript:x'], ['\u0001javascript:x'], ['data:text/html,x'], ['//evil.example'], ['\\\\evil.example'],
    ['tel:123'], ['ftp://x'], [''], ['   '], ['https://'],
  ])('classifyLink_Refused %j', (href) => {
    expect(classifyLink(href, origin)).toBeNull();
  });
});
