import { ref } from 'vue';

// "Draft saved · Continue": set when the wizard is closed with a draft, shown once by the group's case list.
export const draftNotice = ref<{ groupId: string; caseId: string } | null>(null);
