<script setup lang="ts">
  definePageMeta({
    middleware: ['auth'],
  });

  useHead({ title: 'Cards - Settings' });

  const { isKanji } = useSrsCardType();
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
