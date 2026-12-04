import DOMPurify from 'dompurify';
import MarkdownIt from 'markdown-it';
import { linkify, safeLink } from './linkify';

// The allow-list the server applies to LegacyHtml (api-for-ui.md §7.4). The server has sanitised the value already;
// this second pass in the browser means a mistake on either side alone never reaches v-html. Links: http(s) only, every
// one opens in a new tab without opener or referrer and has its host as title, all set here and never kept from the
// input; any other anchor is unwrapped to its text. Bare addresses in the text become links the same way.
const legacyTags = ['p', 'div', 'br', 'b', 'strong', 'i', 'em', 'u', 'ul', 'ol', 'li', 'a'];
const legacyAttributes = ['href'];
const webLinks = /^https?:/i;

// The first guard on its own: the allow-list, with only http(s) addresses kept in href. Exported for its tests.
export function purifyLegacyHtml(html: string): DocumentFragment {
  return DOMPurify.sanitize(html, {
    ALLOWED_TAGS: legacyTags,
    ALLOWED_ATTR: legacyAttributes,
    ALLOWED_URI_REGEXP: webLinks,
    ALLOW_DATA_ATTR: false,
    RETURN_DOM_FRAGMENT: true,
  });
}

export function sanitizeLegacyHtml(html: string): string {
  const fragment = purifyLegacyHtml(html);
  for (const anchor of [...fragment.querySelectorAll('a')]) {
    const link = safeLink(anchor.getAttribute('href') ?? '');
    if (link) {
      setLinkAttributes(anchor, link.href, link.host);
    } else {
      anchor.replaceWith(...anchor.childNodes);
    }
  }

  linkifyTextNodes(fragment);
  const container = document.createElement('div');
  container.append(fragment);
  return container.innerHTML;
}

function setLinkAttributes(anchor: HTMLAnchorElement, href: string, host: string) {
  anchor.setAttribute('href', href);
  anchor.setAttribute('target', '_blank');
  anchor.setAttribute('rel', 'noopener noreferrer');
  anchor.setAttribute('title', host);
}

// Text outside links only; new nodes are built from text, never parsed.
function linkifyTextNodes(root: DocumentFragment) {
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  const texts: Text[] = [];
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    if (!(node.parentElement?.closest('a'))) texts.push(node as Text);
  }

  for (const node of texts) {
    const segments = linkify(node.data);
    if (!segments.some((s) => s.kind === 'link')) continue;
    node.replaceWith(...segments.map((segment) => {
      if (segment.kind === 'text') return document.createTextNode(segment.text);
      const anchor = document.createElement('a');
      setLinkAttributes(anchor, segment.href, segment.href);
      anchor.className = 'xlink';
      anchor.textContent = segment.host;
      return anchor;
    }));
  }
}

// CT1: THE one Markdown renderer (news, front page, pages, terms). Raw HTML is shown as text, never as markup; images are off (an
// image is only a link, so reading a text never requests anything from another origin); the output goes through DOMPurify with an
// explicit tag list and the href attribute alone, and then through the link pass below. markdown-it itself already refuses
// javascript:, vbscript:, file: and data: link targets; the passes behind it are the second and third guard.
const markdown = new MarkdownIt({ html: false, linkify: false, typographer: false }).disable('image');

// A text is shown in bounded time however large it is (the server caps what it stores).
export const maxRenderedLength = 120_000;

const markdownTags = [
  'p', 'br', 'strong', 'em', 's', 'ul', 'ol', 'li', 'a', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'blockquote', 'code', 'pre', 'hr',
  'table', 'thead', 'tbody', 'tr', 'th', 'td',
];
const markdownAttributes = ['href'];
const markdownLinks = /^(?:(?:https?|mailto):|[^a-z]|[a-z+.-]+(?:[^a-z+.\-:]|$))/i;
const schemePrefix = /^[a-z][a-z0-9+.-]*:/i;
// Controls, spaces and the C1 range: a browser drops them inside a scheme ("java\tscript:").
// eslint-disable-next-line no-control-regex
const ignoredInLinks = /[\u0000-\u0020\u007f-\u009f]/g;

export type LinkKind = 'relative' | 'external' | 'mailto';

// What a link target may be: a web address (another origin opens in a new tab), a mail address, or a path of this site. Anything
// else, "//host" included, is no link.
export function classifyLink(href: string, origin: string): LinkKind | null {
  const cleaned = href.replace(ignoredInLinks, '');
  if (cleaned === '' || cleaned.startsWith('//') || cleaned.startsWith('\\')) return null;
  const scheme = schemePrefix.exec(cleaned);
  if (!scheme) return 'relative';
  const name = scheme[0].toLowerCase();
  if (name === 'mailto:') return 'mailto';
  if (name !== 'http:' && name !== 'https:') return null;
  try {
    return new URL(cleaned).origin === origin ? 'relative' : 'external';
  } catch {
    return null;
  }
}

function linkPass(fragment: DocumentFragment, origin: string) {
  for (const anchor of [...fragment.querySelectorAll('a')]) {
    const kind = classifyLink(anchor.getAttribute('href') ?? '', origin);
    for (const attribute of [...anchor.attributes]) {
      if (attribute.name !== 'href') anchor.removeAttribute(attribute.name);
    }

    if (kind === null) {
      anchor.replaceWith(...anchor.childNodes);
    } else if (kind === 'external') {
      anchor.setAttribute('target', '_blank');
      anchor.setAttribute('rel', 'noopener noreferrer');
    }
  }
}

// headingOffset moves the headings down to fit the page's outline: in the register page's terms boxes, "#" becomes h3.
export function markdownToHtml(source: string, headingOffset = 0): string {
  const tokens = markdown.parse(source.slice(0, maxRenderedLength), {});
  for (const token of tokens) {
    if (token.type === 'heading_open' || token.type === 'heading_close') {
      token.tag = `h${Math.min(6, Number(token.tag.slice(1)) + headingOffset)}`;
    }
  }

  return markdown.renderer.render(tokens, markdown.options, {});
}

export function renderMarkdown(source: string, headingOffset = 0): string {
  const fragment = DOMPurify.sanitize(markdownToHtml(source, headingOffset), {
    ALLOWED_TAGS: markdownTags,
    ALLOWED_ATTR: markdownAttributes,
    ALLOWED_URI_REGEXP: markdownLinks,
    ALLOW_DATA_ATTR: false,
    RETURN_DOM_FRAGMENT: true,
  });
  linkPass(fragment, window.location.origin);
  const container = document.createElement('div');
  container.append(fragment);
  return container.innerHTML;
}
