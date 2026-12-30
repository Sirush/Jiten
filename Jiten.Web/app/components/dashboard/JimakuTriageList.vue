<script setup lang="ts">
  import Button from 'primevue/button';
  import Message from 'primevue/message';
  import Skeleton from 'primevue/skeleton';
  import Tag from 'primevue/tag';
  import { formatDateTime } from '~/utils/dateFormat';
  import { formatRelativeTime } from '~/utils/relativeTime';
  import { triageDeckText, triageEpisodesText, triageSeasonText, type JimakuTriageEntry, type JimakuTriageView } from '~/utils/jimakuTriage';

  const props = defineProps<{
    entries: JimakuTriageEntry[];
    counts: Record<JimakuTriageView, number>;
    pending: number;
    loaded: boolean;
    error: string | null;
  }>();
  const view = defineModel<JimakuTriageView>('view', { required: true });
  const emit = defineEmits<{ select: [id: number]; hide: [entry: JimakuTriageEntry]; unhide: [id: number]; retry: [] }>();

  const PAGE = 40;
  const limit = ref(PAGE);
  watch(view, () => (limit.value = PAGE));

  const shown = computed(() => props.entries.slice(0, limit.value));
  const waiting = computed(() => !props.loaded || (props.entries.length === 0 && props.pending > 0));

  const views: { value: JimakuTriageView; label: string; hint: string; empty: string }[] = [
    { value: 'Airing', label: 'Airing', hint: 'Shows airing now.', empty: 'No untracked show airing now received a file in the last 10 days.' },
    {
      value: 'Missing',
      label: 'Finished, not on Jiten',
      hint: 'Tracking one of these imports its episodes, then stops once all of them are in.',
      empty: 'Every finished show with a recent file is already on Jiten.',
    },
    { value: 'OnJiten', label: 'Finished, on Jiten', hint: 'New files for shows that already have a deck. Incomplete decks come first.', empty: 'No finished show on Jiten received a file in the last 10 days.' },
    { value: 'Hidden', label: 'Hidden', hint: 'Hidden shows stay here when they receive new files.', empty: 'No hidden show received a file in the last 10 days.' },
  ];
  const current = computed(() => views.find((v) => v.value === view.value)!);

  const deckSeverity = (entry: JimakuTriageEntry) => (!entry.deck ? 'info' : entry.deckIncomplete || entry.deck.seasonUncertain ? 'warn' : 'secondary');
  const votesText = (votes: number) => `Requested, ${votes} ${votes === 1 ? 'vote' : 'votes'}`;
</script>

