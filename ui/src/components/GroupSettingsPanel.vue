<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { saveGroupSettings, type GroupSettingsChanges } from '../api/content';
import { getSystemSettings, type SystemSettings } from '../api/system';
import type { BlindOpinionsMode, CommentType, GroupDetails, GroupSettingsValues } from '../api/types';
import { caseCommentTypes, commentTypeKeys } from '../content/commentTypes';
import { loadValueSets, switchOf, valueSetOptions } from '../content/valueSets';
import type { ValueSetInfo } from '../api/valueSets';
import { errorMessageKey } from '../account/errorMessages';
import type { SettingDescriptor } from '../content/settings';
import { taskBlock, taskDescriptors, taskKeys } from '../content/taskSettings';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';
import SettingsPanel from './SettingsPanel.vue';

// The group's settings: its descriptor list and its save calls (principle §9). The same component sits in the group
// page's dialog and in a tab of the admin group page. Save sends ONE request with what changed and the version the page was loaded with.
const props = defineProps<{ group: GroupDetails; sticky?: boolean }>();
const emit = defineEmits<{ saved: [group: GroupSettingsValues]; cancel: [] }>();
const { t, locale } = useI18n();
// K1c: the value sets the server loaded (none: no folder configured, the selects are then read-only).
const valueSets = ref<ValueSetInfo[]>([]);
// AI1b: the case assist switch and its provider are for system administrators (the server refuses anyone else); the provider names come from the system settings.
const session = useSession();
const systemAdmin = computed(() => isSystemAdmin(session.me.value));
const assistSystem = ref<SystemSettings | null>(null);
onMounted(async () => {
  valueSets.value = await loadValueSets(locale.value);
  if (systemAdmin.value) {
    const result = await getSystemSettings();
    if (result.ok) assistSystem.value = result.data;
  }
});
const assistOptions = computed(() => {
  const own = props.group.caseAssistSetting?.model ?? '';
  const usable = assistSystem.value?.caseAssistModels ?? [];
  const named = usable.map((p) => ({ value: p.name, label: t(p.external ? 'shell.settings.caseAssistModelExternal' : 'shell.settings.caseAssistModelLocal', { name: p.name }) }));
  return [
    { value: '', label: t('shell.settings.caseAssistModelDefault') },
    ...named,
    ...(own !== '' && !usable.some((p) => p.name === own) ? [{ value: own, label: own }] : []),
  ];
});

