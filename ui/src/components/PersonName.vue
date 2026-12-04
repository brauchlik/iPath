<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { transport } from '../api/transport';
import { ipathUserKey, shownUserName, showPersonCard, type PersonRef } from '../content/personCard';

// A person's name that opens the person card (everywhere a name appears).
defineProps<{ person: PersonRef }>();
const { t } = useI18n();
// The person card is not something a device token may read: in the app a name is plain text.
const plain = transport().bearer;

function open(event: MouseEvent, person: PersonRef) {
  showPersonCard(person, event.currentTarget as HTMLElement);
}
</script>

<template>
  <span v-if="plain" class="pname">{{ shownUserName(person.userName) ?? t(ipathUserKey) }}</span>
  <button
    v-else
    type="button" class="pname" :aria-label="t('shell.person.open', { name: shownUserName(person.userName) ?? t(ipathUserKey) })" aria-haspopup="dialog" data-testid="person-name"
    @click="open($event, person)"
  >
    {{ shownUserName(person.userName) ?? t(ipathUserKey) }}
  </button>
</template>
