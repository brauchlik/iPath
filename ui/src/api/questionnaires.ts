import { request, upload, type ApiResult } from './http';
import type { GridRequest, Paged } from './admin';
import type { FhirQuestionnaire } from '../questionnaires/fhir';
import type { TemplateText, TextMode } from '../questionnaires/responseToText';

// The questionnaire admin API (api-for-ui.md §7b), system admins only.
export type QuestionnaireUsage = 'CaseDescription' | 'Annotation' | 'FollowUp' | 'FinalAssessment';
export const usages: readonly QuestionnaireUsage[] = ['CaseDescription', 'Annotation', 'FollowUp', 'FinalAssessment'];

export type UsedByKind = 'Community' | 'Group';

export interface UsedBy {
  kind: UsedByKind;
  id: string;
  name: string;
  usage: QuestionnaireUsage;
  communityId: string;
}

export interface UsageCount {
  usage: QuestionnaireUsage;
  communities: number;
  groups: number;
}

export interface QuestionnaireRow {
  id: string;
  fhirId: string;
  name: string;
  usage: QuestionnaireUsage;
  // CTPL1: the other usages the form is offered for; 'Annotation' makes it a comment template.
  alsoUsages: QuestionnaireUsage[];
  active: boolean;
  versionNumber: number;
  modifiedOn: string;
  usedBy: UsedBy[];
}

export interface QuestionnaireVersion {
  number: number;
  status: 'Active' | 'Retired';
  itemCount: number;
  fileName: string | null;
  uploadedOn: string;
  uploadedBy: string | null;
  uploadedByName: string | null;
}

export interface QuestionnaireDetail {
  id: string;
  fhirId: string;
  name: string;
  usage: QuestionnaireUsage;
  alsoUsages: QuestionnaireUsage[];
  bodySites: string[];
  textMode: TextMode;
  templates: TemplateText[];
  active: boolean;
  revision: number;
  // W2: the order in the Forms wizard ("first in admin order"), 0 to 9999, ascending.
  sortOrder: number;
  createdOn: string;
  modifiedOn: string;
  modifiedBy: string | null;
  modifiedByName: string | null;
  currentVersion: QuestionnaireVersion;
  usedBy: UsedBy[];
  usageCounts: UsageCount[];
}

export interface QuestionnaireSettings {
  name: string;
  usage: QuestionnaireUsage;
  alsoUsages: QuestionnaireUsage[];
  bodySites: string[];
  textMode: TextMode;
  templates: TemplateText[];
  active: boolean;
  revision: number;
  sortOrder: number;
}

const base = '/api/admin/questionnaires';
const id = (value: string) => encodeURIComponent(value);

function listQuery(r: Pick<GridRequest, 'page' | 'pageSize' | 'sort' | 'desc' | 'search' | 'filter' | 'extra'>) {
  const query = new URLSearchParams({ page: String(r.page), pageSize: String(r.pageSize), desc: String(r.desc) });
  if (r.sort) query.set('sort', r.sort);
  if (r.search) query.set('search', r.search);
  if (r.filter) query.set('filter', r.filter);
  if (r.extra) query.set('usage', r.extra);
  return query.toString();
}

export const listQuestionnaires = (r: GridRequest) => request<Paged<QuestionnaireRow>>('GET', `${base}?${listQuery(r)}`);

// The chip counts: one cheap call per chip (page size 1, only the total is read), for the search and usage of the request.
export async function questionnaireCounts(r: Pick<GridRequest, 'search' | 'extra'>): Promise<Record<string, number> | null> {
  const chips = ['active', 'inactive', 'all'];
  const results = await Promise.all(chips.map((filter) => request<Paged<QuestionnaireRow>>('GET',
    `${base}?${listQuery({ page: 1, pageSize: 1, sort: '', desc: false, search: r.search, filter, extra: r.extra })}`)));
  if (results.some((result) => !result.ok)) return null;
  return Object.fromEntries(chips.map((chip, i) => [chip, (results[i] as { data: Paged<QuestionnaireRow> }).data.totalCount]));
}

export const getQuestionnaire = (questionnaireId: string) => request<QuestionnaireDetail>('GET', `${base}/${id(questionnaireId)}`);
export const listVersions = (questionnaireId: string) => request<QuestionnaireVersion[]>('GET', `${base}/${id(questionnaireId)}/versions`);

// The stored FHIR JSON of a version (the active one when none is given); a download URL for the browser too.
export const downloadUrl = (questionnaireId: string, version?: number) =>
  `${base}/${id(questionnaireId)}/download${version ? `?version=${version}` : ''}`;
export const getQuestionnaireJson = (questionnaireId: string, version?: number) =>
  request<FhirQuestionnaire>('GET', downloadUrl(questionnaireId, version));

// The usage is always sent: the server stores CaseDescription when it is missing.
export const createQuestionnaire = (file: File, fhirId: string, name: string, usage: QuestionnaireUsage, onProgress: (f: number) => void = () => {}) => {
  const query = new URLSearchParams({ usage });
  if (fhirId) query.set('fhirId', fhirId);
  if (name) query.set('name', name);
  return upload<{ id: string; fhirId: string; name: string; itemCount: number }>(`${base}?${query.toString()}`, file, onProgress);
};

export const uploadVersion = (questionnaireId: string, file: File, importAnyway: boolean, onProgress: (f: number) => void = () => {}) =>
  upload<{ number: number; itemCount: number; idRewritten: boolean }>(
    `${base}/${id(questionnaireId)}/versions?importAnyway=${importAnyway}`, file, onProgress);

export const saveSettings = (questionnaireId: string, body: Omit<QuestionnaireSettings, 'active'>) =>
  request<QuestionnaireSettings>('PUT', `${base}/${id(questionnaireId)}/settings`, body);

export const setActive = (questionnaireId: string, active: boolean) =>
  request<QuestionnaireSettings>('PUT', `${base}/${id(questionnaireId)}/active`, { active });

// The id and the mismatch extensions of a 409 Questionnaire.FhirIdMismatch.
export function mismatchOf(result: ApiResult<unknown>): { fileId: string; fhirId: string } | null {
  if (result.ok || result.code !== 'Questionnaire.FhirIdMismatch') return null;
  const fileId = result.extensions?.fileId;
  const fhirId = result.extensions?.fhirId;
  return typeof fileId === 'string' && typeof fhirId === 'string' ? { fileId, fhirId } : null;
}
