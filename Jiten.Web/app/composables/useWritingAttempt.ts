import type { Stroke } from '~/utils/kanjiWriting/geometry';
import type { WritingKanji } from '~/utils/kanjiWriting/reference';
import type { BoxResult, PracticeMode } from '~/utils/kanjiWriting/session';
import { createTracer, createWriter, EMPTY_VIEW, HINT_SHOWN, type CarriedMistakes, type KanjiWriter, type WritingView } from '~/utils/kanjiWriting/writer';

export type WritingAttempt = ReturnType<typeof useWritingAttempt>;

/** The kanji being written on the canvas. Paper mode writes nothing on screen, so every action is a no-op there. */
export function useWritingAttempt() {
  let writer: KanjiWriter | null = null;
  const view = shallowRef<WritingView>(EMPTY_VIEW);
  const feedback = ref('');
  /** The last stroke the writer refused, for the canvas to flash. */
  const rejected = shallowRef<Stroke | null>(null);

  const refresh = () => {
    view.value = writer?.view() ?? EMPTY_VIEW;
  };

  const start = (opened: KanjiWriter | null) => {
    writer = opened;
    feedback.value = '';
    rejected.value = null;
    refresh();
  };

  const open = (kanji: WritingKanji | undefined, mode: PracticeMode, carried?: CarriedMistakes) =>
    start(kanji && mode !== 'paper' ? createWriter(mode, kanji, carried) : null);

  const openTrace = (kanji: WritingKanji) => start(createTracer(kanji));

  const close = () => start(null);

  /** The result once the kanji is finished, else null. */
  const submit = (stroke: Stroke): BoxResult | null => {
    if (!writer) return null;
    const { result, refused } = writer.submit(stroke);
    feedback.value = refused ?? '';
    if (refused !== null) rejected.value = stroke;
    refresh();
    return result;
  };

  const undo = () => {
    if (!writer?.undo()) return;
    feedback.value = '';
    refresh();
  };

  const clear = () => {
    if (!writer) return;
    writer.clear();
    feedback.value = '';
    refresh();
  };

  const hint = () => {
    if (!writer?.hint()) return;
    feedback.value = HINT_SHOWN;
    refresh();
  };

  const check = (): BoxResult | null => writer?.check() ?? null;
  const reveal = (): BoxResult | null => writer?.reveal() ?? null;

  return { view, feedback, rejected, open, openTrace, close, submit, undo, clear, hint, check, reveal };
}
