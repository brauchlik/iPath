'use strict';
// The page keeps no state of its own: the host sends the whole state after every change and this file draws it.

const $ = (id) => document.getElementById(id);

// ---------- transport: the Photino window, or (development) a browser talking to --dev-http ----------
const host = (() => {
  if (window.external && typeof window.external.sendMessage === 'function') {
    return {
      send: (m) => window.external.sendMessage(JSON.stringify(m)),
      listen: (cb) => window.external.receiveMessage((text) => cb(JSON.parse(text))),
    };
  }
  let since = 0;
  return {
    send: (m) => fetch('/api/message', { method: 'POST', body: JSON.stringify(m) }).catch(() => {}),
    listen: (cb) => {
      const poll = async () => {
        try {
          const r = await (await fetch('/api/state?since=' + since)).json();
          since = r.version;
          cb(r.state);
        } catch { await new Promise((ok) => setTimeout(ok, 1000)); }
        setTimeout(poll, 0);
      };
      poll();
    },
  };
})();
const send = (type, extra) => host.send({ type, ...extra });

// ---------- small DOM helper (text only, never innerHTML: file names are the user's) ----------
function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === false || v == null) continue;
    if (k === 'class') el.className = v;
    else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else el.setAttribute(k, v === true ? '' : v);
  }
  for (const c of children.flat()) if (c != null && c !== false) el.append(c.nodeType ? c : document.createTextNode(c));
  return el;
}

let state = null;
let showSetup = false;
let showLink = false;
let lastMessageSeq = 0;
let dragId = null;            // the row being dragged by its grip
let menuFor = null;           // row id whose "Send to..." menu is open
let askMove = null;           // { id, key }: waiting for "yes" before an open upload is stopped
let lastLinkOk = 0;
let lastPasteMiss = 0;
let lastReportSeq = 0;
const boxEls = new Map();
const rowEls = new Map();
const openDetails = new Set();

const DELETE_HINT = {
  keep: 'The converted file stays on this PC next to the original (or in the folder you chose).',
  delete: 'Only the converted file (.dzi.zip) is deleted, and only after iPath has stored it and the check of the whole file passed. The scanner file is never touched. A file that did not reach iPath is kept.',
};
const UPDATE_HINT = {
  on: 'At start the converter asks GitHub, where the converter is published, which versions exist (one small request, like a download from there). Nothing about you or your files is sent. A new version is only installed when you press the button.',
  off: 'The converter does not look for new versions. Come back to the download page of the manual to get one.',
};
const PREVIEW_HINT = {
  off: 'No picture of the slide is shown.',
  on: 'Shows the small overview picture ("macro") that SVS, NDPI and MRXS files hold, about 160 pixels wide. It often shows the label sticker: with names, a barcode or a date, mostly too small to read. The picture is kept in memory only; a short-lived working copy of the overview is made in a private work folder and deleted at once. It is never part of the result and never in a report. Do not share screenshots of the list if the labels hold patient data.',
};
const BROWSER_HINT = {
  on: 'The case page in iPath can open this program. The converter is registered for ipath-wsi:// links (one key for your Windows user). Such a link only shows the case and asks you; it never converts or sends anything by itself.',
  off: 'Links from the browser are refused and the registration is removed. Use Paste case link instead.',
};
const RESULT_HINT = {
  ipath: 'The file for iPath (.dzi.zip): can be sent to a case, and is the file the case page expects.',
  dicom: 'One DICOM file for each zoom level, in a folder named like the slide with -dicom at the end, for viewers and archives that read DICOM slides. JPEG tiles only, no label or overview picture, no patient data. It stays on this PC: iPath does not take it, so nothing is sent. The file name is not written into the DICOM file unless you change the name. Needs a scan that gives its pixel size (SVS, NDPI, MRXS; not VSI yet).',
};
const QUALITY_HINT = {
  smaller: 'Smaller: the quality of the scanner file, minus a little. Smaller files upload faster. The quality of the scanner file is an estimate.',
  same: 'Same as the source (the default): as good as the scanner file, never better (more would only make the file bigger). The result is never bigger than the scanner file: if it would be, it is written again at a lower quality. The quality of the scanner file is an estimate.',
};

const FORMAT_HINT = {
  automatic: 'Automatic: a scanner file that holds JPEG gets JPEG tiles at its own quality (the same compression). Any other file gets WebP.',
  jpeg: 'JPEG tiles: fast to convert, and about the size of a JPEG scanner file. Works everywhere.',
  webp: 'WebP tiles: a quarter to a half smaller than JPEG, but slower to convert (several times). On a slow internet line choose WebP: the upload is smaller.',
};