<template>
  <div>
    <div class="flex flex-wrap gap-2 mb-2" role="group" aria-label="Uploads to show">
      <Button
        v-for="option in views"
        :key="option.value"
        :severity="view === option.value ? undefined : 'secondary'"
        :outlined="view !== option.value"
        :aria-pressed="view === option.value"
        size="small"
        class="min-h-11 sm:min-h-0"
        @click="view = option.value"
      >
        {{ option.label }}
        <span class="tabular-nums">{{ counts[option.value] }}</span>
      </Button>
    </div>

    <p class="text-sm text-surface-600 dark:text-surface-300 mb-3 min-h-5" aria-live="polite">
      {{ current.hint }}
      <template v-if="pending > 0">Looking up {{ pending }} more {{ pending === 1 ? 'show' : 'shows' }}…</template>
    </p>

    <Message v-if="error" severity="error" :closable="false" class="mb-3">
      {{ error }}
      <Button label="Try again" size="small" severity="secondary" class="ml-2" @click="emit('retry')" />
    </Message>

    <ul
      v-if="waiting && !error"
      aria-hidden="true"
      class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700"
    >
      <li v-for="n in 8" :key="n" class="flex items-center gap-3 px-3 py-2">
        <Skeleton width="2.5rem" height="3.75rem" class="shrink-0" />
        <div class="flex-1 space-y-2">
          <Skeleton width="min(18rem, 80%)" height="1rem" />
          <Skeleton width="min(12rem, 60%)" height="0.75rem" />
        </div>
      </li>
    </ul>

    <p v-else-if="entries.length === 0 && !error" class="rounded-lg border border-dashed border-surface-300 dark:border-surface-600 p-6 text-sm">
      {{ current.empty }} Search by title above to find an older one.
    </p>

    <ul
      v-else-if="entries.length > 0"
      class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700"
    >
      <li v-for="entry in shown" :key="entry.id" class="flex items-center gap-2 pr-2 first:rounded-t-lg last:rounded-b-lg row-hover">
        <div class="min-w-0 flex-1 flex flex-col md:flex-row md:items-center gap-x-4 gap-y-1 py-2">
          <button
            type="button"
            class="min-w-0 flex-1 text-left flex items-center gap-3 px-3 cursor-pointer focus-visible:outline focus-visible:outline-2 focus-visible:outline-primary-500 focus-visible:-outline-offset-2"
            @click="emit('select', entry.id)"
          >
            <img
              v-if="entry.airing?.coverUrl"
              :src="entry.airing.coverUrl"
              alt=""
              width="40"
              height="60"
              loading="lazy"
              referrerpolicy="no-referrer"
              class="h-15 w-10 shrink-0 rounded-sm object-cover"
            />
            <span v-else class="h-15 w-10 shrink-0 rounded-sm bg-surface-200 dark:bg-surface-700" aria-hidden="true" />
            <span class="min-w-0">
              <span class="block font-medium break-words">{{ entry.name }}</span>
              <span v-if="entry.japaneseName" class="block text-xs text-surface-600 dark:text-surface-300" v-bind="japaneseTextAttrs(entry.japaneseName)">{{
                entry.japaneseName
              }}</span>
              <span class="flex flex-wrap gap-x-3 text-xs text-surface-600 dark:text-surface-300 mt-0.5 tabular-nums">
                <span v-if="triageSeasonText(entry)"><i class="pi pi-calendar text-xs mr-1" aria-hidden="true" />{{ triageSeasonText(entry) }}</span>
                <span><i class="pi pi-video text-xs mr-1" aria-hidden="true" />{{ triageEpisodesText(entry) }}</span>
              </span>
            </span>
          </button>

          <div class="flex flex-wrap items-center gap-2 shrink-0 pl-16 md:pl-0 text-xs">
            <NuxtLink v-if="entry.request" :to="`/requests/${entry.request.id}`" target="_blank" class="hover:underline">
              <Tag :value="votesText(entry.request.votes)" severity="success" />
            </NuxtLink>
            <NuxtLink v-if="entry.deck" :to="`/dashboard/media/${entry.deck.deckId}`" target="_blank" class="hover:underline">
              <Tag :value="triageDeckText(entry)" :severity="deckSeverity(entry)" />
            </NuxtLink>
            <Tag v-else-if="view !== 'Missing'" :value="triageDeckText(entry)" :severity="deckSeverity(entry)" />
            <Tooltip :content="`Last upload: ${formatDateTime(entry.lastModified)}`">
              <span class="md:w-28 md:text-right text-surface-600 dark:text-surface-300">{{ formatRelativeTime(entry.lastModified) }}</span>
            </Tooltip>
          </div>
        </div>

        <Button
          v-if="entry.hidden"
          label="Restore"
          size="small"
          severity="secondary"
          text
          class="shrink-0 min-h-11"
          :aria-label="`Restore ${entry.name}`"
          @click="emit('unhide', entry.id)"
        />
        <Button v-else label="Hide" size="small" severity="secondary" text class="shrink-0 min-h-11" :aria-label="`Hide ${entry.name}`" @click="emit('hide', entry)" />
      </li>
    </ul>

    <div v-if="entries.length > limit" class="mt-3 text-center">
      <Button :label="`Show ${Math.min(PAGE, entries.length - limit)} more`" severity="secondary" size="small" @click="limit += PAGE" />
    </div>
  </div>
</template>
