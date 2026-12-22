<script setup lang="ts">
  import { formatNumber } from '~/utils/formatNumber';
  import Button from 'primevue/button';
  import Popover from 'primevue/popover';
  import { KnownState, StudyDeckType, type DerivationCoverDto, type Word } from '~/types';
  import { useAuthStore } from '~/stores/authStore';
  import { useJitenStore } from '~/stores/jitenStore';
  import { useSrsStore } from '~/stores/srsStore';
  import { useToast } from 'primevue/usetoast';
  import { useConfirm } from 'primevue/useconfirm';
  import { storeToRefs } from 'pinia';
  import { SRS_TIER_CLASSES, SRS_TIER_LABELS, type SrsTier } from '~/utils/kanjiSrsControl';
  import { resetScheduleConfirm, type CardDeckMenuAction } from '~/utils/srsCardActions';

  const { $api } = useNuxtApp();
  const auth = useAuthStore();
  const srsStore = useSrsStore();
  const toast = useToast();
  const confirm = useConfirm();
  const { quickMasterVocabulary } = storeToRefs(useJitenStore());

  const props = defineProps<{
    word: Word;
    knownStatesOverride?: KnownState[];
    redundantVia?: DerivationCoverDto | null;
    guestStudyAction?: boolean;
  }>();

  const emit = defineEmits<{
    changed: [states: KnownState[]];
  }>();

  const knownStates = ref([...(props.knownStatesOverride ?? props.word.knownStates ?? [])]);
  let syncingFromProps = false;
  watch(knownStates, (states) => {
    if (!syncingFromProps) emit('changed', [...states]);
  });
  const op = ref();
  const opActivated = ref(false);
  const deckOpActivated = ref(false);
  const addingToDeck = ref<number | null>(null);

  watch([() => props.knownStatesOverride, () => props.word.knownStates], async ([override, wordStates]) => {
    syncingFromProps = true;
    knownStates.value = [...(override ?? wordStates ?? [])];
    await nextTick();
    syncingFromProps = false;
  });

  const wordPath = computed(() => `${props.word.wordId}/${props.word.mainReading.readingIndex}`);

  const isBlacklisted = computed(() => knownStates.value.includes(KnownState.Blacklisted));
  const isRedundant = computed(() => knownStates.value.includes(KnownState.Redundant));
  const isSuspended = computed(() => knownStates.value.includes(KnownState.Suspended));

  const staticDecks = computed(() => srsStore.studyDecks.filter((d) => d.deckType === StudyDeckType.StaticWordList));

  const redundantTooltip = computed(() => {
    // A derivation cover comes from a different entry entirely, so the form-sibling wording would mislead.
    if (props.redundantVia) return `Covered by ${props.redundantVia.text} (${props.redundantVia.categoryLabel})`;
    if (knownStates.value.includes(KnownState.Mastered)) return 'Known via another form of this word (Mastered)';
    if (knownStates.value.includes(KnownState.Mature)) return 'Known via another form of this word (Mature)';
    if (knownStates.value.includes(KnownState.Young)) return 'Known via another form of this word (Young)';
    if (knownStates.value.includes(KnownState.Blacklisted)) return 'Known via another form of this word (Blacklisted)';
    return 'Covered by another form of this word in your deck (not yet studied)';
  });

  const notifyRestored = (reviews: number) => {
    if (reviews <= 0) return;
    toast.add({
      severity: 'info',
      summary: 'History restored',
      detail: `Restored ${formatNumber(reviews)} review${reviews === 1 ? '' : 's'} from your previous ${plainText.value} card.`,
      life: 6000,
    });
  };

  const masterWord = async () => {
    op.value?.hide();
    try {
      const result = await $api<{ restored: number; restoredReviews: number }>(`user/vocabulary/add/${wordPath.value}`, { method: 'POST' });
      knownStates.value = [KnownState.Mastered];
      notifyRestored(result?.restoredReviews ?? 0);
    } catch {
      /* state unchanged on failure */
    }
  };

  const blacklistWord = async () => {
    op.value?.hide();
    try {
      await $api<boolean>(`user/vocabulary/blacklist/${wordPath.value}`, { method: 'POST' });
      knownStates.value = [KnownState.Blacklisted];
    } catch {
      /* state unchanged on failure */
    }
  };

  interface ArchivedEntry {
    reviewCount: number;
    archivedAt: string;
    historyTruncated: boolean;
  }

  const archived = ref<ArchivedEntry | null>(null);
  const restoring = ref(false);

  const fetchArchived = async () => {
    try {
      const res = await $api<{ found: boolean } & ArchivedEntry>(`user/vocabulary/archive/${wordPath.value}`);
      archived.value = res?.found ? res : null;
    } catch {
      archived.value = null;
    }
  };

  const restoreWord = async () => {
    restoring.value = true;
    const reviews = archived.value?.reviewCount ?? 0;
    try {
      const result = await $api<{ restored: number; results: { error: string | null; knownStates: KnownState[] | null }[] }>(
        'user/vocabulary/archive/restore',
        {
          method: 'POST',
          body: { forms: [{ wordId: props.word.wordId, readingIndex: props.word.mainReading.readingIndex }] },
        }
      );

      if ((result?.restored ?? 0) === 0) {
        toast.add({
          severity: 'warn',
          summary: 'Could not restore',
          detail: result?.results?.[0]?.error ?? 'This card could not be restored.',
          life: 5000,
        });
        return;
      }

      archived.value = null;
      knownStates.value = result.results?.[0]?.knownStates ?? [KnownState.Young];
      toast.add({
        severity: 'success',
        summary: 'Card restored',
        detail: reviews > 0 ? `Brought back ${formatNumber(reviews)} review${reviews === 1 ? '' : 's'}.` : 'The card is back in your collection.',
        life: 5000,
      });
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Restore failed', detail: extractApiError(e, 'Could not restore this card.'), life: 5000 });
    } finally {
      restoring.value = false;
    }
  };

  const deckMembership = ref<Set<number>>(new Set());
  const membershipLoaded = ref(false);

  const fetchDeckMembership = async () => {
    try {
      const res = await $api<{ result: number[][]; decks: number[][] }>('reader/lookup-vocabulary', {
        method: 'POST',
        body: { words: [[props.word.wordId, props.word.mainReading.readingIndex]] },
      });
      deckMembership.value = new Set(res.decks?.[0] ?? []);
    } catch {
    } finally {
      membershipLoaded.value = true;
    }
  };

  const menuDecks = (contains: boolean) =>
    staticDecks.value.filter((d) => deckMembership.value.has(d.userStudyDeckId) === contains).map((d) => ({ id: d.userStudyDeckId, name: d.name }));
  const decksContaining = computed(() => menuDecks(true));
  const decksNotContaining = computed(() => menuDecks(false));

  const addToDeck = async (deckId: number) => {
    addingToDeck.value = deckId;
    try {
      await srsStore.addDeckWord(deckId, props.word.wordId, props.word.mainReading.readingIndex, 1);
      deckMembership.value.add(deckId);
      toast.add({ severity: 'success', summary: `Added to deck`, life: 1500 });
    } catch {
      fetchDeckMembership();
      toast.add({ severity: 'error', summary: 'Failed to add', life: 3000 });
    } finally {
      addingToDeck.value = null;
    }
  };

  const removeFromDeck = async (deckId: number) => {
    addingToDeck.value = deckId;
    try {
      await srsStore.removeDeckWord(deckId, props.word.wordId, props.word.mainReading.readingIndex);
      deckMembership.value.delete(deckId);
      toast.add({ severity: 'success', summary: 'Removed from deck', life: 1500 });
    } catch {
      toast.add({ severity: 'error', summary: 'Failed to remove', life: 3000 });
    } finally {
      addingToDeck.value = null;
    }
  };

  const deckOp = ref();
  const loadingDecks = ref(false);

  const GUEST_CONTROL_MESSAGES = {
    mark_known: 'Mark the words you know and Jiten shows your coverage (how much you know) on every media.',
    add_to_study: 'Add words to a study list and Jiten schedules their reviews.',
  };
  type GuestControl = keyof typeof GUEST_CONTROL_MESSAGES;

  const guestControl = ref<GuestControl | null>(null);
  const guestPopover = ref<{ show: (event: Event, target?: HTMLElement) => void; hide: () => void } | null>(null);

  const onGuestControlClick = async (control: GuestControl, e: MouseEvent) => {
    const target = e.currentTarget as HTMLElement;
    trackEvent('guest_locked_control_clicked', { control });
    guestPopover.value?.hide();
    guestControl.value = control;
    await nextTick();
    guestPopover.value?.show({ currentTarget: target } as unknown as Event, target);
  };

  const onPlusClick = async (e: MouseEvent) => {
    if (e.ctrlKey) blacklistWord();
    else if (e.shiftKey || quickMasterVocabulary.value) masterWord();
    else {
      opActivated.value = true;
      await nextTick();
      op.value?.toggle(e);
    }
  };

  const onDeckMenuClick = async (e: MouseEvent) => {
    deckOpActivated.value = true;
    await nextTick();
    deckOp.value?.toggle(e);
    fetchDeckMembership();
    fetchArchived();
    if (srsStore.studyDecks.length === 0) {
      loadingDecks.value = true;
      await srsStore.fetchStudyDecks();
      loadingDecks.value = false;
    }
  };

  const reloadKnownStates = async () => {
    knownStates.value = await $api<KnownState[]>(`vocabulary/${wordPath.value}/known-state`);
  };

  const removeWord = async () => {
    try {
      await $api<boolean>(`user/vocabulary/remove/${wordPath.value}`, { method: 'POST' });
      await reloadKnownStates();
      // A word set can still hold the word once its card is gone
      if (!isRedundant.value && (heldTier.value === 'mastered' || heldTier.value === 'blacklisted')) {
        toast.add({
          severity: 'info',
          summary: `Still ${heldTier.value} by a word set`,
          detail: `Use ${heldTier.value === 'mastered' ? 'Unmaster' : 'Unblacklist'} in the menu to override the set for this word.`,
          life: 6000,
        });
      }
    } catch {
      /* state unchanged on failure */
    }
  };

  const plainText = computed(() => stripRubyMarkup(props.word.mainReading.text));

  const confirmForget = () => {
    confirm.require({
      message: `Forget "${plainText.value}"? It leaves your vocabulary and its status resets to new. Your review history is kept — restore it any time from Recently Removed in vocabulary settings, or delete it for good there.`,
      header: 'Forget Word',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Forget',
      rejectLabel: 'Cancel',
      acceptClass: 'p-button-danger',
      accept: removeWord,
    });
  };

  const srsAction = async (action: string) => {
    try {
      await $api('srs/set-vocabulary-state', {
        method: 'POST',
        body: { wordId: props.word.wordId, readingIndex: props.word.mainReading.readingIndex, state: action },
      });
      await reloadKnownStates();
    } catch {
      /* state unchanged on failure */
    }
  };

  const resumeWord = () => srsAction('suspend-remove');
  const suspendWord = () => srsAction('suspend-add');
  const unmasterWord = () => srsAction('neverForget-remove');
  const unblacklistWord = () => srsAction('blacklist-remove');

  const confirmReset = () => confirm.require(resetScheduleConfirm(plainText.value, () => srsAction('reset-schedule')));

  type StateAction = CardDeckMenuAction & { run: () => void };

  const stateAction = (label: string, icon: string, run: () => void, danger = false): StateAction => ({ key: label, label, icon, danger, run });

  const restoreAction = computed<StateAction | null>(() =>
    archived.value === null
      ? null
      : stateAction(
          archived.value.reviewCount > 0
            ? `Restore ${formatNumber(archived.value.reviewCount)} review${archived.value.reviewCount === 1 ? '' : 's'}`
            : 'Restore removed card',
          'pi pi-replay',
          restoreWord
        )
  );

  const stateActions = computed<StateAction[]>(() => {
    if (isRedundant.value) return restoreAction.value ? [restoreAction.value] : [];
    const actions: StateAction[] = [];
    const states = knownStates.value;
    const isActive = states.includes(KnownState.Young) || states.includes(KnownState.Mature) || states.includes(KnownState.Due);

    if (isSuspended.value) {
      actions.push(stateAction('Resume', 'pi pi-play', resumeWord));
      actions.push(stateAction('Master', 'pi pi-check', masterWord));
      actions.push(stateAction('Blacklist', 'pi pi-ban', blacklistWord));
    } else if (states.includes(KnownState.Mastered)) {
      actions.push(stateAction('Unmaster', 'pi pi-replay', unmasterWord));
      actions.push(stateAction('Suspend', 'pi pi-pause', suspendWord));
      actions.push(stateAction('Blacklist', 'pi pi-ban', blacklistWord));
    } else if (isBlacklisted.value) {
      actions.push(stateAction('Unblacklist', 'pi pi-undo', unblacklistWord));
      actions.push(stateAction('Master', 'pi pi-check', masterWord));
    } else if (isActive) {
      actions.push(stateAction('Master', 'pi pi-check', masterWord));
      actions.push(stateAction('Suspend', 'pi pi-pause', suspendWord));
      actions.push(stateAction('Blacklist', 'pi pi-ban', blacklistWord));
      actions.push(stateAction('Reset schedule', 'pi pi-refresh', confirmReset));
    } else {
      return restoreAction.value ? [restoreAction.value] : [];
    }

    if (restoreAction.value) actions.unshift(restoreAction.value);
    actions.push(stateAction('Forget', 'pi pi-trash', confirmForget, true));
    return actions;
  });

  const runStateAction = (key: string) => {
    deckOp.value?.hide();
    stateActions.value.find((action) => action.key === key)?.run();
  };

  const heldTier = computed<SrsTier | null>(() => {
    const states = knownStates.value;
    if (states.includes(KnownState.Mature)) return 'mature';
    if (states.includes(KnownState.Mastered)) return 'mastered';
    if (states.includes(KnownState.Young)) return 'young';
    if (isBlacklisted.value) return 'blacklisted';
    return null;
  });
