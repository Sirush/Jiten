<script setup lang="ts">
  import type { KanjiReading } from '~/utils/kanjiReadings';

  defineProps<{ reading: KanjiReading }>();
</script>

<template>
  <span lang="ja">{{ reading.stem }}<span v-if="reading.okurigana" class="font-normal opacity-85">{{ reading.okurigana }}</span></span>
</template>
