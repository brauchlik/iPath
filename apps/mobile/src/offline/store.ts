import type { CaseDetails, CaseListItem, ViewRegion } from '@ui/api/types';
import type { LocalDatabase, SqlStatement, SqlValue } from '../platform/types';
import { migrate } from './schema';
import { checkedView } from './viewCheck';
import type { OutboxItem, OutboxStatus, StoredCase, StoredImage, SyncCase } from './types';

// The offline copy's data access: the one place that writes SQL. Every method is one statement or one atomic batch. The engine above it
// decides what to keep; this only keeps it.

interface CaseRow {
  id: string;
  body: string;
  fetched_on: string;
  opened_on: string | null;
  is_new: number;
  new_comments: number;
}

interface ListRow {
  id: string;
  title: string;
  subtitle: string | null;
  accession_no: string | null;
  case_type: string | null;
  body_site_code: string | null;
  group_id: string;
  group_name: string;
  entered_on: string;
  image_count: number;
  comment_count: number;
  is_new: number;
  new_comments: number;
  body: string;
}

interface ImageRow {
  path: string;
  case_id: string;
  kind: string;
  file: string;
  size: number;
  stored_on: string;
  used_on: string;
}

interface OutboxRow {
  id: string;
  case_id: string;
  text: string;
  document_id: string | null;
  comment_type: string | null;
  view_region: string | null;
  created_on: string;
  status: string;
  error: string | null;
  attempts: number;
}

// The stored area of an outbox row (JSON text, written by this app): read through the same check as a write (viewCheck.ts); what is not a valid view is no view, and the comment goes as plain text.
function viewOf(json: string | null | undefined): ViewRegion | null {
  if (!json) return null;
  try {
    return checkedView(JSON.parse(json));
  } catch {
    return null;
  }
}

export interface ListFilter {
  groupId?: string | null;
  ownerId?: string | null;
  search?: string;
  // The server owns what is new or unread; offline these are the numbers the last list from the server left (rememberListItems).
  flag?: 'new' | 'newComments' | 'unread';
}

export interface ListQuery extends ListFilter {
  sort: string;
  offset: number;
  limit: number;
}

const sortColumns: Record<string, string> = {
  newest: 'entered_on DESC, id DESC',
  oldest: 'entered_on ASC, id ASC',
  activity: 'activity_on DESC, id DESC',
  title: 'lower(title) ASC, id ASC',
};

const textColumn: Record<string, string> = { sender: 'owner_name', type: 'case_type', accession: 'accession_no', bodysite: 'body_site_code' };

// Cases without a value come last in either direction, like the server's lists.
function orderBy(sort: string): string {
  const [column, direction] = sort.endsWith('-desc') ? [sort.slice(0, -5), 'DESC'] : [sort, 'ASC'];
  const text = Object.hasOwn(textColumn, column) ? textColumn[column] : undefined;
  if (text) return `(${text} IS NULL OR ${text} = '') ASC, lower(${text}) ${direction}, id ASC`;
  return Object.hasOwn(sortColumns, sort) ? (sortColumns[sort] ?? 'entered_on DESC, id DESC') : 'entered_on DESC, id DESC';
}

const escapeLike = (value: string) => value.replace(/[\\%_]/g, (c) => `\\${c}`);

export function searchText(details: CaseDetails): string {
  const live = (details.comments ?? []).filter((c) => !c.removed);
  const parts = [
    details.title, details.subtitle, details.accessionNo, details.caseType, details.bodySiteCode, details.description, details.owner.userName, details.groupName,
    ...live.map((c) => c.text),
  ];
  return parts.filter((p): p is string => typeof p === 'string' && p !== '').join('\n').toLowerCase();
}

// What is stored is the answer without what the phone cannot use or must not trust offline.
export function strip(details: CaseDetails | SyncCase): CaseDetails {
  const copy: Partial<CaseDetails> = { ...details };
  delete copy.commentForms;
  delete copy.valueSets;
  delete copy.commentMorphology;
  delete copy.writableCommentTypes;
  // Unknown writable types: the comment box offers a plain comment (an empty list would hide the box).
  return { ...(copy as CaseDetails), canRevealOpinions: false };
}

function documentIds(nodes: CaseDetails['documents'], into: Set<string>): void {
  for (const node of nodes) {
    if (node.image) into.add(node.image.id);
    if (node.file) into.add(node.file.id);
    documentIds(node.children, into);
  }
}

