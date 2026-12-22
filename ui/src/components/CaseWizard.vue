<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import {
  editCase, getBodySiteQualifiers, getCase, getCaseResponses, getCaseTitleSuggestion, getGroupForms, publishCase, removeCaseResponse, requestCaseAssist, saveCaseResponse, setCaseBodySite, startCase,
} from '../api/content';
import type { AssistResult, BodySiteQualifier, BodySiteQualifierAxis, CaseDetails, CaseFields, CaseImage, CaseResponseRow, GroupDetails, GroupForms, MatchedForm } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import type { ApiResult } from '../api/http';
import { suggestedTitle } from '../content/caseHeader';
import {
  answerText, canStartRun, chooseSite, enoughText, foundIn, formIsSuggestion, hideChip, initialSite, isStale, lineOf, mergeAnswers, mergeFound, pickWithAi, removeAnswer,
  shownChip, siteIsAi, stillAi, suggestSite, type AiMarks, type Found, type LineState, type RunCounts, type RunKind, type SiteState,
} from '../content/caseAssist';
import { caseTypeKeys, caseTypes as builtCaseTypes } from '../content/caseTypes';
import { draftNotice } from '../content/draftNotice';
import { useWizardDraft, withTemplate } from '../content/useWizardDraft';
import { ensureTitles, titleOf } from '../content/valueSets';
import TopographyPicker from '../questionnaires/TopographyPicker.vue';
import BodySiteQualifiers from './BodySiteQualifiers.vue';
import { pruneQualifiers } from '../content/bodySiteQualifiers';
import { hasCaseTypeItem } from '../questionnaires/caseType';
import { allItems, type FhirQuestionnaire, type QuestionnaireResponse } from '../questionnaires/fhir';
import { caseTypeForSave, chosenForm, formDescription, type FormPick } from '../questionnaires/formChoice';
import { formText } from '../questionnaires/formText';
import { hasAnswers, parseResponse, sanitizeResponse } from '../questionnaires/sanitizeResponse';
import { formWords, questionnaireLanguage } from '../questionnaires/responseToText';
import ImageUploader from './ImageUploader.vue';
import UploadLinkPanel from './UploadLinkPanel.vue';
import WizardAdminRow from './WizardAdminRow.vue';
import WizardAiLine from './WizardAiLine.vue';
import WizardCaseHeader from './WizardCaseHeader.vue';
import WizardCaseTypeChips from './WizardCaseTypeChips.vue';
import WizardTemplateLink from './WizardTemplateLink.vue';
import WizardBlindOption from './WizardBlindOption.vue';
import WizardFrame from './WizardFrame.vue';
import LhcForm from './LhcForm.vue';
import Icon from './Icon.vue';

// WIZ3, the one case wizard for every group: 1 Case (accession no., title, case type, free text) · 2 Body site · 3 Questionnaire, only when one
// matches the saved site (the server's rule: nearest ICD-O level, admin order; with no match a Simple group's General form; a draft's stored answers keep the page too) · 4 Images & publish.
// AI1b: a group with case assist (group.caseAssist) has the order Case · Images · Body site and questionnaire on ONE page, which carries Publish; the AI line, the
// runs and the merge rules are in content/caseAssist.ts. Without assist nothing below changes.
// No page blocks Next. The draft is created when page 1 is left (so uploads can start), the site goes with it when page 2 is left, the chosen
// questionnaire's answers when page 3 is left (a form the sender left loses its answers). Whether a case may be published is the server's rule
// (a title, free text beyond the template, or a questionnaire answer). The rule tables are in the project archive (reports W2 and WIZ3).
const props = defineProps<{ group: GroupDetails; draft: CaseDetails | null }>();
const emit = defineEmits<{ created: [caseId: string] }>();
const { t, locale } = useI18n();
// K1c: the names of the body sites come from the topography value set of this group (its own choice, else the community's, else the system's).
const topographySet = computed(() => props.group.valueSets?.effectiveTopography);
const siteName = (code: string) => titleOf(topographySet.value, locale.value, code) || code;
const router = useRouter();

type StepId = 'case' | 'site' | 'form' | 'images' | 'sitef';
const current = ref<StepId>('case');
const caseId = ref<string | null>(props.draft?.id ?? null);
const version = ref(props.draft?.version ?? 0);
const busy = ref(false);
const failureKey = ref('');
const titleErrorKey = ref('');
const subtitleErrorKey = ref('');
const heading = ref<InstanceType<typeof WizardFrame> | null>(null);
const adminRow = ref<InstanceType<typeof WizardAdminRow> | null>(null);
const header = ref<InstanceType<typeof WizardCaseHeader> | null>(null);
const lhc = ref<InstanceType<typeof LhcForm> | null>(null);
const images = ref<CaseImage[]>(props.draft?.documents.flatMap((node) => (node.kind === 'Image' && node.image ? [node.image] : [])) ?? []);
const wizardDraft = useWizardDraft({ caseId, version, images, failureKey, groupId: () => props.group.id });
const { imagesChanged, leave } = wizardDraft;

function insertTemplate() {
  description.value = withTemplate(description.value, template.value);
}

async function discard() {
  heading.value?.closeConfirm();
  await wizardDraft.discard();
}

