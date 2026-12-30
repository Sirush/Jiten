<script setup lang="ts">
  import Button from 'primevue/button';
  import InputNumber from 'primevue/inputnumber';
  import InputText from 'primevue/inputtext';
  import Message from 'primevue/message';
  import SelectButton from 'primevue/selectbutton';
  import Skeleton from 'primevue/skeleton';
  import Tag from 'primevue/tag';
  import { formatDateTime } from '~/utils/dateFormat';
  import { formatRelativeTime } from '~/utils/relativeTime';
  import { jimakuEntryPath, triageDeckText, triageEpisodesText, triageSeasonText, type JimakuKind, type JimakuScope, type JimakuTriageEntry, type JimakuTriageView } from '~/utils/jimakuTriage';

  const props = defineProps<{
    entries: JimakuTriageEntry[];
    kind: JimakuKind;
    counts: Record<JimakuTriageView, number>;
    remaining: number;
    pending: number;
    loaded: boolean;
    loadingMore: boolean;
    error: string | null;
  }>();
  const scope = defineModel<JimakuScope>('scope', { required: true });
  const view = defineModel<JimakuTriageView>('view', { required: true });
  const query = defineModel<string>('query', { required: true });
  const yearFrom = defineModel<number | null>('yearFrom', { required: true });
  const yearTo = defineModel<number | null>('yearTo', { required: true });
  const emit = defineEmits<{ select: [id: number]; hide: [entry: JimakuTriageEntry]; unhide: [id: number]; retry: []; more: [] }>();

  const waiting = computed(() => !props.loaded || (scope.value === 'recent' && props.entries.length === 0 && props.pending > 0));
  const filtered = computed(() => scope.value === 'all' && (!!query.value.trim() || yearFrom.value != null || yearTo.value != null));

  const scopes: { label: string; value: JimakuScope }[] = [
    { label: 'Last 10 days', value: 'recent' },
    { label: 'All of Jimaku', value: 'all' },
  ];

  const viewLabels = computed<Partial<Record<JimakuTriageView, string>>>(() =>
    props.kind === 'film'
      ? { Missing: 'Not on Jiten', OnJiten: 'On Jiten', Hidden: 'Hidden' }
      : { Airing: 'Airing', Missing: 'Finished, not on Jiten', OnJiten: 'Finished, on Jiten', Hidden: 'Hidden' },
  );

  const hint = computed(() => {
    const film = props.kind === 'film';
    switch (view.value) {
      case 'Airing':
        return 'Shows airing now.';
      case 'Missing':
        return film ? 'Each film opens its import page in a new tab.' : 'Tracking one of these imports its episodes, then stops once all of them are in.';
      case 'OnJiten':
        if (film) return 'Films that already have a deck.';
        return scope.value === 'recent' ? 'New files for shows that already have a deck. Incomplete decks come first.' : 'Shows that already have a deck.';
      default:
        return film ? 'Hidden films stay here when they receive new files.' : 'Hidden shows stay here when they receive new files.';
    }
  });

  const empty = computed(() => {
    if (filtered.value) return 'No entry matches these filters.';
    const items = props.kind === 'film' ? 'film' : 'show';
    if (scope.value === 'all') {
      if (view.value === 'Hidden') return `No ${items} is hidden.`;
      return view.value === 'Missing' ? `Every ${items} on Jimaku is already on Jiten.` : `No untracked ${items} on Jimaku fits this view.`;
    }
    return `No ${items} in this view received a file in the last 10 days. Switch to All of Jimaku to find older ones.`;
  });

  const isPlainClick = (event: MouseEvent) => !(event.ctrlKey || event.metaKey || event.shiftKey || event.altKey);
  const onEntryClick = (event: MouseEvent, id: number) => {
    if (props.kind === 'film' || !isPlainClick(event)) return;
    event.preventDefault();
    emit('select', id);
  };

  const coverOf = (entry: JimakuTriageEntry) => entry.airing?.coverUrl ?? (entry.deck?.coverName?.startsWith('http') ? entry.deck.coverName : null);

  const deckSeverity = (entry: JimakuTriageEntry) => (!entry.deck ? 'info' : entry.deckIncomplete || entry.deck.seasonUncertain ? 'warn' : 'secondary');
  const votesText = (votes: number) => `Requested, ${votes} ${votes === 1 ? 'vote' : 'votes'}`;
</script>

