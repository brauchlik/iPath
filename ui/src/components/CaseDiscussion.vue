<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { deleteComment, editComment, getCommentForms, lockComment, postComment, revealHiddenOpinions } from '../api/content';
import type { CaseComment, CaseImage, CommentFormVersion, CommentType, DocumentNode, MatchedForm, ViewRegion } from '../api/types';
import { storedFilesDeep } from '../content/documentTree';
import type { ViewCapture } from '../content/viewRegion';
import { errorMessageKey } from '../account/errorMessages';
import { draftKey, draftSavedAt, getDraft, setDraft } from '../content/commentDrafts';
import { commentTypeKeys, defaultType, labelledType, morphologyOn, offeredTypes, showsTypeSelect } from '../content/commentTypes';
import { newId } from '../content/newId';
import { commentFormRows } from '../content/commentForms';
import { ensureTitles, labelOf } from '../content/valueSets';
import MorphologyPicker from '../questionnaires/MorphologyPicker.vue';
import { hasAnswers, sanitizeResponse } from '../questionnaires/sanitizeResponse';
import type { FhirQuestionnaire } from '../questionnaires/fhir';
import CaseFormText from './CaseFormText.vue';
import CommentThumbnail from './CommentThumbnail.vue';
import LhcForm from './LhcForm.vue';
import { hiddenHintKey } from '../content/opinions';
import { initials } from '../content/initials';
import { ipathUserKey, shownUserName } from '../content/personCard';
import { formatDateTime, formatTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import LinkedText from './LinkedText.vue';
import PersonName from './PersonName.vue';
import NoticeBox from './NoticeBox.vue';
import Icon from './Icon.vue';

const maxLength = 10_000;

// Blind opinions (D1, api-for-ui.md §7.10): comments holds what the caller sees; their own unlocked opinion is shown
// with "Lock my opinion", and a hint counts the others' locked opinions still hidden. A moderator or admin may show
// them for this view ("Show hidden opinions"; the server records it). Edit appears on a comment the caller may edit
// (the author within the grace time, moderators and admins after it). documentId (the image view's "This image"): only
// the comments on that document, and the box posts with it; idPrefix keeps the element ids apart.
const props = withDefaults(
  defineProps<{
    caseId: string;
    comments: readonly CaseComment[];
    commentCount: number;
    commentsHidden: boolean;
    images: readonly CaseImage[];
    canComment: boolean;
    blindOpinions?: boolean;
    hiddenOpinionCount?: number;
    canRevealOpinions?: boolean;
    documentId?: string | null;
    idPrefix?: string;
    // The case's group: the person card shows the author's role there.
    groupId?: string | null;
    // The comment drawer over an image: Cancel and a sent comment close it (emit close); on the page they fold the box to one line.
    closable?: boolean;
    // K1a: the case-level types the caller may write and that are on (the select offers them; none or one: no select). On an image
    // the box writes a Note and offers no choice.
    writableTypes?: readonly CommentType[];
    // K1c: the writable types whose morphology field is on, and the morphology value set that counts for the group; the box and the edit
    // offer the picker for those types.
    morphology?: readonly CommentType[];
    morphologyValueSet?: string | null;
    // K1b: the forms of the answers the comments carry (CaseDetails.commentForms); the box offers the calculated form of the chosen type.
    commentForms?: readonly CommentFormVersion[];
    // The app (a device token may only read and write a plain new comment): no comment forms are asked for, and no edit, lock, remove or reveal.
    phone?: boolean;
    // Where a new comment is sent (the app puts its data layer here); the web UI posts to the API directly.
    post?: typeof postComment;
    // VIEW1: the case's document tree, so a comment on an image or a slide shows its thumbnail (none given: no thumbnails).
    documents?: readonly DocumentNode[];
    // VIEW1: given only while a slide (Wsi) is open in the viewer: reads the area on screen and its picture when the comment is sent. With it
    // the box offers "Save view with comment" (ticked); without it the comment is plain text.
    currentView?: (() => ViewCapture | null) | null;
    // VIEW1-POLISH: the page under an open image lists every comment that is NOT about this file (case and other images, date order), as a
    // read-only list: no box, no edit, lock or remove, and nothing at all when there are none. The drawer over the image lists only its own.
    othersOf?: string | null;
  }>(),
  { blindOpinions: false, hiddenOpinionCount: 0, canRevealOpinions: false, documentId: null, idPrefix: 'case', groupId: null, closable: false, writableTypes: undefined, morphology: undefined, morphologyValueSet: null, commentForms: undefined, phone: false, post: undefined, documents: () => [], currentView: null, othersOf: null },
);
const emit = defineEmits<{ posted: [comment: CaseComment]; changed: []; close: [] }>();
const sentShownMs = 1200;
const { t, locale } = useI18n();

// The comment box (mockup 09, N1b): one line waiting for input; a click or c (the page focuses it) opens it to about five lines with
// Cancel and Send. The draft is kept in this browser per user and case or image (content/commentDrafts.ts): "Draft kept · hh:mm ·
// Discard draft". While the box has the focus, ← → u f c are typed (the level keys skip text fields).
const draft = computed(() => draftKey(props.caseId, props.documentId));
const text = computed({ get: () => getDraft(draft.value), set: (value: string) => setDraft(draft.value, value) });
const savedAt = computed(() => draftSavedAt(draft.value));
const expanded = ref(text.value !== '');
const justSent = ref(false);
let closeTimer: ReturnType<typeof setTimeout> | undefined;
const saveView = ref(true);
// The box is ticked but the viewer gave no area (not opened yet, or failed): the comment is not sent silently without its view.
const viewHint = ref(false);
watch(saveView, () => (viewHint.value = false));
const listOnly = computed(() => props.othersOf !== null);
// Edit, lock, remove and the menu: not in the app, and not in the read-only list of the other comments.
const acting = computed(() => !props.phone && !listOnly.value);
const viewOffered = computed(() => props.documentId !== null && props.currentView !== null);
const filesById = computed(() => new Map(storedFilesDeep(props.documents).map((file) => [file.id, file])));
const fileOf = (comment: CaseComment) => (comment.documentId ? filesById.value.get(comment.documentId) ?? null : null);
watch(() => props.documentId, () => {
  saveView.value = true;
  viewHint.value = false;
  clearTimeout(closeTimer);
  justSent.value = false;
  expanded.value = text.value !== '';
});
const busy = ref(false);
// DUP1: one id per compose action. It stays while the text is not sent (a retry after a failed or lost answer carries the same id, and the server
// answers the comment it already has) and changes when the box is emptied by a send or a discard, or the box is another one (case, image).
let commentId = newId();
watch(draft, () => (commentId = newId()));
const fieldError = ref('');
const failureKey = ref('');
const posted = ref('');
const box = ref<HTMLTextAreaElement | null>(null);
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const editingId = ref<string | null>(null);
const editText = ref('');
const editError = ref('');
const editBox = ref<HTMLTextAreaElement[] | null>(null);
const revealed = ref<CaseComment[] | null>(null);
const revealedForms = ref<readonly CommentFormVersion[] | undefined>(undefined);
const menuFor = ref<string | null>(null);
const offered = computed(() => offeredTypes(props.writableTypes, props.documentId !== null));
const chosen = ref<CommentType | null>(defaultType(offered.value));
const chosenCode = ref('');
const showsCode = computed(() => !props.phone && morphologyOn(props.morphology, chosen.value, props.documentId !== null));
watch(chosen, () => (chosenCode.value = ''));
// K1b: the form of the chosen type is calculated by the server (body site, usage, nearest level, admin order); the first is the default,
// "Free text only" drops it. Nothing is offered on an image, and a failed or empty lookup is free text.
const offeredForms = ref<MatchedForm[]>([]);
const formChoice = ref<string>('');
const lhc = ref<InstanceType<typeof LhcForm> | null>(null);
const chosenForm = computed(() => offeredForms.value.find((form) => form.questionnaireId === formChoice.value) ?? null);
const chosenDefinition = computed<FhirQuestionnaire | null>(() => {
  try {
    return chosenForm.value ? (JSON.parse(chosenForm.value.questionnaire) as FhirQuestionnaire) : null;
  } catch {
    return null;
  }
});
let formsRun = 0;
async function loadForms() {
  const run = ++formsRun;
  offeredForms.value = [];
  formChoice.value = '';
  if (props.phone || listOnly.value || props.documentId !== null || chosen.value === null || !props.canComment) return;
  const result = await getCommentForms(props.caseId, chosen.value);
  if (run !== formsRun || !result.ok) return;
  offeredForms.value = result.data.forms;
  formChoice.value = result.data.forms[0]?.questionnaireId ?? '';
}
watch([chosen, () => props.caseId, () => props.documentId], () => void loadForms(), { immediate: true });
const rowsOf = (comment: CaseComment) => commentFormRows(comment, formsOfView.value);
const editCode = ref('');
const editShowsCode = (comment: CaseComment) => morphologyOn(props.morphology, comment.type, comment.documentId !== null);
const codeLabel = (code: string) => labelOf(props.morphologyValueSet, locale.value, code);
watch(offered, (types) => {
  if (chosen.value === null || !types.includes(chosen.value)) chosen.value = defaultType(types);
});
// K1a: nothing listed (undefined: the caller does not say) shows the box as before; an empty list on the case means no type may be written
// here right now, so there is no box. With a single choice that is not a plain Comment, the box names the type it will post.
const nothingWritable = computed(() => props.writableTypes !== undefined && props.documentId === null && props.writableTypes.length === 0);
const singleType = computed(() => (offered.value.length === 1 && offered.value[0] !== 'Comment' ? offered.value[0] : null));
// K1a: removing a comment asks first, naming what goes; removed ones stay in the thread as a line.
const confirmingId = ref<string | null>(null);
const liveCount = computed(() => shown.value.filter((c) => !c.removed).length);

const when = (iso: string) => formatDateTime(iso, locale.value as Locale);
const until = (iso: string) => formatTime(iso, locale.value as Locale);
const imagePositions = computed(() => new Map(props.images.map((image) => [image.id, image.position])));
const source = computed(() => revealed.value ?? props.comments);
watch(
  [source, () => props.morphologyValueSet, locale],
  () => void ensureTitles(props.morphologyValueSet, locale.value, source.value.flatMap((c) => (c.morphologyCode ? [c.morphologyCode] : []))),
  { immediate: true },
);
const formsOfView = computed(() => (revealed.value ? revealedForms.value : props.commentForms));
const shown = computed(() => {
  if (props.othersOf !== null) return source.value.filter((c) => c.documentId !== props.othersOf);
  return props.documentId ? source.value.filter((c) => c.documentId === props.documentId) : source.value;
});
const hint = computed(() => (props.blindOpinions ? hiddenHintKey(props.comments, props.hiddenOpinionCount) : null));
// D1 fix round (provisional): hidden opinions are counted in the heading instead of reading as "no comments"; while the
// caller's own opinion is not locked, there is no box for another one (they edit or lock the one they have).
const hidden = computed(() => (props.blindOpinions && !revealed.value ? props.hiddenOpinionCount : 0));
const ownUnlocked = computed(() => props.blindOpinions && props.comments.some((c) => c.canLock));
const placeholder = computed(() => t(props.documentId ? 'shell.comment.placeholderImage' : 'shell.comment.placeholder'));
const keptAt = computed(() => (savedAt.value === null ? '' : formatTime(new Date(savedAt.value).toISOString(), locale.value as Locale)));

function onBlur() {
  if (!text.value.trim() && !justSent.value) expanded.value = false;
}

function cancel() {
  fieldError.value = '';
  if (props.closable) {
    emit('close');
    return;
  }

  expanded.value = false;
  box.value?.blur();
}

function discard() {
  text.value = '';
  commentId = newId();
  fieldError.value = '';
  expanded.value = false;
  box.value?.blur();
}

const composerLabel = computed(() => {
  if (props.documentId) return 'shell.imageView.writeComment';
  if (!props.blindOpinions) return 'shell.case.writeComment';
  return props.commentsHidden ? 'shell.case.writeOpinion' : 'shell.case.addComment';
});
const ids = computed(() => ({
  heading: `${props.idPrefix}-discussion-heading`,
  text: `${props.idPrefix}-comment-text`,
  error: `${props.idPrefix}-comment-error`,
}));

async function fail(result: { status: number; code: string | null }) {
  failureKey.value = errorMessageKey(result);
  await nextTick();
  notice.value?.focus();
}

async function send() {
  // A second tap while a send is in flight does nothing (the button is disabled too).
  if (busy.value) return;
  fieldError.value = '';
  failureKey.value = '';
  posted.value = '';
  // DUP1: what is in the box, not what the bound draft holds. A phone keyboard keeps the last word "composing", and Vue's v-model ignores the
  // box until the composition ends (the Send button keeps the focus, so it never does): the draft then lacks that word.
  const typed = box.value?.value ?? text.value;
  if (typed !== text.value) text.value = typed;
  const trimmed = typed.trim();
  const answers = chosenForm.value ? sanitizeResponse(lhc.value?.response() ?? null) : null;
  const withForm = chosenForm.value !== null && hasAnswers(answers);
  if (!trimmed && !withForm) {
    fieldError.value = 'common.field.required';
  } else if (trimmed.length > maxLength) {
    fieldError.value = 'error.Comment.TextLength';
  }

  if (fieldError.value) {
    box.value?.focus();
    return;
  }

  // The area and its picture are read now, not when the box opened: the person may have moved the slide while writing.
  const wantsView = viewOffered.value && saveView.value;
  const captured = wantsView ? props.currentView?.() ?? null : null;
  if (wantsView && !captured) {
    viewHint.value = true;
    return;
  }

  const view: ViewRegion | null = captured ? { ...captured.region, ...(captured.thumbnail ? { thumbnail: captured.thumbnail } : {}) } : null;
  busy.value = true;
  const form = withForm && chosenForm.value ? { questionnaireId: chosenForm.value.questionnaireId, versionId: chosenForm.value.versionId, response: JSON.stringify(answers) } : null;
  const sender = props.post ?? postComment;
  // The web UI sends its own comment id; the app's data layer (props.post) makes its own.
  const id = props.post ? null : commentId;
  const result = await (view
    ? sender(props.caseId, trimmed, props.documentId, chosen.value, chosenCode.value || null, form, id, view)
    : id ? sender(props.caseId, trimmed, props.documentId, chosen.value, chosenCode.value || null, form, id)
      : sender(props.caseId, trimmed, props.documentId, chosen.value, chosenCode.value || null, form));
  busy.value = false;
  if (result.ok) {
    emit('posted', result.data);
    text.value = '';
    commentId = newId();
    // v-model does not rewrite a box that is still composing, so the sent text would stay in it and go out a second time.
    if (box.value) box.value.value = '';
    saveView.value = true;
    chosenCode.value = '';
    void loadForms();
    // 202: the app kept the comment on the phone and sends it when there is a connection (MOB3); it is not posted yet.
    posted.value = result.status === 202 ? t('shell.case.commentQueued')
      : result.data.isDraft && result.data.publishAt ? t('shell.case.commentDraftSaved', { time: until(result.data.publishAt) })
        : t('shell.case.commentPosted');
    justSent.value = true;
    clearTimeout(closeTimer);
    closeTimer = setTimeout(() => {
      justSent.value = false;
      expanded.value = false;
      if (props.closable) emit('close');
      else box.value?.blur();
    }, sentShownMs);
    return;
  }

  if (result.code === 'Comment.TextRequired' || result.code === 'Comment.TextLength') {
    fieldError.value = result.code === 'Comment.TextRequired' ? 'common.field.required' : 'error.Comment.TextLength';
    box.value?.focus();
    return;
  }

  await fail(result);
}

// Moderators and admins edit after the grace time: Edit sits in a small menu on the comment (the author's own Edit during the
// grace time stays a plain link). Esc and a click elsewhere close it.
function toggleMenu(comment: CaseComment) {
  menuFor.value = menuFor.value === comment.id ? null : comment.id;
}

function closeMenu(event: Event) {
  if (menuFor.value && !(event.target as HTMLElement).closest?.('.cmenu')) menuFor.value = null;
}

async function editFromMenu(comment: CaseComment) {
  menuFor.value = null;
  await startEdit(comment);
}

// CGRACE1: a draft turns into a normal comment by itself at its publishAt (the server decides from the clock): the page asks for the case again then, so the
// author sees it published. A little after the time, and never more often than every 5 seconds if the server's clock disagrees.
let publishTimer: ReturnType<typeof setTimeout> | undefined;
const nextPublishAt = computed(() => {
  const times = props.comments.filter((c) => c.isDraft && c.publishAt).map((c) => new Date(c.publishAt as string).getTime());
  return times.length > 0 ? Math.min(...times) : null;
});

watch(nextPublishAt, (at) => {
  clearTimeout(publishTimer);
  if (at === null) return;
  const delay = Math.min(Math.max(at - Date.now() + 1000, 5000), 2_000_000_000);
  publishTimer = setTimeout(() => emit('changed'), delay);
}, { immediate: true });

onMounted(() => document.addEventListener('click', closeMenu));
onBeforeUnmount(() => {
  document.removeEventListener('click', closeMenu);
  clearTimeout(closeTimer);
  clearTimeout(publishTimer);
});

async function startEdit(comment: CaseComment) {
  failureKey.value = '';
  editError.value = '';
  editText.value = comment.text;
  editCode.value = comment.morphologyCode ?? '';
  editingId.value = comment.id;
  await nextTick();
  editBox.value?.[0]?.focus();
}

async function saveEdit(comment: CaseComment) {
  editError.value = '';
  const trimmed = editText.value.trim();
  // K1b: a comment with a form may have no text (the server allows it).
  if (!trimmed && !comment.form) {
    editError.value = 'common.field.required';
    return;
  }

  busy.value = true;
  // '' clears the code; an unchanged code is not sent.
  const result = await editComment(props.caseId, comment.id, trimmed, editCode.value === (comment.morphologyCode ?? '') ? null : editCode.value);
  busy.value = false;
  editingId.value = null;
  if (!result.ok) {
    await fail(result);
  } else {
    posted.value = t('shell.case.commentSaved');
    if (revealed.value) {
      revealed.value = revealed.value.map((c) => (c.id === comment.id ? result.data : c));
    }
  }

  emit('changed');
}

async function lock(comment: CaseComment) {
  failureKey.value = '';
  busy.value = true;
  const result = await lockComment(props.caseId, comment.id);
  busy.value = false;
  if (!result.ok) {
    await fail(result);
  } else {
    posted.value = t('shell.case.opinionLocked');
  }

  emit('changed');
}

async function remove(comment: CaseComment) {
  failureKey.value = '';
  busy.value = true;
  const result = await deleteComment(props.caseId, comment.id);
  busy.value = false;
  confirmingId.value = null;
  if (!result.ok) {
    await fail(result);
  } else {
    posted.value = t('shell.case.commentRemoved');
    if (revealed.value) revealed.value = revealed.value.map((c) => (c.id === comment.id ? result.data : c));
  }

  emit('changed');
}

async function reveal() {
  failureKey.value = '';
  busy.value = true;
  const result = await revealHiddenOpinions(props.caseId);
  busy.value = false;
  if (!result.ok) {
    await fail(result);
    return;
  }

  revealed.value = result.data.comments;
  revealedForms.value = result.data.commentForms;
}
</script>

<template>
  <section v-if="!listOnly || shown.length > 0 || hidden > 0" class="discussion" :class="{ 'list-only': listOnly }" :aria-labelledby="ids.heading">
    <h2 :id="ids.heading" class="sec-h" tabindex="-1">
      {{ listOnly ? t('shell.imageView.otherComments') : documentId ? t('shell.imageView.thisImage') : t('shell.case.discussion') }}
      <span v-if="!documentId && hidden > 0" class="count" data-testid="hidden-count">
        {{ liveCount > 0 ? `${liveCount} · ` : '· ' }}{{ t('shell.case.hiddenCount', { n: hidden }) }}
      </span>
      <span v-else-if="!documentId" class="count">{{ liveCount }}</span>
    </h2>
    <NoticeBox ref="notice" :visible="failureKey !== ''">
      <span>{{ failureKey ? t(failureKey) : '' }}</span>
    </NoticeBox>
    <div v-if="blindOpinions && !revealed" class="note hidden-note opinions-hint" data-testid="opinions-hint">
      <p>{{ hint ? t(hint, hiddenOpinionCount) : t('shell.case.opinionsBlind') }}</p>
      <button v-if="canRevealOpinions && !phone" type="button" class="sbtn" data-testid="reveal-opinions" :disabled="busy" @click="reveal">
        {{ t('shell.case.revealOpinions') }}
      </button>
    </div>
    <p v-if="revealed" class="note warn" data-testid="opinions-revealed">{{ t('shell.case.opinionsRevealed') }}</p>
    <ol v-if="shown.length > 0" class="thread">
      <li v-for="comment in shown" :key="comment.id" class="ann" :class="{ removed: comment.removed }" :data-testid="comment.removed ? 'comment-removed' : listOnly ? 'other-comment' : 'comment'">
        <p v-if="comment.removed" class="muted tomb">
          {{ t(comment.removedBy === 'Author' ? 'shell.case.removedByAuthor' : comment.removedBy === 'Import' ? 'shell.case.removedByImport' : 'shell.case.removedByModerator') }}
          · <time :datetime="comment.postedOn">{{ when(comment.postedOn) }}</time>
        </p>
        <template v-else>
          <span class="av" aria-hidden="true">{{ initials(shownUserName(comment.author.userName) ?? t(ipathUserKey)) }}</span>
          <div class="ann-body">
            <div class="hd">
              <b><PersonName :person="comment.author" /></b>
              <span v-if="comment.author.city">{{ comment.author.city }}</span>
              <time :datetime="comment.postedOn">{{ when(comment.postedOn) }}</time>
              <span v-if="!documentId && comment.documentId && imagePositions.has(comment.documentId) && !(listOnly && fileOf(comment))" class="on-image" data-testid="comment-on-image">
                {{ t('shell.case.commentOnImage', { n: imagePositions.get(comment.documentId) }) }}
              </span>
              <span v-if="labelledType(comment.type)" class="state" data-testid="comment-type-label">{{ t(commentTypeKeys[comment.type]) }}</span>
              <span v-if="blindOpinions && !comment.locked" class="state state-draft" data-testid="opinion-unlocked">{{ t('shell.case.opinionUnlocked') }}</span>
              <span v-if="comment.isDraft && comment.publishAt" class="state state-draft" data-testid="comment-draft">{{ t('shell.case.commentDraft', { time: until(comment.publishAt) }) }}</span>
            </div>
            <form v-if="editingId === comment.id" class="edit-comment" novalidate @submit.prevent="saveEdit(comment)">
              <label class="sr-only" :for="`${ids.text}-edit-${comment.id}`">{{ t('shell.case.editComment') }}</label>
              <textarea
                :id="`${ids.text}-edit-${comment.id}`" ref="editBox" v-model="editText" class="inp" rows="3" :maxlength="maxLength"
                :aria-invalid="editError ? 'true' : undefined"
              />
              <div v-if="editShowsCode(comment)" class="row start" data-testid="edit-morphology">
                <label :for="`${ids.text}-edit-code-${comment.id}`">{{ t('shell.morphology.label') }}</label>
                <MorphologyPicker v-model="editCode" :value-set="morphologyValueSet" :input-id="`${ids.text}-edit-code-${comment.id}`" :placeholder="t('shell.morphology.none')" />
              </div>
              <p v-if="editError" class="err">{{ t(editError) }}</p>
              <div class="row start">
                <button type="submit" class="sbtn pri" :disabled="busy">{{ t('shell.caseActions.save') }}</button>
                <button type="button" class="sbtn" @click="editingId = null">{{ t('shell.caseActions.cancel') }}</button>
              </div>
            </form>
            <p v-else-if="comment.text" class="tx"><LinkedText :text="comment.text" /></p>
            <CaseFormText v-if="editingId !== comment.id && comment.form" :rows="rowsOf(comment)" />
            <p v-if="editingId !== comment.id && comment.morphologyCode" class="muted" data-testid="comment-morphology">
              {{ t('shell.morphology.label') }}: {{ codeLabel(comment.morphologyCode) }}
            </p>
            <div v-if="acting && editingId !== comment.id && comment.canEdit && !comment.editableUntil" class="cmenu" @keydown.esc.stop.prevent="menuFor = null">
              <button
                type="button" class="cmore" aria-haspopup="menu" :aria-expanded="menuFor === comment.id" :aria-label="t('shell.case.moreOnComment')"
                :title="t('shell.case.moreOnComment')" data-testid="comment-more" @click="toggleMenu(comment)"
              >
                <Icon name="more_vert" size="20" />
              </button>
              <div v-if="menuFor === comment.id" class="cmenu-list" role="menu">
                <button type="button" role="menuitem" data-testid="edit-comment" @click="editFromMenu(comment)">{{ t('shell.case.editComment') }}</button>
              </div>
            </div>
            <div v-if="acting && editingId !== comment.id && (comment.canLock || (comment.canEdit && comment.editableUntil))" class="ann-actions">
              <button v-if="comment.canLock" type="button" class="sbtn pri sm" data-testid="lock-opinion" :disabled="busy" @click="lock(comment)">
                {{ t('shell.case.lockOpinion') }}
              </button>
              <button v-if="comment.canEdit && comment.editableUntil" type="button" class="linkbtn" data-testid="edit-comment" @click="startEdit(comment)">
                {{ t('shell.case.editComment') }}
              </button>
              <small v-if="comment.canEdit && comment.editableUntil" class="muted" data-testid="editable-until">
                {{ t('shell.case.editableUntil', { time: until(comment.editableUntil) }) }}
              </small>
            </div>
            <div v-if="acting && editingId !== comment.id && comment.canDelete" class="ann-actions">
              <button v-if="confirmingId !== comment.id" type="button" class="linkbtn" data-testid="delete-comment" @click="confirmingId = comment.id">
                {{ t('shell.case.removeComment') }}
              </button>
              <template v-else>
                <span class="note warn" role="alert" data-testid="delete-confirm">{{ t('shell.case.removeConfirm') }}</span>
                <button type="button" class="sbtn pri sm" data-testid="delete-confirmed" :disabled="busy" @click="remove(comment)">{{ t('shell.case.removeYes') }}</button>
                <button type="button" class="sbtn sm" data-testid="delete-cancel" @click="confirmingId = null">{{ t('shell.caseActions.cancel') }}</button>
              </template>
            </div>
          </div>
          <CommentThumbnail v-if="editingId !== comment.id" :comment="comment" :case-id="caseId" :document="fileOf(comment)" :author="shownUserName(comment.author.userName) ?? t(ipathUserKey)" :when="when(comment.postedOn)" />
        </template>
      </li>
    </ol>
    <p v-else-if="hidden === 0" class="muted">{{ documentId ? t('shell.imageView.noComments') : t('shell.case.noComments') }}</p>

    <p v-if="!listOnly && canComment && !ownUnlocked && nothingWritable" class="muted" data-testid="no-writable-type">{{ t('shell.commentType.none') }}</p>
    <form v-else-if="!listOnly && canComment && !ownUnlocked" class="composer compose" :class="{ open: expanded, drawer: closable }" novalidate data-testid="comment-box" @submit.prevent="send">
      <label class="sr-only" :for="ids.text">{{ t(composerLabel) }}</label>
      <p v-if="singleType" class="muted" data-testid="comment-type-single">{{ t('shell.commentType.single', { type: t(commentTypeKeys[singleType]) }) }}</p>
      <div v-if="showsTypeSelect(offered)" class="row start">
        <label class="sr-only" :for="`${ids.text}-type`">{{ t('shell.commentType.label') }}</label>
        <select :id="`${ids.text}-type`" v-model="chosen" class="inp" data-testid="comment-type">
          <option v-for="type in offered" :key="type" :value="type">{{ t(commentTypeKeys[type]) }}</option>
        </select>
      </div>
      <div v-if="offeredForms.length > 0" class="row start" data-testid="comment-form-box">
        <label class="sr-only" :for="`${ids.text}-form`">{{ t('shell.commentForm.label') }}</label>
        <select :id="`${ids.text}-form`" v-model="formChoice" class="inp" data-testid="comment-form-select">
          <option v-for="form in offeredForms" :key="form.questionnaireId" :value="form.questionnaireId">{{ form.name }}</option>
          <option value="">{{ t('shell.commentForm.freeText') }}</option>
        </select>
      </div>
      <LhcForm v-if="chosenForm" :key="chosenForm.versionId" ref="lhc" :questionnaire="chosenDefinition" testid="comment-lhc" />
      <div v-if="showsCode" class="row start" data-testid="comment-morphology-box">
        <label class="sr-only" :for="`${ids.text}-code`">{{ t('shell.morphology.label') }}</label>
        <MorphologyPicker v-model="chosenCode" :value-set="morphologyValueSet" :input-id="`${ids.text}-code`" />
      </div>
      <textarea
        :id="ids.text" ref="box" v-model="text" class="inp" rows="1" :maxlength="maxLength" :placeholder="placeholder"
        :aria-invalid="fieldError ? 'true' : undefined" :aria-describedby="fieldError ? ids.error : undefined"
        @focus="expanded = true" @click="expanded = true" @input="expanded = true" @blur="onBlur"
      />
      <p v-if="fieldError" :id="ids.error" class="err">{{ t(fieldError) }}</p>
      <label v-if="viewOffered && expanded" class="saveview" data-testid="save-view-row">
        <input v-model="saveView" type="checkbox" data-testid="save-view">
        <span>{{ t('shell.commentView.saveView') }}</span>
      </label>
      <p v-if="viewHint" class="err" role="alert" data-testid="save-view-hint">{{ t('shell.commentView.notReady') }}</p>
      <div v-if="expanded || justSent || savedAt !== null" class="crow">
        <span v-if="savedAt !== null && !justSent" class="kept" data-testid="draft-kept">
          {{ t('shell.comment.kept', { time: keptAt }) }} ·
          <button type="button" class="linkbtn" data-testid="draft-discard" @mousedown.prevent @click="discard">{{ t('shell.comment.discard') }}</button>
        </span>
        <span v-if="expanded || justSent" class="cacts">
          <button type="button" class="sbtn" data-testid="comment-cancel" @mousedown.prevent @click="cancel">{{ t('shell.caseActions.cancel') }}</button>
          <button class="btn send" type="submit" :disabled="busy || justSent" data-testid="comment-send" @mousedown.prevent>
            {{ busy ? t('shell.case.sending') : justSent ? t('shell.case.sent') : t('shell.case.send') }}
          </button>
        </span>
      </div>
    </form>
    <p class="sr-only" aria-live="polite">{{ posted }}</p>
  </section>
</template>