const title = ref(props.draft?.title ?? '');
const subtitle = ref(props.draft?.subtitle ?? '');
const accessionNo = ref(props.draft?.accessionNo ?? '');
const chips = ref<string | null>(props.draft?.caseType ?? null);
const description = ref(props.draft?.description ?? '');
const blindOpinions = ref(props.draft ? props.draft.blindOpinions : props.group.blindOpinions === 'Default');
const blindMode = computed(() => props.draft?.groupBlindOpinions ?? props.group.blindOpinions);
const template = computed(() => props.group.caseTemplate);

const assist = computed(() => props.group.caseAssist === true);

// Page 2: the marked site (the "Selected" line) and the one saved with the draft; the forms of each site asked so far. The marked site is the user's or, until
// the user marks one, the AI's (siteState); a change by the user first keeps what is typed in the form, which may switch to another form.
const siteState = ref<SiteState>(initialSite(props.draft?.bodySiteCode ?? null));
const site = computed<string | null>({
  get: () => siteState.value.site,
  set: (code) => {
    capture();
    siteState.value = chooseSite(siteState.value, code);
  },
});
const savedSite = ref<string | null>(props.draft?.bodySiteCode ?? null);
const qualifiers = ref<BodySiteQualifier[]>(props.draft?.bodySiteQualifiers ?? []);
const qualifierAxes = ref<BodySiteQualifierAxis[]>([]);
let qualifierRequest = 0;
async function loadQualifiers(code: string | null) {
  const mine = ++qualifierRequest;
  if (!code) { qualifierAxes.value = []; qualifiers.value = []; return; }
  const result = await getBodySiteQualifiers(props.group.id, code, locale.value);
  if (mine !== qualifierRequest) return;
  const axes = result.ok ? result.data : [];
  qualifierAxes.value = axes;
  qualifiers.value = pruneQualifiers(qualifiers.value, axes);
}
const formsBySite = ref<Record<string, GroupForms>>({});
const matched = ref<GroupForms | null>(null);

// Page 3: the stored answers of the draft (with the form version they were made on), what is typed in each form meanwhile, the pick.
const storedRows = ref<CaseResponseRow[]>([]);
const savedResponses = ref<Record<string, string>>({});
const typedAnswers = ref<Record<string, QuestionnaireResponse>>({});
const pick = ref<FormPick>(null);
const menuOpen = ref(false);

interface Option extends MatchedForm {
  description: string;
}

// The answers the server holds now (loaded with the draft, minus those removed since).
const storedNow = computed(() => storedRows.value.filter((row) => row.questionnaireId in savedResponses.value));
// The matched forms, and a form the draft still has answers on although it no longer matches (it stays writable, rule R4').
const options = computed<Option[]>(() => {
  const list: MatchedForm[] = [...(matched.value?.forms ?? [])];
  for (const row of storedNow.value) {
    if (!list.some((form) => form.questionnaireId === row.questionnaireId)) list.push({ ...row, name: row.questionnaireName });
  }

  return list.map((form) => ({ ...form, description: formDescription(form.questionnaire) }));
});
const aiForm = ref<string | null>(null);
const aiMarks = ref<Record<string, AiMarks>>({});
const aiBump = ref(0);
const chosen = computed(() => chosenForm(options.value, pickWithAi(options.value, pick.value, aiForm.value)));
const structuredText = computed(() => options.value.length > 0 || assist.value);
const formSuggested = computed(() => assist.value && formIsSuggestion(options.value, pick.value, aiForm.value));
// A stored response is shown on the form version it was made on (W1).
const shownForm = computed(() => {
  const form = chosen.value;
  if (!form) return null;
  const row = storedNow.value.find((r) => r.questionnaireId === form.questionnaireId);
  return row ? { ...form, questionnaire: row.questionnaire, versionId: row.versionId } : form;
});
const formDefinition = computed<FhirQuestionnaire | null>(() => {
  try {
    return shownForm.value ? (JSON.parse(shownForm.value.questionnaire) as FhirQuestionnaire) : null;
  } catch {
    return null;
  }
});
const shownAnswers = computed(() => (chosen.value ? typedAnswers.value[chosen.value.questionnaireId] ?? null : null));
const atParent = computed(() => {
  const at = matched.value?.matchedAt;
  return at && at !== (assist.value ? site.value : savedSite.value) ? at : null;
});
const asksCaseType = computed(() => hasCaseTypeItem(formDefinition.value));

const steps = computed<StepId[]>(() => {
  if (assist.value) return ['case', 'images', 'sitef'];
  return options.value.length > 0 ? ['case', 'site', 'form', 'images'] : ['case', 'site', 'images'];
});
const step = computed(() => steps.value.indexOf(current.value));
const stepNames = computed<Record<StepId, string>>(() => ({
  case: 'shell.wizard.stepCase',
  site: 'shell.wizard.forms.stepSite',
  form: 'shell.wizard.stepForm',
  images: assist.value ? 'shell.wizard.imagesTitle' : 'shell.wizard.stepImages',
  sitef: 'shell.wizard.ai.stepSiteForm',
}));
const stepLabels = computed(() => steps.value.map((id) => t(stepNames.value[id])));
// The last page carries Publish: the images page, or with assist the page of body site and questionnaire.
const last = computed(() => step.value === steps.value.length - 1);
const onFormPage = computed(() => current.value === 'form' || current.value === 'sitef');

const chipOptions = computed(() => (props.group.caseTypes.length
  ? props.group.caseTypes.map((code) => ({ code, label: code }))
  : builtCaseTypes.map((code) => ({ code, label: t(caseTypeKeys[code]) }))));
