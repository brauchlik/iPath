import type { ApiFailure } from '../api/http';

// One message per error code of the content endpoints (CT1). Listed literally so the i18n key check sees every key.
const keys: Readonly<Record<string, string>> = {
  'News.TitleRequired': 'content.error.News.TitleRequired',
  'News.TitleInvalid': 'content.error.News.TitleInvalid',
  'News.TitleLength': 'content.error.News.TitleLength',
  'News.BodyRequired': 'content.error.News.BodyRequired',
  'News.BodyInvalid': 'content.error.News.BodyInvalid',
  'News.TextLength': 'content.error.News.TextLength',
  'News.AudienceUnknown': 'content.error.News.AudienceUnknown',
  'News.CommunityNeedsSignedIn': 'content.error.News.CommunityNeedsSignedIn',
  'News.NotFound': 'content.error.News.NotFound',
  'Community.NotFound': 'content.error.Community.NotFound',
  'Page.NameInvalid': 'content.error.Page.NameInvalid',
  'Page.Reserved': 'content.error.Page.Reserved',
  'Page.NameTaken': 'content.error.Page.NameTaken',
  'Page.TitleRequired': 'content.error.Page.TitleRequired',
  'Page.TitleInvalid': 'content.error.Page.TitleInvalid',
  'Page.TitleLength': 'content.error.Page.TitleLength',
  'Page.BodyRequired': 'content.error.Page.BodyRequired',
  'Page.BodyInvalid': 'content.error.Page.BodyInvalid',
  'Page.TextLength': 'content.error.Page.TextLength',
  'Page.NotFound': 'content.error.Page.NotFound',
  'Terms.TextRequired': 'content.error.Terms.TextRequired',
  'Terms.TextLength': 'content.error.Terms.TextLength',
  'Conflict.Concurrency': 'content.error.Conflict.Concurrency',
  'Settings.VersionRequired': 'content.error.Conflict.Concurrency',
  'Authorization.Forbidden': 'content.error.Authorization.Forbidden',
};

export function contentErrorKey(failure: ApiFailure): string {
  if (failure.status === 0) return 'common.error.network';
  if (failure.status === 503) return 'content.error.readOnly';
  return keys[failure.code ?? ''] ?? 'common.error.generic';
}
