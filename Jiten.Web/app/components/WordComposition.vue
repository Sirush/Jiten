<script setup lang="ts">
  import type { WordSummary } from '~/types';

  defineProps<{
    components: WordSummary[];
    hideHeading?: boolean;
    dense?: boolean;
  }>();

  const convertToRuby = useConvertToRuby();
</script>

<template>
  <div v-if="components.length > 0" :class="{ 'mt-2': !dense }">
    <h3 v-if="!hideHeading" class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm" :class="dense ? 'mb-1' : 'mb-2'">Composed of</h3>
    <div class="flex flex-wrap items-center gap-2">
      <template v-for="(component, i) in components" :key="i">
        <span
          v-if="component.isGrammatical"
          class="inline-flex items-center px-1 text-surface-500 dark:text-surface-400"
          :class="dense ? 'text-base' : 'py-2 text-xl'"
          lang="ja"
        >
          {{ component.reading }}
        </span>
        <Tooltip v-else :content="component.mainDefinition ?? ''">
          <NuxtLink
            :to="`/vocabulary/${component.wordId}/${component.readingIndex}`"
            class="group relative inline-flex items-center transition-all"
            :class="
              dense
                ? 'gap-2 py-1 !no-underline'
                : 'gap-3 px-3 py-2 rounded-lg border border-surface-200 dark:border-surface-700 hover:border-primary-500 dark:hover:border-primary-400 hover:bg-surface-50 dark:hover:bg-surface-800'
            "
          >
            <span :class="dense ? 'text-base' : 'text-xl'" class="font-medium" lang="ja" v-html="convertToRuby(component.readingFurigana || component.reading)" />
            <span v-if="component.mainDefinition" class="text-surface-600 dark:text-surface-400 text-xs max-w-[14rem] line-clamp-2">
              {{ component.mainDefinition }}
            </span>
          </NuxtLink>
        </Tooltip>
      </template>
    </div>
  </div>
</template>
