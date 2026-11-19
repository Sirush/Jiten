import { boundingBox, centroid, scaleAbout, translate, type Stroke } from './geometry';

/** A bounding box says nothing reliable about the size of 一 or 乙, so short drawings are only moved. */
const MIN_STROKES_FOR_SCALING = 3;

/** Fits the drawing as a whole, never stroke by stroke: where each stroke sits is what tells 土 from 士. */
export function normaliseDrawing(drawing: Stroke[], reference: Stroke[]): Stroke[] {
  const inked = drawing.filter((s) => s.length > 0);
  if (inked.length === 0 || reference.length === 0) return drawing;

  if (inked.length < MIN_STROKES_FOR_SCALING) {
    const from = centroid(inked);
    const to = centroid(reference);
    return drawing.map((s) => translate(s, to.x - from.x, to.y - from.y));
  }

  const ink = boundingBox(inked);
  const target = boundingBox(reference);
  const inkSize = Math.max(ink.width, ink.height);
  const factor = inkSize === 0 ? 1 : Math.max(target.width, target.height) / inkSize;
  const inkCentre = { x: (ink.minX + ink.maxX) / 2, y: (ink.minY + ink.maxY) / 2 };
  const dx = (target.minX + target.maxX) / 2 - inkCentre.x;
  const dy = (target.minY + target.maxY) / 2 - inkCentre.y;

  return drawing.map((s) => translate(scaleAbout(s, inkCentre, factor), dx, dy));
}