const typeLabel = (code: string) => chipOptions.value.find((option) => option.code === code)?.label ?? code;

const caseType = computed(() => caseTypeForSave(shownAnswers.value, chips.value));
// WIZ4b (R24): the title is asked for on the last page; `titleSuggested`: the field holds a suggestion the user has not touched or confirmed.
const titleAsked = ref(false);
const titleSuggested = ref(false);
// The title of the last save, or nothing before the first one.
const savedTitle = (): string => (savedFields.value ? (JSON.parse(savedFields.value) as CaseFields).title ?? '' : '');
// An untouched suggestion is never saved: while it stands (titleSuggested) the fields carry the saved title. It becomes the title only when the user confirms it
// (the check button, Publish) or types in the field.
const fields = computed<CaseFields>(() => ({
  title: (titleSuggested.value ? savedTitle() : title.value.trim()) || null,
  subtitle: subtitle.value.trim(),
  accessionNo: accessionNo.value.trim() || null,
  caseType: caseType.value,
  description: description.value.trim() ? description.value : null,
  blindOpinions: blindOpinions.value,
}));
const savedFields = ref<string>(props.draft ? JSON.stringify(fields.value) : '');
const closeHintKey = ref('');
const typed = computed(() => [title.value, subtitle.value, accessionNo.value, description.value].some((text) => text.trim() !== '') || caseType.value !== null);

const summary = computed(() => {
  const forms = site.value ? formsBySite.value[site.value] : undefined;
  if (!forms) return '…';
  if (forms.forms.length === 0) return t('shell.wizard.forms.summaryNone');
  return forms.forms.length === 1 ? t('shell.wizard.forms.summaryOne', { name: forms.forms[0]!.name }) : t('shell.wizard.forms.summaryMany', { n: forms.forms.length });
});
// WIZ4b: the header of the last page (and of the images page of an assist group, which is where the title is asked for before Publish).
const onHeaderPage = computed(() => current.value === 'images' || (assist.value && current.value === 'sitef'));
const readAs = computed(() => {
  const form = shownForm.value;
  if (!form) return null;
  const words = { yes: t('questionnaire.text.yes'), no: t('questionnaire.text.no'), attachment: t('questionnaire.text.attachment') };
  return formText({ questionnaire: form.questionnaire, response: shownAnswers.value ?? sanitizeResponse(null), textMode: form.textMode, templates: form.templates }, locale.value, words);
});
const readLive = computed(() => (readAs.value ? { name: shownForm.value?.name ?? '', text: readAs.value } : null));
// The line under the title when the clinical information is empty: the readable text of the questionnaire, the one the case page shows.
const headerSummary = computed(() => (readAs.value && readAs.value.count > 0 ? readAs.value.text : ''));
const discardWhat = computed(() => {
  const text = description.value.trim() !== '';
  if (Object.keys(savedResponses.value).length > 0 || hasAnswers(shownAnswers.value)) {
    return t(text ? 'shell.wizard.discardAnswersTextAndImages' : 'shell.wizard.discardAnswersImages', images.value.length);
  }

  return text ? t('shell.wizard.discardTextAndImages', images.value.length) : t('shell.wizard.discardImages', images.value.length);
});

async function formsFor(code: string): Promise<GroupForms | null> {
  const known = formsBySite.value[code];
  if (known) return known;
  const result = await getGroupForms(props.group.id, code);
  if (!result.ok) {
    failureKey.value = errorMessageKey(result);
    return null;
  }

  formsBySite.value = { ...formsBySite.value, [code]: result.data };
  return result.data;
}

// A draft opened again shows the form it has answers on; after another site was saved the first matched form is the default.
function defaultPick(opening: boolean): FormPick {
  return opening ? options.value.find((form) => form.questionnaireId in savedResponses.value)?.questionnaireId ?? null : null;
}

// The answers the server holds, with the version of each form they were made on.
async function loadStored(id: string) {
  const rows = await getCaseResponses(id);
  if (!rows.ok) return;
  storedRows.value = rows.data;
  savedResponses.value = Object.fromEntries(rows.data.map((row) => [row.questionnaireId, JSON.stringify(parseResponse(row.response))]));
  typedAnswers.value = { ...typedAnswers.value, ...Object.fromEntries(rows.data.map((row) => [row.questionnaireId, parseResponse(row.response)])) };
}

async function load() {
  if (props.draft) {
    await loadStored(props.draft.id);
    matched.value = await formsFor(savedSite.value ?? '');
    pick.value = defaultPick(true);
  } else {
    matched.value = await formsFor('');
  }

  await nextTick();
  heading.value?.focus();
}

// LHC-Forms has no change events: what is in the form now, kept per form so switching forms and pages keeps it.
function capture() {
  const form = chosen.value;
  if (!form || !onFormPage.value) return;
  const raw = lhc.value?.response();
  if (raw) typedAnswers.value = { ...typedAnswers.value, [form.questionnaireId]: sanitizeResponse(raw) };
}

function choose(next: FormPick) {
  capture();
  pick.value = next;
  menuOpen.value = false;
}

function mark(code: string) {
  site.value = code;
  void formsFor(code);
}

// With assist the site and the questionnaire share one page: a pick only marks (the page is left with Next or Publish).
async function pickSite(code: string | null) {
  site.value = code;
  if (!assist.value) await next();
}

