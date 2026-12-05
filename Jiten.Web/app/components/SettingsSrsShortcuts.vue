<script setup lang="ts">
  import SettingsMore from '~/components/SettingsMore.vue';
  import { DEFAULT_KEYBINDS } from '~/composables/useStudyKeyboard';
  import { ACTION_KEYBIND_ENTRIES, gradeKeybindEntries, hasKeybindConflict, keybindConflict } from '~/utils/studyKeybindEntries';

  const { form, inline, gridClass } = useSrsSettingsForm();

  const gradeEntries = computed(() => gradeKeybindEntries(form.gradingButtons));
  const conflict = (key: keyof typeof form.keybinds) => keybindConflict(form.keybinds, form.gradingButtons, key);
  const anyConflict = computed(() => hasKeybindConflict(form.keybinds, form.gradingButtons));
  const keywords = computed(() =>
    ['keyboard keybinds hotkeys mouse buttons keys shortcuts', ...[...gradeEntries.value, ...ACTION_KEYBIND_ENTRIES].map(([, label]) => label)].join(' ')
  );

  function resetKeybinds() {
    Object.assign(form.keybinds, DEFAULT_KEYBINDS);
  }
</script>

<template>
  <SettingsSrsSection :inline="inline" :keywords="keywords">
    <component :is="inline ? SettingsMore : 'div'" v-bind="inline ? { label: 'Shortcuts' } : {}">
      <div class="flex flex-col gap-4">
        <p class="text-sm text-surface-600 dark:text-surface-400">
          Click a shortcut, then press a key or a mouse button to rebind. Escape or left click to cancel.
        </p>
        <div :class="gridClass">
          <div class="flex flex-col gap-2">
            <h4 class="text-sm font-medium text-surface-600 dark:text-surface-400">Grading</h4>
            <KeybindInput v-for="[key, label] in gradeEntries" :key="key" v-model="form.keybinds[key]" :label="label" :conflict="conflict(key)" />
          </div>
          <div class="flex flex-col gap-2">
            <h4 class="text-sm font-medium text-surface-600 dark:text-surface-400">Actions</h4>
            <KeybindInput v-for="[key, label] in ACTION_KEYBIND_ENTRIES" :key="key" v-model="form.keybinds[key]" :label="label" :conflict="conflict(key)" />
          </div>
        </div>
        <div class="flex flex-wrap items-center justify-between gap-3">
          <p class="text-xs text-surface-600 dark:text-surface-400">Escape and Enter are always available as shortcuts for wrap up and flip card.</p>
          <Button severity="secondary" size="small" label="Reset to defaults" @click="resetKeybinds" />
        </div>
      </div>
    </component>
    <p v-if="anyConflict" role="status" class="text-sm text-orange-700 dark:text-orange-400">
      Two shortcuts use the same key. Changes on this page will be saved once the conflict is resolved.
    </p>
  </SettingsSrsSection>
</template>
