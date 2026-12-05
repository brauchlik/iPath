<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { getCaseResponses, getGroupForms } from '../api/content';
import type { CaseResponseRow, MatchedForm } from '../api/types';
import type { FhirQuestionnaire, QuestionnaireResponse } from '../questionnaires/fhir';
import { defaultForm, droppedForms, editOptions, planWrites, responseText, storedTexts, type AnswerWrite, type FormState } from '../questionnaires/editAnswers';
import { hasAnswers, parseResponse, sanitizeResponse } from '../questionnaires/sanitizeResponse';
import LhcForm from './LhcForm.vue';

// EDITQ1: the case's questionnaire in the case page's edit mode (the wizard's page 3, for a case that exists): the form the case has answers on, on the
// version they were made on, or, with none, the form the server offers for the saved body site, empty. The page asks `plan()` when Save is pressed and
// writes what it names; this component only reads and shows (see questionnaires/editAnswers.ts for the rules). LHC-Forms has no change events, so what is
// in the form is read when it is drawn, after typing stops, and when focus leaves it.
// readOnly: the person may not edit; busy: a save is under way (the form holds still, so what is typed meanwhile cannot slip past it).
const props = defineProps<{ caseId: string; groupId: string; site: string | null; readOnly?: boolean; busy?: boolean }>();
const { t } = useI18n();

const status = ref<'loading' | 'ready' | 'failed'>('loading');
const rows = ref<CaseResponseRow[]>([]);
const known = ref<Record<string, string>>({});
const offered = ref<MatchedForm[]>([]);
const pick = ref<string | null>(null);
const lhc = ref<InstanceType<typeof LhcForm> | null>(null);
// Per form that was drawn: what it showed first, and what it holds now.
const baseline = reactive<Record<string, string>>({});
const typed = reactive<Record<string, QuestionnaireResponse>>({});
// Forms that have stored answers but showed none when drawn (the form could not take them in): shown read-only, never written, so one typed answer cannot
// replace the whole stored response.
const locked = reactive<Record<string, true>>({});
// What the last plan() took from each form (what Save writes, or clears): that, and not what is typed meanwhile, is the new "unchanged" once it is written.
const planned = new Map<string, QuestionnaireResponse>();
const versions = new Map<string, string>();
// The form that was drawn last: the one the form on screen belongs to, also while the options change under it.
let drawnId: string | null = null;
const formsBySite = new Map<string, MatchedForm[]>();
let pending: Promise<void> = Promise.resolve();
// Counted up to draw the form again (after Reload), so the answers the server holds now show in the forms the person did not change.
const redraw = ref(0);

const options = computed(() => editOptions(rows.value, offered.value));
const chosen = computed(() => options.value.find((o) => o.questionnaireId === pick.value) ?? options.value.find((o) => o.questionnaireId === defaultForm(options.value)) ?? null);
// Only the definition's text is watched, so a new site (new options) does not draw the same form again.
const definitionText = computed(() => chosen.value?.questionnaire ?? null);
const definition = computed<FhirQuestionnaire | null>(() => {
  try {
    return definitionText.value ? (JSON.parse(definitionText.value) as FhirQuestionnaire) : null;
  } catch {
    return null;
  }
});
const shownAnswers = computed(() => {
  const form = chosen.value;
  if (!form) return null;
  const row = rows.value.find((r) => r.questionnaireId === form.questionnaireId);
  return typed[form.questionnaireId] ?? (row ? parseResponse(row.response) : null);
});

// Every form that was drawn, also one a new site no longer offers (its typed answers are then reported, not lost without a word).
const states = computed<FormState[]>(() => Object.keys(baseline).flatMap((id) => {
  const current = typed[id];
  return current === undefined ? [] : [{ questionnaireId: id, versionId: versions.get(id) ?? '', stored: id in known.value, baseline: baseline[id]!, current }];
}));
const writes = computed<AnswerWrite[]>(() => (props.readOnly ? [] : planWrites(states.value, options.value.map((o) => o.questionnaireId).filter((id) => !locked[id]))));
const dirty = computed(() => writes.value.length > 0);
const frozen = computed(() => props.readOnly || props.busy || (chosen.value !== null && locked[chosen.value.questionnaireId] === true));

function formsFor(site: string | null): Promise<void> {
  const code = site ?? '';
  const cached = formsBySite.get(code);
  if (cached) {
    offered.value = cached;
    return Promise.resolve();
  }

  const run = getGroupForms(props.groupId, code).then((result) => {
    // A site picked again meanwhile wins. A refusal keeps the forms shown so far: the answers typed in them stay in the editor (the server checks them on Save).
    if ((props.site ?? '') !== code || !result.ok) return;
    formsBySite.set(code, result.data.forms);
    offered.value = result.data.forms;
  });
  pending = run;
  return run;
}

async function loadStored(): Promise<boolean> {
  const result = await getCaseResponses(props.caseId);
  if (!result.ok) return false;
  rows.value = result.data;
  known.value = storedTexts(result.data);
  return true;
}

function capture() {
  const raw = drawnId ? lhc.value?.response() : null;
  if (drawnId && raw) typed[drawnId] = sanitizeResponse(raw);
}

