import { describe, expect, it } from 'vitest';
import { memoryDatabaseHost } from '../../src/platform/memoryDatabase';
import { flushOutbox } from '../../src/offline/outbox';
import { openStore } from '../../src/offline/store';
import { comment, me, other, syncCase } from '../helpers/fixtures';
import { nodeSqlJs } from '../helpers/platform';

const now = '2026-11-22T10:00:00Z';

async function fresh() {
  const host = memoryDatabaseHost(nodeSqlJs);
  const store = await openStore(await host.open());
  return { host, store };
}

describe('the database behind the platform interface', () => {
  it('batch_failingStatement_rollsEverythingBack', async () => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    await db.batch([{ sql: 'CREATE TABLE t (id TEXT PRIMARY KEY)' }]);
    await expect(db.batch([{ sql: 'INSERT INTO t VALUES (?)', params: ['a'] }, { sql: 'INSERT INTO t VALUES (?)', params: ['a'] }])).rejects.toThrow();
    expect(await db.query('SELECT * FROM t')).toEqual([]);
  });

  it('open_afterClose_keepsTheDataUntilDestroy', async () => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const first = await openStore(await host.open());
    await first.setMeta('k', { a: 1 });
    await first.close();
    const second = await openStore(await host.open());
    expect(await second.getMeta('k')).toEqual({ a: 1 });
    await host.destroy();
    const third = await openStore(await host.open());
    expect(await third.getMeta('k')).toBeNull();
  });
});

