<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { caseDisplayTitle } from '../content/caseSummary';
import { useRoute, useRouter, type RouteLocationRaw } from 'vue-router';
import BodySiteSelect from '../components/BodySiteSelect.vue';
import BodySiteQualifiers from '../components/BodySiteQualifiers.vue';
import { pruneQualifiers } from '../content/bodySiteQualifiers';
import CaseEditForm from '../components/CaseEditForm.vue';
import AutoGrowTextarea from '../components/AutoGrowTextarea.vue';
import CaseEditHead from '../components/CaseEditHead.vue';
import { editHeadFields, editHeadOf } from '../content/caseEdit';
import { editCase, editDocument, getBodySiteQualifiers, getCase, getCaseNeighbours, getCaseResponses, publishCase, recordCaseVisit, removeCaseImage, removeCaseResponse, saveCaseResponse, setCaseBodySite, unpublishCase } from '../api/content';
import type { BodySiteQualifier, BodySiteQualifierAxis, CaseComment, CaseDetails, CaseImage, CaseNeighbours, CaseResponseRow } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { resolveActions } from '../content/actions';
import { filePlace, listPage, type LevelMove } from '../content/browse';
import { caseActions, type CaseActionHandlers } from '../content/caseActions';
import { rememberedListQuery } from '../content/caseList';
import { backDestination, levelNav, moveTarget } from '../content/caseLevel';
import { legacyHtmlToText } from '../content/legacyText';
import { sameStored, writeAnswers } from '../questionnaires/editAnswers';
import { caseTypeForSave } from '../questionnaires/formChoice';
import { checkSiteChange } from '../questionnaires/siteChange';
import { stateKeys } from '../content/caseState';
import { breadcrumb, folderFromQuery, folderLevel, galleryTiles, storedFiles, type StoredFile } from '../content/documentTree';
import { focusViewHandler } from '../content/focusView';
import { canDownloadOriginal } from '../content/downloadOriginal';
import { loadOutcome } from '../content/loadOutcome';
import { hasViewer } from '../content/slideSource';
import { regionToOpen } from '../content/viewRegion';
import { slideShowSteps } from '../content/slideShow';
import { startRoom } from '../api/rooms';
import { casePageSize } from '../content/paging';
import { filesChanged, isStreamOpen, livePause } from '../content/liveUpdates';
import { useGroups } from '../content/useGroups';
import { useLevelKeys } from '../content/useLevelKeys';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { pageTitle } from '../session/pageTitle';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import CaseClinical from '../components/CaseClinical.vue';
import CaseDiscussion from '../components/CaseDiscussion.vue';
import CaseGallery from '../components/CaseGallery.vue';
import CaseTasks from '../components/CaseTasks.vue';
import { managesTasks } from '../content/caseTasks';
import CaseFileViewer from '../components/CaseFileViewer.vue';
import FocusView from '../components/FocusView.vue';
import ImageUploader from '../components/ImageUploader.vue';
import UploadLinkPanel from '../components/UploadLinkPanel.vue';
import PersonName from '../components/PersonName.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { setCardCase } from '../content/personCard';
import WindowBlock from '../components/WindowBlock.vue';
import NotFoundPage from './NotFoundPage.vue';

// The case page (UI P3): one window-style block on top (title line with ‹ ↑ ›, toolbar, compact metadata), then the
// description, the images section and the discussion. The images section has three levels on this one page: the gallery,
// a folder (?folder=) and an image (/cases/:id/images/:imageId, opened in place); ‹ ↑ › and the keys follow the level.
const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();
const { activeGroupId, refreshCounts } = useGroups();

const caseId = computed(() => String(route.params.caseId));
const imageId = computed(() => (typeof route.params.imageId === 'string' ? route.params.imageId : null));
const status = ref<'loading' | 'ready' | 'notFound' | 'error'>('loading');
const errorKey = ref('');
const details = ref<CaseDetails | null>(null);
const shownTitle = computed(() => (details.value ? caseDisplayTitle(details.value, t) : ''));
// W1: the answers of the case's form (empty for a case without one); only CaseFormText reads them.
const formRows = ref<CaseResponseRow[]>([]);
const neighbours = ref<CaseNeighbours | null>(null);
// false: the neighbours answered 404 (a draft, or an owner who left the group still reading their case): no Previous / Next.
const browsable = ref(true);
const block = ref<InstanceType<typeof WindowBlock> | null>(null);
const pageEl = ref<HTMLElement | null>(null);
let sequence = 0;

const place = computed(() => (imageId.value && details.value ? filePlace(details.value.documents, imageId.value) : null));
const openFile = computed<StoredFile | null>(() => place.value?.files[place.value.index] ?? null);
const commentsOpen = ref(false);
// VIEW1: ?view=<commentId> opens the image at the area that comment saved (regionToOpen: unknown, hidden or misplaced ids are ignored).
const viewRegion = computed(() => regionToOpen(details.value?.comments ?? [], folderFromQuery(route.query.view), openFile.value?.id ?? null));
const slideSteps = computed(() => slideShowSteps(details.value?.documents ?? []));
// ?show=1 on the focus address: the slide show over every viewable file of the case; without it the focus view stays on the open file's level.
const showing = computed(() => route.query.show === '1');
const focusSteps = computed(() => (showing.value
  ? slideSteps.value
  : (place.value?.files ?? []).filter((file) => hasViewer(file.file)).map((file) => ({ file, folder: null }))));