<template>
  <div>
    <div class="flex flex-wrap items-end gap-3 mb-3">
      <SelectButton v-model="scope" :options="scopes" option-label="label" option-value="value" :allow-empty="false" size="small" aria-label="Entries to list" />
      <template v-if="scope === 'all'">
        <div class="basis-full sm:basis-0 flex-1 sm:min-w-48 sm:max-w-sm">
          <label for="triageQuery" class="block text-sm font-medium mb-1">Title</label>
          <InputText id="triageQuery" v-model="query" size="small" fluid />
        </div>
        <div class="w-24">
          <label for="triageYearFrom" class="block text-sm font-medium mb-1">From year</label>
          <InputNumber v-model="yearFrom" input-id="triageYearFrom" :min="1900" :max="2100" :use-grouping="false" placeholder="2010" size="small" fluid />
        </div>
        <div class="w-24">
          <label for="triageYearTo" class="block text-sm font-medium mb-1">To year</label>
          <InputNumber v-model="yearTo" input-id="triageYearTo" :min="1900" :max="2100" :use-grouping="false" placeholder="2020" size="small" fluid />
        </div>
      </template>
    </div>

    <div class="flex flex-wrap gap-2 mb-2" role="group" aria-label="Uploads to show">
      <Button
        v-for="(label, option) in viewLabels"
        :key="option"
        :severity="view === option ? undefined : 'secondary'"
        :outlined="view !== option"
        :aria-pressed="view === option"
        size="small"
        class="min-h-11 sm:min-h-0"
        @click="view = option"
      >
        {{ label }}
        <span class="tabular-nums">{{ counts[option] }}</span>
      </Button>
    </div>

    <p class="text-sm text-surface-600 dark:text-surface-300 mb-3 min-h-5" aria-live="polite">
      {{ hint }}
      <template v-if="pending > 0 && scope === 'recent'">Looking up {{ pending }} more {{ pending === 1 ? 'entry' : 'entries' }}…</template>
      <template v-else-if="pending > 0">The year is still being looked up for {{ pending }} {{ pending === 1 ? 'entry' : 'entries' }}…</template>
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
      {{ empty }}
    </p>

    <ul
      v-else-if="entries.length > 0"
      class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700"
    >
      <li v-for="entry in entries" :key="entry.id" class="flex items-center gap-2 pr-2 first:rounded-t-lg last:rounded-b-lg row-hover">
        <div class="min-w-0 flex-1 flex flex-col md:flex-row md:items-center gap-x-4 gap-y-1 py-2">
          <a
            :href="jimakuEntryPath(entry.id, kind)"
            :target="kind === 'film' ? '_blank' : undefined"
            class="group min-w-0 flex-1 text-left flex items-center gap-3 px-3 cursor-pointer focus-visible:outline focus-visible:outline-2 focus-visible:outline-primary-500 focus-visible:-outline-offset-2"
            @click="onEntryClick($event, entry.id)"
          >
            <img
              v-if="coverOf(entry)"
              :src="coverOf(entry)!"
              alt=""
              width="40"
              height="60"
              loading="lazy"
              referrerpolicy="no-referrer"
              class="h-15 w-10 shrink-0 rounded-sm object-cover"
            />
            <span v-else class="h-15 w-10 shrink-0 rounded-sm bg-surface-200 dark:bg-surface-700" aria-hidden="true" />
            <span class="min-w-0">
              <span class="block font-medium break-words group-hover:underline">{{ entry.name }}</span>
              <span v-if="entry.japaneseName" class="block text-xs text-surface-600 dark:text-surface-300" v-bind="japaneseTextAttrs(entry.japaneseName)">{{
                entry.japaneseName
              }}</span>
              <span class="flex flex-wrap gap-x-3 text-xs text-surface-600 dark:text-surface-300 mt-0.5 tabular-nums">
                <span v-if="triageSeasonText(entry)"><i class="pi pi-calendar text-xs mr-1" aria-hidden="true" />{{ triageSeasonText(entry) }}</span>
                <span v-if="kind !== 'film' && !(scope === 'all' && entry.deck && !entry.airing)"><i class="pi pi-video text-xs mr-1" aria-hidden="true" />{{ triageEpisodesText(entry) }}</span>
              </span>
            </span>
          </a>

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

    <div v-if="remaining > 0 && !waiting" class="mt-3 text-center">
      <Button :label="`Show more (${remaining} left)`" severity="secondary" size="small" :loading="loadingMore" @click="emit('more')" />
    </div>
  </div>
</template>
