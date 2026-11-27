import { boundingBox, centroid, scaleAbout, translate, type Stroke } from './geometry';
import { inkLength } from './strokeDistance';

/** A bounding box says nothing reliable about the size of 一 or 乙, so shorter drawings are sized by how much ink they hold. */
const MIN_STROKES_FOR_BOX = 3;
const MIN_INK_SCALE = 0.5;
const MAX_INK_SCALE = 2;

const totalInk = (strokes: Stroke[]) => strokes.reduce((sum, stroke) => sum + inkLength(stroke), 0);

/** Fits the drawing as a whole, never stroke by stroke: where each stroke sits is what tells 土 from 士. */
export function normaliseDrawing(drawing: Stroke[], reference: Stroke[]): Stroke[] {
  if (drawing.length === 0 || reference.length === 0) return drawing;

  if (drawing.length < MIN_STROKES_FOR_BOX) {
    const from = centroid(drawing);
    const to = centroid(reference);
    const ink = totalInk(drawing);
    const factor = ink === 0 ? 1 : Math.min(MAX_INK_SCALE, Math.max(MIN_INK_SCALE, totalInk(reference) / ink));
    return drawing.map((s) => translate(scaleAbout(s, from, factor), to.x - from.x, to.y - from.y));
  }

  const ink = boundingBox(drawing);
  const target = boundingBox(reference);
  const inkSize = Math.max(ink.width, ink.height);
  const factor = inkSize === 0 ? 1 : Math.max(target.width, target.height) / inkSize;
  const inkCentre = { x: (ink.minX + ink.maxX) / 2, y: (ink.minY + ink.maxY) / 2 };
  const dx = (target.minX + target.maxX) / 2 - inkCentre.x;
  const dy = (target.minY + target.maxY) / 2 - inkCentre.y;

  return drawing.map((s) => translate(scaleAbout(s, inkCentre, factor), dx, dy));
}
