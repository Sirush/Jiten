<script setup lang="ts">
import Toast from 'primevue/toast';
import type {ToastMessageOptions} from 'primevue/toast';
import {useToast} from 'primevue/usetoast';
import {UNDO_TOAST_GROUP, type UndoDetail} from '~/composables/useMediaListSync';

const toast = useToast();

function undo(message: ToastMessageOptions) {
  toast.remove(message);
  void (message.detail as UndoDetail).run();
}
</script>

<template>
  <Toast position="bottom-center" :group="UNDO_TOAST_GROUP" :pt="{ root: { class: '!z-[20000]', style: 'bottom: var(--undo-toast-bottom, 20px)' } }">
    <template #message="{ message }">
      <div class="flex w-full items-center gap-3">
        <span class="text-sm font-medium">{{ message.summary }}</span>
        <Button v-if="(message.detail as UndoDetail | undefined)?.run" label="Undo" size="small" text class="-my-2 ml-auto min-h-11 shrink-0" @click="undo(message)"/>
      </div>
    </template>
  </Toast>
</template>
