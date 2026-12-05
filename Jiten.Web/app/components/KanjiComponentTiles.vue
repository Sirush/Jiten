<script setup lang="ts">
  import type { KanjiComponent, KanjiNestedRadical } from '~/types';

  type TileComponent = KanjiComponent & { known?: boolean };

  const props = defineProps<{
    components: TileComponent[];
    nestedRadical: KanjiNestedRadical | null;
    highlightKnown?: boolean;
    newTab?: boolean;
  }>();

  const NuxtLink = resolveComponent('NuxtLink');
  const target = computed(() => (props.newTab ? '_blank' : undefined));

  const { meaningOf } = useKanjiKeywords();
  const tileMeaning = (component: TileComponent) => meaningOf(component.linkCharacter ?? component.character, component.meaning);

  const isKnown = (component: TileComponent) => props.highlightKnown && !!component.known;

  const roles = (component: TileComponent) => [component.isRadical ? 'radical' : null, component.isPhonetic ? 'phonetic' : null].filter(Boolean).join(', ');

  const tileTooltip = (component: TileComponent) => {
    const parts: string[] = [];
    if (component.original) parts.push(`Variant of ${component.original}`);
    if (component.isPhonetic) parts.push("Phonetic component (音符): often hints at the on'yomi");
    return parts.join('. ');
  };
</script>

<template>
  <div class="flex flex-wrap gap-2">
    <Tooltip v-for="component in components" :key="component.character" :content="tileTooltip(component)">
      <component
        :is="component.linkCharacter ? NuxtLink : 'div'"
        :to="component.linkCharacter ? `/kanji/${component.linkCharacter}` : undefined"
        :target="component.linkCharacter ? target : undefined"
        class="inline-flex max-w-full items-center gap-2 px-3 py-2 rounded-lg border"
        :class="[
          isKnown(component) ? 'border-green-300 dark:border-green-800' : 'border-surface-200 dark:border-surface-700',
          component.linkCharacter ? 'hover:border-primary-500 dark:hover:border-primary-400 hover:bg-surface-50 dark:hover:bg-surface-800 transition-colors' : '',
        ]"
      >
        <span class="text-2xl font-medium" :class="isKnown(component) ? 'text-green-600 dark:text-green-300' : undefined" lang="ja">{{ component.character }}</span>
        <span v-if="tileMeaning(component) || roles(component) || isKnown(component)" class="flex min-w-0 flex-col">
          <span v-if="tileMeaning(component)" class="text-sm text-surface-700 dark:text-surface-300 max-w-[10rem] truncate">{{ tileMeaning(component) }}</span>
          <span v-if="roles(component) || isKnown(component)" class="flex flex-wrap gap-x-1.5 text-[11px]">
            <span v-if="roles(component)" class="text-primary-600 dark:text-primary-400">{{ roles(component) }}</span>
            <span v-if="isKnown(component)" class="text-green-700 dark:text-green-300">known</span>
          </span>
        </span>
      </component>
    </Tooltip>
  </div>
  <p v-if="nestedRadical" class="mt-3 text-sm text-surface-600 dark:text-surface-400">
    Radical:
    <NuxtLink
      v-if="nestedRadical.linkCharacter"
      :to="`/kanji/${nestedRadical.linkCharacter}`"
      :target="target"
      class="text-base font-medium text-primary-600 dark:text-primary-400 hover:underline"
      lang="ja"
      >{{ nestedRadical.character }}</NuxtLink
    >
    <span v-else class="text-base font-medium text-surface-800 dark:text-surface-100" lang="ja">{{ nestedRadical.character }}</span>
    <template v-if="nestedRadical.meaning"> ({{ nestedRadical.meaning }})</template>, inside <span class="text-base" lang="ja">{{ nestedRadical.inside }}</span>
  </p>
</template>
