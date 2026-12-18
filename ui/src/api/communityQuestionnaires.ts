import { request } from './http';
import type { QuestionnaireUsage } from './questionnaires';
import type { TemplateText, TextMode } from '../questionnaires/responseToText';

// QCOMM1: what a community admin sees of the questionnaires (api-for-ui.md §7l-2). textMode/templates: the global setting; ownTextMode/ownTemplates:
// this community's (null: none, the global one applies); linkedFor: the usages the community links it for (empty: its text cannot be set here).
export interface CommunityQuestionnaireRow {
  id: string;
  name: string;
  usage: QuestionnaireUsage;
  alsoUsages: QuestionnaireUsage[];
  currentVersion: number;
  language: string | null;
  bodySites: string[];
  textMode: TextMode;
  templates: TemplateText[];
  ownTextMode: TextMode | null;
  ownTemplates: TemplateText[] | null;
  effectiveTextMode: TextMode;
  linkedFor: QuestionnaireUsage[];
}

export interface CommunityQuestionnaires {
  version: number;
  items: CommunityQuestionnaireRow[];
}

// fhir: the active version's Questionnaire as JSON text.
export interface CommunityQuestionnaire {
  version: number;
  questionnaire: CommunityQuestionnaireRow;
  effectiveTemplates: TemplateText[];
  fhir: string;
}

const base = (communityId: string) => `/api/communities/${encodeURIComponent(communityId)}`;

export const listCommunityQuestionnaires = (communityId: string) =>
  request<CommunityQuestionnaires>('GET', `${base(communityId)}/questionnaires`);

export const getCommunityQuestionnaire = (communityId: string, questionnaireId: string) =>
  request<CommunityQuestionnaire>('GET', `${base(communityId)}/questionnaires/${encodeURIComponent(questionnaireId)}`);

// textMode null and templates [] take the community back to the global setting.
export const setCommunityQuestionnaireText = (communityId: string, questionnaireId: string, version: number, textMode: TextMode | null, templates: TemplateText[]) =>
  request<CommunityQuestionnaire>('PUT', `${base(communityId)}/questionnaire-links/${encodeURIComponent(questionnaireId)}/text`, { version, textMode, templates });
