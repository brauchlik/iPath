import { defineComponent, h, type PropType, type VNode } from 'vue';
import type { Inline, TemplateBlock } from './templateMarkdown';

// TPLMD1: draws the blocks of a template's Markdown (templateMarkdown.ts). Only strong, em, h3-h5, ul/li, p and br can come out of it; every text,
// the template's and the answers', goes in as a text node, so no input can make any other markup. Never v-html.
const inline = (nodes: readonly Inline[]): (VNode | string)[] =>
  nodes.map((n) => (n.kind === 'text' || n.kind === 'value' ? n.text : h(n.kind, inline(n.children))));

const withBreaks = (lines: readonly (readonly Inline[])[]): (VNode | string)[] =>
  lines.flatMap((line, i) => (i === 0 ? inline(line) : [h('br'), ...inline(line)]));

const block = (b: TemplateBlock): VNode =>
  b.kind === 'p'
    ? h('p', withBreaks(b.lines))
    : b.kind === 'h'
      ? h(`h${b.level}`, inline(b.content))
      : h('ul', b.items.map((item) => h('li', inline(item))));

export const TemplateBlocks = defineComponent({
  name: 'TemplateBlocks',
  props: { blocks: { type: Array as PropType<readonly TemplateBlock[]>, required: true } },
  setup: (props) => () => props.blocks.map(block),
});
