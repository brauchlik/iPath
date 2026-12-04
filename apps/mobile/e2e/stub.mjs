// A stand-in for the iPath server, for the app's smoke tests: synthetic content only, a fixed pairing code, a fixed token, and a log of every
// request (method, path, Authorization, Origin) so a test can check that the token only ever travels in the header. It speaks the parts of the
// API the app calls (docs/api-for-ui.md): version, pair, me, groups, counts, case lists, case, comments, visit, images, thumbnails, DZI, the
// stream and DELETE /api/devices/self. Control calls live under /__stub and are not part of the API.
import { createServer } from 'node:http';
import { readFileSync } from 'node:fs';
import { deflateSync, gzipSync, crc32 } from 'node:zlib';

export const pairingCode = 'ABCD2345';
export const token = 'ipd_stubtoken_0123456789abcdefghijklmnopqrstuvwx';
const deviceId = '0192a000-0000-7000-8000-000000000001';

const ids = {
  community: '0192b000-0000-7000-8000-000000000001',
  groupA: '0192b000-0000-7000-8000-0000000000a1',
  groupB: '0192b000-0000-7000-8000-0000000000b1',
  groupC: '0192b000-0000-7000-8000-0000000000c1',
  caseNew: '0192c000-0000-7000-8000-000000000001',
  caseComments: '0192c000-0000-7000-8000-000000000002',
  caseOld: '0192c000-0000-7000-8000-000000000003',
  caseJoined: '0192c000-0000-7000-8000-000000000004',
  imageOne: '0192d000-0000-7000-8000-000000000001',
  imageTwo: '0192d000-0000-7000-8000-000000000002',
  odd: '0192d000-0000-7000-8000-000000000009',
  fresh: '0192d000-0000-7000-8000-0000000000a1',
  slide: '0192d000-0000-7000-8000-000000000003',
  tiff: '0192d000-0000-7000-8000-000000000004',
  userA: '0192e000-0000-7000-8000-000000000001',
  userB: '0192e000-0000-7000-8000-000000000002',
};

// Left half in one colour, right half in another when two are given (a test can then tell a panned picture from a still one).
function png(width, height, left, right = left) {
  const row = Buffer.alloc(1 + width * 3);
  for (let x = 0; x < width; x++) {
    const [r, g, b] = x < width / 2 ? left : right;
    row[1 + x * 3] = r;
    row[2 + x * 3] = g;
    row[3 + x * 3] = b;
  }

  const raw = Buffer.concat(Array.from({ length: height }, () => row));
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type), data]);
    const length = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    const sum = Buffer.alloc(4);
    sum.writeUInt32BE(crc32(body) >>> 0);
    return Buffer.concat([length, body, sum]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8;
  header[9] = 2;
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', header), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
}

const pictures = {
  [ids.imageOne]: png(64, 48, [200, 90, 140]),
  // A portrait picture (480 x 640, big enough to zoom into): its box on the phone is as tall as the screen allows, the case the old bottom-right button fell off.
  [ids.imageTwo]: png(480, 640, [90, 140, 200], [230, 160, 40]),
};
const tile = png(256, 256, [160, 80, 160]);
const small = png(16, 12, [120, 120, 120]);

// The real server hands out ABSOLUTE addresses for original, thumbnails.* and download (built from App:PublicBaseUrl, docs/api-for-ui.md 7.5); the stand-in does the same
// (control "relativeAddresses" switches it off). A stand-in with root-relative addresses hid MOB7's finding: the app could not show a single thumbnail.
const publicBase = `http://127.0.0.1:${process.env.IPATH_STUB_PORT ?? 5391}`;
const absolute = (record, on, base = publicBase) => {
  if (!record || !on) return record;
  const at = (a) => base + a;
  return { ...record, original: at(record.original), download: at(record.download), thumbnails: record.thumbnails ? { small: at(record.thumbnails.small), medium: at(record.thumbnails.medium), large: at(record.thumbnails.large) } : null };
};

const person = (userId, userName) => ({ userId, userName, city: null });
const owner = person(ids.userB, 'Dr. Example');

// MOB7: images whose original is not stored (yet): `available` is false and the image endpoints answer the placeholder (a light grey picture), as the real server does.
let unavailable = [];
const placeholder = png(16, 12, [230, 230, 230]);
const imageRecord = (id, name) => ({
  id, position: 0, originalFileName: name, contentType: 'image/png', size: 1234, original: `/api/images/${id}`,
  thumbnails: { small: `/api/images/${id}/thumbnails/small`, medium: `/api/images/${id}/thumbnails/medium`, large: `/api/images/${id}/thumbnails/large` },
  available: !unavailable.includes(id), kind: 'Image', download: `/api/files/${id}`,
});
// An image of a type the web view cannot show (a plain TIFF): the viewer is given its large thumbnail instead of the original.
const oddRecord = { ...imageRecord(ids.odd, 'odd.tif'), contentType: 'image/tiff' };

