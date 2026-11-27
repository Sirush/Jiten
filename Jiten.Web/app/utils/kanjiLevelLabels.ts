export const KANJI_GRADE_NAMES: Record<number, string> = {
  1: 'Grade 1',
  2: 'Grade 2',
  3: 'Grade 3',
  4: 'Grade 4',
  5: 'Grade 5',
  6: 'Grade 6',
  8: 'Secondary',
  9: 'Jinmeiyou',
  10: 'Jinmeiyou (variant)',
};

export function kanjiGradeLabel(grade: number | null | undefined): string | null {
  if (!grade) return null;
  return KANJI_GRADE_NAMES[grade] ?? `Grade ${grade}`;
}

/** The five-level JLPT value every kanji SRS endpoint returns, 5 = N5. */
export function jlptLevelLabel(level: number | null | undefined): string | null {
  return level && level >= 1 && level <= 5 ? `N${level}` : null;
}
