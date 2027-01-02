<script setup lang="ts">
  import Tag from 'primevue/tag';
  import { hasRelease, type JimakuRelease } from '~/utils/jimakuReleases';

  const props = defineProps<{ releases: JimakuRelease[]; pattern: string }>();
  const emit = defineEmits<{ toggle: [release: JimakuRelease] }>();

  const labelId = useId();
  const severalSeasons = computed(() => new Set(props.releases.map((r) => r.season).filter((s) => s != null)).size > 1);

  const ordered = computed(() => (severalSeasons.value ? [...props.releases].sort((a, b) => (a.season ?? 0) - (b.season ?? 0)) : props.releases));

  const hasTwin = (release: JimakuRelease) =>
    release.label !== release.pattern &&
    props.releases.some((r) => r !== release && r.season === release.season && r.label.toLowerCase() === release.label.toLowerCase());
</script>

<template>
  <div>
    <div :id="labelId" class="text-sm font-medium mb-1">{{ severalSeasons ? 'Releases' : 'Release' }}</div>
    <ul
      :aria-labelledby="labelId"
      class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700"
    >
      <li v-for="release in ordered" :key="release.pattern">
        <button
          type="button"
          class="w-full text-left flex flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2 min-h-11 text-sm cursor-pointer hover:bg-surface-100 dark:hover:bg-surface-800 focus-visible:outline focus-visible:outline-2 focus-visible:outline-primary-500 focus-visible:-outline-offset-2"
          :class="hasRelease(pattern, release) ? 'bg-primary-50 dark:bg-primary-950' : ''"
          :aria-pressed="hasRelease(pattern, release)"
          @click="emit('toggle', release)"
        >
          <i :class="hasRelease(pattern, release) ? 'pi pi-check-circle' : 'pi pi-circle'" class="text-sm" aria-hidden="true" />
          <span class="min-w-0 grow basis-36 break-words">
            <span class="font-medium">{{ release.label }}<template v-if="release.season != null">, season {{ release.season }}</template></span>
            <span v-if="hasTwin(release)" class="block text-xs text-surface-600 dark:text-surface-300">{{ release.pattern }}</span>
          </span>
          <Tag v-if="release.inDeck > 0" value="In deck" severity="secondary" />
          <span class="tabular-nums text-xs">{{ release.episodes }} {{ release.episodes === 1 ? 'episode' : 'episodes' }}</span>
          <span v-if="release.held > 0" class="tabular-nums text-xs">{{ release.held }} on hold</span>
          <span class="text-xs text-surface-600 dark:text-surface-300">{{ release.extension }}</span>
        </button>
      </li>
    </ul>
    <p v-if="severalSeasons" class="text-xs text-surface-600 dark:text-surface-300 mt-1">
      Select every season the deck covers. Episodes are numbered from the first season to the last.
    </p>
  </div>
</template>
