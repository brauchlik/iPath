import { classifyLine, parseInline, plainLines, stripSentinels, toBlocks, valueMark, type FilledLine, type TemplateBlock } from './templateMarkdown';
import { allItems, type FhirQuestionnaire, type ResponseAnswer, type ResponseItem, type QuestionnaireResponse } from './fhir';

// The readable text of a filled-in form (mockup 16, the maintainer 6 Nov), plain text with "\n" between lines, always shown as text and
// never as HTML. Used by the admin preview and later by the case page (W1).
//   AnswerList: "question: answer", one line per answered question, in form order.
//   Template:   the template with each {linkId} replaced: a question gives its answers ("Core biopsy, FNA"); a group gives its
//               answered items in short form ("Pain (3 weeks), Night sweat"), where a "yes" gives the item's text and a "no" is
//               left out. A line whose placeholders are all empty is dropped. No template text: the answer list. TPLMD1: the template may use
//               a little Markdown (templateMarkdown.ts); the text here is plain: marks removed, "- item" for a bullet, values untouched.
//   Summary:    (QPREV1) one line per section, "Section: answer, answer", see summaryText below.
// A value the UI does not know (a mode added later) is read as AnswerList by readableText.
export type TextMode = 'AnswerList' | 'Template' | 'Summary';

export interface TextWords {
  yes: string;
  no: string;
  // The word for an attachment without a title (an attachment is still an answer); English when not given.
  attachment?: string;
}

export interface TemplateText {
  language: string;
  text: string;
}

const englishWords: TextWords = { yes: 'yes', no: 'no' };

// The form's own language decides the small words when iPath has them; otherwise the reader's words stay.
const wordsByLanguage: Readonly<Record<string, TextWords>> = {
  en: { yes: 'yes', no: 'no', attachment: 'attachment' },
  de: { yes: 'ja', no: 'nein', attachment: 'Anhang' },
  fr: { yes: 'oui', no: 'non', attachment: 'pièce jointe' },
};

export function formWords(formLanguage: string | null | undefined, readerWords: TextWords): TextWords {
  const language = formLanguage ? primaryLanguage(formLanguage) : '';
  return wordsByLanguage[language] ?? readerWords;
}

// A linkId is anything without braces or white space (Form Builder ids carry "/" and ".").
const placeholder = /\{([^{}\s]+)\}/g;

export function responseToText(
  questionnaire: Pick<FhirQuestionnaire, 'item'> | null,
  response: QuestionnaireResponse | null,
  mode: TextMode,
  template: string | null | undefined,
  words: TextWords = englishWords,
): string {
  const items = response?.item ?? [];
  if (mode === 'Template' && template && template.trim()) return fromTemplate(template, items, words);
  const texts = new Map(allItems(questionnaire).map((item) => [item.linkId, item.text]));
  if (mode === 'Summary') return summaryLines(items, texts, words).join('\n');
  return answerList(items, texts, words).join('\n');
}

// The text a reader gets for the mode a questionnaire is set to, and the mode that really made it. The one place that decides the
// fallbacks, used by the case page, the wizard and the settings tab (the same text for the group and the sender):
//   Template without a template of the reader's language -> answer list; a mode this UI does not know (an older UI meeting a newer
//   value) -> answer list. A Summary with nothing left to say stays a Summary with an EMPTY text (the rule leaves out the unanswered
//   options, so the answer list must not bring them back); the case page then shows no form card, see formText's count.
export function readableText(
  questionnaire: Pick<FhirQuestionnaire, 'item'> | null,
  response: QuestionnaireResponse | null,
  wanted: string,
  template: string | null | undefined,
  words: TextWords = englishWords,
): { mode: TextMode; text: string; blocks: TemplateBlock[] | null } {
  const effective = formWords(questionnaireLanguage(questionnaire), words);
  // blocks (TPLMD1): the template's Markdown for the page, only in Template mode and only when the template uses a mark; `text` is always the plain text.
  if (wanted === 'Template' && template && template.trim()) {
    return { mode: 'Template', text: responseToText(questionnaire, response, 'Template', template, effective), blocks: templateBlocks(template, response, effective) };
  }

  if (wanted === 'Summary') return { mode: 'Summary', text: responseToText(questionnaire, response, 'Summary', null, effective), blocks: null };

  return { mode: 'AnswerList', text: responseToText(questionnaire, response, 'AnswerList', null, effective), blocks: null };
}

