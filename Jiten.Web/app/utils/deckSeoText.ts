import { type Deck, audioVisualTypes } from '~/types';
import { formatNumber } from '~/utils/formatNumber';
import { getMediaTypeText, unitLabel } from '~/utils/mediaTypeMapper';
import { getDifficultyName } from '~/utils/difficultyColours';

const SEO_TITLE_MAX_LENGTH = 70;
const META_DESCRIPTION_MAX_LENGTH = 160;

/** Coverage percentage to the number of most frequent words that reach it. */
export type CoverageMilestones = Record<number, number>;

const capitalise = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);
const sameTitle = (a: string, b: string) => a.trim().toLowerCase() === b.trim().toLowerCase();

function shownDifficulty(d: Deck): number | null {
  const difficulty = d.difficultyRaw >= 0 ? d.difficultyRaw : d.difficulty;
  return difficulty >= 0 ? Math.min(difficulty, 5) : null;
}

/** The value the deck page shows, so structured data and prose never disagree with it. */
export function deckDifficultyValue(d: Deck): number | null {
  const difficulty = shownDifficulty(d);
  return difficulty === null ? null : Number(difficulty.toFixed(1));
}

function alternateTitles(shownTitle: string, d: Deck): { japanese: string; english: string } {
  const japanese = d.originalTitle?.trim() ?? '';
  const english = d.englishTitle?.trim() ?? '';
  return {
    japanese: japanese && !sameTitle(japanese, shownTitle) ? japanese : '',
    english: english && !sameTitle(english, shownTitle) && !sameTitle(english, japanese) ? english : '',
  };
}

function releaseYear(d: Deck): number | null {
  if (!d.releaseDate) return null;
  const year = new Date(d.releaseDate).getFullYear();
  return Number.isNaN(year) || year <= 1 ? null : year;
}

function unitCount(d: Deck): string {
  return d.childrenDeckCount > 0 ? `${formatNumber(d.childrenDeckCount)} ${unitLabel(d.childrenDeckCount, d.mediaType).toLowerCase()}` : '';
}

function difficultyPhrase(d: Deck): { name: string; value: string } | null {
  const difficulty = shownDifficulty(d);
  return difficulty === null ? null : { name: getDifficultyName(difficulty).toLowerCase(), value: difficulty.toFixed(1) };
}

export function deckSeoTitle(shownTitle: string, d: Deck): string {
  const type = getMediaTypeText(d.mediaType);
  const { japanese } = alternateTitles(shownTitle, d);
  const candidates = [
    japanese ? `${shownTitle} (${japanese}): ${type} Vocabulary, Difficulty & Anki Deck` : '',
    `${shownTitle}: ${type} Vocabulary, Difficulty & Anki Deck`,
    `${shownTitle}: ${type} Vocabulary & Difficulty`,
  ];
  return candidates.find((text) => text && text.length <= SEO_TITLE_MAX_LENGTH) ?? `${shownTitle}: Japanese ${type}`;
}

/** Fixed en-US formatting: the same text must reach every crawler, whatever the request's display preferences. */
export function deckMetaDescription(shownTitle: string, d: Deck): string {
  const type = getMediaTypeText(d.mediaType).toLowerCase();
  const { japanese, english } = alternateTitles(shownTitle, d);
  const year = releaseYear(d);
  const difficulty = difficultyPhrase(d);

  const names = [[japanese, english].filter(Boolean).join(', '), japanese, ''].filter((n, i, all) => all.indexOf(n) === i);
  const size = [unitCount(d), d.characterCount && !audioVisualTypes.has(d.mediaType) ? `${formatNumber(d.characterCount)} characters` : ''].filter(Boolean);
  const sizes = [size.join(', '), size[0] ?? ''].filter((s, i, all) => all.indexOf(s) === i);
  const offers = [' Vocabulary list and free Anki deck.', ' Free Anki deck.', ''];

  const build = (name: string, sizeText: string, offer: string) => {
    const intro = `${shownTitle}${name ? ` (${name})` : ''} is a ${year ? `${year} ` : ''}Japanese ${type}${sizeText ? `: ${sizeText}` : ''}.`;
    const rating = difficulty ? ` ${capitalise(difficulty.name)} difficulty, ${difficulty.value} out of 5.` : '';
    return `${intro}${rating}${offer}`;
  };

  for (const sizeText of sizes) {
    for (const name of names) {
      for (const offer of offers) {
        const text = build(name, sizeText, offer);
        if (text.length <= META_DESCRIPTION_MAX_LENGTH) return text;
      }
    }
  }

  return (
    build('', '', '')
      .slice(0, META_DESCRIPTION_MAX_LENGTH - 1)
      .replace(/\s+\S*$/, '') + '…'
  );
}

export function deckOverviewHeading(shownTitle: string, d: Deck): string {
  return shownDifficulty(d) === null ? 'Japanese study overview' : `How hard is ${shownTitle} in Japanese?`;
}

export function deckOverviewParagraphs(shownTitle: string, d: Deck, milestones?: CoverageMilestones | null): string[] {
  const type = getMediaTypeText(d.mediaType).toLowerCase();
  const { japanese, english } = alternateTitles(shownTitle, d);
  const names = [japanese, english].filter(Boolean).join(', ');
  const year = releaseYear(d);
  const units = unitCount(d);
  const difficulty = difficultyPhrase(d);

  const about = [`${shownTitle}${names ? ` (${names})` : ''} is a Japanese ${type}${year ? ` from ${year}` : ''}${units ? ` in ${units}` : ''}.`];
  if (difficulty) {
    const votes = d.distinctVoterCount > 0 ? `, based on its text and ${formatNumber(d.distinctVoterCount)} learner ${d.distinctVoterCount === 1 ? 'vote' : 'votes'}` : '';
    about.push(`Its difficulty on Jiten is ${difficulty.name}, ${difficulty.value} out of 5${votes}.`);
  }

  const study: string[] = [];
  if (d.characterCount) {
    const perUnit =
      d.childrenDeckCount > 1
        ? `, about ${formatNumber(Math.round(d.characterCount / d.childrenDeckCount / 100) * 100)} per ${unitLabel(1, d.mediaType).toLowerCase()}`
        : '';
    study.push(
      `It runs to ${formatNumber(d.characterCount)} characters${perUnit}, with ${formatNumber(d.uniqueWordCount)} unique words and ${formatNumber(d.uniqueKanjiCount)} different kanji.`
    );
  }
  const words80 = milestones?.[80] ?? 0;
  const words90 = milestones?.[90] ?? 0;
  if (words80 > 0 && words90 > words80) {
    study.push(`The ${formatNumber(words80)} most common words cover 80% of the text, and ${formatNumber(words90)} cover 90%.`);
  }
  if (d.speechSpeed > 0) {
    study.push(`Speech averages ${formatNumber(Math.round(d.speechSpeed))} mora per minute.`);
  }
  if (d.uniqueWordCount) {
    study.push('You can study the full vocabulary list on Jiten or download it as an Anki deck.');
  }

  return [about.join(' '), study.join(' ')].filter(Boolean);
}
