<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import SwitchControl from '../admin/SwitchControl.vue';
import type { QuestionnaireLinks, UsageLinks } from '../api/questionnaireLinks';
import { usages, type QuestionnaireUsage } from '../api/questionnaires';
import Icon from '../components/Icon.vue';
import {
  droppedInactive, inheritedUsage, overrideFrom, unlinkedChoices, usageOf, withAdded, withMoved, withRemoved, withRow,
  type LinkDraft, type LinkRow, type UsageDraft,
} from './linkDraft';

// The links of a community or a group, per usage (api-for-ui.md §7l): the linked questionnaires in priority order, an add picker, and on a community
// the body site filter. A group per usage inherits the community's list (read only) or overrides it with its own. The page owns the draft and the one Save.
const props = defineProps<{ view: QuestionnaireLinks; draft: LinkDraft; owner: 'community' | 'group'; disabled?: boolean }>();
const emit = defineEmits<{ 'update:draft': [value: LinkDraft] }>();
const { t } = useI18n();
const picked = ref<Partial<Record<QuestionnaireUsage, string>>>({});
const dropped = ref<Partial<Record<QuestionnaireUsage, number>>>({});

const usageLabel = (usage: QuestionnaireUsage) => ({
  CaseDescription: t('questionnaire.usages.CaseDescription'),
  Annotation: t('questionnaire.usages.Annotation'),
  FollowUp: t('questionnaire.usages.FollowUp'),
  FinalAssessment: t('questionnaire.usages.FinalAssessment'),
}[usage]);
const sections = computed(() => usages.map((usage) => ({ usage, info: usageOf(props.view, usage) as UsageLinks })));

function update(usage: QuestionnaireUsage, value: UsageDraft) {
  emit('update:draft', { ...props.draft, [usage]: value });
}

function add(usage: QuestionnaireUsage, info: UsageLinks) {
  const choice = info.choices.find((c) => c.id === picked.value[usage]);
  if (!choice) return;
  update(usage, withAdded(props.draft[usage], choice));
  picked.value[usage] = '';
}

function overrides(usage: QuestionnaireUsage, info: UsageLinks, on: boolean) {
  if (!on) {
    dropped.value[usage] = 0;
    update(usage, inheritedUsage());
    return;
  }

  const inherited = info.inheritedLinks ?? [];
  dropped.value[usage] = droppedInactive(inherited);
  update(usage, overrideFrom(inherited));
}

function toggleSite(usage: QuestionnaireUsage, index: number, row: LinkRow, site: string) {
  const filter = row.bodySiteFilter.includes(site) ? row.bodySiteFilter.filter((s) => s !== site) : [...row.bodySiteFilter, site];
  update(usage, withRow(props.draft[usage], index, { bodySiteFilter: filter }));
}

const sitesOf = (row: LinkRow) => [...new Set([...row.bodySites, ...row.bodySiteFilter])];
</script>