// The primary subtag of a language tag, lower case: "de-CH" and "DE" give "de". A blank tag gives "".
export function primaryLanguage(tag: string): string {
  return tag.trim().split(/[-_]/)[0]!.toLowerCase();
}

// The questionnaire's own language (FHIR Questionnaire.language), or null when it has none (missing, not a string, blank). Tolerant: the
// questionnaire is read from stored JSON.
export function questionnaireLanguage(questionnaire: unknown): string | null {
  const language = typeof questionnaire === 'object' && questionnaire !== null ? (questionnaire as { language?: unknown }).language : undefined;
  return typeof language === 'string' && primaryLanguage(language) ? language.trim() : null;
}

// The template for the readable text, or null (then the answer list shows). TPLLANG1: form content is never translated, so the template
// follows the FORM's language, not the reader's. First hit wins; a template counts only when its text is not blank:
//   1. the template of the form's own language (primary subtag, case-insensitive: "de-CH" = "de");
//   2. the form has a language but no template matches: the only template there is, if there is exactly one;
//   3. the form has no language: the template of the reader's language, else the only template, if there is exactly one;
//   4. none.
// The same rule is ResponseText.FormText on the server (the mail); test/fixtures/case-text/parity.json holds the cases for both.
export function templateFor(templates: readonly TemplateText[], readerLanguage: string, formLanguage?: string | null): string | null {
  const usable = templates.filter((t) => t.text.trim());
  const own = formLanguage ? primaryLanguage(formLanguage) : '';
  if (own) {
    const match = usable.find((t) => primaryLanguage(t.language) === own);
    if (match) return match.text;
    return usable.length === 1 ? usable[0]!.text : null;
  }

  const read = usable.find((t) => t.language === readerLanguage);
  if (read) return read.text;
  return usable.length === 1 ? usable[0]!.text : null;
}

export function placeholders(template: string): string[] {
  return [...new Set([...template.matchAll(placeholder)].map((m) => m[1]!))];
}

// The {linkId}s of the template that the form does not have (they would stay empty).
export function unknownPlaceholders(template: string, questionnaire: Pick<FhirQuestionnaire, 'item'> | null): string[] {
  const known = new Set(allItems(questionnaire).map((item) => item.linkId));
  return placeholders(template).filter((id) => !known.has(id));
}

function oneLine(text: string): string {
  return text.replace(/\s+/g, ' ').trim();
}

// The text of a coding / reference / title as one clean line: white space (NBSP, double spaces) collapsed, composed form (NFC).
const clean = (text: string | undefined): string => oneLine(text ?? '').normalize('NFC');

// A long free text is cut in the Summary (the full text stays in the answer list, "Show all answers").
export const summaryTextLimit = 120;
// One Summary line (a section) is never longer than this, so a hostile or huge response stays short.
export const summaryLineLimit = 600;

// Cut at a word boundary with an ellipsis; a text without a usable space is cut hard. By code points, so no lone surrogate is left.
export function cutText(text: string, limit = summaryTextLimit): string {
  const chars = Array.from(text);
  if (chars.length <= limit) return text;
  const head = chars.slice(0, limit);
  const space = head.lastIndexOf(' ');
  const cut = (space >= limit / 2 ? head.slice(0, space) : head).join('');
  return `${cut.replace(/[\s,;:.\-–]+$/, '')}…`;
}

// limit: cut every text to that many characters (the Summary); none: whole (the answer list and the template).
function valueOf(answer: ResponseAnswer, words: TextWords, limit?: number): string {
  const cut = (text: string) => (limit === undefined ? text : cutText(text, limit));
  if (answer.valueCoding) return cut(clean(answer.valueCoding.display || answer.valueCoding.code));
  if (answer.valueQuantity) {
    const q = answer.valueQuantity;
    // A quantity without a number (only a unit) is not an answer.
    return typeof q.value === 'number' && Number.isFinite(q.value) ? cut(clean(`${q.value} ${q.unit || q.code || ''}`)) : '';
  }

  if (answer.valueBoolean === true) return words.yes;
  if (answer.valueBoolean === false) return words.no;
  // An attachment without a title is still an answer.
  if (answer.valueAttachment) return cut(clean(answer.valueAttachment.title) || words.attachment || 'attachment');
  if (answer.valueReference) return cut(clean(answer.valueReference.display));
  const plain = answer.valueString ?? answer.valueInteger ?? answer.valueDecimal ?? answer.valueDate ?? answer.valueDateTime ?? answer.valueTime ?? answer.valueUri;
  return plain === undefined || plain === null ? '' : cut(oneLine(String(plain)));
}

