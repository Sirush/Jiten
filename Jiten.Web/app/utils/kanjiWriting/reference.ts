import type { KanjiStrokes, KanjiStrokeSource, KanjiWritingPrompt } from '~/types';
import { assignRows } from './assignment';
import type { Stroke } from './geometry';
import { sampleStrokePath } from './path';
import { bestDirection } from './strokeDistance';
import { WRITING_TOLERANCE } from './tolerance';

export interface WritingReference {
  /** KanjiVG file suffix; null for the base file, which is the model shown to the learner. */
  name: string | null;
  paths: string[];
  strokes: Stroke[];
  strokeTypes: string[];
  /** The model stroke each stroke stands for, so notes can use the numbers the learner sees; null when the form does not line up with the model stroke for stroke. */
  modelStrokes: number[] | null;
}

export interface ConfusableReference {
  character: string;
  reference: WritingReference;
}

/** A prompt with its strokes sampled once, ready for either matcher. */
export interface WritingKanji {
  prompt: KanjiWritingPrompt;
  /** Empty for a kanji without stroke data. */
  references: WritingReference[];
  confusables: ConfusableReference[];
}

const FORM_MARKERS = /Kaisho|Hyougai|Jinmei|Insatsu|NoDot/g;

/** Pairs each stroke with the model stroke in the same place, whichever way it runs; null unless every stroke finds one. */
function modelStrokesOf(strokes: Stroke[], model: Stroke[]): number[] | null {
  if (strokes.length !== model.length) return null;

  const limit = WRITING_TOLERANCE.strict.maxStrokeDistance;
  const costs = strokes.map((stroke) => model.map((target) => bestDirection(stroke, target, WRITING_TOLERANCE.strict, limit).cost));
  const assigned = assignRows(costs.map((row) => row.map((cost) => Math.min(cost, limit * 2))));
  return assigned.every((j, i) => costs[i]![j]! <= limit) ? assigned : null;
}

function toReference(name: string | null, source: KanjiStrokeSource, model?: WritingReference): WritingReference {
  const strokes = source.paths.map((d) => sampleStrokePath(d));
  const modelStrokes = model ? modelStrokesOf(strokes, model.strokes) : strokes.map((_, i) => i);
  return { name, paths: source.paths, strokes, strokeTypes: source.strokeTypes, modelStrokes };
}

/** The base file first, then every variant: each is an accepted way to write the kanji. */
export function buildReferences(base: KanjiStrokeSource, variants: (KanjiStrokeSource & { name: string })[]): WritingReference[] {
  const model = toReference(null, base);
  return [model, ...variants.filter((v) => v.paths.length > 0).map((v) => toReference(v.name, v, model))];
}

export function buildConfusables(confusables: (KanjiStrokeSource & { character: string })[]): ConfusableReference[] {
  return confusables.filter((c) => c.paths.length > 0).map((c) => ({ character: c.character, reference: toReference(null, c) }));
}

export function writingKanji(prompt: KanjiWritingPrompt): WritingKanji {
  return {
    prompt,
    references: prompt.reference ? buildReferences(prompt.reference, prompt.variants) : [],
    confusables: buildConfusables(prompt.confusables),
  };
}

/** A suffix made only of order markers (HzFst, VtLst, Ten3) is the same shape written in another order. */
export function variantKind(name: string): 'order' | 'form' {
  return name.replace(FORM_MARKERS, '') === name ? 'order' : 'form';
}

/** Where KanjiVG puts the number of each stroke; strokes it gives no position are left out. */
export function strokeNumberPositions(strokes: KanjiStrokes): { index: number; x: number; y: number }[] {
  return strokes.paths
    .map((_, index) => ({ index, x: strokes.numberPositions[index * 2], y: strokes.numberPositions[index * 2 + 1] }))
    .filter((p): p is { index: number; x: number; y: number } => p.x != null && p.y != null);
}

const NUMBER_HALF_DIGIT_WIDTH = 2.2;
const NUMBER_HALF_HEIGHT = 2.9;

/** Centre of each stroke number; KanjiVG anchors a number at the baseline-left of an 8-unit glyph. */
export function strokeNumberCentres(strokes: KanjiStrokes): { index: number; x: number; y: number }[] {
  return strokeNumberPositions(strokes).map((p) => ({
    index: p.index,
    x: p.x + NUMBER_HALF_DIGIT_WIDTH * String(p.index + 1).length,
    y: p.y - NUMBER_HALF_HEIGHT,
  }));
}
