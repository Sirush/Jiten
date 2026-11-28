<script setup lang="ts">
  import { CardType, type RecentKanjiReviewDto, type RecentReviewDto } from '~/types';
  import { stripRuby } from '~/utils/stripRuby';
  import { cardRefOfRow, kanjiPageLink } from '~/utils/studyCard';

  definePageMeta({ middleware: ['auth'] });
  const route = useRoute();
  const router = useRouter();
  const { isKanji, cardTypeQuery, typeTitle } = useSrsCardType();

  const pageTitle = computed(() => typeTitle((type) => `${type} Review History`, 'Review History'));
  useHead({ title: pageTitle });

  const offset = computed(() => (route.query.offset ? Number(route.query.offset) : 0));
  const limit = computed(() => (route.query.limit ? Number(route.query.limit) : undefined));

  const cardType = computed(() => cardTypeQuery.value.cardType);

  const { data: response, status } = await useApiFetchPaginated<RecentReviewDto[] | RecentKanjiReviewDto[]>('srs/review-history', {
    query: { offset, limit, cardType },
    watch: [offset, limit, cardType],
  });

  watch(cardType, () => {
    if (route.query.offset) router.replace({ query: { ...route.query, offset: undefined } });
  });

  const reviewsOf = <T extends RecentKanjiReviewDto | RecentReviewDto>(type: CardType) =>
    (response.value?.data ?? []).filter((review) => cardRefOfRow(review).type === type) as T[];
  const kanjiReviews = computed(() => reviewsOf<RecentKanjiReviewDto>(CardType.Kanji));
  const wordReviews = computed(() => reviewsOf<RecentReviewDto>(CardType.Word));

  const { start, end, totalItems, previousLink, nextLink, currentPage, totalPages, pageLinkFor, pageSize } = usePagination(response);

  function wordDisplay(review: RecentReviewDto) {
    return review.wordText ? stripRuby(review.wordText) : `${review.wordId}`;
  }
</script>

<template>
  <div class="container mx-auto p-2 md:p-4">
    <SrsSubNav />
    <div class="flex flex-wrap items-center justify-between gap-2 mb-4 min-h-[2.5rem]">
      <h1 class="text-xl sm:text-2xl font-bold">{{ pageTitle }}</h1>
      <SrsCardTypeSwitch />
    </div>

    <PaginationControls
      :previous-link="previousLink"
      :next-link="nextLink"
      :current-page="currentPage"
      :total-pages="totalPages"
      :page-link-for="pageLinkFor"
      :start="start"
      :end="end"
      :total-items="totalItems"
      item-label="reviews"
      :page-size="pageSize"
      :page-size-options="[25, 50, 100]"
    />

    <div
      v-if="status === 'pending'"
      class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm overflow-hidden divide-y divide-surface-100 dark:divide-surface-800"
    >
      <div v-for="i in 10" :key="i" class="flex items-center gap-2 py-2 px-3">
        <div class="h-4 w-28 rounded bg-surface-200 dark:bg-surface-700 animate-pulse shrink-0" />
        <div class="h-4 w-24 rounded bg-surface-200 dark:bg-surface-700 animate-pulse" />
        <div class="h-4 w-[40px] rounded bg-surface-200 dark:bg-surface-700 animate-pulse ml-auto shrink-0" />
        <div class="h-5 w-[48px] rounded bg-surface-200 dark:bg-surface-700 animate-pulse shrink-0" />
      </div>
    </div>

    <template v-else-if="response?.data?.length">
      <SrsReviewRows v-if="isKanji" :reviews="kanjiReviews" show-state>
        <template #link="{ review }">
          <NuxtLink
            :to="kanjiPageLink(review.character)"
            class="font-medium text-xl leading-none text-primary hover:underline shrink-0"
            v-bind="japaneseTextAttrs(review.character)"
          >
            {{ review.character }}
          </NuxtLink>
        </template>
      </SrsReviewRows>
      <SrsReviewRows v-else :reviews="wordReviews">
        <template #link="{ review }">
          <NuxtLink :to="`/vocabulary/${review.wordId}/${review.readingIndex}/reviews`" class="font-medium text-sm text-primary hover:underline truncate">
            {{ wordDisplay(review) }}
          </NuxtLink>
        </template>
      </SrsReviewRows>
    </template>

    <div
      v-else
      class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm p-12 text-center text-surface-400"
    >
      No reviews yet
    </div>

    <PaginationControls
      :previous-link="previousLink"
      :next-link="nextLink"
      :current-page="currentPage"
      :total-pages="totalPages"
      :page-link-for="pageLinkFor"
      :start="start"
      :end="end"
      :total-items="totalItems"
      :show-summary="false"
      :scroll-to-top-on-navigate="true"
    />
  </div>
</template>
