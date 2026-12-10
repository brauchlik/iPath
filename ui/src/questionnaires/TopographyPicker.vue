<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { searchValueSet, type ValueSetCode } from '../api/valueSets';
import { ensureTitles, frequentSites as defaultFrequentSites, rememberTitle, titleOf, topographyPattern } from '../content/valueSets';
import Icon from '../components/Icon.vue';

// K1c, the one picker for a topography code (the body site; W2 mockup 17 variant 3, page 1) over the topography value set of the case's group. The
// value set is a tree: browse it (the left column on a wide screen, one list with a breadcrumb on a phone: a heading, a site, a sub-site) or narrow
// it down with the search, which finds any level. A row marks the site; its ✓ picks and continues. Only the code is stored. When the server holds
// no such value set (no folder configured), the box takes the code as typed and only the pattern is checked.
// frequentSites: the chips above the tree (codes; each shows only when the value set holds it); production uses the default list.
// multiple: the admin form picks several sites (a pick toggles in selected, nothing is chosen or skipped); the wizard picks one.
// AI1b: aiBadge marks the selected site as the AI's ("suggested by AI"; its ✕ clears both); chip is the AI's site when the user already marked another (a tap marks it, ✕ hides it).
const props = withDefaults(defineProps<{ site: string | null; summary: string; valueSet: string | null | undefined; frequentSites?: readonly string[]; multiple?: boolean; selected?: readonly string[]; aiBadge?: boolean; chip?: string | null }>(), { frequentSites: () => defaultFrequentSites, multiple: false, selected: () => [], aiBadge: false, chip: null });
const emit = defineEmits<{ mark: [code: string]; pick: [code: string]; skip: []; clear: []; hideChip: [] }>();
const { t, locale } = useI18n();

const query = ref('');
const results = ref<ValueSetCode[]>([]);
// The trail of opened nodes, top first; the children of each node are asked for once.
const levels = ref<ValueSetCode[]>([]);
const children = reactive(new Map<string, ValueSetCode[]>());
const unavailable = ref(!props.valueSet);
const typedCode = ref('');
const settledFor = ref('');
const desktop = ref(true);
let media: MediaQueryList | null = null;
let timer: ReturnType<typeof setTimeout> | undefined;
let latest = 0;
const follow = (event: MediaQueryListEvent | MediaQueryList) => { desktop.value = event.matches; };
onMounted(() => {
  media = window.matchMedia('(min-width: 768px)');
  follow(media);
  media.addEventListener('change', follow);
  void start();
});
onBeforeUnmount(() => {
  media?.removeEventListener('change', follow);
  clearTimeout(timer);
});

const isOn = (code: string) => (props.multiple ? props.selected.includes(code) : props.site === code);
const markIt = (code: string) => (props.multiple ? emit('pick', code) : emit('mark', code));
const searching = computed(() => query.value.trim().length >= 2);
const settled = computed(() => settledFor.value === query.value.trim());
const roots = computed(() => children.get('') ?? []);
const last = computed(() => levels.value[levels.value.length - 1] ?? null);
const rows = computed(() => (last.value ? (children.get(last.value.code) ?? []) : []));
const showChips = computed(() => desktop.value || levels.value.length === 0);
const frequent = computed(() => props.frequentSites.filter((code) => titleOf(props.valueSet, locale.value, code) !== ''));
const siteTitle = computed(() => (props.site ? titleOf(props.valueSet, locale.value, props.site) : ''));
const looksBad = computed(() => typedCode.value !== '' && !topographyPattern.test(typedCode.value.toUpperCase()));

// A node's children, all pages of them (the server caps a page), once.
async function loadChildren(parent: string): Promise<void> {
  if (!props.valueSet || children.has(parent)) return;
  const all: ValueSetCode[] = [];
  for (let page = 0; page < 6; page++) {
    const result = await searchValueSet(props.valueSet, locale.value, { parent: parent || undefined, skip: all.length, take: 50 });
    if (!result.ok) {
      if (result.status === 404 || result.status === 0) unavailable.value = true;
      return;
    }

    all.push(...result.data.items);
    result.data.items.forEach((item) => rememberTitle(props.valueSet!, locale.value, item.code, item.title));
    if (all.length >= result.data.total || result.data.items.length === 0) break;
  }

  children.set(parent, all);
}