function imageLinks(details: CaseDetails): SqlStatement[] {
  const ids = new Set(details.images.map((i) => i.id));
  documentIds(details.documents, ids);
  return [
    { sql: 'DELETE FROM case_images WHERE case_id = ?', params: [details.id] },
    ...[...ids].map((imageId) => ({ sql: 'INSERT OR IGNORE INTO case_images (image_id, case_id) VALUES (?, ?)', params: [imageId, details.id] })),
  ];
}

function latestActivity(details: CaseDetails): string {
  let latest = details.enteredOn;
  for (const comment of details.comments ?? []) if (!comment.removed && comment.postedOn > latest) latest = comment.postedOn;
  return latest;
}

function whereOf(filter: ListFilter): { where: string; params: SqlValue[] } {
  const clauses: string[] = [];
  const params: SqlValue[] = [];
  if (filter.groupId) {
    clauses.push('group_id = ?');
    params.push(filter.groupId);
  }

  if (filter.ownerId) {
    clauses.push('owner_id = ?');
    params.push(filter.ownerId);
  }

  const search = filter.search?.trim().toLowerCase();
  if (search) {
    clauses.push(`search LIKE ? ESCAPE '\\'`);
    params.push(`%${escapeLike(search)}%`);
  }

  if (filter.flag === 'new') clauses.push('is_new = 1');
  else if (filter.flag === 'newComments') clauses.push('new_comments > 0');
  else if (filter.flag === 'unread') clauses.push('(is_new = 1 OR new_comments > 0)');
  return { where: clauses.length ? `WHERE ${clauses.join(' AND ')}` : '', params };
}

const imageOf = (row: ImageRow): StoredImage => ({
  path: row.path, caseId: row.case_id, kind: row.kind as StoredImage['kind'], file: row.file, size: row.size, storedOn: row.stored_on, usedOn: row.used_on,
});

