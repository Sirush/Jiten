import type { Stroke } from './geometry';
import { sampleStrokePath } from './path';

export interface ReferenceSource {
  paths: string[];
  strokeTypes: string[];
}

export interface WritingReference {
  /** KanjiVG file suffix; null for the base file, which is the model shown to the learner. */
  name: string | null;
  paths: string[];
  strokes: Stroke[];
  strokeTypes: string[];
}

const FORM_MARKERS = /Kaisho|Hyougai|Jinmei|Insatsu|NoDot/g;

function toReference(name: string | null, source: ReferenceSource): WritingReference {
  return { name, paths: source.paths, strokes: source.paths.map((d) => sampleStrokePath(d)), strokeTypes: source.strokeTypes };
}

/** The base file first, then every variant: each is an accepted way to write the kanji. */
export function buildReferences(base: ReferenceSource, variants: (ReferenceSource & { name: string })[]): WritingReference[] {
  return [toReference(null, base), ...variants.filter((v) => v.paths.length > 0).map((v) => toReference(v.name, v))];
}

/** A suffix made only of order markers (HzFst, VtLst, Ten3) is the same shape written in another order. */
export function variantKind(name: string): 'order' | 'form' {
  return name.replace(FORM_MARKERS, '') === name ? 'order' : 'form';
}

export interface ConfusableReference {
  character: string;
  reference: WritingReference;
}

export function buildConfusables(confusables: (ReferenceSource & { character: string })[]): ConfusableReference[] {
  return confusables.filter((c) => c.paths.length > 0).map((c) => ({ character: c.character, reference: toReference(null, c) }));
}
