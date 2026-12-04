import { request } from './http';

// K1c (rule table V in the K1c report (project archive)): the ICD-O value sets the server loaded from its own folder. Reference data, the same for
// everybody; the server answers 404 for a set it does not hold (no folder configured, or the file did not load).
export type ValueSetKind = 'morphology' | 'topography';

export interface ValueSetInfo {
  id: string;
  kind: ValueSetKind;
  title: string;
  languages: string[];
  codeCount: number;
}

export interface ValueSetCode {
  code: string;
  title: string;
  // A range node of the tree (topography) is a heading, not a code to store.
  pickable: boolean;
  hasChildren: boolean;
  // The titles of the ancestors, top first (topography hits only).
  path: string[];
}

export interface ValueSetCodes {
  items: ValueSetCode[];
  total: number;
}

export interface ValueSetQuery {
  q?: string;
  parent?: string;
  skip?: number;
  take?: number;
}

const id = (value: string) => encodeURIComponent(value);

export const listValueSets = (lang: string) => request<ValueSetInfo[]>('GET', `/api/value-sets?lang=${id(lang)}`);

export function searchValueSet(setId: string, lang: string, query: ValueSetQuery = {}) {
  const parts = [`lang=${id(lang)}`];
  if (query.q) parts.push(`q=${id(query.q)}`);
  if (query.parent) parts.push(`parent=${id(query.parent)}`);
  if (query.skip) parts.push(`skip=${query.skip}`);
  if (query.take) parts.push(`take=${query.take}`);
  return request<ValueSetCodes>('GET', `/api/value-sets/${id(setId)}/codes?${parts.join('&')}`);
}

export const valueSetTitles = (setId: string, lang: string, codes: readonly string[]) =>
  request<Record<string, string>>('GET', `/api/value-sets/${id(setId)}/titles?lang=${id(lang)}&codes=${codes.map(id).join(',')}`);