export async function openStore(db: LocalDatabase) {
  await migrate(db);

  const getMeta = async <T>(key: string): Promise<T | null> => {
    const [row] = await db.query<{ v: string }>('SELECT v FROM meta WHERE k = ?', [key]);
    if (!row) return null;
    try {
      return JSON.parse(row.v) as T;
    } catch {
      return null;
    }
  };

  const metaStatement = (key: string, value: unknown): SqlStatement =>
    value === null
      ? { sql: 'DELETE FROM meta WHERE k = ?', params: [key] }
      : { sql: 'INSERT INTO meta (k, v) VALUES (?, ?) ON CONFLICT(k) DO UPDATE SET v = excluded.v', params: [key, JSON.stringify(value)] };

  const caseStatement = (c: CaseDetails | SyncCase, now: string): SqlStatement => {
    const details = strip(c);
    return {
      sql: `INSERT INTO cases (id, group_id, group_name, owner_id, owner_name, title, subtitle, accession_no, case_type, body_site_code, entered_on, activity_on,
              image_count, comment_count, fetched_on, search, body)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            ON CONFLICT(id) DO UPDATE SET group_id = excluded.group_id, group_name = excluded.group_name, owner_id = excluded.owner_id, owner_name = excluded.owner_name,
              title = excluded.title, subtitle = excluded.subtitle, accession_no = excluded.accession_no, case_type = excluded.case_type,
              body_site_code = excluded.body_site_code, entered_on = excluded.entered_on, activity_on = excluded.activity_on, image_count = excluded.image_count,
              comment_count = excluded.comment_count, fetched_on = excluded.fetched_on, search = excluded.search, body = excluded.body`,
      params: [
        // A field the server leaves out (a null it does not write) is null in the columns.
        details.id, details.groupId, details.groupName, details.owner.userId, details.owner.userName ?? null, details.title ?? '', details.subtitle ?? null, details.accessionNo ?? null,
        details.caseType ?? null, details.bodySiteCode ?? null, details.enteredOn, latestActivity(details), details.images?.length ?? 0, details.commentCount ?? 0, now,
        searchText(details), JSON.stringify(details),
      ],
    };
  };

  return {
    getMeta,
    setMeta: (key: string, value: unknown) => db.batch([metaStatement(key, value)]),
    setMetaMany: (values: Record<string, unknown>) => db.batch(Object.entries(values).map(([key, value]) => metaStatement(key, value))),
    metaStatement,

    async caseIds(): Promise<string[]> {
      return (await db.query<{ id: string }>('SELECT id FROM cases')).map((r) => r.id);
    },

    async getCase(id: string): Promise<StoredCase | null> {
      const [row] = await db.query<CaseRow>('SELECT id, body, fetched_on, opened_on, is_new, new_comments FROM cases WHERE id = ?', [id]);
      if (!row) return null;
      return { id: row.id, details: JSON.parse(row.body) as CaseDetails, fetchedOn: row.fetched_on, openedOn: row.opened_on, isNew: row.is_new === 1, newComments: row.new_comments };
    },

    // Replaces each case and its comments as a whole, keeping what the phone itself knows (when it was opened, the list numbers). Idempotent.
    // `extra` runs in the same transaction (the position, the visible list).
    async putCases(cases: (CaseDetails | SyncCase)[], now: string, extra: SqlStatement[] = []): Promise<void> {
      const statements = cases.flatMap((c) => [caseStatement(c, now), ...imageLinks(strip(c))]);
      await db.batch([...statements, ...extra]);
    },

    async removeCases(ids: string[], extra: SqlStatement[] = []): Promise<void> {
      const statements = ids.flatMap((id) => [
        { sql: 'DELETE FROM cases WHERE id = ?', params: [id] },
        { sql: 'DELETE FROM images WHERE case_id = ?', params: [id] },
        { sql: 'DELETE FROM case_images WHERE case_id = ?', params: [id] },
      ]);
      await db.batch([...statements, ...extra]);
    },

    async markOpened(id: string, now: string): Promise<void> {
      await db.batch([{ sql: 'UPDATE cases SET opened_on = ?, is_new = 0, new_comments = 0 WHERE id = ?', params: [now, id] }]);
    },

    // Most recently opened first; `since` leaves out what was opened before that time.
    async openedIds(limit: number, since?: string): Promise<string[]> {
      const sql = `SELECT id FROM cases WHERE opened_on IS NOT NULL ${since ? 'AND opened_on >= ?' : ''} ORDER BY opened_on DESC LIMIT ?`;
      return (await db.query<{ id: string }>(sql, since ? [since, limit] : [limit])).map((r) => r.id);
    },

    async visibleIds(): Promise<string[]> {
      return (await db.query<{ id: string }>('SELECT id FROM visible')).map((r) => r.id);
    },

    visibleStatements: (hash: string, ids: string[]): SqlStatement[] => [
      { sql: 'DELETE FROM visible' },
      ...ids.map((id) => ({ sql: 'INSERT OR IGNORE INTO visible (id) VALUES (?)', params: [id] })),
      metaStatement('visibleHash', hash),
    ],

    // What the last list from the server said about read state; the lists offline show these numbers.
    async rememberListItems(items: CaseListItem[]): Promise<void> {
      await db.batch(items.map((i) => ({ sql: 'UPDATE cases SET is_new = ?, new_comments = ? WHERE id = ?', params: [i.isNew ? 1 : 0, i.newComments, i.id] })));
    },

    async countCases(filter: ListFilter): Promise<number> {
      const { where, params } = whereOf(filter);
      const [row] = await db.query<{ n: number }>(`SELECT count(*) AS n FROM cases ${where}`, params);
      return row?.n ?? 0;
    },

    async listCases(query: ListQuery): Promise<CaseListItem[]> {
      const { where, params } = whereOf(query);
      const rows = await db.query<ListRow>(
        `SELECT id, title, subtitle, accession_no, case_type, body_site_code, group_id, group_name, entered_on, image_count, comment_count, is_new, new_comments, body
         FROM cases ${where} ORDER BY ${orderBy(query.sort)} LIMIT ? OFFSET ?`,
        [...params, query.limit, query.offset],
      );
      return rows.map((row) => {
        const details = JSON.parse(row.body) as CaseDetails;
        return {
          id: row.id, title: row.title, subtitle: row.subtitle, accessionNo: row.accession_no, caseType: row.case_type, bodySiteCode: row.body_site_code,
          imageCount: row.image_count, commentCount: row.comment_count, state: details.state, enteredOn: row.entered_on, owner: details.owner,
          isNew: row.is_new === 1, newComments: row.new_comments, groupId: row.group_id, groupName: row.group_name,
        };
      });
    },

    async idsMatching(filter: ListFilter): Promise<string[]> {
      const { where, params } = whereOf(filter);
      return (await db.query<{ id: string }>(`SELECT id FROM cases ${where}`, params)).map((r) => r.id);
    },

    async addOutbox(item: Omit<OutboxItem, 'status' | 'error' | 'attempts'>): Promise<void> {
      const view = checkedView(item.viewRegion);
      await db.batch([{
        sql: `INSERT OR IGNORE INTO outbox (id, case_id, text, document_id, comment_type, view_region, created_on, status) VALUES (?, ?, ?, ?, ?, ?, ?, 'waiting')`,
        params: [item.id, item.caseId, item.text, item.documentId, item.commentType, view ? JSON.stringify(view) : null, item.createdOn],
      }]);
    },

    // pictures: false leaves the saved view's picture in the database (review M4: a list that only counts and names the waiting comments must not carry up to
    // 32 KB per row across the native bridge on every refresh); a row then says `hasView` and has no `viewRegion`.
    async outbox(caseId?: string, pictures = true): Promise<OutboxItem[]> {
      const columns = pictures ? '*' : 'id, case_id, text, document_id, comment_type, created_on, status, error, attempts, (view_region IS NOT NULL) AS has_view';
      const rows = await db.query<OutboxRow & { has_view?: number }>(`SELECT ${columns} FROM outbox ${caseId ? 'WHERE case_id = ?' : ''} ORDER BY created_on ASC, id ASC`, caseId ? [caseId] : []);
      return rows.map((r) => ({
        id: r.id, caseId: r.case_id, text: r.text, documentId: r.document_id, commentType: r.comment_type, createdOn: r.created_on,
        ...(pictures ? { viewRegion: viewOf(r.view_region) } : { hasView: r.has_view === 1 }),
        status: r.status as OutboxStatus, error: r.error, attempts: r.attempts,
      }));
    },

    async setOutboxState(id: string, status: OutboxStatus, error: string | null, countAttempt: boolean): Promise<void> {
      await db.batch([{ sql: 'UPDATE outbox SET status = ?, error = ?, attempts = attempts + ? WHERE id = ?', params: [status, error, countAttempt ? 1 : 0, id] }]);
    },

    // The server refused the row's view: it goes without it from now on (a retry never repeats the refused view).
    async clearOutboxView(id: string): Promise<void> {
      await db.batch([{ sql: 'UPDATE outbox SET view_region = NULL WHERE id = ?', params: [id] }]);
    },

    async removeOutbox(id: string): Promise<void> {
      await db.batch([{ sql: 'DELETE FROM outbox WHERE id = ?', params: [id] }]);
    },

    // Which case a picture belongs to (the cases' image and file ids), so a picture shown later can be filed under its case and go with it.
    async ownerOfImage(imageId: string): Promise<string | null> {
      const [row] = await db.query<{ case_id: string }>('SELECT case_id FROM case_images WHERE image_id = ? LIMIT 1', [imageId]);
      return row?.case_id ?? null;
    },

    async image(path: string): Promise<StoredImage | null> {
      const [row] = await db.query<ImageRow>('SELECT * FROM images WHERE path = ?', [path]);
      return row ? imageOf(row) : null;
    },

    async putImage(image: StoredImage): Promise<void> {
      await db.batch([{
        sql: `INSERT INTO images (path, case_id, kind, file, size, stored_on, used_on) VALUES (?, ?, ?, ?, ?, ?, ?)
              ON CONFLICT(path) DO UPDATE SET case_id = excluded.case_id, kind = excluded.kind, file = excluded.file, size = excluded.size, stored_on = excluded.stored_on, used_on = excluded.used_on`,
        params: [image.path, image.caseId, image.kind, image.file, image.size, image.storedOn, image.usedOn],
      }]);
    },

    async touchImage(path: string, now: string): Promise<void> {
      await db.batch([{ sql: 'UPDATE images SET used_on = ? WHERE path = ?', params: [now, path] }]);
    },

    // Oldest used first.
    async images(): Promise<StoredImage[]> {
      return (await db.query<ImageRow>('SELECT * FROM images ORDER BY used_on ASC')).map(imageOf);
    },

    async imagesOfCases(ids: string[]): Promise<StoredImage[]> {
      if (ids.length === 0) return [];
      return (await db.query<ImageRow>(`SELECT * FROM images WHERE case_id IN (${ids.map(() => '?').join(',')})`, ids)).map(imageOf);
    },

    async removeImages(paths: string[]): Promise<void> {
      await db.batch(paths.map((path) => ({ sql: 'DELETE FROM images WHERE path = ?', params: [path] })));
    },

    // Everything of the account: cases, comments, the outbox, the image index, the position. The schema stays.
    async clearAll(): Promise<void> {
      await db.batch(['cases', 'visible', 'outbox', 'images', 'case_images', 'meta'].map((table) => ({ sql: `DELETE FROM ${table}` })));
    },

    close: () => db.close(),
  };
}

export type Store = Awaited<ReturnType<typeof openStore>>;