// R15: the expandable panels of the page. The first (Basics) starts open; the others open by themselves on an error or a change.
const sections = computed(() => [
  { key: 'basics', label: t('shell.settings.section.basics') },
  { key: 'cases', label: t('shell.settings.section.cases') },
  { key: 'comments', label: t('shell.settings.section.comments') },
  { key: 'tasks', label: t('shell.settings.section.tasks') },
  { key: 'other', label: t('shell.settings.section.other') },
]);
const messages = ref<Record<string, string>>({});
// A refusal that belongs to no field (someone else saved first: 409 Conflict.Concurrency, or the server was not reachable).
const general = ref('');
const saving = ref(false);
const saved = ref(false);
const modes: readonly BlindOpinionsMode[] = ['Never', 'Optional', 'Default'];
// W2: the case types are edited one per line.
const caseTypeLines = (text: string) => text.split('\n').map((line) => line.trim()).filter((line) => line !== '');
const fieldErrors = {
  'Group.NameRequired': 'shell.settings.error.nameRequired',
  'Group.NameLength': 'shell.settings.error.nameLength',
  'Group.NameTaken': 'shell.settings.error.nameTaken',
  'Group.DescriptionLength': 'shell.settings.error.descriptionLength',
  'Group.DescriptionLines': 'shell.settings.error.descriptionLines',
  'Group.CaseTemplateLength': 'shell.settings.error.caseTemplateLength',
  'Group.CaseTypeInvalid': 'shell.settings.error.caseTypeInvalid',
  'Group.TooManyCaseTypes': 'shell.settings.error.tooManyCaseTypes',
} as const;
// K1a: one plain switch per case-level comment type: the community's value, or on, or off for this group.
const switchKeys = {
  inherit: ['shell.settings.commentTypes.inherit', 'shell.settings.commentTypes.hint.inherit'],
  on: ['shell.settings.commentTypes.on', 'shell.settings.commentTypes.hint.on'],
  off: ['shell.settings.commentTypes.off', 'shell.settings.commentTypes.hint.off'],
} as const;
const ownOf = (type: CommentType) => props.group.commentTypes.find((entry) => entry.type === type)?.own ?? null;
const ownMorphologyOf = (type: CommentType) => props.group.commentTypes.find((entry) => entry.type === type)?.ownMorphology ?? null;
const morphologyKeys = {
  inherit: ['shell.settings.morphology.inherit', 'shell.settings.morphology.hint.inherit'],
  on: ['shell.settings.morphology.on', 'shell.settings.morphology.hint.on'],
  off: ['shell.settings.morphology.off', 'shell.settings.morphology.hint.off'],
} as const;
const setOf = (kind: 'morphology' | 'topography') => (kind === 'morphology' ? props.group.valueSets?.morphology : props.group.valueSets?.topography) ?? '';
const valueSetSetting = (kind: 'morphology' | 'topography', editable: boolean): SettingDescriptor => ({
  key: `${kind}ValueSet`, label: kind === 'morphology' ? t('shell.settings.valueSets.morphology') : t('shell.settings.valueSets.topography'),
  explanation: valueSets.value.length === 0
    ? t('shell.settings.valueSets.notLoaded')
    : kind === 'morphology' ? t('shell.settings.valueSets.morphologyHint') : t('shell.settings.valueSets.topographyHint'),
  control: 'select', value: setOf(kind), message: messages.value[`${kind}ValueSet`], editable: editable && valueSets.value.length > 0, section: kind === 'morphology' ? 'comments' : 'cases',
  options: valueSetOptions(valueSets.value, kind, setOf(kind), t('shell.settings.valueSets.inherit'), (id) => t('shell.settings.valueSets.gone', { id })),
});
// WSI1: Slide Scan upload of the group. Inherit shows what it comes to now; On is offered to the community's admins and system admins only (and while it is set), the server refuses it for anyone else.
const slideScanOptions = computed(() => {
  const own = props.group.slideScan?.own ?? null;
  // The server refuses a moderator's "inherit" that would raise the value that counts (the community is on and an admin set the group off): the option is not offered then.
  const mayInherit = props.group.access.canManage || !(props.group.slideScan?.community && own === false);
  const inherit = { value: 'inherit', label: t('shell.settings.slideScan.inherit'), explanation: t(props.group.slideScan?.community ? 'shell.settings.slideScan.hint.inheritOn' : 'shell.settings.slideScan.hint.inheritOff') };
  const on = { value: 'on', label: t('shell.settings.slideScan.on'), explanation: t('shell.settings.slideScan.hint.on') };
  const off = { value: 'off', label: t('shell.settings.slideScan.off'), explanation: t('shell.settings.slideScan.hint.off') };
  const offered = props.group.access.canManage || own === true ? [inherit, on, off] : [inherit, off];
  return mayInherit ? offered : offered.filter((option) => option.value !== 'inherit');
});

// CFIELD1: show case type / show subtitle of the group: as the community (with what that comes to now), on or off.
const caseFieldLabelKeys = { showCaseType: 'shell.settings.showCaseType.label', showSubtitle: 'shell.settings.showSubtitle.label' } as const;
const caseFieldSetting = (field: 'showCaseType' | 'showSubtitle', editable: boolean): SettingDescriptor => {
  const entry = props.group.caseFields?.[field];
  return {
    key: field, label: t(caseFieldLabelKeys[field]), explanation: t('shell.settings.caseField.explain'), control: 'options', value: switchOf(entry?.own), message: messages.value[field], editable, section: 'cases',
    options: [
      { value: 'inherit', label: t('shell.settings.caseField.inherit'), explanation: t(entry?.community === false ? 'shell.settings.caseField.hint.inheritOff' : 'shell.settings.caseField.hint.inheritOn') },
      { value: 'on', label: t('shell.settings.caseField.on'), explanation: t('shell.settings.caseField.hint.on') },
      { value: 'off', label: t('shell.settings.caseField.off'), explanation: t('shell.settings.caseField.hint.off') },
    ],
  };
};

const optionKeys = {
  Never: ['shell.settings.blind.Never', 'shell.settings.blind.hint.Never'],
  Optional: ['shell.settings.blind.Optional', 'shell.settings.blind.hint.Optional'],
  Default: ['shell.settings.blind.Default', 'shell.settings.blind.hint.Default'],
} as const;

