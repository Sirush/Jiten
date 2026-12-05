const STROKE_COLOURS = [
  'text-red-600 dark:text-red-400',
  'text-amber-600 dark:text-amber-400',
  'text-green-600 dark:text-green-400',
  'text-cyan-600 dark:text-cyan-400',
  'text-blue-600 dark:text-blue-400',
  'text-violet-600 dark:text-violet-400',
  'text-pink-600 dark:text-pink-400',
];

export const strokeColourClass = (index: number) => STROKE_COLOURS[index % STROKE_COLOURS.length]!;
