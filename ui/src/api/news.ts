import type { GridRequest, Paged, TermsVersion } from './admin';
import { request } from './http';

// CT1 (rule tables V, W, P in the CT1 report (project archive)). The texts are Markdown; the one renderer (content/sanitize.ts) shows them.
export type NewsAudience = 'Public' | 'SignedIn';

export interface NewsItem {
  id: string;
  title: string;
  body: string;
  publishedOn: string;
  pinned: boolean;
  audience: NewsAudience;
  communityId: string | null;
  communityName: string | null;
  version: string;
  // The admin list only; a public reader never gets the author.
  authorName: string | null;
}

export interface NewsInput {
  title: string;
  body: string;
  audience: NewsAudience;
  communityId: string | null;
  pinned: boolean;
}

export interface NewsChipCounts {
  all: number;
  pinned: number;
  public: number;
  signedIn: number;
  community: number;
}

export interface ContentPage {
  id: string;
  name: string;
  title: string;
  body: string;
  version: string;
  modifiedOn: string;
}

// What an anonymous reader gets of a page: no id, no edit time.
export type PublicPage = Pick<ContentPage, 'name' | 'title' | 'body' | 'version'>;

const id = (value: string) => encodeURIComponent(value);

// Anonymous reads: the server decides what this caller may see (anonymous, signed in, member of a community).
export const getNews = (page = 1, pageSize = 10) => request<Paged<NewsItem>>('GET', `/api/news?page=${page}&pageSize=${pageSize}`);

export const getNewsItem = (newsId: string) => request<NewsItem>('GET', `/api/news/${id(newsId)}`);

export const getContentPage = (name: string) => request<PublicPage>('GET', `/api/pages/${id(name)}`);

export const searchNews = (r: GridRequest) => {
  const query = new URLSearchParams({ page: String(r.page), pageSize: String(r.pageSize) });
  if (r.sort) query.set('sort', r.sort);
  if (r.desc) query.set('desc', 'true');
  if (r.search) query.set('search', r.search);
  if (r.filter && r.filter !== 'all') query.set('filter', r.filter);
  return request<Paged<NewsItem>>('GET', `/api/admin/news?${query.toString()}`);
};

export const countNews = (search: string) => request<NewsChipCounts>('GET', `/api/admin/news/counts?search=${encodeURIComponent(search)}`);

export const createNews = (input: NewsInput) => request<NewsItem>('POST', '/api/admin/news', input);

export const saveNews = (newsId: string, version: string, input: NewsInput) => request<NewsItem>('PUT', `/api/admin/news/${id(newsId)}`, { version, ...input });

export const deleteNews = (newsId: string) => request<void>('DELETE', `/api/admin/news/${id(newsId)}`);

export const listAdminPages = () => request<ContentPage[]>('GET', '/api/admin/pages');

export const createPage = (name: string, title: string, body: string) => request<ContentPage>('POST', '/api/admin/pages', { name, title, body });

export const savePage = (name: string, version: string, title: string, body: string) =>
  request<ContentPage>('PUT', `/api/admin/pages/${id(name)}`, { version, title, body });

export const deletePage = (name: string) => request<void>('DELETE', `/api/admin/pages/${id(name)}`);

// The general terms: the existing endpoints (system admin); the list now carries how many accounts accepted each version.
export const getGeneralTermsVersions = () => request<TermsVersion[]>('GET', '/api/terms');

export const publishGeneralTerms = (text: string) => request<TermsVersion>('PUT', '/api/terms', { text });