const settings = computed<SettingDescriptor[]>(() => {
  const editable = props.group.access.canConfigure;
  return [
    {
      key: 'name', label: t('shell.settings.name'), explanation: t('shell.settings.nameHint'), control: 'text', value: props.group.name,
      maxLength: 100, message: messages.value.name, editable, section: 'basics',
    },
    {
      key: 'description', label: t('shell.settings.description'), explanation: t('shell.settings.descriptionHint'), control: 'shortText',
      value: props.group.description ?? '', maxLength: 200, message: messages.value.description, editable, section: 'basics',
    },
    {
      key: 'blindOpinions', label: t('shell.settings.blindLabel'), explanation: t('shell.settings.blindHint'), control: 'options',
      value: props.group.blindOpinions, message: messages.value.blindOpinions, editable, section: 'basics',
      options: modes.map((mode) => ({ value: mode, label: t(optionKeys[mode][0]), explanation: t(optionKeys[mode][1]) })),
    },
    {
      key: 'caseTemplate', label: t('shell.settings.caseTemplate'), explanation: t('shell.settings.caseTemplateHint'), control: 'longText',
      value: props.group.caseTemplate ?? '', maxLength: 4000, message: messages.value.caseTemplate, editable, section: 'cases',
    },
    {
      key: 'caseTypes', label: t('shell.settings.caseTypes'), explanation: t('shell.settings.caseTypesHint'), control: 'longText',
      value: props.group.caseTypes.join('\n'), maxLength: 1100, message: messages.value.caseTypes, editable, section: 'cases',
    },
    ...caseCommentTypes.map((type) => ({
      key: `commentType.${type}`, label: t('shell.settings.commentTypes.label', { type: t(commentTypeKeys[type]) }), explanation: t('shell.settings.commentTypes.explain'),
      control: 'options' as const, value: switchOf(ownOf(type)), message: messages.value[`commentType.${type}`], editable, section: 'comments',
      options: (['inherit', 'on', 'off'] as const).map((value) => ({ value, label: t(switchKeys[value][0]), explanation: t(switchKeys[value][1]) })),
    })),
    ...taskDescriptors(t, props.group.tasks, editable, messages.value, {
      inheritKey: 'shell.tasks.settings.asCommunity', inheritHintKey: 'shell.tasks.settings.asCommunityHint', emptyHintKey: 'shell.tasks.settings.emptyGroup',
    }).map((d) => ({ ...d, section: 'tasks' })),
    ...(systemAdmin.value
      ? [
        {
          key: 'caseAssist', label: t('shell.settings.caseAssist'), explanation: t('shell.settings.caseAssistHint'), control: 'options' as const,
          value: props.group.caseAssistSetting?.on ? 'on' : 'off', message: messages.value.caseAssist, editable, section: 'other',
          options: [{ value: 'off', label: t('shell.settings.caseAssistOff') }, { value: 'on', label: t('shell.settings.caseAssistOn') }],
        },
        {
          key: 'caseAssistModel', label: t('shell.settings.caseAssistModel'), explanation: t('shell.settings.caseAssistModelHint'), control: 'select' as const,
          value: props.group.caseAssistSetting?.model ?? '', message: messages.value.caseAssistModel, editable, options: assistOptions.value, section: 'other',
        },
      ]
      : []),
    {
      key: 'slideScan', label: t('shell.settings.slideScan.label'), explanation: t('shell.settings.slideScan.explain'), control: 'options' as const,
      value: switchOf(props.group.slideScan?.own), message: messages.value.slideScan, editable, section: 'cases',
      options: slideScanOptions.value,
    },
    caseFieldSetting('showCaseType', editable),
    caseFieldSetting('showSubtitle', editable),
    valueSetSetting('morphology', editable),
    valueSetSetting('topography', editable),
    ...caseCommentTypes.map((type) => ({
      key: `morphologyField.${type}`, label: t('shell.settings.morphology.label', { type: t(commentTypeKeys[type]) }), explanation: t('shell.settings.morphology.explain'),
      control: 'options' as const, value: switchOf(ownMorphologyOf(type)), message: messages.value[`morphologyField.${type}`], editable, section: 'comments',
      options: (['inherit', 'on', 'off'] as const).map((value) => ({ value, label: t(morphologyKeys[value][0]), explanation: t(morphologyKeys[value][1]) })),
    })),
  ];
});

const messageOf = (failure: { status: number; code: string | null }) => t(fieldErrors[failure.code as keyof typeof fieldErrors] ?? errorMessageKey(failure));

