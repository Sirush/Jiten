import { useToast } from 'primevue/usetoast';

export function useMediaListExport() {
  const { $api } = useNuxtApp();
  const toast = useToast();
  const exporting = ref(false);

  async function exportList(format: 'csv' | 'json') {
    exporting.value = true;
    try {
      const blob = await $api<Blob>(`user/media-list/export?format=${format}`, { responseType: 'blob' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = `jiten-media-list.${format}`;
      a.click();
      URL.revokeObjectURL(url);
    } catch {
      toast.add({ severity: 'error', summary: 'Export failed', detail: 'Could not export your media list. Please try again.', life: 6000 });
    } finally {
      exporting.value = false;
    }
  }

  return { exporting, exportList };
}
