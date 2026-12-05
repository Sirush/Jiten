<script setup lang="ts" generic="K extends string">
  import type { CardDeckMenuAction, CardDeckMenuDeck } from '~/utils/srsCardActions';

  withDefaults(
    defineProps<{
      actions: CardDeckMenuAction<K>[];
      actionsDisabled?: boolean;
      decksLoading: boolean;
      containing: CardDeckMenuDeck[];
      available: CardDeckMenuDeck[];
      /** Whether the user has any deck this card could go in, so an empty Add list reads as "in all of them". */
      hasDecks: boolean;
      busyId: number | null;
      emptyLabel: string;
      createLink?: string;
      historyLink?: string;
    }>(),
    { actionsDisabled: false, createLink: undefined, historyLink: undefined }
  );

  const emit = defineEmits<{ action: [key: K]; add: [deckId: number]; remove: [deckId: number]; history: []; close: [] }>();

  const rowClass =
    'flex items-center gap-2 rounded-md px-3 py-1.5 text-sm text-surface-700 dark:text-surface-300 hover:bg-surface-100 dark:hover:bg-surface-700 cursor-pointer';
  const headerClass = 'px-3 py-1 text-xs font-semibold text-surface-400 uppercase tracking-wide';
  const divider = 'border-t border-surface-200 dark:border-surface-700 my-1';
</script>

<template>
  <div class="flex flex-col">
    <template v-if="actions.length > 0">
      <span :class="headerClass">Card</span>
      <button
        v-for="action in actions"
        :key="action.key"
        type="button"
        class="flex items-center gap-2 rounded-md px-3 py-1.5 text-sm cursor-pointer"
        :class="
          action.danger
            ? 'text-red-600 dark:text-red-400 hover:bg-red-50 dark:hover:bg-red-900/20'
            : 'text-surface-700 dark:text-surface-300 hover:bg-surface-100 dark:hover:bg-surface-700'
        "
        :disabled="actionsDisabled"
        @click="emit('action', action.key)"
      >
        <i :class="action.icon" class="w-4 text-center" />
        <span>{{ action.label }}</span>
      </button>
      <div :class="divider" />
    </template>

    <div v-if="decksLoading" class="flex justify-center py-2">
      <i class="pi pi-spin pi-spinner text-surface-400" />
    </div>
    <template v-else>
      <template v-if="containing.length > 0">
        <span :class="headerClass">In decks</span>
        <button
          v-for="deck in containing"
          :key="deck.id"
          type="button"
          class="group flex items-center gap-2 rounded-md px-3 py-1.5 text-sm cursor-pointer text-green-600 dark:text-green-300 hover:bg-red-50 dark:hover:bg-red-900/20 hover:text-red-600 dark:hover:text-red-300"
          title="Remove from deck"
          :disabled="busyId === deck.id"
          @click="emit('remove', deck.id)"
        >
          <i v-if="busyId === deck.id" class="pi pi-spin pi-spinner w-4 text-center" />
          <i v-else class="pi pi-check w-4 text-center" />
          <span class="truncate max-w-40" v-bind="japaneseTextAttrs(deck.name)">{{ deck.name }}</span>
          <span class="ml-auto pl-2 text-xs invisible group-hover:visible">Remove</span>
        </button>
        <div :class="divider" />
      </template>

      <span :class="headerClass">Add to deck</span>
      <template v-if="available.length > 0">
        <button v-for="deck in available" :key="deck.id" type="button" :class="rowClass" :disabled="busyId === deck.id" @click="emit('add', deck.id)">
          <i v-if="busyId === deck.id" class="pi pi-spin pi-spinner w-4 text-center" />
          <i v-else class="pi pi-list w-4 text-center" />
          <span class="truncate max-w-40" v-bind="japaneseTextAttrs(deck.name)">{{ deck.name }}</span>
        </button>
      </template>
      <span v-else-if="hasDecks" class="px-3 py-1.5 text-sm text-surface-400 italic">In all your decks</span>
      <template v-else>
        <span class="px-3 py-1.5 text-sm text-surface-400 italic">{{ emptyLabel }}</span>
        <NuxtLink v-if="createLink" :to="createLink" :class="[rowClass, 'w-full']" @click="emit('close')">
          <i class="pi pi-plus w-4 text-center" />
          <span>Create Deck</span>
        </NuxtLink>
      </template>
    </template>

    <div :class="divider" />
    <NuxtLink v-if="historyLink" :to="historyLink" :class="[rowClass, 'w-full']" @click="emit('close')">
      <i class="pi pi-history w-4 text-center" />
      <span>Review history</span>
    </NuxtLink>
    <button v-else type="button" :class="[rowClass, 'w-full']" @click="emit('history')">
      <i class="pi pi-history w-4 text-center" />
      <span>Review history</span>
    </button>
  </div>
</template>
