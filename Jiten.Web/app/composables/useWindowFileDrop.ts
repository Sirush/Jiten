/** Takes a file dropped anywhere on the page; `dragOver` is true while one is being dragged over the window. */
export function useWindowFileDrop(options: { enabled: () => boolean; onFile: (file: File) => void }) {
  const dragOver = ref(false);
  /** Enter and leave fire for every element crossed, so only a depth of zero means the drag left the window. */
  let depth = 0;

  function isFileDrag(e: DragEvent): boolean {
    return !!e.dataTransfer && Array.from(e.dataTransfer.types).includes('Files');
  }

  function reset() {
    depth = 0;
    dragOver.value = false;
  }

  function onDragEnter(e: DragEvent) {
    if (!options.enabled() || !isFileDrag(e)) return;
    depth++;
    dragOver.value = true;
  }

  function onDragOver(e: DragEvent) {
    if (options.enabled() && dragOver.value && isFileDrag(e)) e.preventDefault();
  }

  function onDragLeave() {
    if (!options.enabled() || !dragOver.value) return;
    depth = Math.max(0, depth - 1);
    if (depth === 0) dragOver.value = false;
  }

  function onDrop(e: DragEvent) {
    if (!options.enabled()) return;
    const wasOver = dragOver.value;
    reset();
    if (!wasOver || !isFileDrag(e)) return;
    e.preventDefault();
    const file = e.dataTransfer?.files?.[0];
    if (file) options.onFile(file);
  }

  onMounted(() => {
    window.addEventListener('dragenter', onDragEnter);
    window.addEventListener('dragover', onDragOver);
    window.addEventListener('dragleave', onDragLeave);
    window.addEventListener('drop', onDrop);
  });
  onUnmounted(() => {
    window.removeEventListener('dragenter', onDragEnter);
    window.removeEventListener('dragover', onDragOver);
    window.removeEventListener('dragleave', onDragLeave);
    window.removeEventListener('drop', onDrop);
  });

  return { dragOver, reset };
}
