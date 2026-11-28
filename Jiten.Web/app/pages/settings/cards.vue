<script setup lang="ts">
  definePageMeta({
    middleware: ['auth'],
  });

  const { isKanji, typeTitle } = useSrsCardType();

  useHead({ title: () => typeTitle((type) => `${type} Cards - Settings`, 'Cards - Settings') });
</script>

<template>
  <div class="container mx-auto p-2 md:p-4 pb-24">
    <SrsSubNav />
    <KeepAlive include="SrsWordCardsList">
      <SrsKanjiCardsList v-if="isKanji" />
      <SrsWordCardsList v-else />
    </KeepAlive>
  </div>
</template>
