<script setup lang="ts">
  import type { KanjiComponent, KanjiNestedRadical, KanjiUsedIn } from '~/types';

  const props = defineProps<{
    character: string;
    components: KanjiComponent[];
    nestedRadical: KanjiNestedRadical | null;
    usedIn: KanjiUsedIn[];
    usedInTotal: number;
  }>();

  const { $api } = useNuxtApp();
  const { meaningOf } = useKanjiKeywords();

  const allUsedIn = ref<KanjiUsedIn[] | null>(null);
  const loadingUsedIn = ref(false);
  const visibleUsedIn = computed(() => allUsedIn.value ?? props.usedIn);

  const loadAllUsedIn = async () => {
    loadingUsedIn.value = true;
    try {
      allUsedIn.value = await $api<KanjiUsedIn[]>(`kanji/${encodeURIComponent(props.character)}/used-in`);
    } finally {
      loadingUsedIn.value = false;
    }
  };
</script>

<template>
  <div v-if="components.length > 0" class="border-surface-200 dark:border-surface-700 border rounded-lg p-4">
    <h2 class="text-lg font-semibold mb-3">Composed of</h2>
    <KanjiComponentTiles :components="components" :nested-radical="nestedRadical" />
    <KanjiVgCredit />
  </div>

  <div v-if="usedInTotal > 0" class="border-surface-200 dark:border-surface-700 border rounded-lg p-4">
    <h2 class="text-lg font-semibold mb-3">
      Kanji containing <span lang="ja">{{ character }}</span>
      <span class="ml-1 text-sm font-normal text-surface-500 dark:text-surface-400">({{ usedInTotal }})</span>
    </h2>
    <div class="flex flex-wrap gap-1.5">
      <Tooltip v-for="kanji in visibleUsedIn" :key="kanji.character" :content="meaningOf(kanji.character, kanji.meaning) ?? ''">
        <NuxtLink
          :to="`/kanji/${kanji.character}`"
          class="inline-flex items-center justify-center w-11 h-11 rounded-lg border border-surface-200 dark:border-surface-700 text-2xl hover:border-primary-500 dark:hover:border-primary-400 hover:bg-surface-50 dark:hover:bg-surface-800 transition-colors"
          lang="ja"
        >
          {{ kanji.character }}
        </NuxtLink>
      </Tooltip>
    </div>
    <div v-if="usedInTotal > usedIn.length" class="mt-2">
      <button
        v-if="!allUsedIn"
        class="text-sm text-primary-600 dark:text-primary-400 hover:underline cursor-pointer"
        :disabled="loadingUsedIn"
        @click="loadAllUsedIn"
      >
        {{ loadingUsedIn ? 'Loading...' : `View all ${usedInTotal}` }}
      </button>
      <button v-else class="text-sm text-primary-600 dark:text-primary-400 hover:underline cursor-pointer" @click="allUsedIn = null">View less</button>
    </div>
    <KanjiVgCredit v-if="components.length === 0" />
  </div>
</template>