// The form is drawn: what it shows now is what "unchanged" means (a form drawn again later keeps its first baseline).
function drawn() {
  const form = chosen.value;
  const raw = form ? lhc.value?.response() : null;
  if (!form || !raw) return;
  const clean = sanitizeResponse(raw);
  const id = form.questionnaireId;
  versions.set(id, form.versionId);
  if (baseline[id] === undefined) {
    baseline[id] = responseText(clean);
    const row = rows.value.find((r) => r.questionnaireId === id);
    if (row && hasAnswers(parseResponse(row.response)) && !hasAnswers(clean)) locked[id] = true;
  }

  typed[id] = clean;
  drawnId = id;
}

// The form could not be drawn at all (not even without the answers): no baseline exists, so nothing is ever written for it; with stored answers it is
// also locked, so the note says why the form area stays dead and the fields stay shut.
function failed() {
  const id = chosen.value?.questionnaireId;
  const row = id ? rows.value.find((r) => r.questionnaireId === id) : undefined;
  if (id && row && hasAnswers(parseResponse(row.response))) locked[id] = true;
}

let timer: ReturnType<typeof setTimeout> | undefined;
function edited() {
  clearTimeout(timer);
  timer = setTimeout(capture, 250);
}

function choose(id: string) {
  capture();
  pick.value = id;
}

// Enter in a field of the form must not submit the case form (it would save).
function keep(event: KeyboardEvent) {
  if ((event.target as HTMLElement | null)?.tagName === 'INPUT') event.preventDefault();
}

onMounted(async () => {
  const [stored] = await Promise.all([loadStored(), formsFor(props.site)]);
  status.value = stored ? 'ready' : 'failed';
});
watch(() => props.site, (site) => void formsFor(site));
// The forms change under the form on screen (a new site): what was typed in it is kept before it is drawn away, as choose() does.
watch(() => chosen.value?.questionnaireId, () => capture());
onBeforeUnmount(() => clearTimeout(timer));

defineExpose({
  dirty,
  // What Save has to write, taken from the form as it is now. `typeAnswers`: the answers of the form that is shown, when they are to be saved (they may
  // define the case type, as in the wizard).
  plan(): { writes: AnswerWrite[]; typeAnswers: QuestionnaireResponse | null; dropped: string[] } {
    capture();
    planned.clear();
    for (const write of writes.value) {
      const current = typed[write.questionnaireId];
      if (current) planned.set(write.questionnaireId, current);
    }

    const shown = chosen.value?.questionnaireId;
    const save = writes.value.find((w) => w.kind === 'save' && w.questionnaireId === shown);
    // dropped: forms with answers typed in them that the (new) site no longer offers; Save does not go on without the person knowing.
    return { writes: writes.value, typeAnswers: save && save.kind === 'save' ? save.response : null, dropped: droppedForms(states.value, options.value.map((o) => o.questionnaireId)) };
  },
  // The forms of a new site are known before Save writes anything.
  async settled() {
    await pending;
  },
  storedKnown: (): Record<string, string> => known.value,
  // The button of the conflict message: the stored answers are read again; a form the person changed keeps what they typed, the others show what the server holds.
  async reload() {
    capture();
    const changed = new Set(writes.value.map((w) => w.questionnaireId));
    for (const id of Object.keys(baseline)) {
      if (changed.has(id)) continue;
      delete baseline[id];
      delete typed[id];
      delete locked[id];
    }

    await loadStored();
    redraw.value++;
  },
  // Some writes went through (all of them, or the first ones of a failed save): they are the new "unchanged", and the stored answers are read again.
  async written(done: readonly AnswerWrite[]) {
    for (const write of done) {
      const was = planned.get(write.questionnaireId);
      if (was) baseline[write.questionnaireId] = responseText(was);
    }

    await loadStored();
  },
});
</script>

<template>
  <div v-if="status === 'failed'" class="note warn" role="status" data-testid="edit-form-failed">{{ t('shell.caseEdit.answersFailed') }}</div>
  <section v-else-if="status === 'ready' && chosen" class="editform" data-testid="edit-form" @keydown.enter="keep">
    <div v-if="options.length > 1" class="field">
      <label class="lbl" for="edit-form-pick">{{ t('shell.caseEdit.formPick') }}</label>
      <select id="edit-form-pick" class="inp" :value="chosen.questionnaireId" data-testid="edit-form-pick" @change="choose(($event.target as HTMLSelectElement).value)">
        <option v-for="form in options" :key="form.questionnaireId" :value="form.questionnaireId">{{ form.name }}</option>
      </select>
    </div>
    <h3 class="sec-h" data-testid="edit-form-title">{{ chosen.name }}</h3>
    <p v-if="locked[chosen.questionnaireId]" class="note warn" role="status" data-testid="edit-form-locked">{{ t('shell.caseEdit.formUnreadable') }}</p>
    <fieldset class="editform-fields" :disabled="frozen">
      <LhcForm
        :key="`${chosen.questionnaireId}:${redraw}`" ref="lhc" :questionnaire="definition" :answers="shownAnswers" testid="edit-lhc"
        @ready="drawn" @failed="failed" @input="edited" @change="edited" @focusout="edited"
      />
    </fieldset>
  </section>
</template>

<style scoped>
.editform { margin-top: 18px; }
.editform-fields { border: 0; margin: 0; padding: 0; min-width: 0; }
</style>