const focusFiles = computed(() => focusSteps.value.map((step) => step.file));
const focusIndex = computed(() => focusFiles.value.findIndex((file) => file.id === openFile.value?.id));
// The focus view (?focus=1 on the file's address, so Back closes it) is only for a file the viewer can show.
const focusOpen = computed(() => route.query.focus === '1' && focusIndex.value >= 0);
let focusPushed = false;
const folderId = computed(() => (imageId.value ? (place.value?.path.at(-1)?.id ?? null) : folderFromQuery(route.query.folder)));
const highlightId = computed(() => folderFromQuery(route.query.image));
const level = computed(() => folderLevel(details.value?.documents ?? [], folderId.value));
const tiles = computed(() => galleryTiles(level.value.nodes));
const crumbs = computed(() => breadcrumb(t('shell.gallery.allImages'), level.value.path));
const hasDocuments = computed(() => (details.value?.documents.length ?? 0) > 0);
const date = (iso: string) => formatDate(iso, locale.value as Locale);

const nav = computed(() => {
  const current = details.value;
  if (!current) return null;
  const files = place.value?.files ?? [];
  const at = place.value?.index ?? 0;
  const around = neighbours.value
    ? { previousId: neighbours.value.previousId, nextId: neighbours.value.nextId, listPage: listPage(neighbours.value.position, casePageSize) }
    : browsable.value ? { previousId: null, nextId: null, listPage: 1 } : null;
  return levelNav({
    caseId: current.id,
    groupId: current.groupId,
    folderId: level.value.known ? folderId.value : null,
    parentFolderId: level.value.path.at(-2)?.id ?? null,
    listQuery: rememberedListQuery(current.groupId),
    imageId: openFile.value ? imageId.value : null,
    caseNeighbours: around,
    imageNeighbours: { previousId: files[at - 1]?.id ?? null, nextId: files[at + 1]?.id ?? null },
  });
});

// Where Up leads, in words: the list's group, the parent folder, the folder (or the images) the image is in.
const upName = computed(() => {
  const current = details.value;
  if (!current || !nav.value) return '';
  if (nav.value.level === 'case') return current.groupName;
  const folders = level.value.path;
  const folder = nav.value.level === 'image' ? folders.at(-1) : folders.at(-2);
  return folder?.title ?? t('shell.gallery.allImages');
});
// The back button's name: where Up leads (UI P3.1, 11): the case, the images or the parent folder, the list.
const backKeys = { case: 'shell.back.case', images: 'shell.back.images', list: 'shell.back.list' } as const;
const backName = computed(() => {
  const to = backDestination(nav.value?.level ?? 'case', level.value.path.at(-2)?.title ?? null);
  return typeof to === 'object' ? to.folder : t(backKeys[to]);
});
const confirmUnpublish = ref(false);
// IMGDEL1: the "Delete image" button asks first (no undo window here).
const confirmDeleteImage = ref(false);
const hint = computed(() => (nav.value ? t(nav.value.hint.key, { to: upName.value }) : ''));
const fileLink = (target: StoredFile): RouteLocationRaw => `/cases/${caseId.value}/images/${target.id}`;
const focusLink = (target: StoredFile): RouteLocationRaw => ({ path: `/cases/${caseId.value}/images/${target.id}`, query: showing.value ? { focus: '1', show: '1' } : { focus: '1' } });

const stateFailureKey = ref('');
const editing = ref(false);
const adding = ref(false);
const editTitle = ref('');
const editAccessionNo = ref('');
const editSubtitle = ref('');
const editSubtitleError = ref('');
const editText = ref('');
const editBlind = ref(false);
const editSite = ref<string | null>(null);
const editQualifiers = ref<BodySiteQualifier[]>([]);
const editQualifierAxes = ref<BodySiteQualifierAxis[]>([]);
let qualifierRequest = 0;
async function loadEditQualifiers(code: string | null) {
  const mine = ++qualifierRequest;
  if (!details.value || !code) { editQualifierAxes.value = []; editQualifiers.value = []; return; }
  const result = await getBodySiteQualifiers(details.value.groupId, code, locale.value);
  if (mine !== qualifierRequest) return;
  const axes = result.ok ? result.data : [];
  editQualifierAxes.value = axes;
  editQualifiers.value = pruneQualifiers(editQualifiers.value, axes);
}
const editSiteError = ref('');
const editFailureKey = ref('');
// EDITQ1: said before the reason when the case fields were saved and the answers were not.
const editNoteKey = ref('');
const editTitleError = ref('');
const saving = ref(false);
const editHead = ref<InstanceType<typeof CaseEditHead> | null>(null);
const siteField = ref<InstanceType<typeof BodySiteSelect> | null>(null);
const answerForm = ref<InstanceType<typeof CaseEditForm> | null>(null);
const uploaderSection = ref<HTMLElement | null>(null);
const isLegacyText = computed(() => details.value?.descriptionFormat === 'LegacyHtml' && details.value.description !== null);
// C4b: the uploader edits the level on screen: the root, or the open folder (uploads and order go there).
const levelFiles = computed<CaseImage[]>(() => storedFiles(level.value.nodes).map((file) => file.file));
const levelFolders = computed(() => level.value.nodes.filter((node) => node.kind === 'Folder').map((node) => ({ id: node.id, title: node.title ?? '', itemCount: node.children.length })));
const levelFolderId = computed(() => level.value.path.at(-1)?.id ?? null);
const editingFile = ref(false);
const fileTitle = ref('');
const fileDescription = ref('');
const fileStain = ref('');
const fileFailureKey = ref('');
const savingFile = ref(false);
const fileTitleInput = ref<HTMLInputElement | null>(null);

async function startRoomHere() {
  if (!details.value) return;
  const result = await startRoom(details.value.id);
  if (result.ok) await router.push(`/rooms/${encodeURIComponent(result.data.roomId)}`);
}

// REVIEW2 (R12): the task dialog opens from the toolbar's Tasks button.
const tasksOpen = ref(false);

