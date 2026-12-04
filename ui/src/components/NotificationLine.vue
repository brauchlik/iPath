<script setup lang="ts">
import type { AppNotification } from '../api/types';
import { caseDisplayTitle } from '../content/caseSummary';
import { isTaskKind, taskNotificationKeys } from '../content/taskText';
import { ipathUserKey, shownUserName } from '../content/personCard';
import { useI18n } from 'vue-i18n';

// The words of one case or task row of the bell ("{name} commented on {title}", "A review of {title} was proposed to you", "New case in {group}: {title}"): the bell's list
// and its toast on the web, the notification screen of the phone app. Not for a message (its text is shown by the caller) and only for a row that names a case.
const props = defineProps<{ item: AppNotification }>();
const { t } = useI18n();
const name = () => shownUserName(props.item.actor?.userName) ?? t(ipathUserKey);
const title = () => caseDisplayTitle({ title: props.item.caseTitle }, t);
</script>

<template>
  <i18n-t v-if="isTaskKind(item.kind)" v-bind="{ keypath: taskNotificationKeys[item.kind] }" scope="global">
    <template #name><b>{{ name() }}</b></template>
    <template #title><b>{{ title() }}</b></template>
  </i18n-t>
  <i18n-t v-else-if="item.kind === 'CaseComment'" keypath="shell.notifications.commented" scope="global">
    <template #name><b>{{ name() }}</b></template>
    <template #title><b>{{ title() }}</b></template>
  </i18n-t>
  <i18n-t v-else keypath="shell.notifications.newCase" scope="global">
    <template #group><b>{{ item.groupName }}</b></template>
    <template #title><b>{{ title() }}</b></template>
  </i18n-t>
</template>
