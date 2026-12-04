import { request } from './http';
import type { QuestionnaireUsage } from './questionnaires';

// Questionnaire links of communities and groups (api-for-ui.md §7l).
export interface LinkedQuestionnaire {
  questionnaireId: string;
  name: string;
  active: boolean;
  currentVersion: number;
  bodySites: string[];
  bodySiteFilter: string[] | null;
}

export interface LinkChoice {
  id: string;
  name: string;
  currentVersion: number;
  bodySites: string[];
}

export interface UsageLinks {
  usage: QuestionnaireUsage;
  links: LinkedQuestionnaire[];
  // Group only: true while the group has no links of its own for the usage; both are null on a community.
  inherits: boolean | null;
  inheritedLinks: LinkedQuestionnaire[] | null;
  choices: LinkChoice[];
}

export interface QuestionnaireLinks {
  version: number;
  usages: UsageLinks[];
}

export interface LinkInput {
  questionnaireId: string;
  bodySiteFilter?: string[] | null;
}

export type LinkOwner = 'communities' | 'groups';

const path = (owner: LinkOwner, ownerId: string) => `/api/${owner}/${encodeURIComponent(ownerId)}/questionnaire-links`;

export const getQuestionnaireLinks = (owner: LinkOwner, ownerId: string) => request<QuestionnaireLinks>('GET', path(owner, ownerId));

export const putQuestionnaireLinks = (owner: LinkOwner, ownerId: string, version: number, usage: QuestionnaireUsage, links: LinkInput[]) =>
  request<QuestionnaireLinks>('PUT', path(owner, ownerId), { version, usage, links });
