<script setup lang="ts">
  const { cardType, isKanji, cardTypeInfo, hasKanji: showSwitch } = useSrsCardType();

  const visible = useSettingsSearchGroup(
    () => ['FSRS'],
    () => null
  );

  const switching = ref(false);
  watch(cardType, () => {
    switching.value = true;
  });
  const historyOpen = ref(false);
</script>

<template>
  <section v-show="visible" aria-labelledby="fsrs-settings-title">
    <div class="flex flex-wrap items-center justify-between gap-2">
      <h3 id="fsrs-settings-title" class="text-lg font-semibold">{{ isKanji || showSwitch ? cardTypeInfo.copy.fsrsTitle : 'FSRS' }}</h3>
      <SrsCardTypeSwitch />
    </div>
    <p v-if="isKanji" class="mt-1 text-sm text-muted-color">These settings only apply to kanji cards. Your word cards keep their own parameters.</p>
    <SettingsFsrsParameters :key="cardType" v-model:history-open="historyOpen" :card-type="cardType" :switching="switching" />
  </section>
</template>