// With assist a site picked on the page with the header updates a suggestion that is still untouched (or an empty title).
watch(site, () => {
  if (assist.value && current.value === 'sitef') void askForTitle();
});

// With assist the page shows the forms of the marked site at once (without it the forms are asked when the site is saved).
watch(site, async (code) => {
  if (!assist.value) return;
  const forms = await formsFor(code ?? '');
  if (site.value === code) matched.value = forms;
});

// WIZ4b (R24): arriving at the header with no title of the user's own, the title is asked for, prefilled with the display name of the chosen body site (none without
// one, then no hint). The suggestion is only shown: it is not saved until the user confirms it or types (see `fields`). A title the user typed or saved is never replaced;
// an untouched suggestion follows the site (here on arrival, and in an assist group when the site is picked on the same page, see the watch below).
async function askForTitle() {
  const code = assist.value ? site.value : savedSite.value;
  if (code) await ensureTitles(topographySet.value, locale.value, [code]);
  if (!titleSuggested.value && title.value.trim() !== '') {
    titleAsked.value = false;
    return;
  }

  let suggestion = '';
  if (caseId.value) {
    const result = await getCaseTitleSuggestion(caseId.value, locale.value);
    if (result.ok) suggestion = (result.data ?? '').trim();
  }

  if (!suggestion && code) suggestion = suggestedTitle(titleOf(topographySet.value, locale.value, code));
  title.value = suggestion;
  titleSuggested.value = suggestion !== '';
  titleAsked.value = true;
}

// Leaving the header page drops a suggestion that was never confirmed: the field shows what the case holds again.
function dropSuggestion() {
  if (!titleSuggested.value) return;
  title.value = savedTitle();
  titleSuggested.value = false;
}

async function go(id: StepId) {
  const toHeader = id === 'images' || (assist.value && id === 'sitef');
  if (toHeader) await askForTitle();
  else dropSuggestion();
  current.value = id;
  await nextTick();
  heading.value?.focus();
}

async function created(id: string, newVersion: number) {
  caseId.value = id;
  version.value = newVersion;
  emit('created', id);
  await router.replace(`/cases/${id}/wizard`);
}

// WIZFIX1: the wizard's own words for a version conflict (what is typed stays; the button next to it reloads the case).
const conflictKey = 'shell.wizard.conflict';
const failureOf = (result: { status: number; code: string | null }) => (result.code === 'Case.VersionConflict' ? conflictKey : errorMessageKey(result));

// The case as the server holds it, in the shape of `fields` (what the last save or load stored is in savedFields).
function serverFields(c: CaseDetails): CaseFields {
  return {
    title: c.title.trim() || null,
    subtitle: (c.subtitle ?? '').trim(),
    accessionNo: (c.accessionNo ?? '').trim() || null,
    caseType: c.caseType,
    description: (c.description ?? '').trim() ? c.description : null,
    blindOpinions: c.blindOpinions,
  };
}

// The server stores text as Trim().Normalize(FormC); both sides of a comparison go through the same form, so decomposed input (macOS) does not look like a change.
function normalized(f: CaseFields): string {
  const form = (text: string | null | undefined) => (text == null ? null : text.normalize('NFC'));
  return JSON.stringify({ ...f, title: form(f.title), subtitle: form(f.subtitle), accessionNo: form(f.accessionNo), caseType: form(f.caseType), description: form(f.description) });
}

// The answers the server holds now, as the wizard keeps its own (questionnaire id to the response as JSON text).
function sameAnswers(rows: CaseResponseRow[]): boolean {
  const server = Object.fromEntries(rows.map((row) => [row.questionnaireId, JSON.stringify(parseResponse(row.response))]));
  const mine = savedResponses.value;
  const ids = Object.keys(server);
  return ids.length === Object.keys(mine).length && ids.every((id) => server[id] === mine[id]);
}

// WIZFIX1: every write of the case carries the version the wizard holds. The server counts uploads and removals of images too, and the uploader
// may have told the wizard late (or not at all: it is gone once the page is left). So a write that answers Case.VersionConflict asks the server for
// the case once. 'fields' (case fields, body site): when those are still what this wizard last saved, only files changed and the write is repeated once
// on the new version. 'answers' (questionnaire answers): the same, and the stored answers must be the wizard's too. 'never' (publish): never repeated on
// its own, since another editor's change of files or answers could not be told from the wizard's own uploads; the conflict is shown and Reload then
// Publish again. When what is compared differs, somebody else changed the case. In every case that is not repeated the held version stays as it is, so
// the conflict shows again on the next press; only the Reload button (reloadCase) takes a new version.
type Repeat = 'fields' | 'answers' | 'never';
async function guarded<T>(repeat: Repeat, write: (atVersion: number) => Promise<ApiResult<T>>): Promise<ApiResult<T>> {
  const first = await write(version.value);
  if (first.ok || first.code !== 'Case.VersionConflict' || caseId.value === null || repeat === 'never') return first;
  const id = caseId.value;
  const now = await getCase(id);
  if (!now.ok) return first;
  let ours = savedFields.value !== '' && normalized(serverFields(now.data)) === normalized(JSON.parse(savedFields.value) as CaseFields) && (now.data.bodySiteCode ?? null) === savedSite.value;
  if (ours && repeat === 'answers') {
    const rows = await getCaseResponses(id);
    ours = rows.ok && sameAnswers(rows.data);
  }

  if (!ours) return first;
  version.value = now.data.version;
  return await write(version.value);
}

