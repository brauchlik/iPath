// @vitest-environment jsdom
import { describe, expect, it } from 'vitest';
import { legacyHtmlToText } from '../../src/content/legacyText';

describe('legacyHtmlToText', () => {
  it.each([
    ['<p>One</p><p>Two</p>', 'One\nTwo'],
    ['Line<br>next', 'Line\nnext'],
    ['<a href="https://x.example/a">the slide</a>', 'the slide (https://x.example/a)'],
    ['<a href="https://x.example/a">https://x.example/a</a>', 'https://x.example/a'],
    ['<ul><li>a</li><li>b</li></ul>', '• a\n• b'],
    ['<b>bold</b> <script>alert(1)</script>text', 'bold text'],
    ['<a href="javascript:alert(1)">click</a>', 'click'],
  ])('legacyHtmlToText_%s', (html, expected) => {
    expect(legacyHtmlToText(html)).toBe(expected);
  });
});