// The label of an item: its own text, else the form's, else its linkId (an empty text counts as none).
const labelOf = (item: ResponseItem, texts: Map<string, string | undefined>, limit?: number): string => {
  const label = oneLine(item.text || texts.get(item.linkId) || item.linkId);
  return limit === undefined ? label : cutText(label, limit);
};

// What "answered" means for the answer list, the grouped list, the template and the count: not THE RULE below (which the Summary
// adds to), only "there is an answer": a value that is not empty and not the form's explicit "unanswered" option.
export function isUnanswered(answer: ResponseAnswer | undefined): boolean {
  if (answer === undefined) return true;
  if (valueOf(answer, englishWords) === '') return true;
  return isUnansweredOption(answer);
}

function answered(item: ResponseItem): ResponseAnswer[] {
  return (item.answer ?? []).filter((a) => !isUnanswered(a));
}

// The items below an item: its own and the ones under its answers (follow-up questions).
function children(item: ResponseItem): ResponseItem[] {
  return [...(item.item ?? []), ...(item.answer ?? []).flatMap((a) => a.item ?? [])];
}

// ---- Summary (QPREV1) -------------------------------------------------------------------------------------------------------------
// Modelled on the "Compact" case description of the earlier implementation, written again for iPath's response tree (no code taken).
// One line per section (a top-level group): "Section: answer, answer". A "yes" gives the question's text, a "no" gives "Fever (no)", a
// quantity question names its value ("Weight loss 88 kg"), free text, numbers and dates are labelled ("Age: 54", "Comment: ..."), a coded
// answer stands alone ("Core biopsy") unless it is an "unknown" answer, which would be unreadable without its question ("Clinical history:
// Unknown"). Follow-up answers go in brackets: "Pain (Duration: 3 weeks, Night pain)"; a single quantity follow-up is not labelled (its
// parent names it), several are; every other follow-up value carries its question. A section with nothing left is dropped. Plain text
// only; every text is cut (summaryTextLimit) and one line is capped (summaryLineLimit).

// Coded answers are bare ("Core biopsy") except the "unknown" ones. Set to true to label every coded answer ("Material: Core biopsy").
const labelAllCodedAnswers = false;

// The explicit "unanswered" option of a questionnaire. In the FHIR forms of iPath it is the coding `no-information-provided` (shown
// "No information provided", "Keine Angabe"); the display is matched too, as a form made elsewhere may use its own code. "Unknown" is
// NOT here: "unknown" is a statement (the sender looked and does not know), not a missing answer.
const unansweredCodes = new Set(['no-information-provided', 'no-data', 'not-answered']);
const unansweredDisplays = /^(no information( provided)?|no data|not answered|keine angaben?|keine daten|nicht beantwortet|aucune information|pas d.information|pas de donn[ée]es|non renseign[ée]e?)\.?$/i;

// The "unknown"-type answers (a statement, shown, but labelled with their question): the FHIR codes and the wording in en, de, fr, it.
const unknownCodes = new Set(['unknown', 'unk', 'asku', 'asked-unknown']);
const unknownDisplays = /^(unknown|not known|unklar|unbekannt|inconnue?|sconosciuto|non noto)\.?$/i;

const codeOf = (answer: ResponseAnswer): string | undefined => {
  const code = clean(answer.valueCoding?.code).toLowerCase();
  return code || undefined;
};

function isUnansweredOption(answer: ResponseAnswer): boolean {
  const code = codeOf(answer);
  const display = clean(answer.valueCoding?.display);
  return (code !== undefined && unansweredCodes.has(code)) || (display !== '' && unansweredDisplays.test(display));
}

function isUnknownAnswer(answer: ResponseAnswer): boolean {
  const code = codeOf(answer);
  const display = clean(answer.valueCoding?.display);
  return (code !== undefined && unknownCodes.has(code)) || (display !== '' && unknownDisplays.test(display));
}

