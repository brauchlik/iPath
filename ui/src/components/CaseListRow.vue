<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { caseDisplayTitle } from '../content/caseSummary';
import type { CaseListItem } from '../api/types';
import type { RowColumns } from '../content/caseListColumns';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import Icon from './Icon.vue';
import PersonName from './PersonName.vue';

// The one row of every case list (mockup 24, R47): Group > cases, My cases, New cases and New comments. The grid comes from the list
// (CaseList.vue: `four` with the Accession / Body site column, `three` without), the container width picks 4, 3 or 2 columns. Only
// the title is a link (stretched over the row, so the row is one target); a missing value draws nothing. `showGroup`: lists over all groups.
// phoneLayout (the app, and the web UI on a phone under 560 px): two lines, the title and under it the group (across-groups lists) on the left and the sender (right-aligned, no "from"), the date and the counts on the right (UIMOB3); the web UI above that keeps its container-width layout.
const props = defineProps<{ item: CaseListItem; columns: RowColumns; showGroup: boolean; highlight: boolean; phoneLayout?: boolean }>();
const { t, locale } = useI18n();

// A draft opens on its case page in the edit form (as in My drafts, WIZ4b), every other case on its case page.
const link = computed(() => (props.item.state === 'Draft' ? `/cases/${props.item.id}?edit=1` : `/cases/${props.item.id}`));
const date = computed(() => formatShortDate(props.item.enteredOn, locale.value as Locale));
const site = computed(() => [props.item.bodySiteTitle, props.item.bodySiteCode].filter(Boolean) as string[]);
const accession = computed(() => (props.columns.accession ? props.item.accessionNo : null));
const bodySite = computed(() => (props.columns.bodySite && props.item.bodySiteCode ? site.value : null));
const qualifierText = computed(() => (props.item.bodySiteQualifiers ?? []).map((q) => q.title ?? q.code).join(' · '));
const type = computed(() => (props.columns.type ? props.item.caseType : null));
const images = computed(() => props.item.imageCount ?? 0);
const comments = computed(() => props.item.commentCount ?? 0);
</script>

<template>
  <li
    class="crow" :class="{ unseen: item.isNew, hl: highlight, draft: item.state === 'Draft', pl: phoneLayout }"
    :data-case="item.id" :aria-current="highlight ? 'true' : undefined"
  >
    <span class="icons">
      <span
        v-if="item.state === 'Draft'" class="ico sti" :title="t('shell.drafts.draftTip')" role="img" :aria-label="t('shell.drafts.draftTip')"
        data-testid="icon-draft"
      ><Icon name="edit" size="14" /></span>
      <span v-if="item.isNew" class="ico nw" :title="t('shell.caseList.newCase')" role="img" :aria-label="t('shell.caseList.newCase')" data-testid="icon-new" />
      <span
        v-if="item.newComments > 0" class="ico nc" :title="t('shell.caseList.newComments', item.newComments)" role="img"
        :aria-label="t('shell.caseList.newComments', item.newComments)" data-testid="icon-comments"
      ><Icon name="comment" size="14" /></span>
    </span>
    <span class="t">
      <template v-if="item.canOpen === false">
        <span class="title" data-testid="row-no-access">{{ caseDisplayTitle(item, t) }}</span>
        <span class="sub">{{ t('shell.caseList.noAccess') }}</span>
      </template>
      <RouterLink v-else class="title" :to="link">{{ caseDisplayTitle(item, t) }}</RouterLink>
      <span v-if="item.subtitle" class="subtitle" data-testid="row-subtitle">{{ item.subtitle }}</span>
      <span v-if="accession || bodySite" class="sec" data-testid="row-second-line">
        <span v-if="accession" class="acc">{{ accession }}</span>
        <span v-if="accession && bodySite" class="dot" aria-hidden="true">·</span>
        <span v-if="bodySite">{{ site[0] }}<span v-if="site.length > 1" class="cd"> {{ site[1] }}</span><span v-if="qualifierText" class="cd"> · {{ qualifierText }}</span></span>
      </span>
    </span>
    <span class="c2">
      <PersonName class="who" :person="item.owner" />
      <span v-if="type" class="ty" data-testid="row-type">{{ type }}</span>
      <span v-if="showGroup && item.groupName" class="grp" data-testid="row-group">{{ item.groupName }}</span>
    </span>
    <span v-if="columns.detail" class="c1" data-testid="row-detail">
      <span v-if="accession" class="acc">{{ accession }}</span>
      <span v-if="bodySite" class="st">{{ site[0] }}<span v-if="site.length > 1" class="cd"> {{ site[1] }}</span><span v-if="qualifierText" class="cd"> · {{ qualifierText }}</span></span>
    </span>
    <span class="c3">
      <time class="date" :datetime="item.enteredOn">{{ date }}</time>
      <span v-if="images > 0 || comments > 0" class="cn">
        <span v-if="images > 0" class="cnt" role="img" :aria-label="t('shell.caseList.images', images)" data-testid="row-images">
          <Icon name="image" />{{ images }}
        </span>
        <span v-if="comments > 0" class="cnt" role="img" :aria-label="t('shell.caseList.comments', comments)" data-testid="row-comments">
          <Icon name="comment" />{{ comments }}
        </span>
      </span>
    </span>
  </li>
</template>