const handlers: CaseActionHandlers = {
  back: () => go('up'),
  comment: comment,
  edit: startEdit,
  editImage: startEditFile,
  deleteImage: () => { confirmDeleteImage.value = true; },
  addImages: openUploader,
  slideShow: startFullscreen,
  startRoom: () => void startRoomHere(),
  publish: () => void changeState('publish'),
  unpublish: () => { confirmUnpublish.value = true; },
  tasks: () => { tasksOpen.value = true; },
};
const downloadOriginal = computed(() => details.value !== null && canDownloadOriginal(details.value, session.me.value));
const actions = computed(() => (details.value ? resolveActions(caseActions, { details: details.value, handlers, fileOpen: openFile.value !== null, atCase: (nav.value?.level ?? 'case') === 'case', hasSlides: slideSteps.value.length > 0, fileViewable: openFile.value === null || hasViewer(openFile.value.file), busy: editing.value || adding.value, backName: backName.value, canStartRoom: details.value.state === 'Published', canTasks: managesTasks(details.value.tasks) }) : []));

function go(move: LevelMove) {
  const current = nav.value;
  if (!current || editing.value || adding.value || focusOpen.value) return;
  const target = moveTarget(current, move);
  if (!target) return;
  if (move !== 'up' && current.replace) void router.replace(target);
  else void router.push(target);
}

useLevelKeys({
  move: go,
  keys: {
    f: () => {
      const focusView = focusViewHandler.value;
      if (focusOpen.value || nav.value?.level !== 'image' || !focusView) return false;
      focusView();
    },
    c: () => {
      if (focusOpen.value || editing.value || adding.value || !details.value?.canComment) return false;
      void comment();
    },
    // Escape closes the comments over the image first, then goes up.
    Escape: () => {
      if (focusOpen.value || !commentsOpen.value || !openFile.value) return false;
      commentsOpen.value = false;
    },
  },
  swipeOn: pageEl,
});

// The focus view's hook (the ⛶ button and the key f): registered while a file the viewer can show is open.
function openFocus() {
  focusPushed = true;
  void router.push({ path: route.path, query: { ...route.query, focus: '1' } });
}

// Fullscreen: with a viewable file open it is the focus view on that file; otherwise the slide show from the first one.
function startFullscreen() {
  if (openFile.value !== null && hasViewer(openFile.value.file) && !focusOpen.value) openFocus();
  else startSlideShow();
}

function startSlideShow() {
  const first = slideSteps.value[0];
  if (!first) return;
  focusPushed = true;
  void router.push({ path: `/cases/${caseId.value}/images/${first.file.id}`, query: { focus: '1', show: '1' } });
}

function closeFocus() {
  if (focusPushed) {
    focusPushed = false;
    router.back();
    return;
  }

  const query = { ...route.query };
  delete query.focus;
  delete query.show;
  void router.replace({ path: route.path, query, hash: route.hash });
}

watch(() => openFile.value !== null && hasViewer(openFile.value.file) && !focusOpen.value, (available) => {
  focusViewHandler.value = available ? openFocus : null;
}, { immediate: true });

// Comment: with a file open the comments slide in over its image and the box takes the focus; else
// the case's box. A case whose composer is hidden (a blind opinion still to lock) brings the discussion into view instead.
async function comment() {
  if (openFile.value) commentsOpen.value = true;

  await nextTick();
  const box = pageEl.value?.querySelector<HTMLElement>(openFile.value ? '#iv-comment-text' : '#case-comment-text');
  const target = box ?? pageEl.value?.querySelector<HTMLElement>(openFile.value ? '#iv-discussion-heading' : '#case-discussion-heading');
  target?.scrollIntoView({ block: 'center' });
  target?.focus();
}

function closeDrawer() {
  commentsOpen.value = false;
  pageEl.value?.querySelector<HTMLElement>('[data-action="comment"]')?.focus();
}

async function startEditFile() {
  const file = openFile.value;
  if (!file) return;
  fileTitle.value = file.title === file.file.originalFileName ? '' : file.title;
  fileDescription.value = file.description ?? '';
  fileStain.value = file.stain ?? '';
  fileFailureKey.value = '';
  editingFile.value = true;
  await nextTick();
  fileTitleInput.value?.focus();
}

// IMGDEL1: removes the open file, then shows the next one of its level (the one before when it was the last), or the level itself when it was the only one; the case is read again.
async function deleteOpenImage() {
  confirmDeleteImage.value = false;
  const file = openFile.value;
  const current = place.value;
  if (!details.value || !file || !current) return;
  stateFailureKey.value = '';
  const result = await removeCaseImage(details.value.id, file.id);
  if (!result.ok && result.status !== 404) {
    stateFailureKey.value = errorMessageKey(result);
    return;
  }

  const other = current.files[current.index + 1] ?? current.files[current.index - 1];
  const target = other ? fileLink(other) : nav.value?.up;
  if (target) await router.replace(target);
  await load(true);
  block.value?.focusHeading();
}

async function saveFile() {
  const file = openFile.value;
  if (!details.value || !file) return;
  fileFailureKey.value = '';
  savingFile.value = true;
  const result = await editDocument(details.value.id, file.id, fileTitle.value.trim() || null, fileDescription.value.trim() || null, fileStain.value.trim() || null);
  savingFile.value = false;
  if (!result.ok) {
    fileFailureKey.value = errorMessageKey(result);
    return;
  }

  editingFile.value = false;
  await load(true);
}

// What the editor starts with: the case's own values (a legacy text as plain text).
function loadedEdit(d: CaseDetails) {
  return {
    ...editHeadOf(d),
    text: isLegacyText.value ? legacyHtmlToText(d.description ?? '') : (d.description ?? ''),
    blind: d.blindOpinions,
    site: d.bodySiteCode ?? null,
    qualifiers: d.bodySiteQualifiers ?? [],
  };
}