async function start() {
  if (!props.valueSet) return;
  await loadChildren('');
  void ensureTitles(props.valueSet, locale.value, [...props.frequentSites, ...(props.site ? [props.site] : [])]);
}

watch(() => [props.valueSet, locale.value] as const, () => {
  children.clear();
  levels.value = [];
  unavailable.value = !props.valueSet;
  void start();
});
watch(() => props.site, (code) => { if (code) void ensureTitles(props.valueSet, locale.value, [code]); }, { immediate: true });
watch(() => props.chip, (code) => { if (code) void ensureTitles(props.valueSet, locale.value, [code]); }, { immediate: true });

async function open(node: ValueSetCode, depth: number) {
  levels.value = [...levels.value.slice(0, depth), node];
  await loadChildren(node.code);
  // R45: a region with a single entry that has sub-sites (Breast, C50) opens that entry by itself, so its sub-sites show without another click.
  const only = children.get(node.code);
  if (only?.length === 1 && only[0]!.hasChildren && levels.value[depth] === node) await open(only[0]!, depth + 1);
}

function back(depth: number) {
  levels.value = levels.value.slice(0, depth);
}

function clear() {
  query.value = '';
  levels.value = [];
  typedCode.value = '';
  emit('clear');
}

watch(query, () => {
  clearTimeout(timer);
  if (!searching.value || !props.valueSet) {
    results.value = [];
    return;
  }

  timer = setTimeout(async () => {
    const mine = ++latest;
    const asked = query.value.trim();
    const result = await searchValueSet(props.valueSet!, locale.value, { q: asked, take: 8 });
    if (mine !== latest) return;
    if (!result.ok && (result.status === 404 || result.status === 0)) unavailable.value = true;
    results.value = result.ok ? result.data.items : [];
    settledFor.value = result.ok ? asked : '';
    if (result.ok) result.data.items.forEach((item) => rememberTitle(props.valueSet!, locale.value, item.code, item.title));
  }, 200);
});

const searchBox = ref<HTMLInputElement | null>(null);

function emptySearch() {
  query.value = '';
  searchBox.value?.focus();
}

function pickTyped() {
  const code = typedCode.value.trim().toUpperCase();
  if (topographyPattern.test(code)) emit('pick', code);
}

const crumbs = computed(() => levels.value.map((node, i) => ({ depth: i + 1, name: node.title })));
const pathOf = (item: ValueSetCode) => item.path.join(' › ');
const zoomOrMark = (row: ValueSetCode, depth: number) => (row.hasChildren ? void open(row, depth) : row.pickable ? markIt(row.code) : undefined);
</script>