describe('the store', () => {
  it('putCases_sameCaseTwice_replacesTheCaseAndItsComments', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1', { comments: [comment('m1', 'first', '2026-11-21T10:00:00Z')], commentCount: 1 })], now);
    await store.putCases([syncCase('c1', { comments: [comment('m2', 'second', '2026-11-21T11:00:00Z')], commentCount: 1 })], now);
    const stored = await store.getCase('c1');
    expect(stored?.details.comments.map((c) => c.id)).toEqual(['m2']);
    expect(await store.caseIds()).toEqual(['c1']);
  });

  it('putCases_keepsOpenedOnAndListNumbers', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1')], now);
    await store.markOpened('c1', '2026-11-22T11:00:00Z');
    await store.putCases([syncCase('c1', { title: 'Changed' })], now);
    const stored = await store.getCase('c1');
    expect(stored?.openedOn).toBe('2026-11-22T11:00:00Z');
    expect(stored?.details.title).toBe('Changed');
  });

  it('putCases_caseWithoutItsNullFields_isStored', async () => {
    const { store } = await fresh();
    const bare = JSON.parse(JSON.stringify(syncCase('c1', { subtitle: null, accessionNo: null, caseType: null, bodySiteCode: null }), (_k, v: unknown) => (v === null ? undefined : v)));
    await store.putCases([bare], now);
    expect((await store.getCase('c1'))?.details.title).toBe('Case c1');
    expect((await store.listCases({ sort: 'newest', offset: 0, limit: 5 }))[0]?.subtitle).toBeNull();
  });

  it('putCases_dropsFormsAndWritableTypes', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1', { writableCommentTypes: ['Note'], commentForms: [], canRevealOpinions: true })], now);
    const stored = (await store.getCase('c1'))!;
    expect(stored.details.commentForms).toBeUndefined();
    expect(stored.details.writableCommentTypes).toBeUndefined();
    expect(stored.details.canRevealOpinions).toBe(false);
  });

  it('listCases_filtersSortsAndSearches', async () => {
    const { store } = await fresh();
    await store.putCases([
      syncCase('c1', { title: 'Alpha liver', enteredOn: '2026-11-01T00:00:00Z', owner: me }),
      syncCase('c2', { title: 'Beta skin', enteredOn: '2026-11-03T00:00:00Z' }),
      syncCase('c3', { title: 'Gamma 100% sure', enteredOn: '2026-11-02T00:00:00Z', groupId: 'group-b' }),
    ], now);
    expect((await store.listCases({ sort: 'newest', offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c2', 'c3', 'c1']);
    expect((await store.listCases({ sort: 'oldest', offset: 1, limit: 1 })).map((i) => i.id)).toEqual(['c3']);
    expect((await store.listCases({ sort: 'title', groupId: 'group-a', offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c1', 'c2']);
    expect((await store.listCases({ sort: 'newest', ownerId: me.userId, offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c1']);
    expect((await store.listCases({ sort: 'newest', search: 'SKIN', offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c2']);
    expect((await store.listCases({ sort: 'newest', search: '100%', offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c3']);
    expect((await store.listCases({ sort: 'newest', search: '%', offset: 0, limit: 10 })).map((i) => i.id)).toEqual(['c3']);
    expect(await store.countCases({ groupId: 'group-a' })).toBe(2);
  });

  it('listCases_searchFindsCommentTextButNotARemovedOne', async () => {
    const { store } = await fresh();
    await store.putCases([
      syncCase('c1', { comments: [comment('m1', 'granuloma noted', '2026-11-21T10:00:00Z')] }),
      syncCase('c2', { comments: [comment('m2', 'secret removed text', '2026-11-21T10:00:00Z', other, true)] }),
    ], now);
    expect((await store.listCases({ sort: 'newest', search: 'granuloma', offset: 0, limit: 5 })).map((i) => i.id)).toEqual(['c1']);
    expect(await store.listCases({ sort: 'newest', search: 'secret', offset: 0, limit: 5 })).toEqual([]);
  });

  it('removeCases_alsoRemovesTheImageIndexOfThoseCases', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1'), syncCase('c2')], now);
    await store.putImage({ path: '/api/images/a', caseId: 'c1', kind: 'preview', file: 'f1', size: 10, storedOn: now, usedOn: now });
    await store.putImage({ path: '/api/images/b', caseId: 'c2', kind: 'preview', file: 'f2', size: 10, storedOn: now, usedOn: now });
    await store.removeCases(['c1']);
    expect((await store.images()).map((i) => i.path)).toEqual(['/api/images/b']);
  });

  it('clearAll_removesCasesOutboxAndMeta', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1')], now);
    await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'hello', documentId: null, commentType: null, createdOn: now });
    await store.setMeta('position', 'p');
    await store.clearAll();
    expect(await store.caseIds()).toEqual([]);
    expect(await store.outbox()).toEqual([]);
    expect(await store.getMeta('position')).toBeNull();
  });
});

// VIEW1-APP: the outbox row keeps the area a slide comment saves; schema version 2 adds one nullable column to the app's own database.
describe('the outbox and the saved view', () => {
  const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: '/9j/QUJD' };

  it('addOutbox_withAView_keepsTheRegionAndThePictureAndReadsThemBack', async () => {
    const { store } = await fresh();
    await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'in this area', documentId: 'slide', commentType: null, viewRegion: view, createdOn: now });
    await store.addOutbox({ id: 'g2', caseId: 'c1', text: 'no picture', documentId: 'slide', commentType: null, viewRegion: { x: 0, y: 0, width: 1, height: 1 }, createdOn: '2026-11-22T10:00:01Z' });
    await store.addOutbox({ id: 'g3', caseId: 'c1', text: 'plain', documentId: null, commentType: null, createdOn: '2026-11-22T10:00:02Z' });

    const rows = await store.outbox('c1');

    expect(rows.map((r) => r.viewRegion)).toEqual([view, { x: 0, y: 0, width: 1, height: 1 }, null]);
  });

  it('outbox_aDamagedViewColumn_readsAsNoView_andTheCommentStillSends', async () => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    const store = await openStore(db);
    await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'x', documentId: 'slide', commentType: null, createdOn: now });
    await db.batch([{ sql: 'UPDATE outbox SET view_region = ? WHERE id = ?', params: ['{not json', 'g1'] }]);
    expect((await store.outbox())[0]).toMatchObject({ id: 'g1', text: 'x', viewRegion: null });
    await db.batch([{ sql: 'UPDATE outbox SET view_region = ? WHERE id = ?', params: [JSON.stringify({ x: 'a', y: 1, width: 1, height: 1 }), 'g1'] }]);
    expect((await store.outbox())[0]?.viewRegion).toBeNull();
  });

  // S2 (review): a stored view is checked when it is written and when it is read; an invalid one is dropped (the text goes without it), never sent as it is.
  const jpeg = '/9j/QUJD';
  const cells: [string, string, unknown][] = [
    ['numbers out of range', JSON.stringify({ x: 5, y: -1, width: 1e9, height: 0, thumbnail: jpeg }), null],
    ['a side of zero', JSON.stringify({ x: 0.1, y: 0.1, width: 0, height: 0.2 }), null],
    ['an area sticking out of the image', JSON.stringify({ x: 0.8, y: 0.1, width: 0.5, height: 0.2 }), null],
    ['text where a number belongs', JSON.stringify({ x: 'a', y: 1, width: 1, height: 1 }), null],
    ['not JSON', '{not json', null],
    ['JSON that is no object', '42', null],
    ['a 60,000 character picture that is not base64', JSON.stringify({ x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: '*'.repeat(60_000) }), { x: 0.1, y: 0.1, width: 0.2, height: 0.2 }],
    ['a base64 picture that is not a JPEG', JSON.stringify({ x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: 'iVBORw0KGgo=' }), { x: 0.1, y: 0.1, width: 0.2, height: 0.2 }],
    ['a base64 picture over the 24 KB limit', JSON.stringify({ x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: `/9j/${'A'.repeat(32_768)}` }), { x: 0.1, y: 0.1, width: 0.2, height: 0.2 }],
    ['a valid view', JSON.stringify({ x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: jpeg }), { x: 0.1, y: 0.1, width: 0.2, height: 0.2, thumbnail: jpeg }],
  ];

  it.each(cells)('outbox_aStoredCellWith_%s_ReadsAsWhatIsValidOfIt', async (_name, cell, expected) => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    const store = await openStore(db);
    await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'kept', documentId: 'slide', commentType: null, createdOn: now });
    await db.batch([{ sql: 'UPDATE outbox SET view_region = ? WHERE id = ?', params: [cell, 'g1'] }]);

    const [row] = await store.outbox();

    expect(row).toMatchObject({ id: 'g1', text: 'kept' });
    expect(row!.viewRegion ?? null).toEqual(expected);
  });

  it.each(cells.filter(([name]) => name !== 'not JSON' && name !== 'a valid view'))('addOutbox_aViewWith_%s_IsNotWrittenAsItIs', async (_name, cell) => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    const store = await openStore(db);
    const value = JSON.parse(cell) as never;

    await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'kept', documentId: 'slide', commentType: null, viewRegion: value, createdOn: now });

    const [raw] = await db.query<{ view_region: string | null }>('SELECT view_region FROM outbox');
    const written = raw!.view_region ? (JSON.parse(raw!.view_region) as { thumbnail?: string; x: number }) : null;
    // Nothing invalid reaches the column: no area, or the area without its bad picture.
    expect(written === null || (written.x >= 0 && written.x < 1)).toBe(true);
    expect(written?.thumbnail === undefined || /^\/9j\/[A-Za-z0-9+/]*={0,2}$/.test(written.thumbnail)).toBe(true);
    expect(written?.thumbnail === undefined || written.thumbnail.length <= 32_768).toBe(true);
    expect((await store.outbox())[0]).toMatchObject({ text: 'kept' });
  });

  // The database of the app before VIEW1-APP: schema version 1, an outbox table without the column, a waiting comment in it.
  async function versionOneDatabase() {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    await db.batch([
      { sql: 'CREATE TABLE meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)' },
      { sql: `CREATE TABLE outbox (id TEXT PRIMARY KEY, case_id TEXT NOT NULL, text TEXT NOT NULL, document_id TEXT, comment_type TEXT, created_on TEXT NOT NULL, status TEXT NOT NULL, error TEXT, attempts INTEGER NOT NULL DEFAULT 0)` },
      { sql: `INSERT INTO meta (k, v) VALUES ('schema', '1')` },
      { sql: `INSERT INTO outbox (id, case_id, text, document_id, comment_type, created_on, status) VALUES ('old', 'c1', 'written before the update', 'img', NULL, ?, 'waiting')`, params: [now] },
    ]);
    return { host, db };
  }

  it('openStore_aVersionOneDatabase_getsTheColumn_keepsItsRows_andSendsThemAsPlainComments', async () => {
    const { db } = await versionOneDatabase();

    const store = await openStore(db);

    expect(await store.outbox()).toMatchObject([{ id: 'old', text: 'written before the update', documentId: 'img', viewRegion: null, status: 'waiting' }]);
    expect(await db.query(`SELECT v FROM meta WHERE k = 'schema'`)).toEqual([{ v: '2' }]);
    // The upgraded row goes out like a plain comment.
    const sent: unknown[] = [];
    await flushOutbox(store, (item) => {
      sent.push(item.viewRegion ?? null);
      return Promise.resolve({ ok: true, status: 201, data: comment('old', 't', now) });
    });
    expect(sent).toEqual([null]);
    expect(await store.outbox()).toEqual([]);
    // New rows keep a view.
    await store.addOutbox({ id: 'new', caseId: 'c1', text: 'x', documentId: 'slide', commentType: null, viewRegion: view, createdOn: now });
    expect((await store.outbox())[0]?.viewRegion).toEqual(view);
  });

  it('openStore_theUpgradeRunsOnce_openingAgainAndALostVersionRowAreHarmless', async () => {
    const { db } = await versionOneDatabase();
    await openStore(db);

    const again = await openStore(db);
    expect((await again.outbox())[0]?.id).toBe('old');

    // clearAll empties the meta table, the version row with it; the column is still there and the next open must not try to add it twice.
    await again.clearAll();
    const afterClear = await openStore(db);
    await afterClear.addOutbox({ id: 'n', caseId: 'c1', text: 'x', documentId: 'slide', commentType: null, viewRegion: view, createdOn: now });
    expect((await afterClear.outbox())[0]?.viewRegion).toEqual(view);
    expect(await db.query(`SELECT v FROM meta WHERE k = 'schema'`)).toEqual([{ v: '2' }]);
  });

  it('openStore_aFreshDatabase_isVersionTwoWithTheColumn', async () => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    await openStore(db);
    expect(await db.query(`SELECT v FROM meta WHERE k = 'schema'`)).toEqual([{ v: '2' }]);
    await expect(db.query('SELECT view_region FROM outbox LIMIT 0')).resolves.toEqual([]);
  });

  it('openStore_aDatabaseFromANewerApp_isRefused', async () => {
    const host = memoryDatabaseHost(nodeSqlJs);
    const db = await host.open();
    await openStore(db);
    await db.batch([{ sql: `UPDATE meta SET v = '3' WHERE k = 'schema'` }]);
    await expect(openStore(db)).rejects.toThrow('newer app');
  });
});

describe('sort keys', () => {
  it('listCases_sortThatIsAnObjectPropertyName_fallsBackToNewest', async () => {
    const { store } = await fresh();
    await store.putCases([syncCase('c1', { enteredOn: '2026-11-01T00:00:00Z' }), syncCase('c2', { enteredOn: '2026-11-02T00:00:00Z' })], now);
    for (const sort of ['constructor', 'toString', '__proto__', 'hasOwnProperty-desc']) {
      expect((await store.listCases({ sort, offset: 0, limit: 5 })).map((i) => i.id)).toEqual(['c2', 'c1']);
    }
  });
});
