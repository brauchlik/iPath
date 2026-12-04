// ACCT1: the readable text of a token's scopes ("Cases: Read"), the same words as the administrators' token list. Written out so the key check sees every
// key; a scope this code does not know yet shows its own name.
const scopeKeys: Readonly<Record<string, string>> = {
  'questionnaires:read': 'admin.apiTokens.scope.questionnaires_read',
  'questionnaires:write': 'admin.apiTokens.scope.questionnaires_write',
  'community-questionnaires:read': 'admin.apiTokens.scope.community-questionnaires_read',
  'community-questionnaires:write': 'admin.apiTokens.scope.community-questionnaires_write',
  'community-value-sets:read': 'admin.apiTokens.scope.community-value-sets_read',
  'community-value-sets:write': 'admin.apiTokens.scope.community-value-sets_write',
  'cases:read': 'admin.apiTokens.scope.cases_read',
  'cases:write': 'admin.apiTokens.scope.cases_write',
  'comments:write': 'admin.apiTokens.scope.comments_write',
};
const areaKeys: Readonly<Record<string, string>> = {
  questionnaires: 'admin.apiTokens.area.questionnaires',
  'community-questionnaires': 'admin.apiTokens.area.community-questionnaires',
  'community-value-sets': 'admin.apiTokens.area.community-value-sets',
  cases: 'admin.apiTokens.area.cases',
  comments: 'admin.apiTokens.area.comments',
};
const stateKeys: Readonly<Record<string, string>> = {
  Active: 'admin.apiTokens.state.Active',
  Expired: 'admin.apiTokens.state.Expired',
  Dormant: 'admin.apiTokens.state.Dormant',
};

type Translate = (key: string) => string;

export function scopeLabel(scope: string, t: Translate): string {
  const [area = '', action = ''] = scope.split(':');
  const areaText = areaKeys[area] ? t(areaKeys[area]) : area;
  if (action === 'read') return `${areaText}: ${t('admin.apiTokens.action.read')}`;
  return action === 'write' ? `${areaText}: ${t('admin.apiTokens.action.write')}` : scope;
}

export function scopeHint(scope: string, t: Translate): string {
  return scopeKeys[scope] ? t(scopeKeys[scope]) : scope;
}

export function stateLabel(state: string, t: Translate): string {
  return stateKeys[state] ? t(stateKeys[state]) : state;
}
