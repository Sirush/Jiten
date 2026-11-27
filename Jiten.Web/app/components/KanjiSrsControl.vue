<script setup lang="ts">
  import Button from 'primevue/button';
  import Popover from 'primevue/popover';
  import { useToast } from 'primevue/usetoast';
  import type { CardStateDto, FsrsState, KanjiListDeckMembershipDto } from '~/types';
  import { apiErrorMessage, apiStatusCode } from '~/utils/apiErrorMessage';
  import { SRS_TIER_CLASSES, SRS_TIER_LABELS, kanjiSrsTier, splitKanjiListDecks } from '~/utils/kanjiSrsControl';
  import { CARD_MENU_ACTIONS, cardStateActions, type CardStateAction } from '~/utils/srsCardActions';

  const props = defineProps<{
    character: string;
    /** The card state a list already holds (null without a card); the control then shows the menu alone and leaves loading to the list. */
    listedState?: FsrsState | null;
  }>();

  const emit = defineEmits<{ changed: [] }>();

  const isListed = computed(() => props.listedState !== undefined);

  const kanjiApi = useKanjiSrsApi();
  const toast = useToast();

  const card = ref<CardStateDto | null>(null);
  const tier = computed(() => kanjiSrsTier(card.value));
  const menuActions = computed(() => cardStateActions(isListed.value ? (props.listedState ?? undefined) : card.value?.state).map((key) => ({ key, ...CARD_MENU_ACTIONS[key] })));
  const cardBusy = ref(false);

  const decks = ref<KanjiListDeckMembershipDto[]>([]);
  const decksLoaded = ref(false);
  const deckBusy = ref<number | null>(null);
  const sections = computed(() => splitKanjiListDecks(decks.value));

  const popover = ref<{ toggle: (event: Event) => void; hide: () => void } | null>(null);
  const popoverActivated = ref(false);
  const historyActivated = ref(false);
  const historyVisible = ref(false);

  let cardRequest = 0;
  let deckRequest = 0;

  const loadCard = async () => {
    if (isListed.value) return;
    const id = ++cardRequest;
    try {
      const result = await kanjiApi.getKanjiCardState(props.character);
      if (id === cardRequest) card.value = result.card;
    } catch {}
  };

  const loadDecks = async () => {
    const id = ++deckRequest;
    try {
      const result = await kanjiApi.getKanjiListDecks(props.character);
      if (id !== deckRequest) return;
      decks.value = result;
    } catch {
      if (id !== deckRequest) return;
      decks.value = [];
    } finally {
      if (id === deckRequest) decksLoaded.value = true;
    }
  };

  onMounted(loadCard);

  watch(
    () => props.character,
    () => {
      card.value = null;
      decks.value = [];
      decksLoaded.value = false;
      void loadCard();
    }
  );

  const hidePopover = async () => {
    await nextTick();
    popover.value?.hide();
  };

  async function withRetryOn429<T>(request: () => Promise<T>): Promise<T> {
    try {
      return await request();
    } catch (e) {
      if (apiStatusCode(e) !== 429) throw e;
      await new Promise((resolve) => setTimeout(resolve, 1000));
      return request();
    }
  }

  const onMenuClick = async (e: MouseEvent) => {
    popoverActivated.value = true;
    await nextTick();
    popover.value?.toggle(e);
    void loadDecks();
  };

  const runCardAction = async (action: CardStateAction) => {
    void hidePopover();
    if (cardBusy.value) return;
    cardBusy.value = true;
    try {
      await withRetryOn429(() => kanjiApi.setKanjiState(props.character, action));
      await loadCard();
      emit('changed');
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Action failed', detail: apiErrorMessage(e, 'Could not update this card.'), life: 5000 });
    } finally {
      cardBusy.value = false;
    }
  };

  const setContains = (deckId: number, contains: boolean) => {
    decks.value = decks.value.map((d) => (d.userStudyDeckId === deckId ? { ...d, contains } : d));
  };

  const addToDeck = async (deckId: number) => {
    deckBusy.value = deckId;
    try {
      await kanjiApi.addDeckKanjiBatch(deckId, { characters: [props.character] });
      setContains(deckId, true);
      emit('changed');
      toast.add({ severity: 'success', summary: 'Added to deck', life: 1500 });
    } catch (e) {
      void loadDecks();
      toast.add({ severity: 'error', summary: 'Failed to add', detail: apiErrorMessage(e, 'Could not add this kanji.'), life: 4000 });
    } finally {
      deckBusy.value = null;
    }
  };

  const removeFromDeck = async (deckId: number) => {
    deckBusy.value = deckId;
    try {
      await kanjiApi.removeDeckKanjiBatch(deckId, [props.character]);
      setContains(deckId, false);
      emit('changed');
      toast.add({ severity: 'success', summary: 'Removed from deck', life: 1500 });
    } catch (e) {
      void loadDecks();
      toast.add({ severity: 'error', summary: 'Failed to remove', detail: apiErrorMessage(e, 'Could not remove this kanji.'), life: 4000 });
    } finally {
      deckBusy.value = null;
    }
  };

  const openHistory = async () => {
    void hidePopover();
    historyActivated.value = true;
    await nextTick();
    historyVisible.value = true;
  };
</script>

<template>
  <span class="inline-flex items-center whitespace-nowrap">
    <span class="relative inline-flex items-center">
      <Tooltip content="Card & Decks">
        <Button icon="pi pi-ellipsis-h" size="small" text severity="secondary" aria-label="Kanji card and decks" @click="onMenuClick" />
      </Tooltip>

      <span v-if="!isListed" class="absolute left-full top-1/2 ml-1 -translate-y-1/2 text-sm transition-opacity" :class="{ 'opacity-60': cardBusy }" aria-live="polite">
        <Tooltip v-if="tier === 'suspended'" content="Paused, retains its scheduling but is not due for review">
          <span class="cursor-default" :class="SRS_TIER_CLASSES.suspended">{{ SRS_TIER_LABELS.suspended }}</span>
        </Tooltip>
        <span v-else-if="tier" :class="SRS_TIER_CLASSES[tier]">{{ SRS_TIER_LABELS[tier] }}</span>
      </span>
    </span>

    <Popover v-if="popoverActivated" ref="popover" :pt="{ content: { class: 'p-1' } }">
      <SrsCardDeckMenu
        :actions="menuActions"
        :actions-disabled="cardBusy"
        :decks-loading="!decksLoaded"
        :containing="sections.containing"
        :available="sections.available"
        :has-decks="decks.length > 0"
        :busy-id="deckBusy"
        empty-label="No kanji list decks"
        create-link="/srs/decks?add=kanji-list"
        @action="runCardAction"
        @add="addToDeck"
        @remove="removeFromDeck"
        @history="openHistory"
        @close="hidePopover"
      />
    </Popover>

    <KanjiSrsHistoryDialog v-if="historyActivated" v-model:visible="historyVisible" :character="character" />
  </span>
</template>
