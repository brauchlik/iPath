<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import type { ApiFailure } from '../api/http';

// The amber "+ Add ..." autocomplete of the membership grid (mockup 14): one request at a time, debounced, and a refusal shown
// next to the option. A picked option goes to the grid, which asks for the role in a short dialog and saves; nothing is saved here.
export interface AddOption {
  key: string;
  label: string;
  detail: string;
  // ok: can be added; banned: banned here (refused); listed: already a member (an active row, as the list shows); inherit: members come from the community.
  state: 'ok' | 'banned' | 'listed' | 'inherit';
  data: unknown;
}

const props = defineProps<{
  placeholder: string;
  minLength: number;
  find: (text: string, allUsers: boolean) => Promise<{ ok: true; options: AddOption[] } | ApiFailure>;
  allUsersLabel?: string;
  testid: string;
}>();
const emit = defineEmits<{ pick: [option: AddOption] }>();
const { t } = useI18n();

const text = ref('');
const allUsers = ref(false);
const options = ref<AddOption[]>([]);
const open = ref(false);
const active = ref(-1);
const message = ref('');
const busy = ref(false);
let timer: ReturnType<typeof setTimeout> | undefined;
let asked = '';
let dead = false;

const enough = computed(() => text.value.trim().length >= props.minLength);
const stateText = (state: AddOption['state']) => {
  if (state === 'banned') return t('membership.add.banned');
  if (state === 'listed') return t('membership.add.listed');
  if (state === 'inherit') return t('membership.add.inherit');
  return '';
};

async function run() {
  const wanted = `${text.value.trim()}|${allUsers.value}`;
  if (busy.value || !enough.value || wanted === asked) return;
  busy.value = true;
  asked = wanted;
  const result = await props.find(text.value.trim(), allUsers.value);
  busy.value = false;
  if (dead) return;
  if (result.ok) {
    options.value = result.options;
    message.value = result.options.length === 0 ? t('membership.add.none') : '';
    active.value = result.options.findIndex((o) => o.state === 'ok');
  } else {
    options.value = [];
    message.value = result.status === 429 ? t('membership.add.tooMany') : t(errorMessageKey(result));
  }

  if (`${text.value.trim()}|${allUsers.value}` !== asked && enough.value) schedule();
}

function schedule() {
  clearTimeout(timer);
  timer = setTimeout(() => void run(), 250);
}

watch([text, allUsers], () => {
  if (!enough.value) {
    clearTimeout(timer);
    options.value = [];
    message.value = text.value.trim() ? t('membership.add.minLength', { n: props.minLength }) : '';
    asked = '';
    return;
  }

  message.value = '';
  schedule();
});

function choose(option: AddOption) {
  if (option.state !== 'ok') return;
  emit('pick', option);
  text.value = '';
  options.value = [];
  message.value = '';
  asked = '';
  open.value = false;
}

function move(step: number) {
  if (options.value.length === 0) return;
  open.value = true;
  active.value = (active.value + step + options.value.length) % options.value.length;
}

function enter() {
  const option = options.value[active.value];
  if (option) choose(option);
}

const close = () => setTimeout(() => (open.value = false), 150);
onBeforeUnmount(() => {
  dead = true;
  clearTimeout(timer);
});
</script>

<template>
  <div class="combo add" :class="{ open: open && (options.length > 0 || message !== '') }" :data-testid="`${testid}-add`">
    <input
      v-model="text" type="text" role="combobox" autocomplete="off" aria-autocomplete="list" :aria-expanded="open" :aria-controls="`${testid}-add-list`"
      :aria-label="placeholder" :placeholder="`＋ ${placeholder}`" :data-testid="`${testid}-add-input`"
      @focus="open = true" @blur="close" @keydown.down.prevent="move(1)" @keydown.up.prevent="move(-1)" @keydown.enter.prevent="enter" @keydown.esc="open = false"
    >
    <label v-if="allUsersLabel" class="chk addall">
      <input v-model="allUsers" type="checkbox" :data-testid="`${testid}-add-all`"> {{ allUsersLabel }}
    </label>
    <div :id="`${testid}-add-list`" class="dd" role="listbox" :data-testid="`${testid}-add-options`">
      <div
        v-for="(o, i) in options" :key="o.key" role="option" :aria-selected="i === active" :aria-disabled="o.state !== 'ok'"
        :class="{ refused: o.state !== 'ok', on: i === active }" :data-state="o.state" :data-testid="`${testid}-add-option`" @mousedown.prevent="choose(o)"
      >
        {{ o.label }}<small v-if="o.detail">{{ o.detail }}</small>
        <span v-if="o.state !== 'ok'" class="bd" :class="o.state === 'banned' ? 'ban' : 'imp'">{{ stateText(o.state) }}</span>
        <small v-if="o.state === 'banned'" class="why">{{ t('membership.add.bannedWhy') }}</small>
      </div>
      <p v-if="message" class="ddmsg" role="status" :data-testid="`${testid}-add-message`">{{ message }}</p>
    </div>
  </div>
</template>
