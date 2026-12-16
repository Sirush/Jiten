<script setup lang="ts">
  import { CARD_MENU_ACTIONS, type CardMenuAction } from '~/utils/srsCardActions';

  defineProps<{
    selected: boolean;
    expanded: boolean;
    menuOpen: boolean;
    actions: CardMenuAction[];
    selectLabel?: string;
    menuLabel: string;
  }>();

  const emit = defineEmits<{ toggleExpand: []; toggleSelect: []; toggleMenu: []; action: [action: CardMenuAction]; history: [] }>();

  const menuItemClass = 'w-full flex items-center gap-2 px-3 py-2 text-sm hover:bg-surface-100 dark:hover:bg-surface-800 transition-colors text-left';
</script>

<template>
  <div>
    <div
      class="flex items-center gap-2 sm:gap-3 px-3 py-2 sm:py-2.5 row-hover cursor-pointer select-none"
      :class="{
        'bg-primary-50 dark:bg-primary-900/20': selected,
        'bg-surface-50 dark:bg-surface-800/30': expanded && !selected,
      }"
      @click="emit('toggleExpand')"
    >
      <Checkbox :model-value="selected" :binary="true" :aria-label="selectLabel" @change="emit('toggleSelect')" @click.stop />

      <slot />

      <div class="relative shrink-0" @click.stop>
        <Button
          icon="pi pi-ellipsis-v"
          text
          rounded
          size="small"
          severity="secondary"
          class="!w-8 !h-8"
          :aria-label="menuLabel"
          aria-haspopup="menu"
          :aria-expanded="menuOpen"
          @click="emit('toggleMenu')"
        />

        <Transition name="fade">
          <div
            v-if="menuOpen"
            role="menu"
            class="absolute right-0 top-full mt-1 z-30 min-w-40 max-w-[calc(100vw-1rem)] rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-lg py-1"
          >
            <button
              v-for="action in actions"
              :key="action"
              role="menuitem"
              :class="[menuItemClass, CARD_MENU_ACTIONS[action].danger ? 'text-red-600 dark:text-red-400' : '']"
              @click="emit('action', action)"
            >
              <i :class="CARD_MENU_ACTIONS[action].icon" class="text-xs" />
              {{ CARD_MENU_ACTIONS[action].label }}
            </button>
            <div role="separator" class="my-1 border-t border-surface-200 dark:border-surface-700" />
            <button role="menuitem" :class="menuItemClass" @click="emit('history')">
              <i class="pi pi-history text-xs" />
              Review history
            </button>
          </div>
        </Transition>
      </div>
    </div>

    <Transition name="expand">
      <div v-if="expanded" class="px-3 pb-3 pt-1 bg-surface-50 dark:bg-surface-800/30">
        <slot name="details" />
      </div>
    </Transition>
  </div>
</template>

<style scoped>
  .fade-enter-active,
  .fade-leave-active {
    transition: opacity 0.15s;
  }
  .fade-enter-from,
  .fade-leave-to {
    opacity: 0;
  }

  .expand-enter-active {
    transition:
      max-height 0.2s ease-out,
      opacity 0.2s ease-out;
    overflow: hidden;
  }
  .expand-leave-active {
    transition:
      max-height 0.15s ease-in,
      opacity 0.15s ease-in;
    overflow: hidden;
  }
  .expand-enter-from {
    max-height: 0;
    opacity: 0;
  }
  .expand-enter-to {
    max-height: 10rem;
  }
  .expand-leave-from {
    max-height: 10rem;
  }
  .expand-leave-to {
    max-height: 0;
    opacity: 0;
  }
</style>