// QTEXT2: the region forms answer yes / no with a CODED answer; it reads like valueBoolean. SNOMED 373066001 (yes) and 373067005 (no),
// matched by code alone like the codes above (no system check; the codes are long numbers that no other system uses), or the display
// words of en, de, fr, it. "Unknown" stays what it is (isUnknownAnswer): it is not a yes or a no.
const yesCodes = new Set(['373066001']);
const noCodes = new Set(['373067005']);
const yesDisplays = /^(yes|ja|oui|sì)\.?$/i;
const noDisplays = /^(no|nein|non)\.?$/i;

function codedYesNo(answer: ResponseAnswer): boolean | undefined {
  if (!answer.valueCoding) return undefined;
  const code = codeOf(answer);
  const display = clean(answer.valueCoding.display);
  if ((code !== undefined && yesCodes.has(code)) || (display !== '' && yesDisplays.test(display))) return true;
  if ((code !== undefined && noCodes.has(code)) || (display !== '' && noDisplays.test(display))) return false;
  return undefined;
}

// The yes / no of each answer of ONE question (aligned with `answers`): valueBoolean, or a coded yes / no. A coded yes / no counts only
// when every answer of the question is a boolean or a coded yes / no / unknown; a multi-answer question that also holds a real coded
// value (a site, a diagnosis) is left as it is.
function truths(answers: ResponseAnswer[]): (boolean | undefined)[] {
  const allYesNo = answers.every((a) => a.valueBoolean !== undefined || (a.valueCoding !== undefined && (codedYesNo(a) !== undefined || isUnknownAnswer(a))));
  return answers.map((a) => (a.valueBoolean !== undefined ? a.valueBoolean : allYesNo ? codedYesNo(a) : undefined));
}

// THE RULE (the maintainer, 3 Dec 2026): the Summary leaves out only what was not answered, and nothing else.
//   left out: no answer item (undefined), an empty value, the form's explicit "unanswered" option (isUnanswered);
//   shown:    every active answer, an explicit "no" (valueBoolean false) included. (The earlier implementation hid a "no".)
// To hide an explicit "no" after all, add ONE line before the final return:
//     if (answer.valueBoolean === false) return true;
// (Only the Summary asks isLeftOut; the answer list, the grouped list and the template keep showing a "no".)
export function isLeftOut(answer: ResponseAnswer | undefined): boolean {
  if (isUnanswered(answer)) return true;
  return false;
}

const shown = (item: ResponseItem): ResponseAnswer[] => (item.answer ?? []).filter((a) => !isLeftOut(a));

const isGroup = (item: ResponseItem): boolean => shown(item).length === 0 && children(item).length > 0;

const isQuantity = (item: ResponseItem): boolean => shown(item).some((a) => a.valueQuantity !== undefined);

type Texts = Map<string, string | undefined>;

// An item and everything under it as Summary pieces. nested: a follow-up under an answer ("Pain (...)"): there a coded answer always
// carries its question, and a single quantity is bare. bare: this item is the only quantity among its siblings.
function pieces(item: ResponseItem, texts: Texts, words: TextWords, nested: boolean, bare: boolean): string[] {
  const answers = shown(item);
  if (!answers.length) return list(children(item), texts, words, nested);

  const label = labelOf(item, texts, summaryTextLimit);
  const sub = list(children(item), texts, words, true);
  let attached = !sub.length;
  const withSub = (text: string): string => {
    if (attached) return text;
    attached = true;
    return `${text} (${sub.join(', ')})`;
  };
  const out: string[] = [];
  const truth = truths(answers);
  const booleans = new Set(truth.filter((t) => t !== undefined));
  if (booleans.has(true)) out.push(withSub(label));
  if (booleans.has(false)) {
    // An explicit "no" whose follow-ups are answered shows them too: "Pain (no, Night pain)".
    out.push(attached ? `${label} (${words.no})` : `${label} (${words.no}, ${sub.join(', ')})`);
    attached = true;
  }

  const quantities = [...new Set(answers.filter((a) => a.valueQuantity).map((a) => valueOf(a, words, summaryTextLimit)))];
  if (quantities.length) out.push(withSub(bare ? quantities.join(', ') : `${label} ${quantities.join(', ')}`));

  const others = [...new Set(answers.filter((a, i) => truth[i] === undefined && !a.valueQuantity).map((a) => (
    a.valueCoding && !nested && !labelAllCodedAnswers && !isUnknownAnswer(a)
      ? valueOf(a, words, summaryTextLimit)
      : `${label}: ${valueOf(a, words, summaryTextLimit)}`
  )))];
  out.push(...others);
  // Follow-ups of an answer that has no bracket to hold them (free text, coded) stand next to it, each with its question.
  if (!attached) out.push(...sub);
  return out;
}