// ---------- top-level wiring ----------
$('addFiles').onclick = () => send('chooseFiles');
$('addFolder').onclick = () => send('chooseFolder');
$('emptyAdd').onclick = () => send('chooseFiles');
window.addEventListener('keydown', (e) => {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'o') { e.preventDefault(); send(e.shiftKey ? 'chooseFolder' : 'chooseFiles'); }
  else if (e.key === 'Escape' && (menuFor != null || askMove)) { menuFor = null; askMove = null; draw(); }
});
document.addEventListener('click', (e) => {
  if (menuFor != null && !e.target.closest('.menu, [data-menu-btn]')) { menuFor = null; askMove = null; draw(); }
});
$('chooseOutput').onclick = () => send('chooseOutputFolder');
$('nextToOriginal').onclick = () => send('outputNextToOriginal');
$('allOriginal').onclick = () => send('allOriginal');
$('allNeutral').onclick = () => send('allNeutral');
$('convert').onclick = () => send('convert');
$('stopAll').onclick = () => send('cancelAll');
$('clearFinished').onclick = () => send('clearFinished');
$('setupBtn').onclick = () => { showSetup = !showSetup; draw(); };
$('setupClose').onclick = () => { showSetup = false; draw(); };
$('setupAll').onclick = () => send('setupInstall', { includeVsi: true });
$('setupSvs').onclick = () => send('setupInstall', { includeVsi: false });
$('setupFile').onclick = () => send('setupFromFile');
$('setupCancel').onclick = () => send('setupCancel');
$('resultSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-r]'); if (b) send('setResult', { result: b.dataset.r }); });
$('formatSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-f]'); if (b) send('setPictureFormat', { format: b.dataset.f }); });
$('updateSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-u]'); if (b) send('setCheckForUpdates', { on: b.dataset.u === 'on' }); });
$('previewSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-p]'); if (b) send('setShowPreview', { on: b.dataset.p === 'on' }); });
$('browserSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-b]'); if (b) send('setOpenBrowserLinks', { on: b.dataset.b === 'on' }); });
// The answers carry the id of the question they answer: a later link can never be confirmed by an answer meant for an earlier one.
let browserId = -1;
let browserStage = '';
$('bUse').onclick = () => send(browserStage === 'contact' ? 'browserLinkContact' : 'browserLinkUse', { id: browserId });
$('bCancel').onclick = () => send('browserLinkCancel', { id: browserId });
// Escape is "Cancel" too; a click on the dimmed area does not confirm anything.
$('dBrowser').addEventListener('cancel', () => send('browserLinkCancel', { id: browserId }));
$('updateInstall').onclick = () => send('installUpdate');
$('updateOpen').onclick = () => send('openUpdatePage');
$('updateNo').onclick = () => send('dismissUpdate');
$('deleteSeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-d]'); if (b) send('setDeleteAfterUpload', { on: b.dataset.d === 'delete' }); });
$('qualitySeg').addEventListener('click', (e) => { const b = e.target.closest('button[data-q]'); if (b) send('setQuality', { quality: b.dataset.q }); });
// "Paste case link…": the program looks at the clipboard; a good link is added at once, and the field is shown only when there is none (or it is not accepted).
function openPaste() { $('dTarget').close(); send('pasteCase'); }
$('pasteCase').onclick = openPaste;
$('editTarget').onclick = () => $('dTarget').showModal();
$('editSettings').onclick = () => $('dSettings').showModal();
// About (ABOUT1): the version comes from the host's state; the two buttons send no address and no path, the host opens its own fixed ones.
$('aboutBtn').onclick = () => $('dAbout').showModal();
$('aboutSource').onclick = () => send('openSourceCode');
// The report is made by the program (the page sends only the number of a row, if any) and shown before it is copied.
$('aboutReport').onclick = () => send('report');
function closeReport() { $('dReport').close(); send('reportClose'); }
$('dReportX').onclick = closeReport;
$('dReportDone').onclick = closeReport;
$('dReport').addEventListener('cancel', () => send('reportClose'));
$('reportCopy').onclick = async () => {
  const box = $('reportText');
  box.focus();
  box.select();
  let ok = false;
  try { await navigator.clipboard.writeText(box.value); ok = true; } catch { /* the older way below */ }
  if (!ok) { try { ok = document.execCommand('copy'); } catch { ok = false; } }
  toast(ok ? 'The report is on the clipboard. Paste it into your message.' : 'The text is selected: press Ctrl+C to copy it.');
};
$('aboutLicences').onclick = () => send('openLicences');
for (const [dlg, ids] of [['dTarget', ['dTargetX', 'dTargetDone']], ['dSettings', ['dSettingsX', 'dSettingsDone']], ['dAbout', ['dAboutX', 'dAboutDone']]]) {
  for (const id of ids) $(id).onclick = () => $(dlg).close();
  // A click on the dimmed area outside the box closes it too.
  $(dlg).addEventListener('click', (e) => { if (e.target === $(dlg)) $(dlg).close(); });
}
$('linkClose').onclick = () => { showLink = false; $('linkInput').value = ''; draw(); };
$('linkCheck').onclick = () => send('linkCheck', { link: $('linkInput').value });
$('linkInput').addEventListener('keydown', (e) => { if (e.key === 'Enter') send('linkCheck', { link: $('linkInput').value }); });
$('linkPaste').onclick = () => send('pasteClipboard');
$('offerUse').onclick = () => { showLink = true; send('clipboardUse'); };
$('offerNo').onclick = () => send('clipboardNo');
$('ipForgetOpen').onclick = () => send('forgetOpenUploads');
// When the window comes to the front the program looks at the clipboard once (only a link is ever offered, never used silently).
window.addEventListener('focus', () => send('windowFocus'));
$('devAdd').onclick = () => send('addPaths', { paths: $('devPaths').value.split('\n').map((s) => s.trim()).filter(Boolean) });
$('devSetOut').onclick = () => send('setOutputFolderText', { path: $('devOut').value.trim() });

// A dropped file arrives in the page without its location, and a multi-GB slide cannot be read through the page.
// Say so instead of letting the web view open the file.
for (const type of ['dragover', 'drop']) window.addEventListener(type, (e) => {
  e.preventDefault();
  if (type === 'drop') toast('Dropping files does not work yet: the window cannot see where a dropped file is. Use Choose files.');
});

function toast(text) {
  const t = $('toast');
  t.textContent = text;
  t.hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => { t.hidden = true; }, 7000);
}