// The button of the conflict banner: takes the server's version of the case. What the user typed since the last save is kept; the rest shows what the server holds.
async function reloadCase() {
  if (caseId.value === null) return;
  const result = await getCase(caseId.value);
  if (!result.ok) {
    failureKey.value = errorMessageKey(result);
    return;
  }

  const c = result.data;
  const base = savedFields.value ? (JSON.parse(savedFields.value) as CaseFields) : null;
  const mine = fields.value;
  const typedSince = (key: keyof CaseFields) => base !== null && JSON.stringify(mine[key]) !== JSON.stringify(base[key]);
  if (!typedSince('title')) {
    title.value = c.title;
    titleSuggested.value = false;
  }

  if (!typedSince('subtitle')) subtitle.value = c.subtitle ?? '';
  if (!typedSince('accessionNo')) accessionNo.value = c.accessionNo ?? '';
  if (!typedSince('description')) description.value = c.description ?? '';
  if (!typedSince('blindOpinions')) blindOpinions.value = c.blindOpinions;
  if (!typedSince('caseType')) chips.value = c.caseType;
  if (site.value === savedSite.value) siteState.value = initialSite(c.bodySiteCode ?? null);
  savedSite.value = c.bodySiteCode ?? null;
  if (JSON.stringify(qualifiers.value) !== JSON.stringify(c.bodySiteQualifiers ?? [])) qualifiers.value = c.bodySiteQualifiers ?? [];
  version.value = c.version;
  savedFields.value = JSON.stringify(serverFields(c));
  failureKey.value = '';
  closeHintKey.value = '';
}

const focusTitle = () => (adminRow.value ? adminRow.value.focusTitle() : header.value?.focusTitle());

function refused(result: { status: number; code: string | null }): false {
  if (result.code === 'Case.TitleLength') {
    titleErrorKey.value = 'error.Case.TitleLength';
    focusTitle();
  } else if (result.code === 'Case.SubtitleLength' || result.code === 'Case.SubtitleLineBreak') {
    subtitleErrorKey.value = `error.${result.code}`;
    adminRow.value?.focusSubtitle();
  } else {
    failureKey.value = failureOf(result);
  }

  return false;
}

// Page 1 left: creates the draft, or saves the changed fields (this also carries a case type that a questionnaire's answer set).
async function saveCase(): Promise<boolean> {
  failureKey.value = '';
  closeHintKey.value = '';
  leaveAnyway = false;
  titleErrorKey.value = '';
  subtitleErrorKey.value = '';
  await wizardDraft.settled();
  busy.value = true;
  try {
    if (caseId.value === null) {
      const result = await startCase(props.group.id, { ...fields.value, bodySiteCode: null });
      if (!result.ok) return refused(result);
      await created(result.data.id, result.data.version);
      savedFields.value = JSON.stringify(fields.value);
      return true;
    }

    if (JSON.stringify(fields.value) !== savedFields.value) {
      const id = caseId.value;
      const result = await guarded('fields', (at) => editCase(id, at, fields.value));
      if (!result.ok) return refused(result);
      version.value = result.data.version;
      savedFields.value = JSON.stringify(fields.value);
    }

    return true;
  } finally {
    busy.value = false;
  }
}

// Page 2 left, with a site or without one (Skip, Next): the site goes with the draft, then the forms it matches are known.
async function saveSite(code: string | null): Promise<boolean> {
  failureKey.value = '';
  if (caseId.value === null) return true;
  busy.value = true;
  try {
    await loadQualifiers(code);
    if (code !== savedSite.value) {
      const id = caseId.value;
      const result = await guarded('fields', (at) => setCaseBodySite(id, at, code, code ? qualifiers.value : []));
      if (!result.ok) {
        failureKey.value = failureOf(result);
        return false;
      }

      version.value = result.data.version;
      if (!assist.value) pick.value = defaultPick(false);
    }

    savedSite.value = code;
    matched.value = await formsFor(code ?? '');
    return true;
  } finally {
    busy.value = false;
  }
}

// Page 3 left: the chosen form's answers first, then the left forms' answers go (so a failed save loses nothing), then the case type they set.
async function saveForm(): Promise<boolean> {
  failureKey.value = '';
  capture();
  await wizardDraft.settled();
  if (caseId.value === null) return true;
  busy.value = true;
  try {
    const form = shownForm.value;
    if (form) {
      const response = typedAnswers.value[form.questionnaireId] ?? sanitizeResponse(null);
      const text = JSON.stringify(response);
      const stored = form.questionnaireId in savedResponses.value;
      if (savedResponses.value[form.questionnaireId] !== text && (stored || hasAnswers(response))) {
        const id = caseId.value;
        const result = await guarded('answers', (at) => saveCaseResponse(id, form.questionnaireId, at, form.versionId, response));
        if (!result.ok) return refused(result);
        version.value = result.data.version;
        savedResponses.value = { ...savedResponses.value, [form.questionnaireId]: text };
      }
    }

    for (const questionnaireId of Object.keys(savedResponses.value)) {
      if (questionnaireId === form?.questionnaireId) continue;
      const id = caseId.value;
      const result = await guarded('answers', (at) => removeCaseResponse(id, questionnaireId, at));
      if (!result.ok) return refused(result);
      version.value = result.data.version;
      savedResponses.value = Object.fromEntries(Object.entries(savedResponses.value).filter(([id]) => id !== questionnaireId));
    }

    await loadStored(caseId.value);
  } finally {
    busy.value = false;
  }

  return await saveCase();
}