// Several items next to each other: a single quantity among them is bare when they are follow-ups.
function list(items: ResponseItem[], texts: Texts, words: TextWords, nested: boolean): string[] {
  const single = nested && items.filter(isQuantity).length === 1;
  return items.flatMap((item) => pieces(item, texts, words, nested, single && isQuantity(item)));
}

// Top-level items outside any group collect into one unlabelled line at their place.
function summaryLines(items: ResponseItem[], texts: Texts, words: TextWords): string[] {
  const lines: string[] = [];
  let loose: ResponseItem[] = [];
  const add = (head: string, own: string[]) => {
    if (own.length) lines.push(cutText(`${head}${own.join(', ')}`, summaryLineLimit));
  };
  const flush = () => {
    add('', list(loose, texts, words, false));
    loose = [];
  };
  for (const item of items) {
    if (!isGroup(item)) {
      loose.push(item);
      continue;
    }

    flush();
    add(`${labelOf(item, texts, summaryTextLimit)}: `, list(children(item), texts, words, false));
  }

  flush();
  return lines;
}

function answerList(items: ResponseItem[], texts: Map<string, string | undefined>, words: TextWords, out: string[] = []): string[] {
  for (const item of items) {
    const values = answered(item).map((a) => valueOf(a, words));
    if (values.length) out.push(`${labelOf(item, texts)}: ${values.join(', ')}`);
    answerList(children(item), texts, words, out);
  }

  return out;
}

function findAll(items: ResponseItem[], linkId: string, out: ResponseItem[] = []): ResponseItem[] {
  for (const item of items) {
    if (item.linkId === linkId) out.push(item);
    else findAll(children(item), linkId, out);
  }

  return out;
}

// inner: a follow-up under an answer shows its value only ("Pain (3 weeks)").
function short(item: ResponseItem, words: TextWords, inner = false): string {
  const values = answered(item);
  const sub = children(item).map((k) => short(k, words, values.length > 0)).filter(Boolean).join(', ');
  if (!values.length) return sub;
  const truth = truths(values);
  if (values.length === 1 && truth[0] === false) return '';
  const label = oneLine(item.text || item.linkId);
  const joined = values.map((a) => valueOf(a, words)).join(', ');
  const head = values.length === 1 && truth[0] === true ? label : inner ? joined : `${label} ${joined}`;
  return head + (sub ? ` (${sub})` : '');
}

function fill(items: ResponseItem[], linkId: string, words: TextWords): string {
  return findAll(items, linkId)
    .map((item) => {
      const values = answered(item);
      const truth = truths(values);
      // A coded yes / no reads like a boolean here too (the word of the reader's language).
      const text = (a: ResponseAnswer, i: number): string => (truth[i] === undefined ? valueOf(a, words) : truth[i] ? words.yes : words.no);
      return values.length ? values.map(text).join(', ') : children(item).map((k) => short(k, words)).filter(Boolean).join(', ');
    })
    .filter(Boolean)
    .join('; ');
}

// TPLLANG1 addendum: text between two placeholders that is only spaces and ", ; : ·" is a separator. An empty placeholder takes its separator
// with it: the one on its left, and, while no placeholder before it on the line has a value (it is the first or only empty ones come
// before it), the one on its right. "{sex}, {age}, {side}" with age empty gives "Female, Left", with age and side empty "Female", with sex
// empty "68 years, Left". A label ("Symptoms: {x}") is not a separator, so it stays. The same code is ResponseText.FromTemplate (C#).
const separatorOnly = /^[ \t,;:·]*$/;

