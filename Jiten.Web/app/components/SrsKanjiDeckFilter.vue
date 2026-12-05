<script setup lang="ts">
  import { KANJI_DECK_JLPT_OPTIONS, KANJI_DECK_JOUYOU_OPTIONS, KANJI_DECK_STATUS_OPTIONS, type KanjiJouyouFilter } from '~/utils/kanjiDeck';

  const statuses = defineModel<string[]>('statuses', { required: true });
  const jlptLevels = defineModel<string[]>('jlptLevels', { required: true });
  const jouyou = defineModel<KanjiJouyouFilter>('jouyou', { default: '' });

  defineProps<{ hideStatuses?: boolean }>();

  const popover = ref();

  const activeCount = computed(() => statuses.value.length + jlptLevels.value.length + (jouyou.value ? 1 : 0));

  const reset = () => {
    statuses.value = [];
    jlptLevels.value = [];
    jouyou.value = '';
  };
</script>

<template>
  <div class="relative shrink-0">
    <Button class="max-md:px-2!" aria-label="Filters" @click="popover.toggle($event)">
      <Icon name="material-symbols:filter-list" size="1.25em" />
      <span class="hidden md:inline">Filters</span>
    </Button>
    <Badge v-if="activeCount > 0" :value="activeCount" severity="warn" class="absolute -top-2 -right-2 pointer-events-none" />
  </div>

  <Popover ref="popover">
    <div class="flex w-[min(20rem,calc(100vw_-_2rem))] flex-col gap-3 p-1">
      <template v-if="!hideStatuses">
        <div class="flex items-center justify-between gap-2">
          <span class="text-sm font-semibold text-gray-700 dark:text-gray-200">Status</span>
          <span class="text-xs text-gray-500 dark:text-gray-400">{{ statuses.length === 0 ? 'All statuses' : `${statuses.length} selected` }}</span>
        </div>
        <div class="grid grid-cols-2 gap-x-3 gap-y-1">
          <div v-for="option in KANJI_DECK_STATUS_OPTIONS" :key="option.value" class="flex min-h-8 items-center gap-2">
            <Checkbox v-model="statuses" :value="option.value" :input-id="`kanji-status-${option.value}`" class="shrink-0" />
            <label :for="`kanji-status-${option.value}`" class="flex-1 cursor-pointer text-sm">{{ option.label }}</label>
          </div>
        </div>

        <div class="border-t border-gray-200 dark:border-gray-700" />
      </template>

      <div class="flex items-center justify-between gap-2">
        <span class="text-sm font-semibold text-gray-700 dark:text-gray-200">JLPT Level</span>
        <span class="text-xs text-gray-500 dark:text-gray-400">{{ jlptLevels.length === 0 ? 'All levels' : `${jlptLevels.length} selected` }}</span>
      </div>
      <div class="grid grid-cols-3 gap-x-3 gap-y-1">
        <div v-for="option in KANJI_DECK_JLPT_OPTIONS" :key="option.value" class="flex min-h-8 items-center gap-2">
          <Checkbox v-model="jlptLevels" :value="option.value" :input-id="`kanji-jlpt-${option.value}`" class="shrink-0" />
          <label :for="`kanji-jlpt-${option.value}`" class="flex-1 cursor-pointer text-sm">{{ option.label }}</label>
        </div>
      </div>

      <div class="border-t border-gray-200 dark:border-gray-700" />

      <span id="kanjiJouyouFilter" class="text-sm font-semibold text-gray-700 dark:text-gray-200">Jouyou Kanji</span>
      <SelectButton
        v-model="jouyou"
        :options="KANJI_DECK_JOUYOU_OPTIONS"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
        aria-labelledby="kanjiJouyouFilter"
        class="w-full [&>*]:flex-1"
      />

      <div class="flex justify-end border-t border-gray-200 dark:border-gray-700 pt-2">
        <Button severity="danger" size="small" :disabled="activeCount === 0" @click="reset">
          <Icon name="material-symbols:refresh" class="mr-1" />
          Reset
        </Button>
      </div>
    </div>
  </Popover>
</template>
