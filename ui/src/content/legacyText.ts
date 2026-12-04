import { purifyLegacyHtml } from './sanitize';

const blocks = new Set(['P', 'DIV', 'LI', 'TR', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'BLOCKQUOTE', 'PRE', 'TABLE', 'UL', 'OL', 'DL', 'DT', 'DD', 'HR']);

// An imported (LegacyHtml) description as plain text for editing (CE1 fix round, item 7): the allow-list first, then
// the text only; a link keeps its address ("text (address)", or the address alone when that is its text), so the plain
// view shows it as a link again. Blocks and <br> become line breaks.
export function legacyHtmlToText(html: string): string {
  const parts: string[] = [];
  const walk = (node: Node) => {
    if (node.nodeType === Node.TEXT_NODE) {
      parts.push((node.textContent ?? '').replace(/\s+/g, ' '));
      return;
    }

    if (!(node instanceof Element)) return;
    if (node.tagName === 'BR') {
      parts.push('\n');
      return;
    }

    if (node.tagName === 'A') {
      const text = (node.textContent ?? '').trim();
      const href = node.getAttribute('href') ?? '';
      parts.push(!href || text === href ? text || href : text ? `${text} (${href})` : href);
      return;
    }

    if (node.tagName === 'LI') parts.push('• ');
    node.childNodes.forEach(walk);
    if (blocks.has(node.tagName)) parts.push('\n');
  };
  purifyLegacyHtml(html).childNodes.forEach(walk);
  return parts
    .join('')
    .split('\n')
    .map((line) => line.trim())
    .join('\n')
    .replace(/\n{3,}/g, '\n\n')
    .trim();
}