// What leaving the current page saves. Nothing is created for an empty page 1 that is only closed.
async function saveHere(): Promise<boolean> {
  if (current.value === 'case') return caseId.value === null && !typed.value ? true : await saveCase();
  if (current.value === 'site') return site.value === savedSite.value && matched.value !== null ? true : await saveSite(site.value);
  if (current.value === 'form') return await saveForm();
  if (current.value === 'images') return await saveCase();
  if (current.value === 'sitef') return (site.value === savedSite.value && matched.value !== null ? true : await saveSite(site.value)) && (await saveForm());
  return true;
}

async function next() {
  if (!(current.value === 'case' ? await saveCase() : await saveHere())) return;
  const leaving = current.value;
  await go(steps.value[step.value + 1] ?? steps.value[steps.value.length - 1] ?? 'images');
  if (leaving === 'case') startFirstRun();
}

async function back() {
  capture();
  await go(steps.value[step.value - 1] ?? 'case');
}

// "Finish later" and ✕ keep the draft with what is on the page. WIZFIX1: they never stay dead: when the page cannot be saved (a conflict, the network, a
// save that hangs) the reason stays on the page and a note says that pressing again leaves with what the draft already holds.
const saveWaitMilliseconds = 8000;
let leaveAnyway = false;
let closing: Promise<boolean> | null = null;
async function finishLater() {
  const asked = leaveAnyway;
  let saved = false;
  // A save of the first press that still hangs is not started again: the second press leaves.
  if (!(asked && closing)) {
    closing ??= saveHere().catch(() => false).finally(() => { closing = null; });
    let timer: ReturnType<typeof setTimeout> | undefined;
    const wait = new Promise<false>((resolve) => { timer = setTimeout(() => resolve(false), saveWaitMilliseconds); });
    saved = await Promise.race([closing, wait]);
    clearTimeout(timer);
  }

  if (!saved && !asked) {
    leaveAnyway = true;
    closeHintKey.value = 'shell.wizard.closeUnsaved';
    return;
  }

  draftNotice.value = caseId.value ? { groupId: props.group.id, caseId: caseId.value } : null;
  await leave();
}

async function publish() {
  if (!caseId.value) return;
  const id = caseId.value;
  failureKey.value = '';
  titleErrorKey.value = '';
  // WIZ4b: a title that is still empty is refused here, at the field; the user is not sent away. With nothing at all to publish the banner says so too.
  if (!title.value.trim()) {
    titleErrorKey.value = 'shell.wizard.titleNeeded';
    if (!description.value.trim() && Object.keys(savedResponses.value).length === 0 && !hasAnswers(shownAnswers.value)) failureKey.value = 'error.Case.ContentRequired';
    focusTitle();
    return;
  }

  // Publish confirms a suggested title. What is on the page is saved first: the title (and the clinical text) of the header, or with assist the site and the questionnaire.
  titleSuggested.value = false;
  if (!(await saveHere())) return;
  busy.value = true;
  await wizardDraft.settled();
  const result = await guarded('never', (at) => publishCase(id, at));
  busy.value = false;
  if (!result.ok) {
    failureKey.value = failureOf(result);
    if (result.code === 'Case.ContentRequired') focusTitle();
    return;
  }

  await router.push(`/cases/${caseId.value}`);
}

// ---- AI1b: the runs, what they bring, and how the user takes it over

const aiOff = ref(false);
const runs = ref<RunCounts>({ started: 0, ranA: false, ranB: false });
const inflight = ref(0);
const found = ref<Found | null>(null);
const failure = ref<'leak' | 'failed' | null>(null);
const source = ref<'local' | 'cloud' | null>(null);
let issued = 0;
let applied = 0;
let alive = true;
const line = computed<LineState>(() => (!assist.value || aiOff.value ? { kind: 'hidden' } : lineOf({ inflight: inflight.value, found: found.value, failure: failure.value, started: runs.value.started })));

// A suggestion arrives: what the user typed is kept first, then the body site, the form and the answers go to the fields that are still untouched.
function applyAssist(result: AssistResult) {
  capture();
  siteState.value = suggestSite(siteState.value, result.bodySite?.code ?? null);
  if (result.form) aiForm.value = result.form.questionnaireId;
  if (result.form && result.response) {
    const id = result.form.questionnaireId;
    const merged = mergeAnswers(typedAnswers.value[id], aiMarks.value[id] ?? {}, result.response);
    typedAnswers.value = { ...typedAnswers.value, [id]: sanitizeResponse(merged.response) };
    aiMarks.value = { ...aiMarks.value, [id]: merged.marks };
    aiBump.value++;
  }
}

// Never awaited by the page: nothing waits for the AI and nothing blocks. A run that comes back after a newer one is dropped; a failure after a success is not shown.
async function runAssist(kind: RunKind) {
  const id = caseId.value;
  if (!assist.value || aiOff.value || id === null || !canStartRun(runs.value, kind)) return;
  runs.value = { started: runs.value.started + 1, ranA: runs.value.ranA || kind === 'A', ranB: runs.value.ranB || kind === 'B' };
  const seq = ++issued;
  const imageIds = kind === 'A' ? [] : images.value.slice(0, 1).map((image) => image.id);
  inflight.value++;
  const result = await requestCaseAssist(id, imageIds, locale.value);
  inflight.value--;
  if (!alive || aiOff.value || isStale(applied, seq)) return;
  if (!result.ok) {
    if (result.code !== 'Assist.Off' && found.value === null) failure.value = result.code === 'Assist.LeakCheck' ? 'leak' : 'failed';
    return;
  }

  applied = seq;
  source.value = result.data.source;
  found.value = mergeFound(found.value ?? { site: false, form: false, answers: 0 }, foundIn(result.data));
  applyAssist(result.data);
}

