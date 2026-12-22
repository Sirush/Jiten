/** False until mounted, then tracks whether the viewport is narrower than 768px. */
export function useIsBelowMd() {
  const isBelowMd = ref(false);
  let breakpoint: MediaQueryList | null = null;
  const syncBreakpoint = (event: MediaQueryListEvent | MediaQueryList) => {
    isBelowMd.value = !event.matches;
  };

  onMounted(() => {
    breakpoint = window.matchMedia('(min-width: 768px)');
    syncBreakpoint(breakpoint);
    breakpoint.addEventListener('change', syncBreakpoint);
  });
  onBeforeUnmount(() => breakpoint?.removeEventListener('change', syncBreakpoint));

  return isBelowMd;
}
