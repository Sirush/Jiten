import { describe, expect, it } from 'vitest';
import { joinStrokes, reverseStroke, type Stroke } from '../../app/utils/kanjiWriting/geometry';
import { variantKind, type WritingReference } from '../../app/utils/kanjiWriting/reference';
import { FAILURES_BEFORE_HINT, StrictAttempt } from '../../app/utils/kanjiWriting/strictMatcher';
import { fixtureKanji, referencesOf, strokesOf, transformed } from './fixture';

const attemptOn = (character: string) => new StrictAttempt(referencesOf(character));

const writeAll = (attempt: StrictAttempt, strokes: Stroke[]) => strokes.map((stroke) => attempt.submit(stroke));

const farAway: Stroke = [
  { x: 100, y: 4 },
  { x: 104, y: 30 },
];

describe('strict attempt', () => {
  it('accepts every fixture kanji written as its own reference, without mistakes', () => {
    for (const k of fixtureKanji) {
      const attempt = attemptOn(k.character);
      const verdicts = writeAll(attempt, strokesOf(k.character));

      expect(
        verdicts.every((v) => v.accepted),
        k.character
      ).toBe(true);
      expect(attempt.complete, k.character).toBe(true);
      expect(attempt.mistakes, k.character).toBe(0);
      expect(attempt.alternative, k.character).toBeNull();
    }
  });

  it('accepts every variant written as itself', () => {
    for (const k of fixtureKanji) {
      for (const variant of referencesOf(k.character).slice(1)) {
        const attempt = attemptOn(k.character);
        writeAll(attempt, variant.strokes);

        expect(attempt.complete, `${k.character} ${variant.name}`).toBe(true);
        expect(attempt.mistakes, `${k.character} ${variant.name}`).toBe(0);
      }
    }
  });

  it('accepts a smaller, off-centre copy', () => {
    for (const character of ['時', '語', '食', '漢']) {
      const attempt = attemptOn(character);
      writeAll(attempt, transformed(strokesOf(character), 0.85, 6, 5));

      expect(attempt.complete, character).toBe(true);
      expect(attempt.mistakes, character).toBe(0);
    }
  });

  it('accepts strokes drawn where the snapped strokes are, even after a drifting start', () => {
    const reference = strokesOf('時');
    const attempt = attemptOn('時');
    const drifting = transformed(reference, 0.85, 6, 5);

    writeAll(attempt, [drifting[0]!, drifting[1]!, ...reference.slice(2)]);

    expect(attempt.complete).toBe(true);
    expect(attempt.mistakes).toBe(0);
  });

  it('names an accepted alternative stroke order', () => {
    const variant = referencesOf('必').find((r) => r.name === 'Ten3')!;
    const attempt = attemptOn('必');
    writeAll(attempt, variant.strokes);

    expect(attempt.complete).toBe(true);
    expect(attempt.mistakes).toBe(0);
    expect(attempt.alternative).toBe('Ten3');
    expect(variantKind('Ten3')).toBe('order');
    expect(variantKind('KaishoVtLst')).toBe('form');
  });

  it('numbers the strokes of an alternative order as the model does', () => {
    const variant = referencesOf('必').find((r) => r.name === 'Ten3')!;
    const numbers = variant.modelStrokes!;

    expect([...numbers].sort((a, b) => a - b)).toEqual(variant.strokes.map((_, i) => i));
    expect(numbers).not.toEqual(variant.strokes.map((_, i) => i));

    const early = numbers.findIndex((model, i) => i > 0 && model !== i);
    const verdict = new StrictAttempt([variant]).submit(variant.strokes[early]!);
    expect(verdict).toMatchObject({ accepted: false, mistake: 'wrongOrder', strokeIndex: 0, expectedIndex: numbers[0], drawnIndex: numbers[early] });
  });

  it('takes a dot drawn in any direction', () => {
    const jewel = strokesOf('玉');
    const dot = jewel[4]!;
    const centre = { x: (dot[0]!.x + dot[dot.length - 1]!.x) / 2, y: (dot[0]!.y + dot[dot.length - 1]!.y) / 2 };
    const sideways = dot.map((p) => ({ x: centre.x - (p.y - centre.y), y: centre.y + (p.x - centre.x) }));

    for (const drawn of [sideways, reverseStroke(dot)]) {
      const attempt = attemptOn('玉');
      writeAll(attempt, jewel.slice(0, 4));
      expect(attempt.submit(drawn)).toMatchObject({ accepted: true, complete: true });
    }
  });

  it('finishes on a variant with fewer strokes than the base', () => {
    const base = referencesOf('玉')[0]!;
    const shorter: WritingReference = { ...referencesOf('王')[0]!, name: 'NoDot' };
    const attempt = new StrictAttempt([base, shorter]);

    writeAll(attempt, shorter.strokes);

    expect(attempt.complete).toBe(true);
    expect(attempt.alternative).toBe('NoDot');
    expect(attempt.shown.name).toBe('NoDot');
  });

  it('flags a stroke drawn backwards and takes it once drawn forwards', () => {
    const [across] = strokesOf('一');
    const attempt = attemptOn('一');

    expect(attempt.submit(reverseStroke(across!))).toMatchObject({ accepted: false, mistake: 'backwards', strokeIndex: 0 });
    expect(attempt.acceptedCount).toBe(0);
    expect(attempt.submit(across!)).toMatchObject({ accepted: true, complete: true });
    expect(attempt.mistakes).toBe(1);
  });

  it('flags a later stroke drawn too early and says which one it was', () => {
    const [, down] = strokesOf('十');
    const attempt = attemptOn('十');

    expect(attempt.submit(down!)).toMatchObject({ accepted: false, mistake: 'wrongOrder', strokeIndex: 0, drawnIndex: 1 });
  });

  it('flags two strokes drawn as one', () => {
    const mouth = strokesOf('口');
    const attempt = attemptOn('口');
    attempt.submit(mouth[0]!);

    expect(attempt.submit(joinStrokes(mouth[1]!, mouth[2]!))).toMatchObject({ accepted: false, mistake: 'merged', strokeIndex: 1 });
  });

  it('takes a first stroke drawn away from its place, since nothing yet shows where the kanji sits', () => {
    const shifted = transformed(strokesOf('時'), 1, 9, -8);
    const attempt = attemptOn('時');
    writeAll(attempt, shifted);

    expect(attempt.complete).toBe(true);
    expect(attempt.mistakes).toBe(0);
  });

  it('refuses a stroke drawn twice as long', () => {
    const [across, down] = strokesOf('十');
    const start = down![0]!;
    const twiceAsLong = down!.map((p) => ({ x: start.x + (p.x - start.x) * 2, y: start.y + (p.y - start.y) * 2 }));
    const attempt = attemptOn('十');
    attempt.submit(across!);

    expect(attempt.submit(twiceAsLong).accepted).toBe(false);
    expect(attempt.submit(down!).accepted).toBe(true);
  });

  it('flags a stroke that matches nothing as misplaced', () => {
    const attempt = attemptOn('土');

    expect(attempt.submit(farAway)).toMatchObject({ accepted: false, mistake: 'misplaced', drawnIndex: null });
  });

  it('shows a hint on request, counts it once and drops it with the stroke', () => {
    const attempt = attemptOn('土');

    expect(attempt.showHint()).toBe(true);
    expect(attempt.showHint()).toBe(false);
    expect(attempt.hintVisible).toBe(true);
    expect(attempt.hintsUsed).toBe(1);

    attempt.submit(strokesOf('土')[0]!);
    expect(attempt.hintVisible).toBe(false);

    attempt.undo();
    expect(attempt.hintVisible).toBe(false);
    expect(attempt.hintsUsed).toBe(1);
  });

  it('shows a hint after repeated failures on one stroke, and counts each stroke once', () => {
    const attempt = attemptOn('土');

    for (let i = 0; i < FAILURES_BEFORE_HINT - 1; i++) attempt.submit(farAway);
    expect(attempt.hintVisible).toBe(false);
    attempt.submit(farAway);

    expect(attempt.hintVisible).toBe(true);
    expect(attempt.hintsUsed).toBe(1);
    expect(attempt.mistakes).toBe(1);

    attempt.submit(strokesOf('土')[0]!);
    expect(attempt.hintVisible).toBe(false);
    expect(attempt.hintsUsed).toBe(1);
  });

  it('takes a tap for a dot but not for a line', () => {
    const jewel = strokesOf('玉');
    const dot = jewel[4]!;
    const middle = dot[Math.floor(dot.length / 2)]!;
    const tap: Stroke = [middle, { x: middle.x + 0.5, y: middle.y + 0.5 }];

    const attempt = attemptOn('玉');
    expect(attempt.submit(tap).accepted).toBe(false);
    writeAll(attempt, jewel.slice(0, 4));

    expect(attempt.submit(tap)).toMatchObject({ accepted: true, complete: true });
  });

  it('undoes an accepted stroke while keeping the mistakes already made', () => {
    const soil = strokesOf('土');
    const attempt = attemptOn('土');
    attempt.submit(farAway);
    attempt.submit(soil[0]!);
    attempt.submit(soil[1]!);

    expect(attempt.undo()).toBe(true);
    expect(attempt.acceptedCount).toBe(1);
    expect(attempt.mistakes).toBe(1);

    writeAll(attempt, soil.slice(1));
    expect(attempt.complete).toBe(true);
    expect(attempt.ink).toHaveLength(3);

    attempt.clear();
    expect(attempt.acceptedCount).toBe(0);
    expect(attempt.undo()).toBe(false);
    expect(attempt.mistakes).toBe(1);
  });

  it('refuses strokes once the kanji is complete', () => {
    const attempt = attemptOn('一');
    attempt.submit(strokesOf('一')[0]!);

    expect(attempt.submit(farAway).accepted).toBe(false);
    expect(attempt.mistakes).toBe(0);
  });
});
