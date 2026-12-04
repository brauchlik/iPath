import { ref } from 'vue';
import { getNewFeedbackCount } from '../api/feedback';

// The sidebar's count of feedback not yet exported. Asked only for a system admin or a developer (the AppShell and the Feedback page); anyone else is
// never asked, so a plain account's recent failed calls hold no 403 from this call.
const count = ref(0);

export function useNewFeedback() {
  async function refresh() {
    const result = await getNewFeedbackCount();
    if (result.ok) count.value = result.data.count;
  }

  return { count, refresh, forget: () => { count.value = 0; } };
}
