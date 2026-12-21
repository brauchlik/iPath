// TPLMD1: the small Markdown a questionnaire's text template may use. Only these marks, nothing else:
//   **bold**   *italic*   # / ## / ### headers   "- " or "* " bullet lists   a line break   a blank line = a new paragraph
// Everything else (HTML, links, images, tables, code) stays literal text. The template is parsed FIRST, with the answers still
// placeholders; the values are put in afterwards as plain text (an answer "**x**" or "# y" never formats). The result is a small tree of
// blocks that the page draws as text nodes (TemplateBlocks.ts, never v-html), and that readers of plain text (mail, titles, AI)
// flatten to text without the marks. The same plain-text rule is ResponseText (C#); test/fixtures/case-text/parity.json holds the cases.

export type Inline =
  | { kind: 'text'; text: string }
  | { kind: 'value'; text: string }
  | { kind: 'strong' | 'em'; children: Inline[] };

export type TemplateBlock =
  | { kind: 'p'; lines: Inline[][] }
  // # is h3, ## h4, ### h5: the page's own headings above (case title h1, section h2) stay the top ones.
  | { kind: 'h'; level: 3 | 4 | 5; content: Inline[] }
  | { kind: 'ul'; items: Inline[][] };

export type LineKind = 'text' | 'h1' | 'h2' | 'h3' | 'li';

export interface TemplateLine {
  kind: LineKind;
  // The line without its block mark ("# ", "- "), placeholders still in it.
  content: string;
}

// Private-use characters U+E000 and U+E001 around a number carry a value through the parse. The template's own copies are removed first.
export const valueOpen = '\ue000';
export const valueClose = '\ue001';
const sentinel = /\ue000(\d+)\ue001/g;
export const stripSentinels = (text: string): string => text.replace(/[\ue000\ue001]/g, '');
export const valueMark = (index: number): string => `${valueOpen}${index}${valueClose}`;

const header = /^(#{1,3})[ \t]+(\S.*)$/;
const bullet = /^[-*][ \t]+(\S.*)$/;

// A header or a bullet starts in the first column and needs text after its mark; anything else is a text line (a blank line is a text line
// without content, the caller tells it by its text).
export function classifyLine(line: string): TemplateLine {
  const head = header.exec(line);
  if (head) return { kind: `h${head[1]!.length}` as LineKind, content: head[2]! };
  const item = bullet.exec(line);
  if (item) return { kind: 'li', content: item[1]! };
  return { kind: 'text', content: line };
}

const maxDepth = 3;

// Emphasis: "**" or "*" opens before a non-space and closes after a non-space; the content is not empty; it stays inside one line. An
// opening mark that never closes, or a lone "*" ("5 * 3"), is literal text. Marks nest to a small depth; deeper ones stay literal.
function closeOf(text: string, marker: '**' | '*', from: number): number {
  for (let k = from + 1; k < text.length; k++) {
    if (text[k] !== '*') continue;
    let run = 1;
    while (text[k + run] === '*') run++;
    // A run of stars closes "**" when it has two or more, "*" when it is exactly one; either needs a non-space before it.
    if (!/\s/.test(text[k - 1]!) && (marker === '**' ? run >= 2 : run === 1)) return k;
    k += run - 1;
  }

  return -1;
}

export function parseInline(text: string, values: readonly string[], depth = 0): Inline[] {
  const out: Inline[] = [];
  let buffer = '';
  const flush = () => {
    if (!buffer) return;
    // Split the plain stretches at the value marks.
    let at = 0;
    for (const m of buffer.matchAll(sentinel)) {
      if (m.index > at) out.push({ kind: 'text', text: buffer.slice(at, m.index) });
      out.push({ kind: 'value', text: values[Number(m[1])] ?? '' });
      at = m.index + m[0].length;
    }

    if (at < buffer.length) out.push({ kind: 'text', text: buffer.slice(at) });
    buffer = '';
  };

  let i = 0;
  while (i < text.length) {
    const c = text[i]!;
    if (c === '*' && depth < maxDepth) {
      const double = text[i + 1] === '*';
      const marker = double ? '**' : '*';
      const start = i + marker.length;
      const next = text[start];
      if (next !== undefined && !/\s/.test(next)) {
        const end = closeOf(text, marker, start);
        if (end > start) {
          flush();
          out.push({ kind: double ? 'strong' : 'em', children: parseInline(text.slice(start, end), values, depth + 1) });
          i = end + marker.length;
          continue;
        }
      }
    }

    buffer += c;
    i++;
  }

  flush();
  return out;
}

// The text of a tree without any mark: what a plain-text reader gets. Values and literal text as they are.
export function flatten(nodes: readonly Inline[]): string {
  return nodes.map((n) => (n.kind === 'text' || n.kind === 'value' ? n.text : flatten(n.children))).join('');
}

export interface FilledLine {
  kind: 'blank' | LineKind;
  inline: Inline[];
}

// The plain text of the lines, one per line, a bullet as "- text". Blank lines stay paragraph breaks (the caller has already thinned them).
export function plainLines(lines: readonly FilledLine[]): string[] {
  return lines.map((l) => (l.kind === 'blank' ? '' : l.kind === 'li' ? `- ${flatten(l.inline)}` : flatten(l.inline)));
}

const marked = (nodes: readonly Inline[]): boolean => nodes.some((n) => n.kind === 'strong' || n.kind === 'em');

// The blocks for the page, or null when the template uses no mark at all (then the page draws the plain text as it always did).
export function toBlocks(lines: readonly FilledLine[]): TemplateBlock[] | null {
  const blocks: TemplateBlock[] = [];
  let paragraph: Extract<TemplateBlock, { kind: 'p' }> | null = null;
  let list: Extract<TemplateBlock, { kind: 'ul' }> | null = null;
  let any = false;
  for (const line of lines) {
    if (line.kind === 'blank') {
      paragraph = null;
      list = null;
    } else if (line.kind === 'text') {
      list = null;
      if (!paragraph) blocks.push(paragraph = { kind: 'p', lines: [] });
      paragraph.lines.push(line.inline);
      any ||= marked(line.inline);
    } else if (line.kind === 'li') {
      paragraph = null;
      if (!list) blocks.push(list = { kind: 'ul', items: [] });
      list.items.push(line.inline);
      any = true;
    } else {
      paragraph = null;
      list = null;
      blocks.push({ kind: 'h', level: (Number(line.kind[1]) + 2) as 3 | 4 | 5, content: line.inline });
      any = true;
    }
  }

  return any ? blocks : null;
}
