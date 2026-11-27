/** Announces a revealed answer to screen readers and moves the focus onto it, so the keyboard continues from the answer. */
export function useAnswerReveal(isFlipped: () => boolean) {
  const backRef = ref<HTMLElement | null>(null);
  const answerAnnouncement = ref('');

  watch(isFlipped, (flipped) => {
    if (!flipped) {
      answerAnnouncement.value = '';
      return;
    }
    answerAnnouncement.value = 'Answer revealed';
    nextTick(() => backRef.value?.focus({ preventScroll: true }));
  });

  return { backRef, answerAnnouncement };
}