// The bar shows for as long as the editor is open; "Unsaved changes" only when one of the fields differs from the loaded values.
// The values are taken when the editor opens, so a background reload of the case does not turn them into "changes".
const editLoaded = ref<ReturnType<typeof loadedEdit> | null>(null);
const editDirty = computed(() => {
  const loaded = editLoaded.value;
  if (!loaded) return false;
  return editTitle.value !== loaded.title || editSubtitle.value !== loaded.subtitle || editAccessionNo.value !== loaded.accessionNo
    || editText.value !== loaded.text || editBlind.value !== loaded.blind || editSite.value !== loaded.site
    || JSON.stringify(editQualifiers.value) !== JSON.stringify(loaded.qualifiers) || (answerForm.value?.dirty ?? false);
});
const headDirty = computed(() => {
  const loaded = editLoaded.value;
  return loaded !== null && (editTitle.value !== loaded.title || editSubtitle.value !== loaded.subtitle || editAccessionNo.value !== loaded.accessionNo
    || editText.value !== loaded.text || editBlind.value !== loaded.blind);
});

watch([editSite, locale], () => { if (editing.value) void loadEditQualifiers(editSite.value); });

async function startEdit() {
  if (!details.value) return;
  const loaded = loadedEdit(details.value);
  editLoaded.value = loaded;
  editTitle.value = loaded.title;
  editSubtitle.value = loaded.subtitle;
  editAccessionNo.value = loaded.accessionNo;
  editText.value = loaded.text;
  editBlind.value = loaded.blind;
  editSite.value = loaded.site;
  editQualifiers.value = [...loaded.qualifiers];
  void loadEditQualifiers(editSite.value);
  editFailureKey.value = '';
  editNoteKey.value = '';
  editTitleError.value = '';
  editSubtitleError.value = '';
  editSiteError.value = '';
  editing.value = true;
  await nextTick();
  editHead.value?.focusTitle();
}

// The button of the conflict message: takes the case as it is now; the fields the user changed keep their text, the others show the current values.
async function reloadEdit() {
  const loaded = editLoaded.value;
  const result = await getCase(caseId.value);
  if (!result.ok || !loaded) {
    if (!result.ok) editFailureKey.value = errorMessageKey(result);
    return;
  }

  details.value = result.data;
  const now = loadedEdit(result.data);
  if (editTitle.value === loaded.title) editTitle.value = now.title;
  if (editSubtitle.value === loaded.subtitle) editSubtitle.value = now.subtitle;
  if (editAccessionNo.value === loaded.accessionNo) editAccessionNo.value = now.accessionNo;
  if (editText.value === loaded.text) editText.value = now.text;
  if (editBlind.value === loaded.blind) editBlind.value = now.blind;
  if (editSite.value === loaded.site) editSite.value = now.site;
  editLoaded.value = now;
  editFailureKey.value = '';
  editNoteKey.value = '';
  editSiteError.value = '';
  await answerForm.value?.reload();
}

async function cancelEdit() {
  editing.value = false;
  await nextTick();
  block.value?.focusHeading();
}

async function saveEdit() {
  if (!details.value) return;
  editFailureKey.value = '';
  editNoteKey.value = '';
  editTitleError.value = '';
  editSubtitleError.value = '';
  editSiteError.value = '';
  if (!editTitle.value.trim() && details.value.state !== 'Draft') {
    editTitleError.value = 'common.field.required';
    editHead.value?.focusTitle();
    return;
  }

  const codeChanged = editLoaded.value !== null && editSite.value !== editLoaded.value.site;
  if (codeChanged || editLoaded.value === null) await loadEditQualifiers(editSite.value);
  const qualifiersChanged = editLoaded.value !== null && JSON.stringify(editQualifiers.value) !== JSON.stringify(editLoaded.value.qualifiers);
  const siteChanged = codeChanged || qualifiersChanged;
  // EDITQ1: the questionnaire's answers that changed (forms of a new site are known first); they are written after the case fields and the body site.
  if (codeChanged) await answerForm.value?.settled();
  const plan = answerForm.value?.plan() ?? { writes: [], typeAnswers: null, dropped: [] };
  if (plan.dropped.length > 0) {
    // Answers typed in a questionnaire that the new body site does not offer: nothing is written until the person has seen that.
    editFailureKey.value = 'shell.caseEdit.answersDropped';
    return;
  }

  const typeChanged = caseTypeForSave(plan.typeAnswers, details.value.caseType) !== details.value.caseType;
  let leaving: string[] | null = null;
  if (codeChanged) {
    saving.value = true;
    const check = await checkSiteChange(details.value, editSite.value);
    saving.value = false;
    if ('refusal' in check) {
      editSiteError.value = check.refusal;
      siteField.value?.focus();
      return;
    }

    // A form that gets answers now stays, although its stored response is empty and the new site does not offer it.
    const answered = new Set(plan.writes.filter((w) => w.kind === 'save').map((w) => w.questionnaireId));
    leaving = check.leaving?.filter((id) => !answered.has(id)) ?? null;
  }

  saving.value = true;
  const id = details.value.id;
  const send = (d: CaseDetails) => editCase(id, d.version, {
    ...editHeadFields({ title: editTitle.value, subtitle: editSubtitle.value, accessionNo: editAccessionNo.value }),
    caseType: caseTypeForSave(plan.typeAnswers, d.caseType),
    description: editText.value.trim() ? editText.value : null,
    blindOpinions: d.can.changeBlindOpinions ? editBlind.value : null,
  });
  // A save that only changes the body site writes nothing of the other fields.
  let version = details.value.version;
  if (headDirty.value || typeChanged || (!siteChanged && plan.writes.length === 0)) {
    let result = await send(details.value);
    // WIZFIX1: an upload (here or in another tab) counts the version up without changing the fields. On a conflict the case is asked for once; when its
    // fields are still what the editor opened with, the save is repeated on the new version. Otherwise somebody else changed it: the conflict is shown
    // (the held version stays, so a second Save shows it again) and only "Reload the case" takes the new version.
    if (!result.ok && result.code === 'Case.VersionConflict') {
      const now = await getCase(id);
      if (now.ok && JSON.stringify(loadedEdit(now.data)) === JSON.stringify(editLoaded.value)) result = await send(now.data);
    }

    if (!result.ok) {
      saving.value = false;
      if (result.code === 'Case.VersionConflict') {
        editFailureKey.value = 'shell.wizard.conflict';
      } else if (result.code === 'Case.SubtitleLength' || result.code === 'Case.SubtitleLineBreak') {
        editSubtitleError.value = `error.${result.code}`;
        editHead.value?.focusSubtitle();
      } else {
        editFailureKey.value = errorMessageKey(result);
      }
      return;
    }

    version = result.data.version;
  }

  if (siteChanged) {
    // The fields are saved: the editor continues from the case as it is now, so a failure below does not make the next Save look like a conflict.
    const fresh = await getCase(id);
    if (fresh.ok) {
      details.value = fresh.data;
      editLoaded.value = { ...loadedEdit(fresh.data) };
      version = fresh.data.version;
    }

    // A repeat after a conflict is made only while nobody else changed the body site.
    let result = await setCaseBodySite(id, version, editSite.value, editSite.value ? editQualifiers.value : []);
    if (!result.ok && result.code === 'Case.VersionConflict') {
      const now = await getCase(id);
      if (now.ok && (now.data.bodySiteCode ?? null) === (editLoaded.value?.site ?? null)) result = await setCaseBodySite(id, now.data.version, editSite.value, editSite.value ? editQualifiers.value : []);
    }

    if (!result.ok) {
      saving.value = false;
      editFailureKey.value = result.code === 'Case.VersionConflict' ? 'shell.wizard.conflict' : errorMessageKey(result);
      return;
    }

    // An empty response of a questionnaire the new site does not offer goes with the change, as the wizard drops it when the page is left. A removal is NEVER
    // repeated on a conflict: the conflict may be somebody's answers landing in that very response, and a repeat would delete them. A response left behind is empty
    // and harmless, so the first refusal ends the clean-up quietly.
    version = result.data.version;
    for (const questionnaireId of leaving ?? []) {
      const removed = await removeCaseResponse(id, questionnaireId, version);
      if (!removed.ok) {
        if (removed.code !== 'Case.VersionConflict') {
          saving.value = false;
          editFailureKey.value = errorMessageKey(removed);
          return;
        }

        break;
      }

      version = removed.data.version;
    }
  }

  // Something was written above when the version moved on (the case fields, the body site): then a failure below says so.
  const fieldsWritten = version !== details.value.version;
  if (plan.writes.length > 0 && !(await saveAnswers(id, version, plan.writes, fieldsWritten))) {
    saving.value = false;
    return;
  }

  saving.value = false;
  editing.value = false;
  await load(true);
  block.value?.focusHeading();
}

