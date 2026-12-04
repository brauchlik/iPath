<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import AppShell from '../components/AppShell.vue';
import ActionToolbar from '../components/ActionToolbar.vue';
import CommentThumbnail from '../components/CommentThumbnail.vue';
import PairingCard from '../components/PairingCard.vue';
import PersonName from '../components/PersonName.vue';
import ProfilePanel from '../components/ProfilePanel.vue';
import FileName from '../components/FileName.vue';
import SettingsPanel from '../components/SettingsPanel.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import TableBusy from '../components/TableBusy.vue';
import ViewerState from '../components/ViewerState.vue';
import WindowBlock from '../components/WindowBlock.vue';
import WizardAiLine from '../components/WizardAiLine.vue';
import AdminGrid from '../admin/AdminGrid.vue';
import ActiveSwitch from '../admin/ActiveSwitch.vue';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailHeader from '../admin/AdminDetailHeader.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import PreviewFrame from '../admin/PreviewFrame.vue';
import MembershipGrid from '../admin/MembershipGrid.vue';
import { resolveActions } from '../content/actions';
import { groupActions, type GroupActionContext } from '../content/groupActions';
import type { SettingDescriptor } from '../content/settings';
import { fakeGroup, installFakeApi } from '../dev/fakeApi';
import type { PairingCode } from '../api/devices';
import type { CaseImage } from '../api/types';
import type { StoredFile } from '../content/documentTree';

// The living design catalog (DS0): every shared component with fake data, labelled with the mockup in the project archive
// it implements. Developer role only, like /dev. Texts are plain English: this page is for the people who build the app.
// A sample pairing code (not a real one): the card of "My devices" in its two states.
const samplePairing: PairingCode = { code: 'ABCD2345', expiresOn: '2026-01-15T09:35:00Z', expiresInSeconds: 300, server: 'https://ipath.example.org', pairingUri: 'ipath://pair?server=https%3A%2F%2Fipath.example.org&code=ABCD2345' };
// Sample slide and image for the comment thumbnails (VIEW1): drawn here as pictures, not real files. A tiny JPEG stands for the stored crop.
const sampleSmall = `data:image/svg+xml,${encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="160" height="120"><rect width="160" height="120" fill="#d9b8c9"/><circle cx="70" cy="60" r="34" fill="#b0507c"/></svg>')}`;
const sampleCrop = '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAoHBwgHBgoICAgLCgoLDhgQDg0NDh0VFhEYIx8lJCIfIiEmKzcvJik0KSEiMEExNDk7Pj4+JS5ESUM8SDc9Pjv/2wBDAQoLCw4NDhwQEBw7KCIoOzs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozs7Ozv/wAARCAAoADwDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwCpRRRWp9GFFZl5qBLGOBsAdXHf6VQZmdizMWJ7k5qlElyOiorn4p5YT+7kZfbt+VbFpdrcp2Eg6r/UUmrApXLFFFFIoKjuCVt5SCQQhwR9KkooA5yirl5YtCxeIFoz+O3/AOtVOtDFqwVZ04kXqAEjOc+/FV1VnbaqliewGa17Gz+zrvf/AFjDB9h6UmxxWpboooqDUKKKKACo2gidizRIxPcqDRRQA5ESMYRVUegGKdRRQAUUUUAf/9k=';
const sampleFile = (kind: 'Image' | 'Wsi'): StoredFile => ({
  id: kind === 'Wsi' ? 'slide-1' : 'image-1',
  file: { id: kind === 'Wsi' ? 'slide-1' : 'image-1', position: 0, originalFileName: 'sample', contentType: 'image/jpeg', size: 1, original: '', thumbnails: { small: sampleSmall, medium: sampleSmall, large: sampleSmall }, available: true, kind, download: '' } as CaseImage,
  title: 'Sample', description: null, stain: null, magnification: null,
});
const sampleRegion = { x: 0.25, y: 0.3, width: 0.4, height: 0.35 };
const uninstall = installFakeApi();
onBeforeUnmount(() => {
  uninstall();
  delete document.documentElement.dataset.theme;
});

