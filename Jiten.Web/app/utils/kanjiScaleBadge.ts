import { type KanjiScale, kanjiScaleMembership } from '~/data/kanjiGroupings';

export type KanjiScaleBadgeSeverity = 'primary' | 'info' | 'secondary' | 'success' | 'warn' | 'danger' | 'contrast';

export interface KanjiScaleBadge {
  text: string;
  severity: KanjiScaleBadgeSeverity;
  cls?: string;
}

const SEVERITIES: Record<KanjiScale, KanjiScaleBadgeSeverity> = {
  jlpt: 'info',
  grade: 'secondary',
  kanken: 'success',
  wanikani: 'warn',
  rtk: 'danger',
  klc: 'primary',
  tmw: 'secondary',
};

const CLASSES: Partial<Record<KanjiScale, string>> = {
  tmw: 'p-tag-teal',
};

export function kanjiScaleBadge(character: string, scale: KanjiScale, grade?: number | null): KanjiScaleBadge | null {
  const text = kanjiScaleMembership(character, scale, grade);
  return text == null ? null : { text, severity: SEVERITIES[scale], cls: CLASSES[scale] };
}