// EDITQ1: the answers go last, in order, each on the version the one before answered, starting from the version this save holds: the case is NOT read to get
// a newer one, so a change somebody else made since the editor opened still meets the conflict (never a silent overwrite of their answers). A conflict is repeated
// once only when nothing but files changed since (the case fields and the stored answers are still the editor's, `sameStored`); otherwise the conflict message
// shows, with its Reload button, and what was typed stays. After the case fields or the body site were written, the editor takes over what this save wrote, but
// only when the case is at exactly the version that write returned. Returns whether everything was written.
async function saveAnswers(id: string, held: number, writes: Parameters<typeof writeAnswers>[0], fieldsWritten: boolean): Promise<boolean> {
  if (fieldsWritten) {
    const fresh = await getCase(id);
    if (fresh.ok && fresh.data.version === held) {
      details.value = fresh.data;
      editLoaded.value = { ...loadedEdit(fresh.data) };
    }
  }

  const outcome = await writeAnswers(writes, held, {
    save: (questionnaireId, at, versionId, response) => saveCaseResponse(id, questionnaireId, at, versionId, response),
    remove: (questionnaireId, at) => removeCaseResponse(id, questionnaireId, at),
    retryVersion: async (written) => {
      const now = await getCase(id);
      if (!now.ok || JSON.stringify(loadedEdit(now.data)) !== JSON.stringify(editLoaded.value)) return null;
      const rows = await getCaseResponses(id);
      return rows.ok && sameStored(rows.data, answerForm.value?.storedKnown() ?? {}, written) ? now.data.version : null;
    },
  });
  if (outcome.done.length > 0) {
    await answerForm.value?.written(outcome.done);
    const rows = await getCaseResponses(id);
    if (rows.ok) formRows.value = rows.data;
  }

  if (!outcome.ok) {
    // What this save wrote counted the version up: the next Save goes on from there, so a conflict is still a conflict (never a silent overwrite).
    if (details.value) details.value = { ...details.value, version: outcome.version };
    editFailureKey.value = outcome.failure.code === 'Case.VersionConflict' ? 'shell.wizard.conflict' : errorMessageKey(outcome.failure);
    if (fieldsWritten || outcome.done.length > 0) editNoteKey.value = 'shell.caseEdit.answersNotSaved';
    return false;
  }

  return true;
}

// D1: whoever may edit publishes and unpublishes at any time (CaseDetails.can); the version guards against a change in between.
async function changeState(to: 'publish' | 'unpublish') {
  if (!details.value) return;
  stateFailureKey.value = '';
  const result = to === 'publish' ? await publishCase(details.value.id, details.value.version) : await unpublishCase(details.value.id);
  if (!result.ok) {
    stateFailureKey.value = errorMessageKey(result);
  }

  await load(true);
  block.value?.focusHeading();
}

async function openUploader() {
  adding.value = true;
  await nextTick();
  uploaderSection.value?.querySelector<HTMLElement>('h2')?.focus();
}

async function closeUploader() {
  adding.value = false;
  await load(true);
  block.value?.focusHeading();
}

