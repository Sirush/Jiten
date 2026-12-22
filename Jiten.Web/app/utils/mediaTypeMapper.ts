import { formatNumber } from '~/utils/formatNumber';
import { MediaType, MediaTypeGroup } from '~/types';

export function getMediaTypeText(mediaType: MediaType): string {
  switch (mediaType) {
    case MediaType.Anime:
      return 'Anime';
    case MediaType.Drama:
      return 'Drama';
    case MediaType.Movie:
      return 'Movie';
    case MediaType.Novel:
      return 'Novel';
    case MediaType.NonFiction:
      return 'Non-Fiction';
    case MediaType.VideoGame:
      return 'Video Game';
    case MediaType.VisualNovel:
      return 'Visual Novel';
    case MediaType.WebNovel:
      return 'Web Novel';
    case MediaType.Manga:
      return 'Manga';
    case MediaType.Audio:
      return 'Audio';
    case MediaType.YouTube:
      return 'YouTube';
    default:
      return 'Unknown';
  }
}

// Slugs are a public URL contract (sitemap, inbound links); renaming one needs a 301 from the old value.
const mediaTypeSlugMap: Record<number, string> = {
  [MediaType.Anime]: 'anime',
  [MediaType.Drama]: 'drama',
  [MediaType.Movie]: 'movies',
  [MediaType.Novel]: 'novels',
  [MediaType.NonFiction]: 'non-fiction',
  [MediaType.VideoGame]: 'video-games',
  [MediaType.VisualNovel]: 'visual-novels',
  [MediaType.WebNovel]: 'web-novels',
  [MediaType.Manga]: 'manga',
  [MediaType.Audio]: 'audio',
  [MediaType.YouTube]: 'youtube',
};

// Requestable but not yet browsable
const unlistedMediaTypes = new Set<MediaType>([]);

export function isListedMediaType(mediaType: MediaType): boolean {
  return !unlistedMediaTypes.has(mediaType);
}

export function getListedMediaTypes(): MediaType[] {
  return (Object.values(MediaType).filter((v): v is MediaType => typeof v === 'number') as MediaType[]).filter(isListedMediaType);
}

export function getMediaTypeSlug(mediaType: MediaType): string {
  return mediaTypeSlugMap[mediaType] ?? String(mediaType);
}

export function getMediaTypeFromSlug(slug: string): MediaType | null {
  for (const [type, s] of Object.entries(mediaTypeSlugMap)) {
    if (s === slug) return Number(type) as MediaType;
  }
  return null;
}

export function getMediaTypePluralText(mediaType: MediaType): string {
  switch (mediaType) {
    case MediaType.Anime:
      return 'Anime';
    case MediaType.Drama:
      return 'Dramas';
    case MediaType.Movie:
      return 'Movies';
    case MediaType.Novel:
      return 'Novels';
    case MediaType.NonFiction:
      return 'Non-Fiction Books';
    case MediaType.VideoGame:
      return 'Video Games';
    case MediaType.VisualNovel:
      return 'Visual Novels';
    case MediaType.WebNovel:
      return 'Web Novels';
    case MediaType.Manga:
      return 'Manga';
    case MediaType.Audio:
      return 'Audio Works';
    case MediaType.YouTube:
      return 'YouTube';
    default:
      return 'Media';
  }
}

// Media counted by volume in everyday speech: the unit total is the headline, whole works the sub-line.
const unitHeadlineTypes = new Set([MediaType.Novel, MediaType.Manga, MediaType.NonFiction, MediaType.WebNovel]);

export interface CompletedDisplay {
  value: number;
  label: string;
  sub: string | null;
}

export function unitLabel(count: number, mediaType: MediaType | null): string {
  const plural = mediaType === null ? 'Entries' : getChildrenCountText(mediaType);
  return count === 1 ? (plural === 'Entries' ? 'Entry' : plural.replace(/s$/, '')) : plural;
}

/** Sub-line is null for visual novels (routes are not a tracked unit), not-yet-backfilled rows (unit count 0), or when it would repeat the headline. */
export function getCompletedDisplay(mediaType: MediaType | null, completedUnitCount: number, completedDeckCount: number): CompletedDisplay {
  const units = completedUnitCount || 0;

  if (mediaType !== null && unitHeadlineTypes.has(mediaType) && units > 0) {
    return {
      value: units,
      label: `${unitLabel(units, mediaType)} completed`,
      sub: units === completedDeckCount ? null : `${formatNumber(completedDeckCount)} ${completedDeckCount === 1 ? 'work' : 'works'} completed`,
    };
  }

  return {
    value: completedDeckCount,
    label: 'Completed',
    sub: mediaType !== MediaType.VisualNovel && units > completedDeckCount ? `${formatNumber(units)} ${unitLabel(units, mediaType).toLowerCase()}` : null,
  };
}

export function getChildrenCountText(mediaType: MediaType): string {
  switch (mediaType) {
    case MediaType.Anime:
      return 'Episodes';
    case MediaType.Drama:
      return 'Episodes';
    case MediaType.Movie:
      return 'Movies';
    case MediaType.Manga:
      return 'Volumes';
    case MediaType.Novel:
      return 'Volumes';
    case MediaType.NonFiction:
      return 'Volumes';
    case MediaType.VideoGame:
      return 'Entries';
    case MediaType.VisualNovel:
      return 'Routes';
    case MediaType.WebNovel:
      return 'Parts';
    case MediaType.Audio:
      return 'Entries';
    case MediaType.YouTube:
      return 'Videos';
    default:
      return 'Unknown';
  }
}

export function getMediaTypeGroupText(group: MediaTypeGroup): string {
  switch (group) {
    case MediaTypeGroup.Prose:
      return 'Prose';
    case MediaTypeGroup.VisualText:
      return 'Visual Text';
    case MediaTypeGroup.AudioVisual:
      return 'Audio Visual';
    case MediaTypeGroup.NonFiction:
      return 'Non-Fiction';
    default:
      return 'Unknown';
  }
}

export function getMediaTypePrefix(mediaType?: MediaType): string {
  switch (mediaType) {
    case MediaType.Anime:
    case MediaType.Drama:
    case MediaType.Movie:
    case MediaType.Audio:
      return 'Ep';
    case MediaType.Novel:
    case MediaType.NonFiction:
    case MediaType.WebNovel:
    case MediaType.Manga:
      return 'Vol';
    case MediaType.VisualNovel:
    case MediaType.VideoGame:
      return 'Part';
    default:
      return '#';
  }
}