// ---------- drawing ----------
function draw() {
  if (!state) return;
  const s = state;
  $('aboutVersion').textContent = `Version ${s.version}`;
  $('aboutUrl').textContent = s.about.sourceCode;
  $('aboutLicences').hidden = !s.about.hasLicences;
  const needSetup = !s.setup.svsReady;
  const ip = s.ipath;
  if (ip.linkOk !== lastLinkOk) { lastLinkOk = ip.linkOk; if (showLink) { showLink = false; $('linkInput').value = ''; } }
  if (s.report && s.report.seq !== lastReportSeq) {
    lastReportSeq = s.report.seq;
    $('reportText').value = s.report.text;
    if (!$('dReport').open) $('dReport').showModal();
  }
  if (ip.pasteMiss !== lastPasteMiss) { lastPasteMiss = ip.pasteMiss; showLink = true; setTimeout(() => $('linkInput').focus(), 0); }
  const setupVisible = needSetup || showSetup || s.setup.busy;

  $('devCard').hidden = !s.dev;
  $('setupPanel').hidden = !setupVisible;
  $('listCard').hidden = setupVisible && needSetup;
  $('setupBtn').textContent = '⚙ Setup';
  drawSetup(s, needSetup);

  for (const b of $('qualitySeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.q === s.quality));
  $('qualityHint').textContent = QUALITY_HINT[s.quality] || '';
  for (const b of $('resultSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.r === s.result));
  $('resultHint').textContent = RESULT_HINT[s.result] || '';
  for (const b of $('formatSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.f === s.pictureFormat));
  $('formatHint').textContent = FORMAT_HINT[s.pictureFormat] || '';
  const pvKey = s.showPreview ? 'on' : 'off';
  for (const b of $('previewSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.p === pvKey));
  $('previewHint').textContent = PREVIEW_HINT[pvKey];
  const brKey = s.openBrowserLinks ? 'on' : 'off';
  for (const b of $('browserSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.b === brKey));
  $('browserHint').textContent = BROWSER_HINT[brKey];
  const bl = s.browserLink;
  if (bl) {
    browserId = bl.id;
    browserStage = bl.stage;
    const contact = bl.stage === 'contact';
    $('dbh').textContent = contact ? 'Contact this server?' : 'Use this case?';
    $('bSub').textContent = contact
      ? 'A link from your browser wants the converter to read a case from the server below. The converter would contact it once, only to read the case\'s title and group. Nothing is converted or sent.'
      : 'A link from your browser asks the converter to send Slide Scans to this case. Nothing is converted or sent until you choose the files yourself.';
    $('bUse').textContent = contact ? 'Contact the server' : 'Use this case';
    $('bTitle').textContent = contact ? bl.host : (bl.title || 'A case in iPath');
    $('bGroup').textContent = contact ? 'This server is not in your Target list yet.' : (bl.group ? `Group: ${bl.group}` : '');
    $('bHost').textContent = contact ? '' : `Server: ${bl.host}`;
    $('bNew').hidden = contact || !bl.newServer;
    $('bReplace').hidden = contact || (!bl.replaces && !bl.sending);
    $('bReplace').textContent = (bl.replaces ? `New Slide Scans now go to "${bl.replaces}"; after this they go to the case above. Files already in the list stay with their case.` : '')
      + (bl.sending ? ' A sending is running and continues.' : '');
    if (!$('dBrowser').open) $('dBrowser').showModal();
  } else if ($('dBrowser').open) {
    $('dBrowser').close();
  }
  const updKey = s.checkForUpdates ? 'on' : 'off';
  for (const b of $('updateSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.u === updKey));
  $('updateHint').textContent = UPDATE_HINT[updKey];
  const up = s.update;
  $('updateBar').hidden = !up;
  if (up) {
    const working = up.progress != null;
    $('updateText').textContent = working ? `Downloading the update… ${up.progress} %`
      : up.error ? up.error
      : `Version ${up.version} is available.` + (up.canInstall ? ' The program restarts; open uploads continue.' : '');
    $('updateInstall').hidden = !up.canInstall;
    $('updateInstall').disabled = working;
    $('updateOpen').hidden = up.canInstall && !up.error;
    $('updateNo').disabled = working;
  }
  const delKey = s.deleteAfterUpload ? 'delete' : 'keep';
  for (const b of $('deleteSeg').querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.d === delKey));
  $('deleteHint').textContent = DELETE_HINT[delKey];
  $('outputText').textContent = s.outputFolder ? `Saved in ${s.outputFolder}` : 'Saved next to the original file.';
  $('nextToOriginal').hidden = !s.outputFolder;

  drawIpath(s);
  drawRows(s);
  drawSummaries(s);

  const c = s.counts;
  $('listCount').textContent = c.total ? `${c.total} Slide Scan${c.total === 1 ? '' : 's'}` : '';
  $('empty').hidden = c.total > 0;
  $('dropNote').hidden = c.total === 0 || s.ipath.targets.length === 0;
  $('clearFinished').hidden = !s.items.some((i) => i.status === 'done' && (!i.send || i.send.state === 'done'));

  const pill = $('summaryPill');
  if (c.total && (c.done || c.failed || c.converting)) {
    pill.hidden = false;
    pill.className = 'pill ' + (c.failed ? 'warn' : c.done === c.total ? 'ok' : 'info');
    pill.textContent = c.converting || c.waiting ? `${c.done} of ${c.total} done` : c.failed ? `${c.done} done, ${c.failed} not converted` : `${c.done} of ${c.total} done`;
  } else pill.hidden = true;

  $('stopAll').hidden = !s.busy;
  const convertBtn = $('convert');
  convertBtn.disabled = !s.setup.svsReady || c.ready === 0;
  convertBtn.textContent = c.ready > 0 ? `Convert ${c.ready} Slide Scan${c.ready === 1 ? '' : 's'}` : 'Convert';

  const running = s.items.find((i) => i.status === 'converting');
  let live;
  if (running) live = `Converting ${running.fileName}: step ${running.step} of ${running.steps}, ${running.stepName.toLowerCase()}` + (running.percent != null ? `, ${Math.round(running.percent * 100)} %` : '');
  else if (c.sending) live = `Sending to iPath: ${c.sent} of ${c.total} done.`;
  else if (c.waiting) live = 'Waiting to start.';
  else if (c.total && c.done && !c.ready) live = `All done: ${c.done} Slide Scan${c.done === 1 ? '' : 's'} converted.`;
  else if (c.done || c.failed) live = `${c.done} converted, ${c.failed} not converted.`;
  else live = needSetup ? 'Set up the converter first.' : c.total ? 'Ready.' : 'Add Slide Scans to begin.';
  $('live').textContent = live;

  if (s.message && s.message.seq !== lastMessageSeq) { lastMessageSeq = s.message.seq; toast(s.message.text); }
}


// ---------- icons (built from path data: the page's policy has no inline styles, and file names never go near markup) ----------
const ICONS = {
  gear: [['circle', { cx: 12, cy: 12, r: 3 }], ['path', { d: 'M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z' }]],
  folder: [['path', { d: 'M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z' }]],
  cloud: [['path', { d: 'M7 18a4 4 0 0 1-.5-8A5.5 5.5 0 0 1 17 8.5 4.5 4.5 0 0 1 17 18z' }]],
  quality: [['circle', { cx: 12, cy: 12, r: 8 }], ['path', { d: 'M12 4a8 8 0 0 1 0 16z', fill: 'currentColor' }]],
  picture: [['rect', { x: 3, y: 4, width: 18, height: 16, rx: 2 }], ['circle', { cx: 9, cy: 10, r: 1.5 }], ['path', { d: 'm21 16-5-5-8 8' }]],
  text: [['path', { d: 'M4 7h16M4 12h16M4 17h10' }]],
  left: [['path', { d: 'm15 18-6-6 6-6' }]],
  right: [['path', { d: 'm9 18 6-6-6-6' }]],
  trash: [['path', { d: 'M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3' }]],
  sliders: [['path', { d: 'M4 7h9M17 7h3M4 17h3M11 17h9' }], ['circle', { cx: 15, cy: 7, r: 2 }], ['circle', { cx: 9, cy: 17, r: 2 }]],
};
function icon(name) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  for (const [k, v] of Object.entries({ viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', 'stroke-width': 1.8, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true' })) svg.setAttribute(k, v);
  for (const [tag, attrs] of ICONS[name]) {
    const el = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
    svg.append(el);
  }
  return svg;
}

// ---------- the two summary boxes: read only, the gear opens the dialog that changes the values ----------
const QUALITY_NAME = { smaller: 'Smaller', same: 'Same as the source' };
const FORMAT_NAME = { automatic: 'Automatic', jpeg: 'JPEG', webp: 'WebP' };
const FORMAT_SUB = { automatic: 'JPEG like the scanner file, otherwise WebP', jpeg: 'Fast; about the size of a JPEG scanner file', webp: 'A quarter to a half smaller, slower' };
const QUALITY_SUB = { smaller: 'A little below the scanner file: smaller uploads', same: 'As good as the scanner file, never better' };
const MAX_CASES_SHOWN = 4;
let tgSig = '';
let stSig = '';

function sumItem(iconName, title, sub, extra) {
  return h('div', { class: 'it' }, h('span', { class: 'ic' }, icon(iconName)), h('div', { class: 'tx' }, h('div', { class: 't' }, title), sub == null ? null : h('div', { class: 's' }, sub), extra));
}

function drawSummaries(s) {
  const ip = s.ipath;
  const cases = ip.targets.map((t) => [t.key, t.title, t.active, t.state, t.paused, t.pending, t.slideUploadOff]);
  const sig = JSON.stringify([s.outputFolder, cases, ip.foreignOpen]);
  if (sig !== tgSig) {
    tgSig = sig;
    const items = [sumItem('folder', 'This PC', s.outputFolder || 'Next to the original file')];
    for (const t of ip.targets.slice(0, MAX_CASES_SHOWN)) {
      const bits = [];
      if (t.active) bits.push('New Slide Scans');
      bits.push(t.state === 'ended' ? 'link ended' : t.slideUploadOff ? 'slide upload is off' : t.paused ? 'paused' : 'ready');
      if (t.pending) bits.push(`${t.pending} waiting`);
      const bad = t.state === 'ended' || t.slideUploadOff;
      const el = sumItem('cloud', t.title, [h('span', { class: 'dot' + (bad ? ' bad' : t.paused ? ' off' : '') }), bits.join(' · ')],
        t.state === 'ended' ? h('button', { class: 'linkbtn', type: 'button', onclick: openPaste }, 'Paste a new link…') : null);
      el.classList.add('case');
      el.dataset.key = t.key;
      // A converted Slide Scan can be dropped on a case here as well (the drag starts at the grip of a row).
      el.addEventListener('dragover', (e) => { if (dragId != null) { e.preventDefault(); el.classList.add('over'); } });
      el.addEventListener('dragleave', () => el.classList.remove('over'));
      el.addEventListener('drop', (e) => { e.preventDefault(); el.classList.remove('over'); if (dragId != null) requestMove(dragId, t.key); dragId = null; });
      items.push(el);
    }
    if (ip.targets.length > MAX_CASES_SHOWN) items.push(h('div', { class: 'more' }, `+ ${ip.targets.length - MAX_CASES_SHOWN} more cases: open the settings of the target`));
    if (!ip.targets.length) items.push(h('div', { class: 'it none' }, h('span', { class: 'ic' }, icon('cloud')), h('div', { class: 'tx' }, h('div', { class: 't' }, 'No iPath case yet'),
      h('div', { class: 's' }, 'Slide Scans are only saved on this PC. ', h('button', { class: 'linkbtn', type: 'button', onclick: openPaste }, 'Paste a case link…')))));
    if (ip.foreignOpen) items.push(h('div', { class: 'more' }, ip.foreignOpen === 1 ? 'An open upload of a case that is not listed is waiting.' : `${ip.foreignOpen} open uploads of cases that are not listed are waiting.`));
    $('tgSummary').replaceChildren(...items);
  }
  const ssig = s.quality + '|' + s.pictureFormat + '|' + s.deleteAfterUpload + '|' + s.result;
  if (ssig !== stSig) {
    stSig = ssig;
    $('stSummary').replaceChildren(...[
      sumItem('quality', QUALITY_NAME[s.quality] || '', QUALITY_SUB[s.quality] || ''),
      sumItem('picture', FORMAT_NAME[s.pictureFormat] || '', FORMAT_SUB[s.pictureFormat] || ''),
      s.result === 'dicom' ? sumItem('picture', 'DICOM files', 'A folder with one file for each zoom level, for this PC only. Nothing is sent to iPath.') : null,
      sumItem('text', 'Original file names', 'Changeable per Slide Scan. Label and overview are always removed.'),
      s.deleteAfterUpload ? sumItem('trash', 'Delete after sending', 'The converted file leaves this PC once it is in iPath.') : null].filter(Boolean));
  }
}

function drawIpath(s) {
  const ip = s.ipath;
  const boxes = ip.targets;
  $('offerBar').hidden = !ip.offer;
  $('linkPanel').hidden = !showLink;
  $('linkChecking').hidden = !ip.checking;
  $('linkCheck').disabled = ip.checking;
  const problem = $('linkError');
  problem.hidden = !ip.problem || !showLink;
  problem.replaceChildren(...(ip.problem ? [h('b', {}, ip.problem.title), ' ', ip.problem.action] : []));

  $('tgSub').textContent = ip.server
    ? `Where the Slide Scans go. New Slide Scans use the highlighted case. Server: ${ip.server}.`
    : 'Where the Slide Scans go. A converted file stays on this PC; paste a case link to send a copy to iPath.';
  $('pasteHint').textContent = boxes.length ? 'or copy the link in iPath: a blue bar offers it here.' : 'Copy the upload link on the case page in iPath.';
  $('ipForeign').hidden = !ip.foreignOpen;
  $('ipForeignText').textContent = ip.foreignOpen === 1 ? 'An open upload of a case that is not listed is waiting.' : `${ip.foreignOpen} open uploads of cases that are not listed are waiting.`;
  $('ipStore').hidden = !boxes.length;
  $('ipStore').textContent = `The links are kept on this PC (${ip.storeKind}) while they can be used: for the case marked "New Slide Scans" and for cases with an open upload.`;

  const seen = new Set();
  let previous = null;
  for (const t of boxes) {
    seen.add(t.key);
    let b = boxEls.get(t.key);
    if (!b) { b = buildBox(t.key); boxEls.set(t.key, b); }
    updateBox(b, t);
    if (b.root.previousElementSibling !== previous || b.root.parentNode !== $('boxes')) $('boxes').insertBefore(b.root, previous ? previous.nextSibling : $('boxes').firstChild);
    previous = b.root;
  }
  for (const [key, b] of boxEls) if (!seen.has(key)) { b.root.remove(); boxEls.delete(key); }
}

function buildBox(key) {
  const b = { key };
  b.title = h('b', {});
  b.tag = h('span', { class: 'tag' }, 'New Slide Scans');
  b.d1 = h('small', {});
  b.d2 = h('small', {});
  b.err = h('div', { class: 'err' });
  b.openBtn = h('button', { class: 'btn sm', type: 'button', onclick: () => send('openCase', { key }) }, 'Open in iPath');
  b.pauseBtn = h('button', { class: 'btn sm', type: 'button' });
  b.useBtn = h('button', { class: 'btn sm', type: 'button', onclick: () => send('useTarget', { key }) }, 'Use for new Slide Scans');
  b.forgetBtn = h('button', { class: 'btn sm danger', type: 'button', onclick: () => send('forgetTarget', { key }) }, 'Forget');
  b.acts = h('div', { class: 'ta' }, b.useBtn, b.openBtn, b.pauseBtn, b.forgetBtn);
  b.root = h('div', { class: 'tgt', role: 'group' }, h('div', { class: 'tt' }, b.title, b.tag), b.d1, b.d2, b.err, b.acts);
  // A converted Slide Scan can be dropped on a case (the drag starts at the grip of a row).
  b.root.addEventListener('dragover', (e) => { if (dragId != null) { e.preventDefault(); b.root.classList.add('over'); } });
  b.root.addEventListener('dragleave', () => b.root.classList.remove('over'));
  b.root.addEventListener('drop', (e) => { e.preventDefault(); b.root.classList.remove('over'); if (dragId != null) requestMove(dragId, key); dragId = null; });
  return b;
}

function updateBox(b, t) {
  b.title.textContent = t.title;
  b.root.classList.toggle('active', t.active);
  b.root.setAttribute('aria-label', `case ${t.title}, ${t.active ? 'active' : 'not active'}`);
  b.tag.hidden = !t.active;
  const d1 = [];
  if (t.group) d1.push(`Group: ${t.group}`);
  if (t.caseLine) d1.push(t.caseLine);
  if (t.host) d1.push(`Server: ${t.host}`);
  b.d1.textContent = d1.join(' · ');
  b.d1.hidden = d1.length === 0;
  const d2 = [`${t.owner}`, t.state === 'ended' ? 'link ended' : `valid until ${t.validUntil}`, `${t.sent} sent, ${t.pending} waiting`];
  if (t.paused) d2.push('paused');
  b.d2.textContent = d2.join(' · ');
  b.err.hidden = !(t.state === 'ended' || t.slideUploadOff);
  const esig = t.state === 'ended' ? 'ended' : t.slideUploadOff ? 'off' : '';
  if (b.errSig !== esig) {
    b.errSig = esig;
    if (esig === 'ended') {
      b.err.replaceChildren(h('b', {}, 'The link has ended. '), 'What was already sent stays in iPath for 48 hours: paste a new link for this case to continue. ',
        h('button', { class: 'linkbtn', type: 'button', onclick: openPaste }, 'Paste a new link…'));
    } else if (esig === 'off') {
      b.err.replaceChildren(h('b', {}, 'Slide upload is not switched on for this group. '), 'Ask your administrator, then press Send again on a Slide Scan.');
    }
  }
  b.useBtn.hidden = t.active;
  b.pauseBtn.hidden = t.state === 'ended';
  b.pauseBtn.textContent = t.paused ? 'Resume sending' : 'Pause sending';
  b.pauseBtn.onclick = () => send(t.paused ? 'resumeTarget' : 'pauseTarget', { key: t.key });
}

function requestMove(id, key) {
  const it = state && state.items.find((x) => x.id === id);
  if (!it) return;
  const sd = it.send;
  if (sd && (sd.hasSession || ['preparing', 'sending', 'interrupted'].includes(sd.state))) { askMove = { id, key }; menuFor = id; draw(); return; }
  send('moveSlide', { id, target: key });
}

function drawSetup(s, needSetup) {
  const su = s.setup;
  $('setupIntro').textContent = needSetup
    ? 'The converter uses free programs from other projects. They are downloaded once, from the projects themselves, and checked before use.'
    : 'The parts of the converter that are installed on this PC.';
  const parts = $('setupParts');
  parts.replaceChildren(...su.components.map((c) => h('div', { class: 'part' },
    h('div', { class: 't' },
      h('b', {}, c.title),
      h('span', { class: 'pill ' + (c.installed ? 'ok' : '') }, c.usesLocal ? 'Your own Java is used' : c.installed ? 'Installed' : 'Not installed'),
      c.phase ? h('span', { class: 'muted' }, c.phase + (c.percent != null ? ` ${Math.round(c.percent * 100)} %` : '')) : null),
    h('small', {}, `Version ${c.version}, ${c.sizeText}. Licence: ${c.licence}. Needed for: ${c.needed.map((n) => n.toUpperCase()).join(', ')}.`),
    h('small', {}, h('button', { class: 'linkbtn', type: 'button', onclick: () => send('openLink', { url: c.source }) }, 'Where it comes from')),
    c.phase === 'Downloading' ? partBar(c) : null)));
  $('setupFolder').textContent = su.folder ? `The parts are kept in ${su.folder}. An update of the converter keeps them: a part is downloaded again only when it gets a new version.` : '';
  const err = $('setupError');
  err.hidden = !su.error;
  err.replaceChildren(...(su.error ? [h('b', {}, 'Not installed. '), su.error] : []));
  const note = $('setupNote');
  const other = su.platform !== 'win-x64';
  note.hidden = !other;
  note.textContent = other ? 'On this system the converter uses the programs installed on the PC: libvips (vips and vipsheader) and Java. Install them with your package manager, then restart the converter. Only Bio-Formats (for VSI) is downloaded here.' : '';
  $('setupAll').hidden = $('setupSvs').hidden = !su.canDownload;
  $('setupSvs').hidden = !su.canDownload || other;
  $('setupAll').textContent = other ? 'Download Bio-Formats' : 'Download and install';
  $('setupAll').disabled = $('setupSvs').disabled = $('setupFile').disabled = su.busy;
  $('setupCancel').hidden = !su.busy;
  $('setupClose').hidden = needSetup || su.busy;
}

function partBar(c) {
  const fill = h('i', {});
  fill.style.width = Math.round((c.percent || 0) * 100) + '%'; // set through the style object: the page's policy has no inline style attributes
  return h('div', { class: 'bar', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': '100', 'aria-valuenow': String(Math.round((c.percent || 0) * 100)), 'aria-label': c.title }, fill);
}

function drawRows(s) {
  const seen = new Set();
  const container = $('rows');
  let previous = null;
  for (const item of s.items) {
    seen.add(item.id);
    let r = rowEls.get(item.id);
    if (!r) { r = buildRow(item); rowEls.set(item.id, r); }
    updateRow(r, item);
    const wantAfter = previous;
    if (r.root.previousElementSibling !== wantAfter || r.root.parentNode !== container) {
      container.insertBefore(r.root, wantAfter ? wantAfter.nextSibling : container.firstChild);
    }
    previous = r.root;
  }
  for (const [id, r] of rowEls) if (!seen.has(id)) { r.root.remove(); rowEls.delete(id); }
}

function buildRow(item) {
  const r = {};
  r.fmt = h('span', { class: 'fmt' });
  r.fname = h('span', { class: 'fname' });
  r.size = h('span', { class: 'muted' });
  r.input = h('input', { class: 'inp', maxlength: '150', 'aria-label': 'Name of the converted file', spellcheck: 'false' });
  r.input.addEventListener('change', () => send('setName', { id: item.id, name: r.input.value }));
  r.input.addEventListener('keydown', (e) => { if (e.key === 'Enter') r.input.blur(); });
  r.original = h('button', { class: 'btn sm', type: 'button', onclick: () => send('useNeutral', { id: item.id }) }, 'Neutral name');
  r.ext = h('span', {}, '.dzi.zip');
  r.nameRow = h('div', { class: 'namerow' }, h('span', {}, 'Save as'), r.input, r.ext, r.original);
  r.pill = h('span', { class: 'pill' });
  r.stat = h('div', { class: 'sstat' }, r.pill);
  r.info = h('div', { class: 'infoline' });
  r.barFill = h('i', {});
  r.bar = h('div', { class: 'bar', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': '100' }, r.barFill);
  r.note = h('div', { class: 'note' });
  r.err = h('div', { class: 'err' });
  r.sendPill = h('span', { class: 'pill' });
  r.sendErr = h('div', { class: 'err' });
  r.sendLine = h('div', { class: 'sstat' }, r.sendPill);
  r.acts = h('div', { class: 'sact' });
  r.thumb = h('img', { class: 'thumb', alt: '', hidden: '' });
  r.sizeLine = h('div', { class: 'sizeline' });
  r.grip = h('span', { class: 'grip', draggable: 'true', title: 'Drag onto a case on the left to send this Slide Scan there', 'aria-hidden': 'true' }, '⋮⋮');
  r.grip.addEventListener('dragstart', (e) => {
    dragId = item.id;
    r.root.classList.add('dragging');
    if (e.dataTransfer) { e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', ''); e.dataTransfer.setDragImage(r.root, 16, 16); }
  });
  r.grip.addEventListener('dragend', () => { dragId = null; r.root.classList.remove('dragging'); for (const b of boxEls.values()) b.root.classList.remove('over'); });
  r.chipFolder = h('span', { class: 'chip' });
  r.chipCase = h('span', { class: 'chip' });
  r.tline = h('div', { class: 'tline' }, r.chipFolder, r.chipCase);
  r.menu = h('div', { class: 'menu', role: 'menu' });
  // The row: the file and its buttons on top; below, across the whole width, the converting (left half) and the sending (right half) side by side, then ONE bar
  // (conversion and sending never run at the same time), the notes and the errors.
  r.root = h('div', { class: 'slide', role: 'listitem' },
    h('div', {}, h('div', { class: 'line1' }, r.grip, r.fmt, r.fname, r.size), r.tline, r.nameRow),
    h('div', { class: 'sright' }, r.acts, r.sizeLine, r.thumb),
    h('div', { class: 'band' }, h('div', { class: 'status2' }, r.stat, r.sendLine), r.bar, r.info, r.note, r.err, r.sendErr, r.menu));
  return r;
}

const SEND_PILLS = {
  waiting: ['', 'Waiting to send'], preparing: ['info', 'Checking the file'], sending: ['info', 'Sending'], interrupted: ['bad', 'Interrupted'],
  finishing: ['info', 'Finishing'], done: ['ok', 'In iPath'], notsent: ['warn', 'Not sent'], stopped: ['', 'Stopped'],
};

// A Slide Scan can change its case until it is stored (or being finished) in iPath; one that is only converted can still be given a case.
// A row makes DICOM files when it did (converting or done), or, before that, when the setting says so.
function dicomRow(i) {
  return ['converting', 'done'].includes(i.status) ? i.result === 'dicom' : !!state && state.result === 'dicom';
}

function canMove(i) {
  if (dicomRow(i)) return false;
  if (i.status === 'converting') return true;
  return !i.send || ['waiting', 'preparing', 'sending', 'interrupted', 'notsent', 'stopped'].includes(i.send.state);
}

function drawTarget(r, i) {
  r.grip.hidden = !canMove(i) || !state.ipath.targets.length;
  r.grip.setAttribute('draggable', r.grip.hidden ? 'false' : 'true');
  r.chipFolder.textContent = '📁 ' + (state.outputFolder ? state.outputFolder : 'next to the original');
  r.chipFolder.title = state.outputFolder || 'Saved next to the original file';
  const t = i.target;
  let text; let cls = 'chip';
  if (dicomRow(i)) { text = 'DICOM files: stay on this PC'; cls += ' none'; }
  else if (t.state === 'none') { text = 'no case: not sent'; cls += ' none'; }
  else if (t.state === 'missing') { text = 'case link missing: paste it again'; cls += ' none'; }
  else if (t.state === 'ended') { text = `→ ${t.title} (link ended)`; cls += ' none'; }
  else if (t.state === 'paused') { text = `→ ${t.title} (paused)`; cls += ' case'; }
  else { text = `→ ${t.title}`; cls += ' case'; }
  r.chipCase.className = cls;
  r.chipCase.textContent = text;
  r.chipCase.title = t.title || '';
  // "Send to..." menu, and the question before an open upload for the old case is stopped.
  const open = menuFor === i.id && canMove(i);
  r.menu.hidden = !open;
  if (!open) { r.menu.replaceChildren(); r.menuSig = ''; return; }
  const msig = (askMove && askMove.id === i.id ? 'ask:' + askMove.key : 'list') + '|' + t.key + '|' + state.ipath.targets.map((x) => x.key + x.title).join(',');
  if (r.menuSig === msig) return;
  r.menuSig = msig;
  if (askMove && askMove.id === i.id) {
    const target = state.ipath.targets.find((x) => x.key === askMove.key);
    r.menu.replaceChildren(h('div', { class: 'ask' }, `Stop the open upload and send to ${target ? target.title : 'the other case'}?`),
      h('button', { type: 'button', role: 'menuitem', onclick: () => { const m = askMove; askMove = null; menuFor = null; send('moveSlide', { id: m.id, target: m.key, confirm: true }); draw(); } }, 'Yes, stop it and send there'),
      h('button', { type: 'button', role: 'menuitem', onclick: () => { askMove = null; menuFor = null; draw(); } }, 'No'));
    return;
  }
  r.menu.replaceChildren(...state.ipath.targets.filter((x) => x.key !== t.key).map((x) =>
    h('button', { type: 'button', role: 'menuitem', onclick: () => { menuFor = null; requestMove(i.id, x.key); draw(); } }, x.title)));
}

function drawSend(r, i) {
  const sd = i.send;
  r.sendLine.hidden = !sd;
  if (!sd) { r.sendErr.hidden = true; return ''; }
  const [cls, word] = SEND_PILLS[sd.state] || ['', sd.state];
  r.sendPill.className = 'pill ' + cls;
  r.sendPill.textContent = word;
  const pct = sd.percent != null ? Math.round(sd.percent * 100) : null;
  let text = '';
  if (sd.state === 'preparing') text = pct != null ? `${pct} %` : '';
  else if (sd.state === 'sending') text = `piece ${sd.piece} of ${sd.pieces}` + (pct != null ? ` · ${pct} %` : '') + (sd.speedText ? ` · ${sd.speedText}` : '');
  else if (sd.state === 'finishing') text = 'iPath joins the pieces and checks the whole file';
  else if (sd.state === 'interrupted') text = sd.retryInSeconds != null ? `tries again in ${sd.retryInSeconds} s` : '';
  else if (sd.state === 'done') text = sd.localDeleted ? 'checked in iPath; the file on this PC is deleted' : 'checked: the same content as the file here';
  else if (sd.state === 'waiting') text = 'starts when the Slide Scan before it is in iPath';
  // The one bar of the row shows the sending while it runs (the conversion bar is hidden by then: they never run together).
  if (['sending', 'done', 'interrupted', 'finishing'].includes(sd.state)) {
    const w = sd.state === 'done' || sd.state === 'finishing' ? 100 : (pct || 0);
    r.bar.hidden = false;
    r.bar.className = 'bar' + (sd.state === 'done' ? ' ok' : '');
    r.barFill.style.width = w + '%';
    r.bar.setAttribute('aria-valuenow', String(w));
    r.bar.setAttribute('aria-label', 'Sending ' + i.fileName);
  }
  r.sendErr.hidden = !sd.error;
  if (sd.error) {
    const kids = [h('b', {}, sd.error.title), ' ', sd.error.action];
    if (sd.error.detail) kids.push(' ', h('small', { class: 'muted' }, sd.error.detail));
    kids.push(' ', h('button', { class: 'linkbtn', type: 'button', onclick: () => send('report', { id: i.id }) }, 'Copy report…'));
    r.sendErr.replaceChildren(...kids);
  }
  return text;
}

function updateRow(r, i) {
  r.fmt.textContent = i.format;
  r.fname.textContent = i.fileName;
  r.fname.title = i.fileName;
  r.size.textContent = '· ' + i.sizeText;
  r.input.setAttribute('aria-label', `Name of the converted file for ${i.fileName}`);
  drawTarget(r, i);
  const idle = ['ready', 'waiting', 'failed', 'cancelled'].includes(i.status);
  r.nameRow.hidden = !idle;
  r.ext.textContent = dicomRow(i) ? '-dicom (folder)' : '.dzi.zip';
  if (document.activeElement !== r.input) r.input.value = i.outputName;
  r.original.disabled = false;

  const pills = { ready: ['', 'Ready'], waiting: ['', 'Waiting'], converting: ['info', 'Converting'], done: ['ok', 'Done'], failed: ['bad', 'Not converted'], cancelled: ['warn', 'Stopped'] };
  const [cls, word] = pills[i.status];
  r.pill.className = 'pill ' + cls;
  r.pill.textContent = word;
  let conv;
  if (i.status === 'converting') conv = `Step ${i.step} of ${i.steps}: ${i.stepName}` + (i.percent != null ? ` · ${Math.round(i.percent * 100)} %` : '') + (i.resultName ? ` · saving as ${i.resultName}` : '');
  else if (i.status === 'done') conv = `Converted: ${i.resultName}${i.result === 'dicom' ? ' (DICOM folder)' : ''}${i.qualityText ? ' · ' + i.qualityText : ''} · ${i.elapsedText}`;
  else if (i.status === 'waiting') conv = 'starts when the Slide Scan before it is done' + (i.formatText ? ' · ' + i.formatText : '');
  else if (i.status === 'cancelled') conv = 'nothing was saved';
  else conv = i.formatText || '';

  // One bar per row: converting has its bar, and when it is done the bar of the sending (if any) takes over.
  r.bar.hidden = i.status !== 'converting';
  r.bar.className = 'bar' + (i.status === 'converting' && i.percent == null ? ' indet' : '');
  const pct = Math.round((i.percent || 0) * 100);
  r.barFill.style.width = pct + '%';
  r.bar.setAttribute('aria-valuenow', String(pct));
  r.bar.setAttribute('aria-label', i.fileName);

  const vsiNote = i.vsiNeedsParts && i.status === 'ready';
  const dicomVsi = i.format === 'VSI' && i.status === 'ready' && dicomRow(i);
  const notes = [];
  if (dicomVsi) notes.push('DICOM files cannot be made from a .vsi file yet (its pixel size is not read). Choose the iPath file in Settings, Result.');
  else if (vsiNote) notes.push('VSI support is not installed yet. Open Setup to download it.');
  else if (i.qualityNote) notes.push(i.qualityNote);
  if (i.caseNote) notes.push(i.caseNote);
  r.note.hidden = notes.length === 0;
  r.note.textContent = notes.join(' ');

  r.err.hidden = !i.error || i.status === 'cancelled';
  if (!r.err.hidden) {
    const kids = [h('b', {}, i.error.note || i.error.title), ' ', i.error.note ? '' : i.error.action];
    kids.push(' ', h('button', { class: 'linkbtn', type: 'button', onclick: () => send('report', { id: i.id }) }, 'Copy report…'));
    if (i.error.detail) {
      const open = openDetails.has(i.id);
      kids.push(' ', h('button', { class: 'linkbtn', type: 'button', onclick: () => { open ? openDetails.delete(i.id) : openDetails.add(i.id); draw(); } }, open ? 'Hide details' : 'Details'));
      if (open) kids.push(h('pre', {}, i.error.detail));
    }
    r.err.replaceChildren(...kids);
  }

  const sent = drawSend(r, i);
  // The line under the bar says what is going on now: the conversion while it runs, the sending while it runs, else what was done.
  const sd = i.send;
  const sendingNow = sd && ['preparing', 'sending', 'finishing', 'interrupted', 'waiting'].includes(sd.state);
  const info = sendingNow && sent ? sent : sd && sd.state === 'done' && sent ? `${conv} · ${sent}` : conv;
  r.info.textContent = info;
  r.info.hidden = !info;
  r.sizeLine.textContent = i.sizeLine || '';
  // The preview: only while the setting is on; the picture is a small data address from the host.
  if (i.thumb) { if (r.thumb.getAttribute('src') !== i.thumb) r.thumb.setAttribute('src', i.thumb); r.thumb.hidden = false; }
  else if (!r.thumb.hidden) { r.thumb.hidden = true; r.thumb.removeAttribute('src'); }
  r.sizeLine.hidden = !i.sizeLine;

  const act = [];
  if (canMove(i) && state.ipath.targets.length) act.push(h('button', { class: 'btn sm', type: 'button', 'aria-haspopup': 'menu', 'data-menu-btn': '', onclick: () => { menuFor = menuFor === i.id ? null : i.id; askMove = null; draw(); } }, 'Send to…'));
  if (i.send) {
    const st = i.send.state;
    if (['preparing', 'sending', 'finishing', 'waiting', 'interrupted'].includes(st)) act.push(h('button', { class: 'btn sm danger', type: 'button', onclick: () => send('cancelUpload', { id: i.id }) }, 'Cancel upload'));
    if (st === 'interrupted') act.push(h('button', { class: 'btn sm primary', type: 'button', onclick: () => send('retryUpload', { id: i.id }) }, 'Try now'));
    if (['notsent', 'stopped'].includes(st) && i.target.state === 'ok') act.push(h('button', { class: 'btn sm', type: 'button', onclick: () => send('retryUpload', { id: i.id }) }, 'Send again'));
    if (st === 'done' && i.target.key) act.push(h('button', { class: 'btn sm', type: 'button', onclick: () => send('openCase', { key: i.target.key }) }, 'Open in iPath'));
  }
  if (i.status === 'converting') act.push(h('button', { class: 'btn sm danger', type: 'button', onclick: () => send('cancel', { id: i.id }) }, 'Cancel'));
  if (i.status === 'waiting') act.push(h('button', { class: 'btn sm', type: 'button', onclick: () => send('cancel', { id: i.id }) }, 'Skip'));
  if (i.status === 'done' && !(i.send && i.send.localDeleted)) act.push(h('button', { class: 'btn sm', type: 'button', onclick: () => send('showInFolder', { id: i.id }) }, 'Show in folder'));
  if (i.status === 'failed' || i.status === 'cancelled') act.push(h('button', { class: 'btn sm', type: 'button', onclick: () => send('retry', { id: i.id }) }, 'Try again'));
  const sending = i.send && ['waiting', 'preparing', 'sending', 'interrupted', 'finishing'].includes(i.send.state);
  if (i.status !== 'converting' && !sending) act.push(h('button', { class: 'ibtn', type: 'button', 'aria-label': `Remove ${i.fileName} from the list`, title: 'Remove from the list', onclick: () => send('remove', { id: i.id }) }, '✕'));
  // Progress changes the state several times a second: buttons are rebuilt only when the set of buttons changes, or a click that lands
  // while the page redraws would be lost.
  const sig = act.map((a) => a.textContent).join('|') + '#' + (i.target.key || '') + '#' + i.id + '#' + (state.ipath.targets.length ? 1 : 0);
  if (r.actSig !== sig) { r.actSig = sig; r.acts.replaceChildren(...act); }
}

$('editTarget').append(icon('gear'));
$('editSettings').append(icon('gear'));
// The side panel is a drawer: it can be folded into a narrow rail (the choice is remembered on this PC when the window allows it).
let drawerOpen = true;
try { drawerOpen = localStorage.getItem('drawer') !== 'closed'; } catch { /* the page keeps working without it */ }
function applyDrawer() {
  $('work').classList.toggle('collapsed', !drawerOpen);
  $('drawerHide').setAttribute('aria-expanded', String(drawerOpen));
  $('drawerShow').setAttribute('aria-expanded', String(drawerOpen));
  try { localStorage.setItem('drawer', drawerOpen ? 'open' : 'closed'); } catch { /* not remembered */ }
}
$('drawerHide').append(icon('left'));
$('drawerShow').append(icon('right'));
$('railTarget').append(icon('cloud'));
$('railSettings').append(icon('sliders'));
$('drawerHide').onclick = () => { drawerOpen = false; applyDrawer(); };
$('drawerShow').onclick = () => { drawerOpen = true; applyDrawer(); };
$('railTarget').onclick = () => $('dTarget').showModal();
$('railSettings').onclick = () => $('dSettings').showModal();
applyDrawer();
host.listen((s) => { state = s; draw(); });
send('ready');
send('windowFocus');