<template>
  <div class="sitepick" data-testid="site-picker">
    <div v-if="site" class="chosen" data-testid="site-chosen">
      <span>{{ t('shell.wizard.forms.selected') }} <b v-if="siteTitle">{{ siteTitle }}</b> <code>{{ site }}</code> <em v-if="aiBadge" class="aibadge" data-testid="site-ai-badge">✦ {{ t('shell.wizard.ai.siteBadge') }}</em> · {{ summary }}</span>
      <button type="button" class="link" data-testid="site-clear" @click="clear">{{ t('shell.wizard.forms.clear') }}</button>
      <button type="button" class="use" :title="t('shell.wizard.forms.accept')" :aria-label="t('shell.wizard.forms.accept')" data-testid="site-accept" @click="emit('pick', site)">
        <Icon name="check" size="20" />
      </button>
    </div>
    <div v-if="chip" class="aichip" data-testid="site-ai-chip">
      <button type="button" class="chip" @click="emit('mark', chip)">{{ t('shell.wizard.ai.siteChip', { name: titleOf(valueSet, locale, chip) || chip, code: chip }) }}</button>
      <button type="button" class="chiphide" :title="t('shell.wizard.ai.chipHide')" :aria-label="t('shell.wizard.ai.chipHide')" data-testid="site-ai-chip-hide" @click="emit('hideChip')"><Icon name="close" size="16" /></button>
    </div>
    <template v-if="unavailable">
      <p class="muted" role="status" data-testid="site-unavailable">{{ t('shell.wizard.forms.listUnavailable') }}</p>
      <div class="srow" data-testid="site-plain-row">
        <input
          v-model="typedCode" class="inp" :placeholder="t('shell.wizard.forms.codePlaceholder')" :aria-label="t('shell.wizard.forms.codeLabel')" :aria-invalid="looksBad ? 'true' : undefined"
          autocomplete="off" data-testid="site-plain" @keydown.enter.prevent="pickTyped"
        >
        <button type="button" class="use" :disabled="looksBad || typedCode === ''" :aria-label="t('shell.wizard.forms.accept')" data-testid="site-plain-pick" @click="pickTyped">
          <Icon name="check" size="20" />
        </button>
        <button v-if="!multiple" type="button" class="wbtn" :title="t('shell.wizard.forms.skipHint')" data-testid="site-skip" @click="emit('skip')">{{ t('shell.wizard.forms.skip') }} <Icon name="chevron_right" size="18" /></button>
      </div>
      <p v-if="looksBad" class="muted" role="alert" data-testid="site-code-invalid">{{ t('shell.wizard.forms.codeInvalid') }}</p>
    </template>
    <template v-else>
      <div class="srow">
        <span class="qwrap">
          <input ref="searchBox" v-model="query" class="inp" type="search" :placeholder="t('shell.wizard.forms.searchPlaceholder')" :aria-label="t('shell.wizard.forms.search')" data-testid="site-search">
          <button v-if="query" type="button" class="qclr" :title="t('shell.wizard.forms.emptySearch')" :aria-label="t('shell.wizard.forms.emptySearch')" @click="emptySearch"><Icon name="close" size="18" /></button>
        </span>
        <button v-if="!multiple" type="button" class="wbtn" :title="t('shell.wizard.forms.skipHint')" data-testid="site-skip" @click="emit('skip')">{{ t('shell.wizard.forms.skip') }} <Icon name="chevron_right" size="18" /></button>
      </div>
      <template v-if="searching">
        <div v-if="results.length" class="res" data-testid="site-results">
          <button v-for="item in results" :key="item.code" type="button" class="tile" :class="{ on: isOn(item.code) }" :disabled="!item.pickable" :title="t('shell.wizard.forms.pickHint')" @click="emit('pick', item.code)">
            <span class="rn">{{ item.title }}<code>{{ item.code }}</code></span>
            <span class="path">{{ pathOf(item) }}</span>
          </button>
        </div>
        <p v-else-if="settled" class="muted" role="status" data-testid="site-nomatch">{{ t('shell.wizard.forms.noMatch', { query: query.trim() }) }}</p>
      </template>
      <template v-else>
        <div v-if="showChips && frequent.length" class="chips freq" data-testid="site-frequent">
          <button v-for="code in frequent" :key="code" type="button" class="chip" :class="{ on: isOn(code) }" :aria-pressed="isOn(code)" @click="markIt(code)">
            {{ titleOf(valueSet, locale, code) }}
          </button>
        </div>
        <div v-if="desktop" class="cols">
          <div class="lvl left" data-testid="site-regions">
            <div v-for="r in roots" :key="r.code" class="lrow par" :class="{ cur: levels[0]?.code === r.code }">
              <button type="button" class="lmain" @click="open(r, 0)"><span class="tl">{{ r.title }}</span><span class="zoom" aria-hidden="true"><Icon name="chevron_right" size="18" /></span></button>
            </div>
          </div>
          <div>
            <template v-if="last">
              <div class="crumbs">
                <template v-for="(crumb, i) in crumbs" :key="crumb.depth">
                  <Icon v-if="i > 0" name="chevron_right" size="16" />
                  <button v-if="i < crumbs.length - 1" type="button" class="link" @click="back(crumb.depth)">{{ crumb.name }}</button>
                  <b v-else>{{ crumb.name }}</b>
                </template>
              </div>
              <div class="lvl" data-testid="site-level">
                <div v-if="levels.length > 1 && last.pickable" class="lrow whole" :class="{ on: isOn(last.code) }">
                  <button type="button" class="lmain" @click="markIt(last.code)">
                    <span class="tl2"><span class="tl">{{ t('shell.wizard.forms.allOf') }} <b>{{ last.title }}</b> <small class="muted">{{ t('shell.wizard.forms.notMoreSpecific') }}</small></span><small class="cd ph">{{ last.code }}</small></span>
                    <code>{{ last.code }}</code><span class="zoom" />
                  </button>
                  <button type="button" class="use" :title="t('shell.wizard.forms.pickHint')" :aria-label="t('shell.wizard.forms.pickNamed', { name: last.title })" @click="emit('pick', last.code)">
                    <Icon name="check" size="20" />
                  </button>
                </div>
                <div v-for="row in rows" :key="row.code" class="lrow" :class="{ par: row.hasChildren, on: isOn(row.code) }">
                  <button type="button" class="lmain" @click="zoomOrMark(row, levels.length)">
                    <span class="tl2"><span class="tl" :title="row.title">{{ row.title }}</span><small class="cd ph">{{ row.code }}</small></span>
                    <code>{{ row.code }}</code><span class="zoom" aria-hidden="true"><Icon v-if="row.hasChildren" name="chevron_right" size="18" /></span>
                  </button>
                  <button v-if="row.pickable" type="button" class="use" :title="t('shell.wizard.forms.pickHint')" :aria-label="t('shell.wizard.forms.pickNamed', { name: row.title })" @click="emit('pick', row.code)">
                    <Icon name="check" size="20" />
                  </button>
                </div>
              </div>
            </template>
            <div v-else class="hint">{{ t('shell.wizard.forms.chooseRegion') }}</div>
          </div>
        </div>
        <template v-else>
          <div class="crumbs">
            <button v-if="levels.length" type="button" class="link" @click="back(0)">{{ t('shell.wizard.forms.allRegions') }}</button>
            <b v-else>{{ t('shell.wizard.forms.allRegions') }}</b>
            <template v-for="(crumb, i) in crumbs" :key="crumb.depth">
              <Icon name="chevron_right" size="16" />
              <button v-if="i < crumbs.length - 1" type="button" class="link" @click="back(crumb.depth)">{{ crumb.name }}</button>
              <b v-else>{{ crumb.name }}</b>
            </template>
          </div>
          <div class="lvl" data-testid="site-level">
            <template v-if="!last">
              <div v-for="r in roots" :key="r.code" class="lrow par">
                <button type="button" class="lmain" @click="open(r, 0)"><span class="tl">{{ r.title }}</span><span class="zoom" aria-hidden="true"><Icon name="chevron_right" size="18" /></span></button>
                <span class="use-gap" />
              </div>
            </template>
            <template v-else>
              <div v-if="levels.length > 1 && last.pickable" class="lrow whole" :class="{ on: isOn(last.code) }">
                <button type="button" class="lmain" @click="markIt(last.code)">
                  <span class="tl2"><span class="tl">{{ t('shell.wizard.forms.allOf') }} <b>{{ last.title }}</b> <small class="muted">{{ t('shell.wizard.forms.notMoreSpecific') }}</small></span><small class="cd ph">{{ last.code }}</small></span>
                  <code>{{ last.code }}</code><span class="zoom" />
                </button>
                <button type="button" class="use" :aria-label="t('shell.wizard.forms.pickNamed', { name: last.title })" @click="emit('pick', last.code)">
                  <Icon name="check" size="20" />
                </button>
              </div>
              <div v-for="row in rows" :key="row.code" class="lrow" :class="{ par: row.hasChildren, on: isOn(row.code) }">
                <button type="button" class="lmain" @click="zoomOrMark(row, levels.length)">
                  <span class="tl2"><span class="tl">{{ row.title }}</span><small class="cd ph">{{ row.code }}</small></span>
                  <code>{{ row.code }}</code><span class="zoom" aria-hidden="true"><Icon v-if="row.hasChildren" name="chevron_right" size="18" /></span>
                </button>
                <button v-if="row.pickable" type="button" class="use" :aria-label="t('shell.wizard.forms.pickNamed', { name: row.title })" @click="emit('pick', row.code)">
                  <Icon name="check" size="20" />
                </button>
              </div>
            </template>
          </div>
        </template>
      </template>
    </template>
  </div>
</template>