</script>

<template>
  <ClientOnly>
    <span class="inline-flex items-center gap-1">
      <template v-if="auth.isAuthenticated">
        <template v-if="isRedundant">
          <Tooltip :content="redundantTooltip">
            <span class="text-blue-500 dark:text-blue-300 cursor-default">Redundant</span>
          </Tooltip>
          <Tooltip v-if="redundantVia" :content="redundantVia.categoryLabel">
            <NuxtLink :to="`/vocabulary/${redundantVia.wordId}/${redundantVia.readingIndex}`" class="text-xs text-blue-500 dark:text-blue-300 hover:underline">
              <span class="font-noto-sans" lang="ja">{{ redundantVia.text }}</span>
            </NuxtLink>
          </Tooltip>
        </template>
        <template v-else-if="isSuspended">
          <Tooltip content="Paused, retains its scheduling but is not due for review">
            <span class="cursor-default" :class="SRS_TIER_CLASSES.suspended">{{ SRS_TIER_LABELS.suspended }}</span>
          </Tooltip>
          <Tooltip content="Resume reviews">
            <Button icon="pi pi-play" size="small" text severity="success" @click="resumeWord" />
          </Tooltip>
        </template>
        <template v-else-if="heldTier">
          <span :class="SRS_TIER_CLASSES[heldTier]">{{ SRS_TIER_LABELS[heldTier] }}</span>
          <Button icon="pi pi-minus" size="small" text severity="danger" @click="confirmForget" />
        </template>
        <template v-else>
          <Tooltip
            :content="
              (quickMasterVocabulary ? 'Click: Master\nCtrl+Click: Blacklist' : 'Shift+Click: Master\nCtrl+Click: Blacklist') +
              '\n(Change in the quick cog settings with the Master in 1 click option)'
            "
          >
            <Button icon="pi pi-plus" size="small" text severity="success" @click="onPlusClick" />
          </Tooltip>
        </template>
        <Popover v-if="opActivated" ref="op" :pt="{ content: { class: 'p-1' } }">
          <div class="flex flex-col">
            <button
              class="flex items-center gap-2 rounded-md px-3 py-1.5 text-sm text-green-600 hover:bg-green-50 dark:hover:bg-green-900/20 cursor-pointer"
              @click="masterWord"
            >
              <i class="pi pi-check w-4 text-center" />
              <span>Master</span>
            </button>
            <button
              class="flex items-center gap-2 rounded-md px-3 py-1.5 text-sm text-surface-600 dark:text-surface-400 hover:bg-surface-100 dark:hover:bg-surface-700 cursor-pointer"
              @click="blacklistWord"
            >
              <i class="pi pi-ban w-4 text-center" />
              <span>Blacklist</span>
            </button>
          </div>
        </Popover>
        <Button icon="pi pi-ellipsis-h" size="small" text severity="secondary" @click="onDeckMenuClick" />
        <Popover v-if="deckOpActivated" ref="deckOp" :pt="{ content: { class: 'p-1' } }">
          <SrsCardDeckMenu
            :actions="stateActions"
            :decks-loading="loadingDecks || !membershipLoaded"
            :containing="decksContaining"
            :available="decksNotContaining"
            :has-decks="staticDecks.length > 0"
            :busy-id="addingToDeck"
            empty-label="No word list decks"
            :history-link="`/vocabulary/${word.wordId}/${word.mainReading.readingIndex}/reviews`"
            @action="runStateAction"
            @add="addToDeck"
            @remove="removeFromDeck"
            @close="deckOp?.hide()"
          />
        </Popover>
      </template>
      <template v-else>
        <Tooltip content="Mark as known (free account)">
          <Button icon="pi pi-plus" size="small" text severity="success" aria-label="Mark as known" @click="onGuestControlClick('mark_known', $event)" />
        </Tooltip>
        <Button
          v-if="guestStudyAction"
          icon="pi pi-list"
          label="Add to Study List"
          size="small"
          outlined
          severity="secondary"
          @click="onGuestControlClick('add_to_study', $event)"
        />
        <GuestAccountPopover v-if="guestControl" ref="guestPopover" :message="GUEST_CONTROL_MESSAGES[guestControl]" :prompt="guestControl" />
      </template>
    </span>
    <template #fallback>
      <span class="inline-flex items-center gap-1" aria-hidden="true" />
    </template>
  </ClientOnly>
</template>