const theme = ref<'light' | 'dark'>(window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light');
document.documentElement.dataset.theme = theme.value;
function setTheme(next: 'light' | 'dark') {
  theme.value = next;
  document.documentElement.dataset.theme = next;
}

const noop = () => undefined;
const contextFor = (canConfigure: boolean): GroupActionContext => ({
  group: { ...fakeGroup, access: { isMember: true, isModerator: canConfigure, canManage: canConfigure, canConfigure, canStartCase: true } },
  infoOpen: false, home: noop, newCase: noop, toggleInfo: noop, openSettings: noop, openMembers: noop, canTasks: false, openTasks: noop,
});
const memberActions = resolveActions(groupActions, contextFor(false));
const moderatorActions = resolveActions(groupActions, contextFor(true));

const { t } = useI18n();
const blind = [
  { value: 'Never', label: t('shell.settings.blind.Never'), explanation: t('shell.settings.blind.hint.Never') },
  { value: 'Optional', label: t('shell.settings.blind.Optional'), explanation: t('shell.settings.blind.hint.Optional') },
  { value: 'Default', label: t('shell.settings.blind.Default'), explanation: t('shell.settings.blind.hint.Default') },
];
const settings = computed<SettingDescriptor[]>(() => [
  { key: 'name', label: 'Name', explanation: 'Shown in the sidebar and on the group page.', control: 'text', value: 'Dermatopathology', maxLength: 100, editable: true },
  { key: 'description', label: 'Description', explanation: 'One short text on the group block.', control: 'shortText', value: 'Skin biopsies.', maxLength: 200, editable: true, message: 'A refusal shows here, in place.' },
  { key: 'blind', label: t('shell.settings.blindLabel'), explanation: t('shell.settings.blindHint'), control: 'options', value: 'Optional', options: blind, editable: true },
]);
const refusedSettings = computed<SettingDescriptor[]>(() => [
  { key: 'blind', label: t('shell.settings.blindLabel'), explanation: t('shell.settings.blindHint'), control: 'options', value: 'Never', options: blind, editable: false, message: t('error.Group.BlindCasesExist', { n: 12 }) },
]);

interface FakeUser { id: string; name: string; email: string; state: string }
const names = ['Ada Lovelace', 'Grace Hopper', 'Alan Turing', 'Edsger Dijkstra', 'Barbara Liskov'];
const users: FakeUser[] = Array.from({ length: 60 }, (_, i) => ({
  id: `u${i}`, name: `${names[i % 5]} ${i + 1}`, email: `user${i + 1}@example.org`, state: i % 7 === 0 ? 'Locked' : 'Active',
}));
const catActive = ref(true);
const barDirty = ref(false);
const catTabs = [{ key: 'settings', label: 'Settings' }, { key: 'usage', label: 'Usage' }, { key: 'concepts', label: 'Concepts (preview)', preview: true }];
const columns = [{ key: 'name', label: 'Name', sortable: true }, { key: 'email', label: 'E-mail', sortable: true }, { key: 'state', label: 'State' }];
const chips = [{ key: 'all', label: 'All', count: 60 }, { key: 'active', label: 'Active', count: 51 }, { key: 'locked', label: 'Locked', count: 9 }];
async function load(request: { page: number; pageSize: number; sort: string; desc: boolean; search: string; filter: string }) {
  let list = users.filter((u) => (request.filter === 'locked' ? u.state === 'Locked' : request.filter === 'active' ? u.state === 'Active' : true));
  if (request.search) list = list.filter((u) => `${u.name} ${u.email}`.toLowerCase().includes(request.search.toLowerCase()));
  if (request.sort === 'name' || request.sort === 'email') {
    const key = request.sort;
    list = [...list].sort((a, b) => a[key].localeCompare(b[key]) * (request.desc ? -1 : 1));
  }

  const start = (request.page - 1) * request.pageSize;
  return { ok: true as const, items: list.slice(start, start + request.pageSize), total: list.length };
}
</script>

<template>
  <AppShell>
    <main class="catalog" data-testid="design-catalog">
      <h1 tabindex="-1">Design catalog</h1>
      <p class="sub">Every shared component with fake data. Mockups and rules: docs/design. New patterns go in here first.</p>
      <div class="seg" role="group" aria-label="Theme" data-testid="theme-toggle">
        <button type="button" :class="{ on: theme === 'light' }" :aria-pressed="theme === 'light'" @click="setTheme('light')">Light</button>
        <button type="button" :class="{ on: theme === 'dark' }" :aria-pressed="theme === 'dark'" @click="setTheme('dark')">Dark</button>
      </div>

      <section data-testid="cat-shell">
        <h2>App shell <small>mockup 13 (sidebar) + 08 (util tab)</small></h2>
        <p class="sub">This page is framed by the live shell. The pieces on their own:</p>
        <div class="cat-row">
          <nav class="side cat-side" aria-label="Sidebar sample">
            <div class="side-in">
              <a class="nav on" href="#cat-shell"><span class="ic" aria-hidden="true">⌂</span><span class="lab">Home</span></a>
              <p class="sec">Me</p>
              <a class="nav" href="#cat-shell"><span class="ic" aria-hidden="true">👥</span><span class="lab">My groups</span></a>
              <a class="nav" href="#cat-shell"><span class="ic" aria-hidden="true">✦</span><span class="lab">New cases</span><span class="n">4</span></a>
              <a class="nav" href="#cat-shell"><span class="ic" aria-hidden="true">✎</span><span class="lab">Drafts</span><span class="n quiet">2</span></a>
              <p class="sec adm">Administration</p>
              <a class="nav adm on" href="#cat-shell"><span class="ic" aria-hidden="true">👤</span><span class="lab">Users</span></a>
              <a class="nav adm" href="#cat-shell"><span class="ic" aria-hidden="true">👥</span><span class="lab">Groups</span></a>
            </div>
          </nav>
          <div class="cat-util">
            <nav class="util-nav" aria-label="Util tab sample">
              <span class="util">🌐 EN</span><a class="util" href="#cat-shell">About</a><a class="util" href="#cat-shell">Help</a><button type="button" class="util utilbtn">Sign out</button>
            </nav>
          </div>
        </div>
      </section>

      <section data-testid="cat-window">
        <h2>WindowBlock and ActionToolbar <small>mockup 09, group page 01</small></h2>
        <h3>Member</h3>
        <WindowBlock title="Dermatopathology" browse-label="Groups" previous="/dev/design" up="/dev/design" next="/dev/design" up-hint="Home" hint="Between groups" :actions="memberActions">
          <p class="sub">12 cases, 3 new.</p>
        </WindowBlock>
        <h3>Moderator (amber: Settings, Members)</h3>
        <WindowBlock title="Dermatopathology" browse-label="Groups" :previous="null" up="/dev/design" next="/dev/design" up-hint="Home" hint="Between groups" :actions="moderatorActions">
          <p class="sub">12 cases, 3 new.</p>
        </WindowBlock>
        <h3>ActionToolbar alone</h3>
        <ActionToolbar :actions="moderatorActions" />
      </section>

      <section data-testid="cat-grid">
        <h2>AdminGrid <small>mockups 13, 14</small></h2>
        <p class="sub">Chips, search, sort and pager over 60 fake rows; no server.</p>
        <AdminGrid title="Users" :columns="columns" testid="catalog" :row-link="() => '/dev/design'" :load="load" :chips="chips" default-sort="name" :page-sizes="[10, 25]" />
      </section>

      <section data-testid="cat-anatomy">
        <h2>Admin anatomy <small>mockup 15 (all admin sections), 16 (questionnaire detail)</small></h2>
        <p class="sub">AdminCrumb (15.1), the list page's header card is AdminGrid above (15.2–3), AdminDetailTabs with AdminDetailHeader in its head slot (15.4), ActiveSwitch and the planned Delete (16), PreviewFrame (15.5).</p>
        <AdminCrumb :items="[{ label: 'Administration', to: '/dev/design' }, { label: 'Questionnaires', to: '/dev/design' }, { label: 'Lymph node case description' }]" />
        <AdminDetailTabs :tabs="catTabs" testid="cat-detail">
          <template #head>
            <AdminDetailHeader title="Lymph node case description" testid="cat-detail">
              <template #sub><code>lymphnode-cd</code> · version 4 · updated 28.10.2026 by Alex Example</template>
              <template #actions>
                <button type="button" class="abtn adm planned" disabled title="Planned">🗑 Delete</button>
                <ActiveSwitch v-model="catActive" on-label="Active" off-label="Inactive" testid="cat-switch" />
              </template>
            </AdminDetailHeader>
          </template>
          <template #tab-settings>
            <div class="tcard">
              <div class="tsec"><h3>Identity</h3><div class="tf"><label for="cat-name">Name</label><input id="cat-name" value="Lymph node case description"><div class="hint">Shown to senders in the case wizard.</div></div></div>
              <div class="foot"><button type="button" class="abtn">Cancel</button><button type="button" class="abtn primary">Save</button></div>
            </div>
          </template>
          <template #tab-usage><p class="sub">A tab card.</p></template>
          <template #tab-concepts>
            <PreviewFrame testid="cat-preview"><p>Parts whose API is not built yet: dashed, greyed, admins only.</p></PreviewFrame>
          </template>
        </AdminDetailTabs>
      </section>

      <section data-testid="cat-settings">
        <h2>SettingsPanel <small>mockup 12</small></h2>
        <div class="gcard cat-pad"><SettingsPanel :settings="settings" /></div>
        <h3>The "Never" refusal (read-only, with the reason)</h3>
        <div class="gcard cat-pad"><SettingsPanel :settings="refusedSettings" /></div>
      </section>

      <section data-testid="cat-members">
        <h2>MembershipGrid <small>mockup 14</small></h2>
        <p class="sub">One component, four views. The server decides what a row may be set to; a row with nothing allowed is read-only. Fake data, nothing is saved.</p>
        <h3>User &rsaquo; Groups (an Inherit row, a banned row, a read-only row, a consultant that is not available, a group banned in the community)</h3>
        <MembershipGrid view="userGroups" owner-id="u-grace" testid="cat-user-groups" :address="false" />
        <h3>Group &rsaquo; Members</h3>
        <MembershipGrid view="groupMembers" owner-id="g-fake" scope-name="iPath" testid="cat-group-members" :address="false" />
        <h3>User &rsaquo; Communities</h3>
        <MembershipGrid view="userCommunities" owner-id="u-grace" testid="cat-user-communities" :address="false" />
        <h3>Community &rsaquo; Members</h3>
        <MembershipGrid view="communityMembers" owner-id="c-fake" testid="cat-community-members" :address="false" />
      </section>

      <section data-testid="cat-loading">
        <h2>Loading state of tables and lists <small>R45: TableBusy, used by AdminGrid (and so the membership grid) and CaseList</small></h2>
        <p class="sub">
          One shared state. First load, no rows yet: a thin indeterminate line along the top edge of the container, calm placeholder rows of the final row height, a
          polite visually hidden "Loading" status and <code>aria-busy</code> on the container; never an empty state before the first answer. A reload keeps the rows and
          shows only the line. An error is an error, never "loading". No spinner; with reduced motion the line and the rows stand still.
        </p>
        <h3>Table, first load</h3>
        <div class="gcard busy-host" aria-busy="true" data-testid="cat-busy-first">
          <div class="tbar"><h2>Users</h2><span class="grow" /></div>
          <TableBusy loading skeleton :cells="3" testid="cat-busy-table" />
        </div>
        <h3>Table, reload (the rows stay, only the line)</h3>
        <div class="gcard busy-host" aria-busy="true" data-testid="cat-busy-reload">
          <div class="tbar"><h2>Users</h2><span class="cnt">60</span><span class="grow" /></div>
          <TableBusy loading testid="cat-busy-reload-line" />
          <table class="dt-table">
            <tbody>
              <tr class="dt-row"><td class="dt-td">Ada Lovelace</td><td class="dt-td">user1@example.org</td><td class="dt-td">Active</td></tr>
              <tr class="dt-row"><td class="dt-td">Grace Hopper</td><td class="dt-td">user2@example.org</td><td class="dt-td">Active</td></tr>
            </tbody>
          </table>
        </div>
        <h3>Case list, first load</h3>
        <div class="list rowlist busy-host" aria-busy="true" data-testid="cat-busy-list"><TableBusy loading skeleton variant="list" :rows="4" testid="cat-busy-list-inner" /></div>
      </section>

      <section data-testid="cat-savebar">
        <h2>StickySaveBar <small>R43, R46, R46b: the one Save / Cancel bar</small></h2>
        <p class="sub">
          Shown while a form has unsaved changes: flush at the bottom, the whole width of the content area (from the sidebar to the right window edge, the whole screen
          on a phone), over the page, with a top border and shadow; text on the left, Cancel and Save on the right; safe-area aware; a short slide-in (none with reduced
          motion). The page keeps room for it, so the last field is never hidden. Used by the settings pages, the profile, the questionnaire links, the system and email
          settings and the membership grid (with the number of pending changes). Inside a dialog it sticks to the bottom of the dialog.
        </p>
        <button type="button" class="abtn" data-testid="cat-savebar-toggle" @click="barDirty = true">Make a change</button>
        <StickySaveBar :dirty="barDirty" @save="barDirty = false" @cancel="barDirty = false" />
      </section>

      <section data-testid="cat-profile">
        <h2>ProfilePanel <small>mockup 13 (user page)</small></h2>
        <div class="gcard cat-pad"><ProfilePanel user-id="u-grace" /></div>
      </section>

      <section data-testid="cat-person">
        <h2>PersonCard <small>mockup 09</small></h2>
        <p class="sub">A name opens the card: <PersonName :person="{ userId: 'u-grace', userName: 'Grace Hopper' }" /></p>
      </section>

      <section data-testid="cat-badges">
        <h2>Badges and tints <small>mockups 01, 08, 13</small></h2>
        <p class="cat-badges">
          <span class="badge">Moderator</span>
          <span class="pill wait">Waiting</span><span class="pill ok">Member</span>
          <span class="state state-draft">Draft</span><span class="state state-published">Published</span>
          <span class="state state-unpublished">Unpublished</span><span class="state state-removed">Removed</span>
          <span class="side"><span class="n">4</span> <span class="n quiet">2</span></span>
        </p>
        <div class="note">Plain note.</div>
        <div class="note warn">Warning, amber tint.</div>
        <div class="note ok">Done.</div>
        <div class="note bad">Problem.</div>
        <p class="cat-swatches">
          <span v-for="name in ['bg', 'surface', 'surface-2', 'line', 'accent', 'accent-soft', 'warn', 'warn-soft', 'ok', 'bad', 'title-bg']" :key="name" class="sw" :style="{ background: `var(--${name})` }">{{ name }}</span>
        </p>
      </section>

      <section data-testid="cat-comment-thumbnail">
        <h2>CommentThumbnail <small>VIEW1: the small picture (longest side 60 px) at the right of a comment about an image or a slide; a click opens the image page (a slide with a view: zoomed to the area). The app shows the same picture in its case discussion and in the drawer under the open image (touch size 48 px); a comment still waiting in the outbox shows the crop it was written with, or the words "With the saved view" when it has none</small></h2>
        <div class="cat-row">
          <figure><CommentThumbnail :comment="{ id: 'c1', documentId: 'image-1' }" case-id="case-1" :document="sampleFile('Image')" /><figcaption class="sub">Image: its small thumbnail</figcaption></figure>
          <figure><CommentThumbnail :comment="{ id: 'c2', documentId: 'slide-1' }" case-id="case-1" :document="sampleFile('Wsi')" /><figcaption class="sub">Slide, no view: its small thumbnail</figcaption></figure>
          <figure><CommentThumbnail :comment="{ id: 'c3', documentId: 'slide-1', viewRegion: { ...sampleRegion, thumbnail: sampleCrop } }" case-id="case-1" :document="sampleFile('Wsi')" /><figcaption class="sub">Slide with a view: the crop sent with the comment</figcaption></figure>
          <figure><CommentThumbnail :comment="{ id: 'c4', documentId: 'slide-1', viewRegion: sampleRegion }" case-id="case-1" :document="sampleFile('Wsi')" /><figcaption class="sub">Slide with a view, no crop: small thumbnail and a frame</figcaption></figure>
        </div>
        <p class="sub">In a comment (the picture at the right of the text; under the text only when the list is very narrow):</p>
        <ol class="thread" data-testid="cat-comment-row">
          <li class="ann">
            <span class="av" aria-hidden="true">AB</span>
            <div class="ann-body">
              <div class="hd"><b>Ann Example</b><time>27 Nov 2026, 10:00</time></div>
              <p class="tx">Mitoses in this area of the slide. The text takes the space; the picture stays small and links to the image page.</p>
            </div>
            <CommentThumbnail :comment="{ id: 'c5', documentId: 'slide-1', viewRegion: { ...sampleRegion, thumbnail: sampleCrop } }" case-id="case-1" :document="sampleFile('Wsi')" author="Ann Example" when="27 Nov 2026, 10:00" />
          </li>
        </ol>
      </section>

      <section data-testid="cat-viewer-state">
        <h2>ViewerState <small>MOB7: the viewer's stage while the picture comes, and when it cannot be opened (image view and full screen; the old picture is gone before either shows)</small></h2>
        <div class="cat-row">
          <figure><div class="cat-stage"><ViewerState state="loading" /></div><figcaption class="sub">Loading: a calm ring (still under reduced motion), a hidden "Loading" status</figcaption></figure>
          <figure><div class="cat-stage"><ViewerState state="failed" /></div><figcaption class="sub">Failed: one plain sentence and Try again, no technical text</figcaption></figure>
        </div>
      </section>

      <section data-testid="cat-file-name">
        <h2>FileName <small>MOB7: a file name on one line in the gallery tiles and the strip: the stem shrinks to an ellipsis, the extension stays, the whole name is the title</small></h2>
        <div class="cat-row">
          <figure><div class="cat-name"><FileName name="B26-04711_A3_p120_20x_a_very_long_synthetic_file_name.jpg" /></div><figcaption class="sub">Long stem, short extension</figcaption></figure>
          <figure><div class="cat-name"><FileName name="A3_p120.png" /></div><figcaption class="sub">Short: whole</figcaption></figure>
          <figure><div class="cat-name"><FileName name="a_very_long_synthetic_name_without_any_extension_at_all" /></div><figcaption class="sub">No extension: the end is cut</figcaption></figure>
        </div>
      </section>

      <section data-testid="cat-pairing">
        <h2>PairingCard <small>MOB1, "My devices": QR for the phone, server, code, countdown</small></h2>
        <PairingCard :pairing="samplePairing" :seconds-left="272" />
        <p class="sub">Expired:</p>
        <PairingCard :pairing="samplePairing" :seconds-left="0" />
      </section>

      <section data-testid="cat-ai-line">
        <h2>WizardAiLine <small>AI1b, case wizard: the one line under the step header of every page (the case assist design note (project archive) section 1). A single row that ends in an ellipsis on a phone; the small line below says whether a local or a cloud AI read the case. Nothing blocks, no dialog</small></h2>
        <div class="cat-ai">
          <figure><WizardAiLine :line="{ kind: 'running' }" :source="null" /><figcaption class="sub">Running</figcaption></figure>
          <figure><WizardAiLine :line="{ kind: 'found', found: { site: true, form: true, answers: 4 } }" source="local" /><figcaption class="sub">Found, a local AI read the case</figcaption></figure>
          <figure><WizardAiLine :line="{ kind: 'found', found: { site: true, form: false, answers: 0 } }" source="cloud" /><figcaption class="sub">Found, a cloud AI read the case</figcaption></figure>
          <figure><WizardAiLine :line="{ kind: 'nothing' }" source="local" /><figcaption class="sub">Nothing to suggest</figcaption></figure>
          <figure><WizardAiLine :line="{ kind: 'leak' }" :source="null" /><figcaption class="sub">Skipped by the leak check</figcaption></figure>
          <figure><WizardAiLine :line="{ kind: 'failed', canRetry: true }" :source="null" /><figcaption class="sub">Failed: "Try again" once</figcaption></figure>
        </div>
      </section>
    </main>
  </AppShell>
</template>

<style scoped>
.catalog { padding: 24px 28px 60px; max-width: 1100px; }
.catalog section { margin-top: 32px; padding-top: 12px; border-top: 1px solid var(--line); }
.catalog h2 small { font-size: 12.5px; font-weight: 400; color: var(--text-3); margin-left: 8px; }
.cat-row { display: flex; gap: 24px; align-items: flex-start; flex-wrap: wrap; }
.cat-side { border: 1px solid var(--line); }
.cat-side :deep(.side-in) { position: static; max-height: none; }
.cat-util { position: relative; flex: 1; min-width: 320px; height: 70px; }
.cat-util .util-nav { margin-top: 0; margin-left: 0; }
.cat-pad { padding: 14px 18px; }
.cat-ai { display: flex; flex-direction: column; gap: 14px; max-width: 520px; }
.cat-ai figure { margin: 0; padding: 8px 12px; border: 1px solid var(--line); border-radius: var(--radius-md); }
.cat-badges { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
.cat-badges .pill { margin-left: 0; }
.cat-swatches { display: flex; flex-wrap: wrap; gap: 6px; }
.cat-stage { position: relative; width: 260px; height: 150px; background: #000; border-radius: var(--radius-md); color-scheme: dark; --text-2: #aaa; --text-3: #888; --surface: #161618; --line: #2a2a2e; --text: #ddd; }
.cat-name { width: 180px; padding: 6px 8px; border: 1px solid var(--line); border-radius: var(--radius-md); font-size: 12px; font-weight: 600; }
.sw { border: 1px solid var(--line); border-radius: var(--radius-md); padding: 8px 10px; font-size: 12px; color: var(--text); min-width: 90px; }
</style>