const slideRecord = {
  id: ids.slide, position: 0, originalFileName: 'synthetic-slide.dzi.zip', contentType: 'application/zip', size: 99999, original: `/api/files/${ids.slide}`,
  thumbnails: { small: `/api/images/${ids.slide}/thumbnails/small`, medium: `/api/images/${ids.slide}/thumbnails/medium`, large: `/api/images/${ids.slide}/thumbnails/large` },
  available: true, kind: 'Wsi', download: `/api/files/${ids.slide}`,
};
const tiffRecord = {
  id: ids.tiff, position: 0, originalFileName: 'synthetic-pyramid.tif', contentType: 'image/tiff', size: 99999, original: `/api/files/${ids.tiff}`,
  thumbnails: { small: `/api/images/${ids.tiff}/thumbnails/small`, medium: `/api/images/${ids.tiff}/thumbnails/medium`, large: `/api/images/${ids.tiff}/thumbnails/large` },
  available: true, kind: 'Wsi', download: `/api/files/${ids.tiff}`,
};
const node = (id, kind, title, record) => ({
  id, kind, title, description: null, stain: null, magnification: null, image: kind === 'Image' ? record : null, file: kind === 'Wsi' ? record : null, children: [], externalSlide: null,
});

const caseItems = [
  { id: ids.caseNew, title: 'Synthetic case: new', subtitle: 'A made-up subtitle', accessionNo: 'S-0001', caseType: null, bodySiteCode: null, imageCount: 3, commentCount: 1, state: 'Published', enteredOn: '2026-11-20T10:00:00Z', owner, isNew: true, newComments: 0, groupId: ids.groupA, groupName: 'Synthetic group A' },
  { id: ids.caseComments, title: 'Synthetic case: with news', subtitle: null, accessionNo: null, caseType: null, bodySiteCode: null, imageCount: 0, commentCount: 2, state: 'Published', enteredOn: '2026-11-18T10:00:00Z', owner, isNew: false, newComments: 2, groupId: ids.groupA, groupName: 'Synthetic group A' },
  { id: ids.caseOld, title: 'Synthetic case: old', subtitle: null, accessionNo: null, caseType: null, bodySiteCode: null, imageCount: 0, commentCount: 1, state: 'Published', enteredOn: '2026-10-01T10:00:00Z', owner, isNew: false, newComments: 0, groupId: ids.groupB, groupName: 'Synthetic group B' },
  // The case of group C, which the person is not a member of until the test joins it (LIVE2).
  { id: ids.caseJoined, title: 'Synthetic case: new group', subtitle: null, accessionNo: null, caseType: null, bodySiteCode: null, imageCount: 0, commentCount: 0, state: 'Published', enteredOn: '2026-11-21T10:00:00Z', owner, isNew: false, newComments: 0, groupId: ids.groupC, groupName: 'Synthetic group C' },
];

// MOB8: tasks and the bell. Synthetic rows only; a task row names its case by id and title as the real server does for a reader who may see the case.
const taskCase = (caseId, title) => ({ caseId, groupId: ids.groupA, title, bodySiteCode: null, groupName: 'Synthetic group A', owner: person(ids.userB, 'Dr. Example'), publishedOn: '2026-11-21T09:00:00Z' });
const makeTask = (id, caseId, taskState, extra = {}) => ({
  id, caseId, type: 'DiagnosticReview', mode: 'Moderator', state: taskState, assignee: person(ids.userA, 'test.person'), assigner: person(ids.userB, 'Dr. Example'), note: null, reason: null,
  deadline: null, attempt: 1, createdOn: '2026-12-01T09:00:00Z', acceptedOn: null, closedOn: null,
  actions: taskState === 'Proposed' ? ['Accept', 'Decline'] : taskState === 'Accepted' ? ['Complete', 'Return'] : [], ...extra,
});
const seedTasks = () => [
  { task: makeTask('0192f000-0000-7000-8000-000000000001', ids.caseNew, 'Proposed', { deadline: '2026-12-20T00:00:00Z', note: 'Please review' }), title: 'Synthetic case: new' },
  { task: makeTask('0192f000-0000-7000-8000-000000000002', ids.caseComments, 'Accepted', { acceptedOn: '2026-12-01T10:00:00Z' }), title: 'Synthetic case: comments' },
];
const seedBell = () => [
  { id: '0192f100-0000-7000-8000-000000000001', kind: 'TaskProposed', text: null, actor: person(ids.userB, 'Dr. Example'), caseId: ids.caseNew, caseTitle: 'Synthetic case: new', groupId: ids.groupA, groupName: 'Synthetic group A', createdOn: '2026-12-01T09:00:00Z', read: false },
  { id: '0192f100-0000-7000-8000-000000000002', kind: 'CaseComment', text: null, actor: person(ids.userB, 'Dr. Example'), caseId: ids.caseComments, caseTitle: 'Synthetic case: comments', groupId: ids.groupA, groupName: 'Synthetic group A', createdOn: '2026-12-01T08:00:00Z', read: false },
  { id: '0192f100-0000-7000-8000-000000000003', kind: 'Message', text: 'A short synthetic message', actor: person(ids.userB, 'Dr. Example'), caseId: null, caseTitle: null, groupId: null, groupName: null, createdOn: '2026-11-30T08:00:00Z', read: true },
];

