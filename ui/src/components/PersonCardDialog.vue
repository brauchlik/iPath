<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { getPersonCard } from '../api/content';
import type { PersonCard } from '../api/types';
import { initials } from '../content/initials';
import { cardCase, closePersonCard, ipathUserKey, openCard, shownUserName } from '../content/personCard';
import MessageBox from './MessageBox.vue';

// The person card: one overlay for every name (mockup 09). A modal dialog, so the focus stays inside and Esc closes it;
// the focus returns to the name that opened it. A business card (the maintainer, 6 Nov; N1b): name, position, institution, place,
// speciality, "iPath member since <year>", Send message; no labels; fields the person left empty are not shown.
const { t } = useI18n();
const dialog = ref<HTMLDialogElement | null>(null);
const state = ref<'loading' | 'ready' | 'unavailable'>('loading');
const card = ref<PersonCard | null>(null);
const writing = ref(false);
let sequence = 0;

const shown = computed(() => openCard.value);
// The card's own name once it is loaded (a name that looks like an address never comes); "iPath user" when there is none.
const name = computed(() => (state.value === 'ready' ? card.value?.name : shownUserName(shown.value?.person.userName)) ?? t(ipathUserKey));

watch(shown, async (open) => {
  const mine = ++sequence;
  if (!open) {
    if (dialog.value?.open) dialog.value.close();
    return;
  }

  state.value = 'loading';
  card.value = null;
  writing.value = false;
  await nextTick();
  if (!dialog.value?.open) dialog.value?.showModal();
  const result = await getPersonCard(open.person.userId);
  if (mine !== sequence) return;
  card.value = result.ok ? result.data : null;
  state.value = result.ok ? 'ready' : 'unavailable';
});

function onClose() {
  const trigger = openCard.value?.trigger;
  closePersonCard();
  if (trigger?.isConnected) trigger.focus();
}

// The focus never leaves the card: Tab from the last control wraps to the first, Shift+Tab the other way. (A modal dialog
// keeps the page inert, but Tab from its last control would still leave the page for the browser's own controls.)
function onKeydown(event: KeyboardEvent) {
  if (event.key !== 'Tab' || !dialog.value) return;
  const controls = [...dialog.value.querySelectorAll<HTMLElement>('button, a[href], [tabindex]:not([tabindex="-1"])')];
  const first = controls[0];
  const last = controls.at(-1);
  if (!first || !last) return;
  if (event.shiftKey && document.activeElement === first) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}

// A click on the backdrop (the dialog element itself, outside the card's own box) closes it.
function onBackdrop(event: MouseEvent) {
  if (event.target === dialog.value) dialog.value?.close();
}
</script>

<template>
  <dialog
    ref="dialog" class="pcard" aria-labelledby="pcard-name" data-testid="person-card" @close="onClose" @click="onBackdrop" @keydown="onKeydown"
  >
    <template v-if="shown">
      <div class="pc-top">
        <span class="av" aria-hidden="true">{{ initials(name) }}</span>
        <div>
          <h2 id="pcard-name" class="pc-name" data-testid="person-card-name">{{ name }}</h2>
          <p v-if="card?.title" class="pc-title" data-testid="person-card-title">{{ card.title }}</p>
        </div>
      </div>
      <p v-if="state === 'loading'" class="muted" role="status" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="state === 'unavailable'" class="muted" role="status" data-testid="person-card-unavailable">{{ t('shell.person.unavailable') }}</p>
      <div v-else-if="card" class="pc-bc">
        <div v-if="card.organisation" data-field="institution">{{ card.organisation }}</div>
        <div v-if="card.place" data-field="place">{{ card.place }}</div>
        <div v-if="card.specialisation" class="spec" data-field="speciality">{{ card.specialisation }}</div>
        <div v-if="card.memberSince" class="since" data-field="since">{{ t('shell.person.memberSince', { year: card.memberSince }) }}</div>
      </div>
      <MessageBox
        v-if="writing && card" :user-id="card.userId" :name="name" :case-id="cardCase"
        @done="(sent) => (sent ? dialog?.close() : (writing = false))"
      />
      <div v-else class="pc-acts">
        <button v-if="card?.canMessage" type="button" class="sbtn pri" data-testid="person-card-message" @click="writing = true">{{ t('shell.person.sendMessage') }}</button>
        <button type="button" class="sbtn" @click="dialog?.close()">{{ t('shell.person.close') }}</button>
      </div>
    </template>
  </dialog>
</template>