// One template line with its placeholders filled. The values are not put in as text but as marks (valueMark) with their texts in `values`, so that the
// Markdown of the template is read before any answer is in it (TPLMD1: an answer never formats). null: the line is dropped.
function templateLine(line: string, items: ResponseItem[], words: TextWords, values: string[]): string | null {
  const found = [...line.matchAll(placeholder)];
  if (!found.length) return stripSentinels(line).trimEnd();
  const filled = found.map((m) => fill(items, m[1]!, words));
  if (!filled.some(Boolean)) return null;

  // literals[0] is before the first placeholder, literals[k] between placeholder k-1 and k, the last after the final one.
  const literals: string[] = [];
  let at = 0;
  for (const m of found) {
    literals.push(stripSentinels(line.slice(at, m.index)));
    at = m.index + m[0].length;
  }

  literals.push(stripSentinels(line.slice(at)));
  const dropped = new Set<number>();
  let filledBefore = false;
  filled.forEach((value, k) => {
    if (value) {
      filledBefore = true;
      return;
    }

    if (k > 0 && separatorOnly.test(literals[k]!)) dropped.add(k);
    if (!filledBefore && k < filled.length - 1 && separatorOnly.test(literals[k + 1]!)) dropped.add(k + 1);
  });

  const mark = (k: number): string => {
    if (!filled[k]) return '';
    values.push(filled[k]!);
    return valueMark(values.length - 1);
  };
  let text = literals[0]! + mark(0);
  for (let k = 1; k < filled.length; k++) text += (dropped.has(k) ? '' : literals[k]!) + mark(k);
  return (text + literals[filled.length]!).trimEnd();
}

// The template as lines: the blocks marks ("# ", "- ") read, the placeholders filled, the inline marks read, the values in as plain text. Blank lines of
// the template stay paragraph breaks, but never two in a row and never at the ends.
function templateLines(template: string, items: ResponseItem[], words: TextWords): FilledLine[] {
  const lines: FilledLine[] = [];
  for (const raw of template.replace(/\r\n?/g, '\n').split('\n')) {
    const { kind, content } = classifyLine(raw);
    const values: string[] = [];
    const text = templateLine(content, items, words, values);
    if (text === null) continue;
    if (text === '' && kind === 'text') {
      if (lines.length > 0 && lines[lines.length - 1]!.kind !== 'blank') lines.push({ kind: 'blank', inline: [] });
      continue;
    }

    lines.push({ kind, inline: parseInline(text, values) });
  }

  while (lines.length > 0 && lines[lines.length - 1]!.kind === 'blank') lines.pop();
  return lines;
}

function fromTemplate(template: string, items: ResponseItem[], words: TextWords): string {
  return plainLines(templateLines(template, items, words)).join('\n').trim();
}

// The same text for the page: its blocks, or null when the template has no Markdown mark (the page then shows the plain text).
export function templateBlocks(template: string, response: QuestionnaireResponse | null, words: TextWords = englishWords): TemplateBlock[] | null {
  return toBlocks(templateLines(template, response?.item ?? [], words));
}

export interface AnswerGroup {
  group: string | null;
  rows: { question: string; answer: string }[];
}

// The grouped list "Show form" folds out on the case page (mockup 09): a group of the form is a header with its answered items below;
// answered items outside any group collect under no header. Empty answers never show. Plain text only.
export function answerGroups(
  questionnaire: Pick<FhirQuestionnaire, 'item'> | null,
  response: QuestionnaireResponse | null,
  words: TextWords = englishWords,
): AnswerGroup[] {
  const texts = new Map(allItems(questionnaire).map((item) => [item.linkId, item.text]));
  const rowsOf = (item: ResponseItem): { question: string; answer: string }[] => {
    const values = answered(item).map((a) => valueOf(a, words));
    const own = values.length ? [{ question: labelOf(item, texts), answer: values.join(', ') }] : [];
    return [...own, ...children(item).flatMap(rowsOf)];
  };
  const groups: AnswerGroup[] = [];
  for (const item of response?.item ?? []) {
    const rows = rowsOf(item);
    if (!rows.length) continue;
    const isGroup = answered(item).length === 0 && children(item).length > 0;
    const group = isGroup ? labelOf(item, texts) : null;
    const last = groups.at(-1);
    if (group === null && last?.group === null) last.rows.push(...rows);
    else groups.push({ group, rows });
  }

  return groups;
}

export const answerCount = (groups: readonly AnswerGroup[]): number => groups.reduce((sum, g) => sum + g.rows.length, 0);