// One request per Save (X12): what changed, with the version the page was loaded with. Any refusal refuses all of it; nothing is saved.
const fieldOfCode: Readonly<Record<string, string>> = {
  'Group.NameRequired': 'name',
  'Group.NameLength': 'name',
  'Group.NameTaken': 'name',
  'Group.DescriptionLength': 'description',
  'Group.DescriptionLines': 'description',
  'Group.UnknownBlindMode': 'blindOpinions',
  'Group.BlindCasesExist': 'blindOpinions',
  'Group.CaseTemplateLength': 'caseTemplate',
  'Group.CaseTypeInvalid': 'caseTypes',
  'Group.TooManyCaseTypes': 'caseTypes',
  'Task.StrategyInvalid': taskKeys.strategy,
  'Task.TimeoutInvalid': taskKeys.timeout,
  'Task.MaxAttemptsInvalid': taskKeys.attempts,
  'Settings.CaseAssistModelUnknown': 'caseAssistModel',
};
// K1c: a refused value set id belongs to the kind that was changed (the server names no field).
const badSetKey = (changes: Record<string, string>) => (changes.morphologyValueSet !== undefined ? 'morphologyValueSet' : 'topographyValueSet');

function requestOf(changes: Record<string, string>): GroupSettingsChanges {
  const body: GroupSettingsChanges = {};
  if (changes.name !== undefined) body.name = changes.name;
  if (changes.description !== undefined) body.description = changes.description;
  if (changes.blindOpinions !== undefined) body.blindOpinions = changes.blindOpinions as BlindOpinionsMode;
  if (changes.caseTemplate !== undefined) body.caseTemplate = changes.caseTemplate;
  if (changes.caseTypes !== undefined) body.caseTypes = caseTypeLines(changes.caseTypes);
  for (const type of caseCommentTypes) {
    const value = changes[`commentType.${type}`];
    if (value !== undefined) (body.commentTypes ??= {})[type] = value as 'inherit' | 'on' | 'off';
  }

  for (const type of caseCommentTypes) {
    const value = changes[`morphologyField.${type}`];
    if (value !== undefined) (body.morphologyField ??= {})[type] = value as 'inherit' | 'on' | 'off';
  }

  const tasks = taskBlock(changes, props.group.tasks).block;
  if (tasks) body.tasks = tasks;
  if (changes.morphologyValueSet !== undefined) body.morphologyValueSet = changes.morphologyValueSet;
  if (changes.topographyValueSet !== undefined) body.topographyValueSet = changes.topographyValueSet;
  if (changes.caseAssist !== undefined) body.caseAssist = changes.caseAssist === 'on';
  if (changes.caseAssistModel !== undefined) body.caseAssistModel = changes.caseAssistModel;
  if (changes.slideScan !== undefined) body.slideScan = changes.slideScan as 'inherit' | 'on' | 'off';
  if (changes.showCaseType !== undefined) body.showCaseType = changes.showCaseType as 'inherit' | 'on' | 'off';
  if (changes.showSubtitle !== undefined) body.showSubtitle = changes.showSubtitle as 'inherit' | 'on' | 'off';

  return body;
}

async function save(changes: Record<string, string>) {
  messages.value = Object.fromEntries(Object.entries(taskBlock(changes, props.group.tasks).messages).map(([field, key]) => [field, t(key)]));
  general.value = '';
  saved.value = false;
  // A task number that is no whole number in its range is not sent; its field says why.
  if (Object.keys(messages.value).length > 0) return;
  saving.value = true;
  const result = await saveGroupSettings(props.group.id, props.group.version, requestOf(changes));
  saving.value = false;
  if (result.ok) {
    emit('saved', result.data);
    saved.value = true;
    return;
  }

  if (result.code === 'ValueSet.Unknown') {
    messages.value[badSetKey(changes)] = t(errorMessageKey(result));
    return;
  }

  const field = fieldOfCode[result.code ?? ''];
  if (!field) {
    general.value = t(errorMessageKey(result));
    return;
  }

  messages.value[field] = result.code === 'Group.BlindCasesExist'
    ? t(errorMessageKey(result), { n: String(result.extensions?.count ?? '') })
    : messageOf(result);
}
</script>

<template>
  <SettingsPanel :settings="settings" :sections="sections" :saving="saving" :saved="saved" :sticky="sticky" :failure="sticky ? general : ''" @save="save" @cancel="emit('cancel')">
    <p v-if="general && !sticky" class="err" role="alert" data-testid="settings-general">{{ general }}</p>
    <p class="later">{{ t('shell.settings.later') }}</p>
  </SettingsPanel>
</template>