export function createStub() {
  const state = {
    tasks: seedTasks(),
    bell: seedBell(),
    codeUsed: false,
    removed: false,
    expired: false,
    refuseAll: false,
    minimum: '0',
    terms: false,
    offline: false,
    streamStatus: 200,
    tiffPath: null,
    oddImage: false,
    relativeAddresses: false,
    foreignAddresses: false,
    // MOB7: slow or failing answers for paths that match a pattern: { match, delayMs, status, times } (times: how often the failure applies, then it works).
    // { match, hold: true } keeps every matching request waiting until the test sends { action: 'release' } (FLAKE1: a loading state is looked at while the
    // answer is held, not while a timer runs); after the release, and after clearRules or reset, the held and every later request pass.
    rules: [],
    longNames: false,
    // A picture uploaded to the case after the app had read it ("Fresh upload").
    extraImage: false,
    noStore: false,
    log: [],
    comments: [],
    streams: new Set(),
    pairings: 0,
    // POST /api/sync as the real server answers it (docs/api-for-ui.md 7n): the bodies it got, a counter standing for its clock, what moved when, what was revoked.
    syncBodies: [],
    syncEncodings: [],
    serial: 1000,
    changedAt: {},
    revoked: [],
    titles: {},
    commentIds: [],
    // VIEW1-APP: the body of every comment POST (the area a slide comment saves, the document it is on), as the app sent it.
    commentBodies: [],
    // VIEW1-APP fix round: answer every comment that carries a view with 400 Comment.ViewRegionInvalid (a view the server refuses; a plain comment is accepted).
    refuseViews: false,
    // The real server may leave a null field out of the answer (position, cursor, visible, ids): the phone must read both.
    omitNulls: false,
    // Whether the person is a member of group C (a test joins and leaves it; the stub raises no event by itself).
    joinedC: false,
  };
  // The cases the person may see: group C's only while a member of it.
  const seen = () => caseItems.filter((c) => c.groupId !== ids.groupC || state.joinedC);
  const inScope = (item) => item.id !== ids.caseOld;

  const cors = (req, res) => {
    const origin = req.headers.origin;
    if (origin) {
      res.setHeader('Access-Control-Allow-Origin', origin);
      res.setHeader('Vary', 'Origin');
      res.setHeader('Access-Control-Allow-Headers', 'Authorization, Content-Type, Range');
      res.setHeader('Access-Control-Allow-Methods', 'GET, POST, DELETE');
      res.setHeader('Access-Control-Expose-Headers', 'Retry-After, Content-Range, Accept-Ranges');
    }
  };
  const json = (res, status, body, type = 'application/json') => {
    res.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' });
    res.end(JSON.stringify(body));
  };
  const problem = (res, status, code) => json(res, status, { type: 'about:blank', title: code, status, code }, 'application/problem+json');
  const bytes = (res, data, type) => {
    // noStore: the browser asks again for every tile and picture (a test that makes one of them fail needs the request to reach the stand-in).
    res.writeHead(200, { 'Content-Type': type, 'Cache-Control': state.noStore ? 'no-store' : 'private, max-age=86400' });
    res.end(data);
  };

  const counts = () => ({ newCases: caseItems.filter((c) => c.isNew).length, newComments: caseItems.reduce((n, c) => n + c.newComments, 0) });
  const groupC = () => ({ id: ids.groupC, name: 'Synthetic group C', communityId: ids.community, communityName: 'Synthetic community', communitySlug: 'synthetic', membershipMode: 'Own', access: { isMember: true, isModerator: false, canManage: false, canConfigure: false, canStartCase: false }, unreadCount: 0, totalCount: 1 });
  const groups = () => [
    { id: ids.groupA, name: 'Synthetic group A', communityId: ids.community, communityName: 'Synthetic community', communitySlug: 'synthetic', membershipMode: 'Own', access: { isMember: true, isModerator: false, canManage: false, canConfigure: false, canStartCase: false }, unreadCount: caseItems.filter((c) => c.groupId === ids.groupA && (c.isNew || c.newComments > 0)).length, totalCount: caseItems.filter((c) => c.groupId === ids.groupA).length },
    { id: ids.groupB, name: 'Synthetic group B', communityId: ids.community, communityName: 'Synthetic community', communitySlug: 'synthetic', membershipMode: 'Own', access: { isMember: true, isModerator: false, canManage: false, canConfigure: false, canStartCase: false }, unreadCount: 0, totalCount: 1 },
    ...(state.joinedC ? [groupC()] : []),
  ];

  // MOB7: very long names, as imported files have: a long stem with a short extension, a long stem with a longer one, a name without an extension, a long folder name.
  const longNameDocuments = () => {
    const long = 'B26-04711_A3_p120_20x_synthetic_very_long_file_name_that_goes_on_and_on_and_on';
    const named = (id, name, record) => node(id, 'Image', name, { ...record, originalFileName: name });
    const folder = { id: '0192a100-0000-7000-8000-0000000000f1', kind: 'Folder', title: 'A synthetic folder with a really quite long name that cannot fit a tile', description: null, stain: null, magnification: null, image: null, file: null, children: [node('0192a100-0000-7000-8000-0000000000f2', 'Image', 'inside.png', imageRecord('0192d000-0000-7000-8000-0000000000f2', 'inside.png'))], externalSlide: null };
    return [
      named('0192a100-0000-7000-8000-000000000001', `${long}.jpg`, imageRecord(ids.imageOne, 'one.png')),
      named('0192a100-0000-7000-8000-000000000002', `${long}.ome.tiff`, imageRecord(ids.imageTwo, 'two.png')),
      named('0192a100-0000-7000-8000-000000000006', long, imageRecord('0192d000-0000-7000-8000-000000000007', 'x.png')),
      named('0192a100-0000-7000-8000-000000000007', 'short.png', imageRecord('0192d000-0000-7000-8000-000000000008', 'y.png')),
      folder,
    ];
  };

  const caseDetails = (item) => ({
    ...item,
    bodySiteCode: item.id === ids.caseNew ? 'C77.0' : item.bodySiteCode,
    valueSets: { effectiveTopography: 'icdo-topo', effectiveMorphology: 'icdo-morpho' },
    commentMorphology: ['Comment'],
    description: 'A made-up description of a synthetic case. No patient is described here.',
    descriptionFormat: 'Plain', legacyType: null, removalReason: null, publishedOn: item.enteredOn,
    images: [imageRecord(ids.imageOne, 'one.png'), imageRecord(ids.imageTwo, 'two.png'), ...(state.extraImage ? [imageRecord(ids.fresh, 'fresh.png')] : []), slideRecord],
    comments: [...(item.commentCount > 0 ? [{ id: '0192f000-0000-7000-8000-000000000001', author: person(ids.userB, 'Dr. Example'), text: 'An earlier made-up comment.', morphologyCode: '8070/3', postedOn: '2026-11-19T10:00:00Z', documentId: null, type: 'Comment', locked: true, canEdit: false, editableUntil: null, canLock: false, canDelete: false, removed: false, comments: [] }] : []), ...state.comments],
    commentCount: item.commentCount + state.comments.length,
    commentsHidden: false, blindOpinions: false, hiddenOpinionCount: 0, canRevealOpinions: false, canComment: true, writableCommentTypes: ['Comment'],
    coverImageId: ids.imageOne,
    documents: item.imageCount > 0 ? (state.longNames ? longNameDocuments() : [node('0192a100-0000-7000-8000-000000000001', 'Image', 'Overview', imageRecord(ids.imageOne, 'one.png')), node('0192a100-0000-7000-8000-000000000002', 'Image', 'Detail', imageRecord(ids.imageTwo, 'two.png')), node('0192a100-0000-7000-8000-000000000003', 'Wsi', 'Slide', slideRecord), ...(state.extraImage ? [node('0192a100-0000-7000-8000-000000000008', 'Image', 'Fresh upload', imageRecord(ids.fresh, 'fresh.png'))] : []), ...(state.oddImage ? [node('0192a100-0000-7000-8000-000000000005', 'Image', 'Odd type', oddRecord)] : []), ...(state.tiffPath ? [node('0192a100-0000-7000-8000-000000000004', 'Wsi', 'Pyramid', tiffRecord)] : [])]) : [],
    version: 1, groupBlindOpinions: 'Never',
    can: { edit: false, publish: false, unpublish: false, discard: false, uploadImages: false, changeBlindOpinions: false },
  });

  // Fix the document ids to the file ids the viewer routes use (a document id is the file id in the real API).
  const withFileIds = (details) => {
    const on = !state.relativeAddresses;
    // foreignAddresses: every address in the answer names another host (a wrong or hostile answer): the app must not ask it, nor the paired server in its place.
    const base = state.foreignAddresses ? 'http://other.example.org' : publicBase;
    const fix = (doc) => ({ ...doc, id: (doc.image ?? doc.file ?? doc).id, image: absolute(doc.image, on, base), file: absolute(doc.file, on, base), children: doc.children.map(fix) });
    details.documents = details.documents.map(fix);
    details.images = details.images.map((image) => absolute(image, on, base));
    return details;
  };

  const touch = (id) => {
    state.serial += 1;
    state.changedAt[id] = state.serial;
  };

  const syncCaseOf = (item) => {
    const details = withFileIds(caseDetails({ ...item, title: state.titles[item.id] ?? item.title }));
    for (const dropped of ['commentForms', 'valueSets', 'writableCommentTypes', 'commentMorphology']) delete details[dropped];
    return details;
  };

  // The real contract: position, viewed and limit are bound into the cursor (a page that changes one is 400 Sync.InvalidCursor), the position and cursor are
  // opaque, pages go by id, the visible list carries a hash and is left out when the phone's is current, only the first sync and fetch by ids are gzipped.
  function sync(req, res, body) {
    const viewable = seen().filter((c) => !state.revoked.includes(c.id));
    if (Array.isArray(body.ids)) {
      const cases = viewable.filter((c) => body.ids.includes(c.id)).map(syncCaseOf);
      const gone = body.ids.filter((id) => !viewable.some((c) => c.id === id));
      return syncAnswer(req, res, true, { serverTime: new Date().toISOString(), position: null, cursor: null, cases, visible: null, gone });
    }

    const limit = Math.min(Math.max(Number(body.limit) || 25, 1), 50);
    const viewed = body.viewed ?? [];
    const bind = JSON.stringify([body.position ?? null, viewed, limit]);
    let after = '';
    if (body.cursor) {
      let parsed;
      try {
        parsed = JSON.parse(Buffer.from(body.cursor, 'base64url').toString());
      } catch {
        return problem(res, 400, 'Sync.InvalidCursor');
      }

      if (parsed.bind !== bind) return problem(res, 400, 'Sync.InvalidCursor');
      after = parsed.last;
    }

    let since = null;
    if (body.position !== undefined) {
      if (!/^p[0-9]+$/.test(body.position)) return problem(res, 400, 'Sync.InvalidPosition');
      since = Number(body.position.slice(1));
    }

    const candidates = viewable
      .filter((c) => (inScope(c) || viewed.includes(c.id)) && (since === null || (state.changedAt[c.id] ?? 0) >= since))
      .map((c) => c.id)
      .sort()
      .filter((id) => id > after);
    const page = candidates.slice(0, limit);
    const more = candidates.length > limit;
    const scope = viewable.filter(inScope).map((c) => c.id).sort();
    const hash = `h${scope.length}:${scope.join(',')}`;
    const first = !body.cursor;
    return syncAnswer(req, res, body.position === undefined, {
      serverTime: new Date().toISOString(),
      position: more ? null : `p${state.serial}`,
      cursor: more ? Buffer.from(JSON.stringify({ bind, last: page.at(-1) })).toString('base64url') : null,
      cases: page.map((id) => syncCaseOf(caseItems.find((c) => c.id === id))),
      visible: first ? { hash, ids: body.visibleHash === hash ? null : scope } : null,
      gone: first ? viewed.filter((id) => !viewable.some((c) => c.id === id)) : [],
    });
  }

  function syncAnswer(req, res, compress, answer) {
    const text = JSON.stringify(answer, state.omitNulls ? (_key, value) => (value === null ? undefined : value) : undefined);
    const gzip = compress && String(req.headers['accept-encoding'] ?? '').includes('gzip');
    state.syncEncodings.push(gzip ? 'gzip' : 'identity');
    res.writeHead(200, { 'Content-Type': 'application/json', 'Cache-Control': 'private, no-store', ...(gzip ? { 'Content-Encoding': 'gzip' } : {}) });
    res.end(gzip ? gzipSync(text) : text);
  }

  const handler = async (req, res) => {
    const url = new URL(req.url, 'http://stub');
    const path = url.pathname;
    cors(req, res);
    if (req.method === 'OPTIONS') {
      res.writeHead(204);
      res.end();
      return;
    }

    if (path.startsWith('/__stub/')) {
      if (path === '/__stub/state') return json(res, 200, { ...state, rules: state.rules.length, streams: state.streams.size, comments: state.comments.length });
      if (path === '/__stub/log') return json(res, 200, state.log);
      if (path === '/__stub/control' && req.method === 'POST') {
        const body = JSON.parse(await readBody(req));
        control(body);
        return json(res, 200, { ok: true });
      }

      return json(res, 404, {});
    }

    state.log.push({ method: req.method, path, query: url.search, authorization: req.headers.authorization ?? null, origin: req.headers.origin ?? null, cookie: req.headers.cookie ? 'yes' : 'no', range: req.headers.range ?? null });
    if (state.offline && path.startsWith('/api/')) {
      req.socket.destroy();
      return;
    }

    if (path === '/api/version') return json(res, 200, { apiVersion: '1.0.0', minimumAppVersion: state.minimum });
    if (path === '/api/devices/pair' && req.method === 'POST') {
      const body = JSON.parse((await readBody(req)) || '{}');
      if (body.code !== pairingCode || state.codeUsed) return problem(res, 400, 'Pairing.CodeInvalid');
      state.codeUsed = true;
      state.pairings += 1;
      state.removed = false;
      state.expired = false;
      return json(res, 200, { deviceId, token, displayName: 'Test Person' });
    }

    if (!path.startsWith('/api/')) return json(res, 404, {});
    if (req.headers.authorization !== `Bearer ${token}` || state.refuseAll) return problem(res, 401, 'Device.Refused');
    if (state.removed) return problem(res, 401, 'Device.Removed');
    if (state.expired) return problem(res, 401, 'Device.Expired');
    if (state.terms && path !== '/api/devices/self') return problem(res, 403, 'Account.TermsRequired');

    const rule = state.rules.find((r) => r.match.test(path) && (r.status === 0 || r.hits < r.times));
    if (rule) {
      rule.hits += 1;
      state.log.at(-1).rule = rule.status > 0 ? `fail ${rule.status}` : rule.hold ? 'hold' : `delay ${rule.delayMs}`;
      if (rule.hold) await rule.gate;
      else if (rule.delayMs > 0) await new Promise((resolve) => setTimeout(resolve, rule.delayMs));
      if (rule.status > 0) return problem(res, rule.status, 'Stub.Failure');
    }

    if (path === '/api/account/me') {
      return json(res, 200, { account: { id: ids.userA, userName: 'test.person', email: 'x@example.test', roles: [], hasPassword: true, externalLogins: [], termsRequired: false }, profile: { firstName: 'Test', familyName: 'Person', initials: 'TP', completeness: { complete: true, missing: [] } }, memberships: [], pendingApplications: [] });
    }

    if (path === '/api/sync' && req.method === 'POST') {
      const body = JSON.parse((await readBody(req)) || '{}');
      state.syncBodies.push(body);
      return sync(req, res, body);
    }

    if (path === '/api/groups') return json(res, 200, groups());
    if (path === '/api/cases/counts') return json(res, 200, counts());
    let match = path.match(/^\/api\/groups\/([^/]+)\/counts$/);
    if (match) {
      const group = groups().find((g) => g.id === match[1]);
      return group ? json(res, 200, { groupId: group.id, unreadCount: group.unreadCount, totalCount: group.totalCount, totals: counts() }) : problem(res, 404, 'Group.NotFound');
    }

    if (path === '/api/cases' || /^\/api\/groups\/[^/]+\/cases$/.test(path)) {
      const groupId = path.match(/^\/api\/groups\/([^/]+)\/cases$/)?.[1];
      let items = seen().filter((c) => !groupId || c.groupId === groupId);
      if (url.searchParams.get('new') === 'true') items = items.filter((c) => c.isNew);
      if (url.searchParams.get('newComments') === 'true') items = items.filter((c) => c.newComments > 0);
      return json(res, 200, { items, page: 1, pageSize: items.length, totalCount: items.length, unreadCount: 0, nextCursor: null, hasAccessionNo: true, hasBodySite: false, hasCaseType: false });
    }

    match = path.match(/^\/api\/cases\/([^/]+)$/);
    if (match) {
      const item = seen().find((c) => c.id === match[1]);
      return item ? json(res, 200, withFileIds(caseDetails(item))) : problem(res, 404, 'Case.NotFound');
    }

    match = path.match(/^\/api\/cases\/([^/]+)\/comments$/);
    if (match && req.method === 'POST') {
      const body = JSON.parse(await readBody(req));
      state.commentIds.push(body.id ?? null);
      state.commentBodies.push(body);
      const existing = body.id ? state.comments.find((c) => c.id === body.id) : null;
      if (existing) return json(res, 201, existing);
      // VIEW1: as the real server (docs/api-for-ui.md 7.5): a view only on a comment about a slide (Wsi); the area must be four numbers inside the image; the picture
      // is a base64 JPEG (kept as sent here: the real server re-encodes it).
      const documentId = body.documentId ?? null;
      const view = body.viewRegion ?? null;
      if (view && state.refuseViews) return problem(res, 400, 'Comment.ViewRegionInvalid');
      if (view) {
        if (!documentId) return problem(res, 400, 'Comment.ViewRegionNeedsDocument');
        if (![ids.slide, ids.tiff].includes(documentId)) return problem(res, 400, 'Comment.ViewRegionNotOnThisDocument');
        const numbers = [view.x, view.y, view.width, view.height];
        if (!numbers.every((n) => typeof n === 'number' && Number.isFinite(n)) || view.x < 0 || view.y < 0 || view.width < 1e-6 || view.height < 1e-6 || view.x + view.width > 1 + 1e-6 || view.y + view.height > 1 + 1e-6) return problem(res, 400, 'Comment.ViewRegionInvalid');
        if (view.thumbnail != null && (typeof view.thumbnail !== 'string' || view.thumbnail.length > 32768)) return problem(res, 400, 'Comment.ViewThumbnailInvalid');
      }

      touch(match[1]);
      const comment = { id: body.id ?? `0192f000-0000-7000-8000-0000000001${String(state.comments.length).padStart(2, '0')}`, author: person(ids.userA, 'test.person'), text: body.text, postedOn: '2026-11-22T12:00:00Z', documentId, type: 'Comment', locked: false, canEdit: false, editableUntil: null, canLock: false, canDelete: false, removed: false, comments: [], viewRegion: view ? { x: view.x, y: view.y, width: view.width, height: view.height, thumbnail: view.thumbnail ?? null } : null };
      state.comments.push(comment);
      return json(res, 201, comment);
    }

    if (/^\/api\/cases\/[^/]+\/visit$/.test(path) && req.method === 'POST') {
      const item = caseItems.find((c) => path.includes(c.id));
      if (item) {
        item.isNew = false;
        item.newComments = 0;
      }

      res.writeHead(204);
      res.end();
      return;
    }

    if (/^\/api\/groups\/[^/]+\/cases\/read$/.test(path) && req.method === 'POST') return json(res, 200, { count: 0 });
    match = path.match(/^\/api\/images\/([^/]+)(\/thumbnails\/\w+)?$/);
    if (match && unavailable.includes(match[1])) {
      res.writeHead(200, { 'Content-Type': 'image/png', 'Cache-Control': 'private, no-store', 'X-iPath-Placeholder': 'missing' });
      res.end(placeholder);
      return;
    }

    if (match) return bytes(res, match[2] ? small : (pictures[match[1]] ?? tile), 'image/png');
    match = path.match(/^\/api\/files\/([^/]+)\/dzi$/);
    // The real descriptor's shape (DziSlides.cs): a root-relative Url for the tiles, which inside the app would point at the app's own origin.
    if (match) return bytes(res, `<?xml version="1.0" encoding="UTF-8"?><Image xmlns="http://schemas.microsoft.com/deepzoom/2008" Format="png" Overlap="0" TileSize="256" Url="/api/files/${match[1]}/dzi_files/"><Size Height="512" Width="512"/></Image>`, 'application/xml');
    if (/^\/api\/files\/[^/]+\/dzi_files\/\d+\/\d+_\d+\.png$/.test(path)) return bytes(res, tile, 'image/png');
    if (path === `/api/files/${ids.tiff}` && state.tiffPath) {
      const data = readFileSync(state.tiffPath);
      const range = /^bytes=(\d*)-(\d*)$/.exec(req.headers.range ?? '');
      if (!range) {
        res.writeHead(200, { 'Content-Type': 'image/tiff', 'Accept-Ranges': 'bytes', 'Content-Length': data.length });
        res.end(data);
        return;
      }

      const start = range[1] === '' ? Math.max(0, data.length - Number(range[2])) : Number(range[1]);
      const end = range[1] === '' || range[2] === '' ? data.length - 1 : Math.min(Number(range[2]), data.length - 1);
      res.writeHead(206, { 'Content-Type': 'image/tiff', 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${data.length}`, 'Content-Length': end - start + 1 });
      res.end(data.subarray(start, end + 1));
      return;
    }

    if (path === '/api/devices/self' && req.method === 'DELETE') {
      state.removed = true;
      for (const stream of state.streams) stream.end();
      state.streams.clear();
      res.writeHead(204);
      res.end();
      return;
    }

    const unreadCount = () => ({ total: state.bell.filter((n) => !n.read).length, messages: state.bell.filter((n) => !n.read && n.kind === 'Message').length, cases: state.bell.filter((n) => !n.read && n.kind !== 'Message').length, tasksWaiting: state.tasks.filter((t) => t.task.state === 'Proposed').length });
    if (path === '/api/notifications/unread-count') return json(res, 200, unreadCount());
    if (path === '/api/notifications' && req.method === 'GET') return json(res, 200, { items: state.bell, nextCursor: null });
    if (path === '/api/notifications/read-all' && req.method === 'POST') {
      for (const n of state.bell) n.read = true;
      res.writeHead(204);
      return res.end();
    }

    match = path.match(/^\/api\/notifications\/([^/]+)\/read$/);
    if (match && req.method === 'POST') {
      const row = state.bell.find((n) => n.id === match[1]);
      if (!row) return problem(res, 404, 'Notification.NotFound');
      row.read = true;
      res.writeHead(204);
      return res.end();
    }

    if (path === '/api/tasks/mine') {
      const tab = new URL(req.url, 'http://x').searchParams.get('tab') ?? 'waiting';
      const inTab = (t) => (tab === 'waiting' ? t.task.state === 'Proposed' : tab === 'inProgress' ? t.task.state === 'Accepted' : !['Proposed', 'Accepted'].includes(t.task.state));
      const items = state.tasks.filter(inTab).map((t) => ({ task: t.task, case: taskCase(t.task.caseId, t.title), lastState: null, attempts: 1, autoStatus: 'None' }));
      const count = (name) => state.tasks.filter((t) => (name === 'waiting' ? t.task.state === 'Proposed' : name === 'inProgress' ? t.task.state === 'Accepted' : !['Proposed', 'Accepted'].includes(t.task.state))).length;
      return json(res, 200, { page: { items, page: 1, pageSize: 25, totalCount: items.length }, counts: { waiting: count('waiting'), inProgress: count('inProgress'), done: count('done') } });
    }

    match = path.match(/^\/api\/tasks\/([^/]+)\/(accept|decline|return)$/);
    if (match && req.method === 'POST') {
      const row = state.tasks.find((t) => t.task.id === match[1]);
      if (!row) return problem(res, 404, 'Task.NotFound');
      const body = JSON.parse((await readBody(req)) || '{}');
      const action = match[2];
      if (action === 'return' && !(body.reason ?? '').trim()) return problem(res, 400, 'Task.ReasonRequired');
      if ((action === 'accept' || action === 'decline') ? row.task.state !== 'Proposed' : row.task.state !== 'Accepted') return problem(res, 409, 'Task.NotInThisState');
      row.task = makeTask(row.task.id, row.task.caseId, action === 'accept' ? 'Accepted' : action === 'decline' ? 'Declined' : 'Returned', { reason: body.reason ?? null, closedOn: action === 'accept' ? null : '2026-12-02T10:00:00Z' });
      return json(res, 200, row.task);
    }

    if (path === '/api/notifications/stream') {
      if (state.streamStatus !== 200) {
        res.writeHead(state.streamStatus, { 'Content-Type': 'application/problem+json', 'Retry-After': '60' });
        res.end(JSON.stringify({ code: 'Stream.Busy' }));
        return;
      }

      res.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store', Connection: 'keep-alive' });
      res.write(`event: count\ndata: ${JSON.stringify(unreadCount())}\n\n`);
      state.streams.add(res);
      req.on('close', () => state.streams.delete(res));
      return;
    }

    // Anything the stub does not know is what a real server would refuse a device (or not have): the log says so, and the smoke test fails on it.
    state.log.at(-1).unmatched = true;
    return problem(res, 403, 'Device.NotAllowed');
  };

  function control(body) {
    switch (body.action) {
      case 'removeDevice': state.removed = true; break;
      case 'expireDevice': state.expired = true; break;
      case 'setMinimum': state.minimum = body.value; break;
      case 'refuseAll': state.refuseAll = body.value; break;
      case 'setTerms': state.terms = body.value; break;
      case 'tiff': state.tiffPath = body.value; break;
      case 'oddImage': state.oddImage = body.value; break;
      case 'relativeAddresses': state.relativeAddresses = body.value; break;
      case 'foreignAddresses': state.foreignAddresses = body.value; break;
      case 'longNames': state.longNames = body.value; break;
      case 'noStore': state.noStore = body.value; break;
      case 'extraImage': state.extraImage = body.value; break;
      case 'unavailable': unavailable = body.value; break;
      case 'rule': {
        const rule = { match: new RegExp(body.match), delayMs: body.delayMs ?? 0, status: body.status ?? 0, times: body.times ?? Number.POSITIVE_INFINITY, hits: 0, hold: body.hold === true, gate: null, release: () => {} };
        if (rule.hold) rule.gate = new Promise((resolve) => { rule.release = resolve; });
        state.rules.push(rule);
        break;
      }
      case 'release': for (const rule of state.rules) rule.release(); break;
      case 'clearRules': for (const rule of state.rules) rule.release(); state.rules = []; break;
      case 'setOffline': state.offline = body.value; break;
      case 'streamStatus': state.streamStatus = body.value; break;
      case 'emit':
        for (const stream of state.streams) stream.write(`event: ${body.event}\ndata: ${JSON.stringify(body.data ?? {})}\n\n`);
        break;
      case 'omitNulls': state.omitNulls = body.value; break;
      case 'seedTasks': state.tasks = seedTasks(); state.bell = seedBell(); break;
      case 'refuseViews': state.refuseViews = body.value; break;
      case 'joinGroupC': state.joinedC = body.value; break;
      // VIEW1-APP: a comment of someone else's that the app has not seen, on a document, with or without a saved view (what a sync then carries).
      case 'seedComment':
        state.comments.push({ id: body.id, author: person(ids.userB, 'Dr. Example'), text: body.text, postedOn: body.postedOn ?? '2026-11-21T09:00:00Z', documentId: body.documentId ?? null, type: 'Comment', locked: true, canEdit: false, editableUntil: null, canLock: false, canDelete: false, removed: false, comments: [], viewRegion: body.viewRegion ?? null });
        touch(body.caseId ?? ids.caseNew);
        break;
      case 'touchCase':
        state.titles[body.id] = body.title;
        touch(body.id);
        break;
      case 'revokeCase':
        state.revoked.push(body.id);
        break;
      case 'newCase': {
        const item = caseItems[0];
        item.isNew = true;
        break;
      }
      case 'reset':
        for (const rule of state.rules) rule.release();
        unavailable = [];
        Object.assign(state, { tasks: seedTasks(), bell: seedBell(), codeUsed: false, removed: false, expired: false, refuseAll: false, minimum: '0', terms: false, offline: false, streamStatus: 200, tiffPath: null, oddImage: false, relativeAddresses: false, foreignAddresses: false, rules: [], longNames: false, extraImage: false, noStore: false, log: [], comments: [], pairings: 0, syncBodies: [], syncEncodings: [], serial: 1000, changedAt: {}, revoked: [], titles: {}, commentIds: [], commentBodies: [], refuseViews: false, omitNulls: false, joinedC: false });
        for (const stream of state.streams) stream.end();
        state.streams.clear();
        caseItems[0].isNew = true;
        caseItems[1].newComments = 2;
        break;
      default:
        break;
    }
  }

  return { server: createServer((req, res) => void handler(req, res).catch(() => { res.writeHead(500); res.end(); })), state, ids };
}

const readBody = (req) => new Promise((resolve) => {
  let data = '';
  req.on('data', (chunk) => (data += chunk));
  req.on('end', () => resolve(data));
});

if (process.argv[1] && import.meta.url.endsWith(process.argv[1].replaceAll('\\', '/').split('/').pop())) {
  const port = Number(process.env.IPATH_STUB_PORT ?? 5391);
  createStub().server.listen(port, '127.0.0.1', () => console.log(`stub server on ${port}`));
}