// Run A, when page 1 is left with enough text (a draft opened again with pictures goes straight to a run with the picture).
function startFirstRun() {
  if (enoughText(description.value, template.value)) void runAssist(images.value.length > 0 ? 'B' : 'A');
}

// Run B: the first image of the wizard session has finished uploading.
watch(() => images.value.length, (now, before) => {
  if (before === 0 && now > 0 && current.value !== 'case' && enoughText(description.value, template.value)) void runAssist('B');
});

// The box above the form: the answers that are still the AI's, each with a ✕ (the form is drawn again without it).
const aiChips = computed(() => {
  const form = chosen.value;
  const marks = form ? aiMarks.value[form.questionnaireId] : undefined;
  if (!assist.value || !marks) return [];
  const items = allItems(formDefinition.value);
  const readerWords = { yes: t('questionnaire.text.yes'), no: t('questionnaire.text.no'), attachment: t('questionnaire.text.attachment') };
  const words = formWords(questionnaireLanguage(formDefinition.value), readerWords);
  return stillAi(shownAnswers.value, marks).map((flat) => {
    const name = items.find((item) => item.linkId === flat.linkId)?.text ?? flat.linkId;
    return { linkId: flat.linkId, name, label: `${name}: ${answerText(flat.answer, words)}` };
  });
});

function dropAnswers(linkIds: string[]) {
  capture();
  const form = chosen.value;
  if (!form) return;
  let response: QuestionnaireResponse = typedAnswers.value[form.questionnaireId] ?? sanitizeResponse(null);
  for (const linkId of linkIds) response = removeAnswer(response, linkId);
  typedAnswers.value = { ...typedAnswers.value, [form.questionnaireId]: sanitizeResponse(response) };
  aiBump.value++;
}

const removeAi = (linkId: string) => dropAnswers([linkId]);
const removeAllAi = () => dropAnswers(aiChips.value.map((chip) => chip.linkId));

function closeMenu(event: MouseEvent) {
  if (menuOpen.value && !(event.target as HTMLElement | null)?.closest('.fmenu')) menuOpen.value = false;
}

watch([site, locale], () => { void loadQualifiers(site.value); }, { immediate: true });
onMounted(() => {
  document.addEventListener('click', closeMenu);
  void load();
});
onBeforeUnmount(() => {
  alive = false;
  document.removeEventListener('click', closeMenu);
});
watch(
  [atParent, savedSite, topographySet, locale],
  () => void ensureTitles(topographySet.value, locale.value, [atParent.value, savedSite.value].filter((code): code is string => !!code)),
  { immediate: true },
);
</script>