async function loadFormRows(id: string, mine: number) {
  const rows = await getCaseResponses(id);
  if (mine === sequence) formRows.value = rows.ok ? rows.data : [];
}

// moveFocus false: a read the server started (a live event) never moves the reader's focus or scrolls.
async function load(quiet = false, moveFocus = true) {
  const mine = ++sequence;
  if (!quiet) {
    status.value = 'loading';
    editing.value = false;
    adding.value = false;
  }

  const result = await getCase(caseId.value);
  if (mine !== sequence) return;

  if (!result.ok) {
    const outcome = loadOutcome(result);
    if (outcome.kind === 'signedOut') {
      await session.refresh();
      await router.replace('/login');
    } else if (outcome.kind === 'notFound') {
      status.value = 'notFound';
      pageTitle.value = { key: 'common.notFound.title' };
    } else {
      errorKey.value = outcome.messageKey;
      status.value = 'error';
    }
    return;
  }

  details.value = result.data;
  activeGroupId.value = result.data.groupId;
  void loadFormRows(result.data.id, mine);
  setTitle();
  status.value = 'ready';
  if (moveFocus && (document.activeElement === null || document.activeElement === document.body)) {
    await nextTick();
    if (!highlightId.value) block.value?.focusHeading();
  }

  // My drafts links here with ?edit=1: the case opens in its edit form (the address is cleaned, so Back and a reload do not open it again).
  if (!quiet && route.query.edit === '1') {
    const query = { ...route.query };
    delete query.edit;
    void router.replace({ path: route.path, query, hash: route.hash });
    if (result.data.can.edit && !imageId.value) await startEdit();
  }

  if (!quiet) {
    // Opening the case is the visit that clears its "new" marks; the sidebar's numbers follow.
    if (result.data.state !== 'Draft') void recordCaseVisit(result.data.id).then(() => { if (!isStreamOpen()) void refreshCounts(); });
    // Without an answer the case page still works: no Previous / Next, Up to the list's first page.
    neighbours.value = null;
    browsable.value = true;
    const around = await getCaseNeighbours(result.data.groupId, result.data.id);
    if (mine !== sequence) return;
    if (around.ok) neighbours.value = around.data;
    else browsable.value = false;
  }
}

function setTitle() {
  if (!details.value) return;
  const name = shownTitle.value;
  pageTitle.value = { text: openFile.value ? `${openFile.value.title} · ${name}` : name };
}

// Blind opinions: what the caller sees depends on their own opinion, so the case is read again.
async function addComment(comment: CaseComment) {
  const current = details.value;
  if (!current) return;
  if (!current.blindOpinions && !comment.form) {
    current.comments.push(comment);
    current.commentCount++;
    return;
  }

  const result = await getCase(current.id);
  if (result.ok && details.value?.id === result.data.id) {
    details.value = result.data;
  } else {
    current.comments.push(comment);
  }
}

watch(caseId, () => load(), { immediate: true });
// UPLOAD2: files were stored in or removed from this case (an upload link, another session, another person): read the case again, quietly and without moving the focus. A burst (a slide's chunks, several files) is one read.
// While the edit form is open the read waits: it would replace the version the form saves against (WIZFIX1's conflict check), so a save after someone else's change would overwrite it unseen. It runs when the form closes.
let filesTimer: ReturnType<typeof setTimeout> | null = null;
let filesWaiting = false;
function refreshFiles() {
  if (editing.value) {
    filesWaiting = true;
    return;
  }

  filesWaiting = false;
  void load(true, false);
}
watch(filesChanged, (change) => {
  if (!change || change.caseId !== caseId.value || status.value !== 'ready') return;
  if (filesTimer !== null) clearTimeout(filesTimer);
  filesTimer = setTimeout(() => {
    filesTimer = null;
    refreshFiles();
  }, livePause);
});
watch(editing, (open) => {
  if (!open && filesWaiting && status.value === 'ready') refreshFiles();
});
onBeforeUnmount(() => {
  if (filesTimer !== null) clearTimeout(filesTimer);
});
watch([status, openFile], () => {
  if (status.value === 'ready') setTitle();
});
watch(imageId, () => {
  editingFile.value = false;
});
// An unknown folder (a stale link, or one from another case) falls back to the case's root; so does an image that is not
// in this case.
watch([status, folderId, imageId, place], () => {
  if (status.value !== 'ready' || details.value?.id !== caseId.value) return;
  if (imageId.value && !place.value) {
    void router.replace(`/cases/${caseId.value}`);
  } else if (!imageId.value && folderId.value && !level.value.known) {
    const query = { ...route.query };
    delete query.folder;
    void router.replace({ path: route.path, query, hash: route.hash });
  }
});
// N1a: a person card opened on this page offers "About this case" (never for a draft, which is the sender's own).
watch(details, (shown) => setCardCase(shown && shown.state !== 'Draft' ? shown.id : null), { immediate: true });
onBeforeUnmount(() => {
  sequence++;
  setCardCase(null);
  activeGroupId.value = null;
  focusViewHandler.value = null;
});
</script>

