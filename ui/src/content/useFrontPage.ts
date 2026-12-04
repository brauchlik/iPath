import { onMounted, ref } from 'vue';
import { getContentPage, type PublicPage } from '../api/news';

export function useFrontPage() {
  const front = ref<PublicPage | null>(null);
  const checked = ref(false);
  onMounted(async () => {
    const result = await getContentPage('front');
    front.value = result.ok ? result.data : null;
    checked.value = true;
  });
  return { front, checked };
}
