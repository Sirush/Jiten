import type { Stroke } from '~/utils/kanjiWriting/geometry';
import type { WritingKanji } from '~/utils/kanjiWriting/reference';
import type { BoxResult, PracticeMode } from '~/utils/kanjiWriting/session';
import { createWriter, EMPTY_VIEW, type CarriedMistakes, type KanjiWriter, type WritingView } from '~/utils/kanjiWriting/writer';

/** The kanji being written on the canvas. Paper mode writes nothing on screen, so every action is a no-op there. */
export function useWritingAttempt() {
  let writer: KanjiWriter | null = null;
  const view = shallowRef<WritingView>(EMPTY_VIEW);
  const feedback = ref('');

  const refresh = () => {
    view.value = writer?.view() ?? EMPTY_VIEW;
  };

  const open = (kanji: WritingKanji | undefined, mode: PracticeMode, carried?: CarriedMistakes) => {
    writer = kanji && mode !== 'paper' ? createWriter(mode, kanji, carried) : null;
    feedback.value = '';
    refresh();
  };

  const close = () => {
    writer = null;
    refresh();
  };

  /** `result` is set once the kanji is finished; `refused` is true when the stroke was not taken. */
  const submit = (stroke: Stroke): { result: BoxResult | null; refused: boolean } => {
    if (!writer) return { result: null, refused: false };
    const { result, refused } = writer.submit(stroke);
    feedback.value = refused ?? '';
    refresh();
    return { result, refused: refused !== null };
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

  const check = (): BoxResult | null => writer?.check() ?? null;
  const reveal = (): BoxResult | null => writer?.reveal() ?? null;

  return { view, feedback, open, close, submit, undo, clear, check, reveal };
}