<template>
  <NotFoundPage v-if="status === 'notFound'" />
  <AppShell v-else>
    <main ref="pageEl" class="casepage">
      <p v-if="status === 'loading'" class="sub page-wide" aria-busy="true">{{ t('common.loading') }}</p>
      <div v-else-if="status === 'error'" class="page-wide">
        <h1 tabindex="-1">{{ t('shell.case.pageTitle') }}</h1>
        <div class="note bad" role="alert">{{ t(errorKey) }}</div>
        <button type="button" class="sbtn" @click="load()">{{ t('shell.retry') }}</button>
      </div>
      <template v-else-if="details && nav">
        <ConfirmDialog
          v-if="confirmUnpublish" :title="t('shell.caseActions.unpublish')" :message="t('shell.caseActions.unpublishConfirm')"
          :confirm-label="t('shell.caseActions.unpublish')" @cancel="confirmUnpublish = false"
          @confirm="confirmUnpublish = false; changeState('unpublish')"
        />
        <ConfirmDialog
          v-if="confirmDeleteImage && openFile" :title="t('shell.caseActions.deleteImage')" :message="t('shell.caseActions.deleteImageConfirm')"
          :confirm-label="t('shell.caseActions.deleteImage')" @cancel="confirmDeleteImage = false" @confirm="deleteOpenImage"
        />
        <div class="case-col winwrap">
          <WindowBlock
            ref="block" :title="shownTitle" :browse-label="t(nav.level === 'case' ? 'shell.browse.cases' : 'shell.browse.images')"
            :previous="nav.previous" :up="nav.up" :next="nav.next" :up-hint="upName" :hint="hint" :steps="nav.steps" :replace="nav.replace"
            :actions="actions" :kicker="details.groupName" data-testid="case-header"
          >
            <p v-if="details.subtitle" class="subtitle" data-testid="case-subtitle">{{ details.subtitle }}</p>
            <dl class="bmeta" data-testid="case-admin">
              <div>
                <dt>{{ t('shell.case.sender') }}</dt>
                <dd>
                  <PersonName :person="details.owner" /><template v-if="details.owner.city">, {{ details.owner.city }}</template>
                </dd>
              </div>
              <div><dt>{{ t('shell.case.date') }}</dt><dd><time :datetime="details.enteredOn">{{ date(details.enteredOn) }}</time></dd></div>
              <div class="metagroup"><dt>{{ t('shell.case.group') }}</dt><dd>{{ details.groupName }}</dd></div>
              <div v-if="details.accessionNo"><dt>{{ t('shell.case.accessionNo') }}</dt><dd>{{ details.accessionNo }}</dd></div>
              <div v-if="details.legacyType"><dt>{{ t('shell.case.legacyType') }}</dt><dd>{{ details.legacyType }}</dd></div>
              <div v-if="details.state !== 'Published'">
                <dt>{{ t('shell.case.status') }}</dt>
                <dd>
                  <span class="state" :class="`state-${details.state.toLowerCase()}`">{{ t(stateKeys[details.state]) }}</span>
                  <span v-if="details.removalReason" class="reason"> {{ t('shell.case.removalReason', { reason: details.removalReason }) }}</span>
                </dd>
              </div>
            </dl>
          </WindowBlock>
          <!-- REVIEW2: the assignee's slim banner sits right under the header; the task dialog opens from the toolbar. -->
          <CaseTasks v-if="details.tasks" v-model:open="tasksOpen" :tasks="details.tasks" :case-id="details.id" :group-id="details.groupId" :owner-id="details.owner.userId" @changed="load(true)" />
        </div>

        <div class="case-col casebody">
          <div v-if="stateFailureKey" class="note bad" role="alert" data-testid="state-failure">{{ t(stateFailureKey) }}</div>
          <p v-if="details.state === 'Draft' && details.can.edit && !editing" class="sub draftlink"><RouterLink class="link" :to="`/cases/${details.id}/wizard`" data-testid="draft-continue-wizard">{{ t('shell.caseEdit.continueWizard') }}</RouterLink></p>
          <section v-if="adding" ref="uploaderSection" class="block sheet" aria-labelledby="add-images-heading" data-testid="add-images">
            <ImageUploader :key="levelFolderId ?? 'root'" :case-id="details.id" :images="levelFiles" :folders="levelFolders" :folder-id="levelFolderId" title-line heading-id="add-images-heading" @stale="load(true)" @done="closeUploader" />
            <UploadLinkPanel :case-id="details.id" :enabled="details.can.addSlides ?? false" />
          </section>
          <section v-if="editing" class="block sheet" aria-labelledby="edit-heading" data-testid="case-edit">
            <h2 id="edit-heading" class="sec-h">{{ t('shell.caseActions.edit') }}</h2>
            <p v-if="details.state === 'Draft'" class="sub"><RouterLink class="link" :to="`/cases/${details.id}/wizard`" data-testid="edit-continue-wizard">{{ t('shell.caseEdit.continueWizard') }}</RouterLink></p>
            <form @submit.prevent="saveEdit">
              <CaseEditHead ref="editHead" v-model:title="editTitle" v-model:subtitle="editSubtitle" v-model:accession-no="editAccessionNo" :title-error-key="editTitleError" :subtitle-error-key="editSubtitleError" :show-subtitle="details.showSubtitle !== false">
                <BodySiteSelect ref="siteField" v-model="editSite" :value-set="details.valueSets?.effectiveTopography" :error-key="editSiteError" :read-only="!details.can.edit" />
              </CaseEditHead>
              <BodySiteQualifiers v-model="editQualifiers" :axes="editQualifierAxes" />
              <div class="field">
                <label class="lbl" for="edit-text">{{ t('shell.wizard.text') }}</label>
                <p v-if="isLegacyText" id="edit-text-note" class="note warn">{{ t('shell.caseActions.legacyText') }}</p>
                <AutoGrowTextarea id="edit-text" v-model="editText" class="inp" :aria-describedby="isLegacyText ? 'edit-text-note' : undefined" />
              </div>
              <div v-if="details.can.changeBlindOpinions" class="field blindopt">
                <label class="row start">
                  <input
                    v-model="editBlind" type="checkbox" data-testid="edit-blind" aria-describedby="edit-blind-hint"
                    :disabled="details.groupBlindOpinions === 'Never' && !editBlind"
                  >
                  <span>{{ t('shell.wizard.blindOpinions') }}</span>
                </label>
                <small id="edit-blind-hint" class="hintline">{{ t('shell.wizard.blindOpinionsHint') }}</small>
              </div>
              <CaseEditForm ref="answerForm" :case-id="details.id" :group-id="details.groupId" :site="editSite" :read-only="!details.can.edit" :busy="saving" />
              <StickySaveBar
                always :dirty="editDirty" :saving="saving" :message="editFailureKey ? [editNoteKey && t(editNoteKey), t(editFailureKey)].filter(Boolean).join(' ') : ''" :failed="editFailureKey !== ''"
                save-testid="case-edit-save" cancel-testid="case-edit-cancel" message-testid="case-edit-message" @save="saveEdit" @cancel="cancelEdit"
              >
                <template v-if="editFailureKey === 'shell.wizard.conflict'" #action>
                  <button type="button" class="abtn" data-testid="case-edit-reload" @click="reloadEdit">{{ t('shell.wizard.reloadCase') }}</button>
                </template>
              </StickySaveBar>
            </form>
          </section>
          <CaseClinical
            v-else class="block" :details="details" :form-rows="formRows" heading-id="clinical-heading" :collapsed="openFile !== null"
          />
          <CaseGallery
            v-if="hasDocuments && !(adding && !openFile)" :case-id="details.id" :tiles="tiles" :folders="level.nodes" :crumbs="crumbs"
            :description="level.path.at(-1)?.description ?? null" :highlight-id="highlightId" :open-file="openFile"
          >
            <template v-if="openFile && place" #viewer>
              <CaseFileViewer
                :files="place.files" :index="place.index" :previous="nav.previous" :next="nav.next" :file-link="fileLink"
                :comments-open="commentsOpen" :paused="focusOpen" :accession-no="details.accessionNo" :can-download-original="downloadOriginal" :region="viewRegion"
              >
                <template #comments="{ view }">
                  <CaseDiscussion
                    id-prefix="iv" data-testid="image-comments" closable
                    :case-id="details.id" :comments="details.comments" :comment-count="details.commentCount"
                    :comments-hidden="details.commentsHidden" :images="details.images" :can-comment="details.canComment"
                    :blind-opinions="details.blindOpinions" :hidden-opinion-count="details.hiddenOpinionCount"
                    :can-reveal-opinions="details.canRevealOpinions" :group-id="details.groupId" :writable-types="details.writableCommentTypes" :morphology="details.commentMorphology" :morphology-value-set="details.valueSets?.effectiveMorphology" :comment-forms="details.commentForms"
                    :document-id="openFile.id" :documents="details.documents" :current-view="view" @posted="addComment" @changed="load(true)" @close="closeDrawer"
                  />
                </template>
                <template v-if="editingFile" #edit>
                  <form class="fedit" data-testid="file-edit" @submit.prevent="saveFile">
                    <h3 class="sec-h">{{ t('shell.caseActions.editImage') }}</h3>
                    <div v-if="fileFailureKey" class="note bad" role="alert">{{ t(fileFailureKey) }}</div>
                    <div class="field">
                      <label class="lbl" for="file-title">{{ t('shell.wizard.title') }}</label>
                      <input id="file-title" ref="fileTitleInput" v-model="fileTitle" class="inp" maxlength="200" :placeholder="openFile.file.originalFileName">
                    </div>
                    <div class="field">
                      <label class="lbl" for="file-stain">{{ t('shell.imageView.stain') }}</label>
                      <input id="file-stain" v-model="fileStain" class="inp" maxlength="100" data-testid="file-stain">
                    </div>
                    <div class="field">
                      <label class="lbl" for="file-description">{{ t('shell.imageView.description') }}</label>
                      <textarea id="file-description" v-model="fileDescription" class="inp" rows="3" maxlength="10000" />
                    </div>
                    <div class="row start">
                      <button type="submit" class="sbtn pri" :disabled="savingFile">{{ t('shell.caseActions.save') }}</button>
                      <button type="button" class="sbtn" @click="editingFile = false">{{ t('shell.caseActions.cancel') }}</button>
                    </div>
                  </form>
                </template>
              </CaseFileViewer>
            </template>
          </CaseGallery>
          <FocusView
            v-if="focusOpen && openFile && place" :title="shownTitle" :files="focusFiles" :index="focusIndex" :file-link="focusLink" :folders="showing ? focusSteps.map((step) => step.folder) : undefined"
            :comment-count="details.comments.filter((c) => c.documentId === openFile?.id).length" :region="viewRegion" @close="closeFocus"
          >
            <template #comments="{ close, view }">
              <CaseDiscussion
                id-prefix="fv" data-testid="focus-comments" closable
                :case-id="details.id" :comments="details.comments" :comment-count="details.commentCount"
                :comments-hidden="details.commentsHidden" :images="details.images" :can-comment="details.canComment"
                :blind-opinions="details.blindOpinions" :hidden-opinion-count="details.hiddenOpinionCount"
                :can-reveal-opinions="details.canRevealOpinions" :group-id="details.groupId" :writable-types="details.writableCommentTypes" :morphology="details.commentMorphology" :morphology-value-set="details.valueSets?.effectiveMorphology" :comment-forms="details.commentForms"
                :document-id="openFile.id" :documents="details.documents" :current-view="view" @posted="addComment" @changed="load(true)" @close="close"
              />
            </template>
          </FocusView>
          <CaseDiscussion
            class="block" :data-testid="openFile ? 'other-comments' : 'discussion'" :others-of="openFile?.id ?? null"
            :case-id="details.id" :comments="details.comments" :comment-count="details.commentCount"
            :comments-hidden="details.commentsHidden" :images="details.images" :can-comment="details.canComment"
            :blind-opinions="details.blindOpinions" :hidden-opinion-count="details.hiddenOpinionCount"
            :can-reveal-opinions="details.canRevealOpinions" :group-id="details.groupId" :writable-types="details.writableCommentTypes" :morphology="details.commentMorphology" :morphology-value-set="details.valueSets?.effectiveMorphology" :comment-forms="details.commentForms"
            :documents="details.documents" @posted="addComment" @changed="load(true)"
          />
        </div>
      </template>
    </main>
  </AppShell>
</template>
