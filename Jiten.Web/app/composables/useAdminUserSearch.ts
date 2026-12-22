import { useToast } from 'primevue/usetoast';
import { extractApiError } from '~/utils/toast';

export interface AdminUserSearchResult {
  userId: string;
  userName: string;
  email: string;
}

export function useAdminUserSearch() {
  const { $api } = useNuxtApp();
  const toast = useToast();
  const searchQuery = ref('');
  const searchResults = ref<AdminUserSearchResult[]>([]);
  const searching = ref(false);

  async function searchUsers() {
    if (searchQuery.value.trim().length < 2) return;
    try {
      searching.value = true;
      searchResults.value = await $api<AdminUserSearchResult[]>(`/admin/search-users?query=${encodeURIComponent(searchQuery.value.trim())}`);
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(e, 'Failed to search users'), life: 5000 });
    } finally {
      searching.value = false;
    }
  }

  return { searchQuery, searchResults, searching, searchUsers };
}
