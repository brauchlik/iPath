<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import ModalDialog from '../components/ModalDialog.vue';
import type { MemberRole } from '../api/memberships';

// The short dialog after picking an entry in the add box: who or what is added, the role, "Add" (saves at once) or "Cancel".
// The grid does the saving; a refusal comes back as error and the dialog stays open.
const props = defineProps<{
  name: string;
  detail: string;
  roles: { role: MemberRole; label: string }[];
  // Roles that may not be chosen (a pure Inherit group takes Moderator only).
  fixed?: MemberRole;
  withConsultant: boolean;
  note?: string;
  saving: boolean;
  error: string;
}>();
const emit = defineEmits<{ add: [role: MemberRole, consultant: boolean]; cancel: [] }>();
const { t } = useI18n();

const role = ref<MemberRole>(props.fixed ?? 'Member');
const consultant = ref(false);
</script>

<template>
  <ModalDialog :title="t('membership.add.dialogTitle')" :subtitle="detail" @close="emit('cancel')">
    <div class="mgadd" data-testid="mg-add-dialog">
      <p class="mgadd-who" data-testid="mg-add-who"><strong>{{ name }}</strong></p>
      <fieldset class="mgadd-roles">
        <legend>{{ t('membership.add.role') }}</legend>
        <label v-for="r in roles" :key="r.role" class="chk">
          <input v-model="role" type="radio" name="mg-add-role" :value="r.role" :disabled="!!fixed && fixed !== r.role" :data-testid="`mg-add-role-${r.role}`"> {{ r.label }}
        </label>
      </fieldset>
      <label v-if="withConsultant" class="chk">
        <input v-model="consultant" type="checkbox" data-testid="mg-add-consultant"> {{ t('membership.consultant') }}
      </label>
      <p v-if="note" class="mgnote" data-testid="mg-add-note">{{ note }}</p>
      <p v-if="error" class="mgadd-error" role="alert" data-testid="mg-add-error">{{ error }}</p>
    </div>
    <template #footer="{ close }">
      <button type="button" class="sbtn" data-testid="mg-add-cancel" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="saving" data-testid="mg-add-confirm" @click="emit('add', role, consultant)">{{ t('membership.add.confirm') }}</button>
    </template>
  </ModalDialog>
</template>
