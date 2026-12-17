import { useSrsStore } from '~/stores/srsStore';

/** Pauses the study timer and hides the mobile grading bar while this editor is open. */
export function useNoteEditorOpen(open: Ref<boolean>) {
  const srsStore = useSrsStore();
  const editorId = useId();

  watch(open, (value) => srsStore.setNoteEditorOpen(editorId, value));
  onBeforeUnmount(() => srsStore.setNoteEditorOpen(editorId, false));
}
