import type { NewsItem } from '../api/news';

const day = 24 * 60 * 60 * 1000;

// The newest item opens and is marked "new" while it is at most a week old. The list is in the server's order (pinned first), so the
// newest by date is looked for, and a pinned old item does not count.
export function newestFreshId(items: readonly Pick<NewsItem, 'id' | 'publishedOn' | 'pinned'>[], now: Date, days = 7): string | null {
  const newest = items.reduce<Pick<NewsItem, 'id' | 'publishedOn'> | null>(
    (best, item) => (best === null || Date.parse(item.publishedOn) > Date.parse(best.publishedOn) ? item : best),
    null,
  );
  return newest !== null && now.getTime() - Date.parse(newest.publishedOn) <= days * day ? newest.id : null;
}

export type NewsVisibilityKind = 'public' | 'signedIn' | 'community';

// What an item's badge says: everyone, signed-in users only, or the members of one community.
export function visibilityOf(item: Pick<NewsItem, 'audience' | 'communityId'>): NewsVisibilityKind {
  return item.communityId !== null ? 'community' : item.audience === 'SignedIn' ? 'signedIn' : 'public';
}
