<script setup lang="ts">
  import type { KanjiMassActionRequest } from '~/types';
  import type { MassActionApi, MassActionWordCard } from '~/utils/srsMassActions';

  const emit = defineEmits<{ changed: [] }>();

  const { $api } = useNuxtApp();
  const kanjiApi = useKanjiSrsApi();
  const { isKanji } = useSrsCardType();

  const wordApi: MassActionApi = {
    preview: (request) => $api<{ data: MassActionWordCard[]; totalItems: number }>('srs/mass-action/preview', { method: 'POST', body: request }),
    execute: (request) => $api<{ affectedCount: number }>('srs/mass-action/execute', { method: 'POST', body: request }),
  };

  /** The kanji form never offers delete-cards, the one action the kanji request type lacks. */
  const kanjiMassApi: MassActionApi = {
    preview: (request) => kanjiApi.previewKanjiMassAction(request as KanjiMassActionRequest),
    execute: (request) => kanjiApi.executeKanjiMassAction(request as KanjiMassActionRequest),
  };
</script>

<template>
  <SettingsMassActionsForm v-if="isKanji" key="kanji" kind="kanji" :api="kanjiMassApi" />
  <SettingsMassActionsForm v-else key="word" kind="word" :api="wordApi" @changed="emit('changed')" />
</template>
