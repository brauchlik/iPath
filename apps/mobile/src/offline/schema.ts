import type { LocalDatabase } from '../platform/types';

// The offline copy (encrypted by SQLCipher on the phone). Whole cases, not rows of comments: a sync replaces a case and its comments as one
// unit (ADR 0003), so the case answer is kept as JSON next to the few columns the lists, the search and the cache rules need.
//  - version 1: the first shape;
//  - version 2 (VIEW1-APP): the outbox row keeps the area a slide comment saved (`view_region`, one nullable JSON column: the area and its small picture).
//    Rows written before it have NULL there and send as plain comments. This is the app's own database, not the server's schema.
export const schemaVersion = 2;

export const schema: string[] = [
  `CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL)`,
  `CREATE TABLE IF NOT EXISTS cases (
    id TEXT PRIMARY KEY,
    group_id TEXT NOT NULL,
    group_name TEXT NOT NULL,
    owner_id TEXT NOT NULL,
    owner_name TEXT,
    title TEXT NOT NULL,
    subtitle TEXT,
    accession_no TEXT,
    case_type TEXT,
    body_site_code TEXT,
    entered_on TEXT NOT NULL,
    activity_on TEXT NOT NULL,
    image_count INTEGER NOT NULL DEFAULT 0,
    comment_count INTEGER NOT NULL DEFAULT 0,
    is_new INTEGER NOT NULL DEFAULT 0,
    new_comments INTEGER NOT NULL DEFAULT 0,
    opened_on TEXT,
    fetched_on TEXT NOT NULL,
    search TEXT NOT NULL,
    body TEXT NOT NULL
  )`,
  `CREATE INDEX IF NOT EXISTS cases_group ON cases (group_id, entered_on)`,
  `CREATE INDEX IF NOT EXISTS cases_entered ON cases (entered_on)`,
  `CREATE TABLE IF NOT EXISTS visible (id TEXT PRIMARY KEY)`,
  `CREATE TABLE IF NOT EXISTS outbox (
    id TEXT PRIMARY KEY,
    case_id TEXT NOT NULL,
    text TEXT NOT NULL,
    document_id TEXT,
    comment_type TEXT,
    created_on TEXT NOT NULL,
    status TEXT NOT NULL,
    error TEXT,
    attempts INTEGER NOT NULL DEFAULT 0
  )`,
  `CREATE TABLE IF NOT EXISTS images (
    path TEXT PRIMARY KEY,
    case_id TEXT NOT NULL,
    kind TEXT NOT NULL,
    file TEXT NOT NULL,
    size INTEGER NOT NULL,
    stored_on TEXT NOT NULL,
    used_on TEXT NOT NULL
  )`,
  `CREATE INDEX IF NOT EXISTS images_case ON images (case_id)`,
  `CREATE TABLE IF NOT EXISTS case_images (image_id TEXT NOT NULL, case_id TEXT NOT NULL, PRIMARY KEY (image_id, case_id))`,
  `CREATE INDEX IF NOT EXISTS case_images_case ON case_images (case_id)`,
];

// Steps from an older shape, run once each, in order. A step is written so that running it on a database that already has its change is harmless
// (`meta` can lose its version row: the store's clearAll empties it), because the version row is only a hint of where to start.
const upgrades: { to: number; run: (db: LocalDatabase) => Promise<void> }[] = [
  {
    to: 2,
    run: async (db) => {
      try {
        await db.batch([{ sql: 'ALTER TABLE outbox ADD COLUMN view_region TEXT' }]);
      } catch (error) {
        // The column is already there (a version row that was lost): fine. Anything else is a real failure.
        const present = await db.query('SELECT view_region FROM outbox LIMIT 0').then(() => true, () => false);
        if (!present) throw error;
      }
    },
  },
];

export async function migrate(db: LocalDatabase): Promise<void> {
  await db.batch(schema.map((sql) => ({ sql })));
  const [row] = await db.query<{ v: string }>(`SELECT v FROM meta WHERE k = 'schema'`);
  // A database written by a newer app is not touched (a downgrade): the caller treats it as unavailable.
  if (row && Number(row.v) > schemaVersion) throw new Error('database from a newer app');
  // `schema` creates the first shape; a missing, damaged or older version row starts from there.
  const from = row && Number.isInteger(Number(row.v)) && Number(row.v) >= 1 ? Number(row.v) : 1;
  for (const step of upgrades) if (step.to > from) await step.run(db);
  if (!row || Number(row.v) !== schemaVersion) {
    await db.batch([{ sql: `INSERT INTO meta (k, v) VALUES ('schema', ?) ON CONFLICT(k) DO UPDATE SET v = excluded.v`, params: [String(schemaVersion)] }]);
  }
}
