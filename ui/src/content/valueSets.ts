import { reactive } from 'vue';
import { listValueSets, valueSetTitles, type ValueSetInfo, type ValueSetKind } from '../api/valueSets';
import type { ApiResult } from '../api/http';
import { transport } from '../api/transport';

// K1c: the server's patterns for the two kinds of code (a code outside them is refused whatever the value set says), the system default sets, and
// the small amount of state the pickers share: the list of value sets and the titles of the codes on screen. Titles come from the server's
// value-set folder; without it a code shows as the code.
export const morphologyPattern = /^[0-9]{4,5}[A-Z]?\/[012369]$/;
export const topographyPattern = /^C[0-9]{2}(\.[0-9](\.[0-9]{3})?)?$/;

export const patternOf = (kind: ValueSetKind): RegExp => (kind === 'morphology' ? morphologyPattern : topographyPattern);

export const defaultValueSet: Readonly<Record<ValueSetKind, string>> = { morphology: 'icdo-morpho', topography: 'icdo-topo' };

// The frequent sites of the Forms wizard's first page (codes only; the names come from the topography value set).
export const frequentSites: readonly string[] = ['C77.0', 'C77.3', 'C73', 'C50', 'C44'];

// Walking up the tree by the shape of the code, as the server does (Topography.Levels): C92.1.100, C92.1, C92.
export function siteLevels(code: string): string[] {
  if (code.length > 5) return [code, code.slice(0, 5), code.slice(0, 3)];
  return code.length > 3 ? [code, code.slice(0, 3)] : [code];
}

// A trimmed, upper-cased code when it fits the kind's pattern, else null (the topography codes are upper-case; morphology codes are as typed).
export function wellFormed(kind: ValueSetKind, text: string): string | null {
  const code = kind === 'topography' ? text.trim().toUpperCase() : text.trim();
  return patternOf(kind).test(code) ? code : null;
}

export type Switch = 'inherit' | 'on' | 'off';

export const switchOf = (own: boolean | null | undefined): Switch => (own === null || own === undefined ? 'inherit' : own ? 'on' : 'off');

// The group's own toggle, else the community's, else off (the server's rule; shown as the value that counts).
export const effectiveToggle = (group: boolean | null | undefined, community: boolean | null | undefined): boolean => group ?? community ?? false;

export interface ChoiceOption {
  value: string;
  label: string;
}

// The select of one kind: "inherit" first (value ''), then the loaded sets of that kind; a stored id that is no longer loaded stays selectable, marked.
export function valueSetOptions(list: readonly ValueSetInfo[], kind: ValueSetKind, current: string, inheritLabel: string, goneLabel: (id: string) => string): ChoiceOption[] {
  const options: ChoiceOption[] = [{ value: '', label: inheritLabel }];
  for (const set of list.filter((s) => s.kind === kind)) options.push({ value: set.id, label: set.title });
  if (current !== '' && !options.some((o) => o.value === current)) options.push({ value: current, label: goneLabel(current) });
  return options;
}

// One list per language for the whole session; a failed or empty answer is kept too (the server has no folder), so the pickers fall back at once.
const lists = new Map<string, Promise<ValueSetInfo[]>>();

export function loadValueSets(lang: string, fetcher: (lang: string) => Promise<ApiResult<ValueSetInfo[]>> = listValueSets): Promise<ValueSetInfo[]> {
  let list = lists.get(lang);
  if (!list) {
    list = fetcher(lang).then((result) => (result.ok && Array.isArray(result.data) ? result.data : []));
    lists.set(lang, list);
  }

  return list;
}

export function forgetValueSets(): void {
  lists.clear();
  titles.clear();
}

// The titles asked for so far, by value set, language and code; '' means "the set does not know this code". Reactive, so a label fills in when it arrives.
const titles = reactive(new Map<string, string>());
const pending = new Set<string>();

const keyOf = (setId: string, lang: string, code: string) => `${setId}|${lang}|${code}`;

export function titleOf(setId: string | null | undefined, lang: string, code: string): string {
  return setId ? (titles.get(keyOf(setId, lang, code)) ?? '') : '';
}

// "9901/3 Title" when the title is known, else the code alone.
export function labelOf(setId: string | null | undefined, lang: string, code: string): string {
  const title = titleOf(setId, lang, code);
  return title ? `${code} ${title}` : code;
}

// Fetches the titles of the codes not asked for yet (at most 50 a call, as the server allows).
export async function ensureTitles(
  setId: string | null | undefined,
  lang: string,
  codes: readonly string[],
  fetcher: (setId: string, lang: string, codes: readonly string[]) => Promise<ApiResult<Record<string, string>>> = valueSetTitles,
): Promise<void> {
  // A device token may not read the value sets (api-for-ui.md 7m): the app shows the code itself, which is what this does without a title.
  if (!setId || transport().bearer) return;
  const wanted = [...new Set(codes)].filter((code) => code !== '' && !titles.has(keyOf(setId, lang, code)) && !pending.has(keyOf(setId, lang, code)));
  for (let from = 0; from < wanted.length; from += 50) {
    const batch = wanted.slice(from, from + 50);
    batch.forEach((code) => pending.add(keyOf(setId, lang, code)));
    const result = await fetcher(setId, lang, batch);
    for (const code of batch) {
      pending.delete(keyOf(setId, lang, code));
      titles.set(keyOf(setId, lang, code), result.ok ? (result.data[code] ?? '') : '');
    }
  }
}

// What a picker also needs: a title it just received in a search answer, so a chosen code shows its title without another call.
export function rememberTitle(setId: string, lang: string, code: string, title: string): void {
  titles.set(keyOf(setId, lang, code), title);
}