<template>
  <WizardFrame
    ref="heading" :group-name="group.name" :saved="caseId !== null" :labels="stepLabels" :step="step" :headline="stepLabels[step] ?? ''"
    :failure-key="failureKey" :hint-key="closeHintKey" :conflict="failureKey === conflictKey" :discard-what="discardWhat" :read-as="last ? { live: readLive, description } : null" @close="finishLater" @discard="discard" @reload="reloadCase"
  >
    <template #status>
      <WizardAiLine v-if="assist" :line="line" :source="source" @again="runAssist('C')" />
    </template>
    <section v-if="onHeaderPage" class="wz-card" data-testid="wizard-header-card">
      <WizardCaseHeader
        ref="header" v-model:title="title" :clinical="description" :summary="headerSummary" :asked="titleAsked" :suggested="titleSuggested"
        :error-key="titleErrorKey" @edited="titleSuggested = false; titleErrorKey = ''" @confirm="titleSuggested = false"
      />
    </section>
    <section v-if="current === 'case'" class="wz-card" data-testid="wizard-case">
      <WizardAdminRow
        ref="adminRow" v-model:accession-no="accessionNo" v-model:title="title" v-model:subtitle="subtitle" :title-error-key="titleErrorKey"
        :show-subtitle="group.showSubtitle !== false" :subtitle-error-key="subtitleErrorKey" :title-hint="t('shell.wizard.titleAutoHint')"
      />
      <WizardCaseTypeChips v-if="group.showCaseType !== false" v-model="chips" :options="chipOptions" />
      <div class="field">
        <label class="lbl" for="wz-text">{{ t(structuredText ? 'shell.wizard.textStructured' : 'shell.wizard.text') }} <em class="hint">{{ t('shell.wizard.optional') }}</em></label>
        <p v-if="structuredText" class="sub" data-testid="wizard-text-structured-hint">{{ t('shell.wizard.textStructuredHint') }}</p>
        <textarea id="wz-text" v-model="description" class="inp" rows="8" data-testid="wizard-text" />
        <WizardTemplateLink v-if="template" @insert="insertTemplate" />
        <small v-else class="muted">{{ t('shell.wizard.textHint') }}</small>
      </div>
      <div v-if="assist" class="field aiopt" data-testid="wizard-ai-opt">
        <small class="muted">{{ t('shell.wizard.ai.hint') }}</small>
        <label class="row start"><input v-model="aiOff" type="checkbox" data-testid="wizard-ai-off"><span>{{ t('shell.wizard.ai.optOut') }}</span></label>
      </div>
    </section>

    <section v-else-if="current === 'images'" class="wz-card" data-testid="wizard-images">
      <h2 class="wz-h">{{ t('shell.wizard.imagesTitle') }}</h2>
      <p class="sub">{{ t('shell.wizard.imagesHint') }}</p>
      <ImageUploader v-if="caseId" :case-id="caseId" :images="images" @changed="imagesChanged" />
      <!-- R46/R47: the same Slide Converter block as on the case page's Add images; only where Slide Scan upload is on for the group (else nothing about it is shown). -->
      <UploadLinkPanel v-if="caseId && group.slideScan?.effective" :case-id="caseId" />
      <WizardBlindOption v-if="blindMode !== 'Never'" v-model="blindOpinions" />
    </section>

    <template v-else>
      <section v-if="current === 'site' || current === 'sitef'" class="wz-card" data-testid="wizard-site">
        <TopographyPicker
          :site="site" :summary="summary" :value-set="topographySet" :ai-badge="siteIsAi(siteState)" :chip="shownChip(siteState)"
          @mark="mark" @pick="pickSite" @skip="pickSite(null)" @clear="site = null" @hide-chip="siteState = hideChip(siteState)"
        />
        <BodySiteQualifiers v-model="qualifiers" :axes="qualifierAxes" />
      </section>

      <section v-if="current === 'form' || (current === 'sitef' && options.length > 0)" class="wz-card formcard" data-testid="wizard-form-card">
        <div v-if="options.length > 1" class="fmenu">
          <button type="button" class="fm-btn" :aria-expanded="menuOpen" data-testid="form-menu" @click="menuOpen = !menuOpen">{{ t('shell.wizard.forms.selectForm') }} <Icon name="expand_more" size="18" /></button>
          <div v-if="menuOpen" class="fm-pop" role="menu">
            <button v-for="form in options" :key="form.questionnaireId" type="button" role="menuitemradio" :aria-checked="chosen?.questionnaireId === form.questionnaireId" @click="choose(form.questionnaireId)">
              <span class="ck" aria-hidden="true"><Icon v-if="chosen?.questionnaireId === form.questionnaireId" name="check" size="18" /></span>
              <span><b>{{ form.name }}</b><small v-if="form.description">{{ form.description }}</small></span>
            </button>
          </div>
        </div>
        <div v-if="chosen">
          <h3 class="formtitle" data-testid="form-title">
            {{ chosen.name }}<span v-if="atParent" class="muted"> · {{ t('shell.wizard.forms.forAllOf', { name: siteName(atParent), code: atParent }) }}</span>
            <em v-if="formSuggested" class="aibadge" data-testid="form-ai-badge">✦ {{ t('shell.wizard.ai.formSuggested') }}</em>
          </h3>
          <p class="sub formsub">{{ t('shell.wizard.forms.answersAsCodes') }}</p>
          <p v-if="asksCaseType" class="sub formsub" data-testid="form-type-line">
            {{ chips ? t('shell.wizard.typeFromFormReplaces', { type: typeLabel(chips) }) : t('shell.wizard.typeFromForm') }}
          </p>
        </div>
        <div v-if="aiChips.length > 0" class="aibox" data-testid="ai-answers">
          <p class="aibox-head">{{ t('shell.wizard.ai.answers', aiChips.length) }}</p>
          <div class="aibox-chips">
            <span v-for="chip in aiChips" :key="chip.linkId" class="aichipa" data-testid="ai-answer">
              {{ chip.label }}
              <button type="button" :aria-label="t('shell.wizard.ai.removeAnswer', { name: chip.name })" @click="removeAi(chip.linkId)"><Icon name="close" size="14" /></button>
            </span>
            <button type="button" class="link" data-testid="ai-remove-all" @click="removeAllAi">{{ t('shell.wizard.ai.removeAll') }}</button>
          </div>
        </div>
        <LhcForm v-if="chosen" :key="`${chosen.questionnaireId}:${aiBump}`" ref="lhc" :questionnaire="formDefinition" :answers="shownAnswers" testid="wizard-lhc" />
      </section>
      <section v-if="current === 'sitef' && blindMode !== 'Never'" class="wz-card" data-testid="wizard-blind-card">
        <WizardBlindOption v-model="blindOpinions" />
      </section>
    </template>
    <template #footer>
      <button v-if="step > 0" type="button" class="wbtn" :aria-label="t('shell.wizard.back')" @click="back"><Icon name="arrow_back" size="20" /> <span class="bt">{{ t('shell.wizard.back') }}</span></button>
      <span class="sp" />
      <button type="button" class="wbtn ghost fl" :disabled="busy" data-testid="finish-later" @click="finishLater">{{ t('shell.wizard.finishLater') }}</button>
      <button v-if="!last" type="button" class="wbtn pri" :disabled="busy" data-testid="wizard-next" @click="next">
        {{ t('shell.wizard.nextTo', { step: stepLabels[step + 1] ?? '' }) }}
      </button>
      <button v-else type="button" class="wbtn pri" :disabled="busy" data-testid="wizard-publish" @click="publish">{{ t('shell.wizard.publish') }}</button>
    </template>
  </WizardFrame>
</template>