<template>
  <div class="qle" data-testid="link-editor">
    <section v-for="{ usage, info } in sections" :key="usage" class="qlu" :data-testid="`links-${usage}`">
      <header class="qlh">
        <h3>{{ usageLabel(usage) }}</h3>
        <label v-if="owner === 'group'" class="qlsw">
          <SwitchControl
            :model-value="!draft[usage].inherits" :label="t('questionnaire.links.ownList')" :disabled="disabled"
            :testid="`links-${usage}-override`" @update:model-value="(on: boolean) => overrides(usage, info, on)"
          />
          <span>{{ draft[usage].inherits ? t('questionnaire.links.inherits') : t('questionnaire.links.overrides') }}</span>
        </label>
      </header>

      <template v-if="owner === 'group' && draft[usage].inherits">
        <p class="hint" data-testid="links-from-community">{{ t('questionnaire.links.fromCommunity') }}</p>
        <ol v-if="info.inheritedLinks?.length" class="qll">
          <li v-for="link in info.inheritedLinks" :key="link.questionnaireId" class="qlr ro" data-testid="link-inherited">
            <span class="qln">{{ link.name }}</span>
            <span v-if="!link.active" class="bd off">{{ t('questionnaire.chip.inactive') }}</span>
          </li>
        </ol>
        <p v-else class="hint" data-testid="links-empty">{{ t('questionnaire.links.emptyInherited') }}</p>
      </template>

      <template v-else>
        <p v-if="owner === 'group' && dropped[usage]" class="hint" role="status" data-testid="links-dropped">{{ t('questionnaire.links.dropped', dropped[usage]!) }}</p>
        <p v-if="owner === 'group'" class="hint">{{ t('questionnaire.links.noFilters') }}</p>
        <div v-if="draft[usage].links.length" class="qlscroll">
          <table class="admintable qltable" data-testid="link-table">
            <thead>
              <tr>
                <th scope="col">{{ t('questionnaire.links.title') }}</th>
                <th v-if="owner === 'community'" scope="col">{{ t('questionnaire.links.sites') }}</th>
                <th scope="col"><span class="sr-only">{{ t('questionnaire.links.actions') }}</span></th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(row, index) in draft[usage].links" :key="row.questionnaireId" data-testid="link-row">
                <td class="qltitle">
                  <span class="qln qlname" data-testid="link-name" :title="row.name">{{ row.name }}</span>
                  <span v-if="!row.active" class="bd off" data-testid="link-inactive">{{ t('questionnaire.links.inactiveNote') }}</span>
                </td>
                <td v-if="owner === 'community'" class="qlsites" data-testid="link-sites">
                  <span v-if="!sitesOf(row).length" class="hint">{{ t('questionnaire.links.sitesNone') }}</span>
                  <div v-else class="qlchips" role="group" :aria-label="t('questionnaire.links.sites')" :title="row.bodySiteFilter.length ? t('questionnaire.links.sitesOnly') : undefined">
                    <button
                      v-for="site in sitesOf(row)" :key="site" type="button" class="chip" :class="{ on: row.bodySiteFilter.includes(site) }"
                      :aria-pressed="row.bodySiteFilter.includes(site)" :disabled="disabled" data-testid="link-site" @click="toggleSite(usage, index, row, site)"
                    >
                      <Icon v-if="row.bodySiteFilter.includes(site)" name="check" size="14" />{{ site }}
                    </button>
                    <span v-if="!row.bodySiteFilter.length" class="hint" data-testid="link-sites-all">{{ t('questionnaire.links.sitesAll') }}</span>
                  </div>
                </td>
                <td class="qlbtns">
                  <button type="button" class="sbtn sm" :disabled="disabled || index === 0" :aria-label="t('questionnaire.links.moveUp', { name: row.name })" data-testid="link-up" @click="update(usage, withMoved(draft[usage], index, -1))"><Icon name="arrow_upward" size="18" /></button>
                  <button type="button" class="sbtn sm" :disabled="disabled || index === draft[usage].links.length - 1" :aria-label="t('questionnaire.links.moveDown', { name: row.name })" data-testid="link-down" @click="update(usage, withMoved(draft[usage], index, 1))"><Icon name="arrow_downward" size="18" /></button>
                  <button type="button" class="sbtn dng sm" :disabled="disabled" :aria-label="t('questionnaire.links.remove', { name: row.name })" data-testid="link-remove" @click="update(usage, withRemoved(draft[usage], index))"><Icon name="close" size="18" /></button>
                </td>
              </tr>
            </tbody>
          </table>
        </div>
        <p v-else class="hint" data-testid="links-empty">{{ t('questionnaire.links.empty') }}</p>

        <div class="qladd">
          <select
            v-model="picked[usage]" class="inp" :disabled="disabled || unlinkedChoices(info.choices, draft[usage].links).length === 0"
            :aria-label="t('questionnaire.links.addLabel', { usage: usageLabel(usage) })" data-testid="link-pick"
          >
            <option value="">{{ unlinkedChoices(info.choices, draft[usage].links).length ? t('questionnaire.links.pick') : t('questionnaire.links.noChoices') }}</option>
            <option v-for="choice in unlinkedChoices(info.choices, draft[usage].links)" :key="choice.id" :value="choice.id">{{ choice.name }}</option>
          </select>
          <button type="button" class="sbtn" :disabled="disabled || !picked[usage]" data-testid="link-add" @click="add(usage, info)">{{ t('questionnaire.links.add') }}</button>
        </div>
      </template>
    </section>
  </div>
</template>

<style scoped>
.qlu { border-top: 1px solid var(--line); padding: 12px 0; }
.qlu:first-child { border-top: 0; }
.qlh { display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; }
.qlh h3 { margin: 0; font-size: 14px; }
.qlsw { display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 400; margin: 0; }
.qll { list-style: none; margin: 8px 0; padding: 0; display: grid; gap: 8px; }
.qlr.ro { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; border: 1px solid var(--line); border-radius: 8px; padding: 8px 10px; background: var(--surface-2); }
.qln { font-weight: 600; overflow-wrap: anywhere; }
.qlscroll { overflow-x: auto; margin: 8px 0; }
.qltable td { vertical-align: middle; }
.qltitle { width: 99%; min-width: 14rem; }
/* the full name is shown: one line where there is room, wrapped to two lines where not (never cut) */
.qlname { display: inline-block; vertical-align: middle; overflow-wrap: break-word; }
.qlsites { width: 1%; }
.qlchips { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; max-width: 22rem; }
.qlbtns { white-space: nowrap; text-align: right; }
/* phone: a row stacks (title and buttons on the first line, the sites below) instead of scrolling the buttons out of sight */
@media (max-width: 760px) {
  .qltable, .qltable tbody { display: block; }
  .qltable thead { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); }
  .qltable tr { display: grid; grid-template-columns: 1fr auto; align-items: center; border-bottom: 1px solid var(--line); }
  .qltable td { border-bottom: 0; }
  .qltitle { width: auto; min-width: 0; grid-column: 1; grid-row: 1; }
  .qlname { overflow-wrap: anywhere; }
  .qlbtns { grid-column: 2; grid-row: 1; }
  .qlsites { grid-column: 1 / -1; grid-row: 2; width: auto; padding-top: 0; }
  .qlchips { max-width: none; }
}
.qladd { display: flex; gap: 8px; flex-wrap: wrap; align-items: center; margin-top: 8px; }
.qladd .inp { flex: 1 1 200px; min-width: 0; width: min(100%, 36rem); max-width: min(100%, 36rem); }
.chip { font: inherit; font-size: 12.5px; padding: 1px 9px; border-radius: 12px; border: 1px solid var(--line); background: var(--surface); color: var(--text-2); cursor: pointer; display: inline-flex; align-items: center; gap: 3px; }
.chip:hover:not(:disabled) { border-color: var(--accent); color: var(--accent); }
.chip:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.chip.on { background: var(--accent); border-color: var(--accent); color: #fff; }
.chip.on:hover:not(:disabled) { color: #fff; filter: brightness(1.1); }
.chip:disabled { opacity: .5; cursor: default; }
</style>
