import type { InjectionKey } from 'vue';
import type { StudySettingsDto } from '~/types';
import { resolveKanjiReviewStyles } from '~/utils/srsKanjiStyles';

interface SrsSettingsFormContext {
  form: StudySettingsDto;
  inline: boolean;
  gridClass: string;
  spanClass: string;
}

const SRS_SETTINGS_FORM_KEY: InjectionKey<SrsSettingsFormContext> = Symbol('srsSettingsForm');

export function provideSrsSettingsForm(form: StudySettingsDto, inline: boolean) {
  provide(SRS_SETTINGS_FORM_KEY, {
    form,
    inline,
    gridClass: inline ? 'grid grid-cols-1 gap-y-5' : 'grid grid-cols-1 gap-x-8 gap-y-5 md:grid-cols-2',
    spanClass: inline ? '' : 'md:col-span-2 md:max-w-[calc(50%-1rem)]',
  });
}

export function useSrsSettingsForm(): SrsSettingsFormContext {
  const context = inject(SRS_SETTINGS_FORM_KEY);
  if (!context) throw new Error('SRS settings form is not provided');
  return context;
}

export function useSrsAnswerStyles(form: StudySettingsDto) {
  const kanjiStyles = computed(() => (form.kanjiStudyEnabled ? resolveKanjiReviewStyles(form.kanjiReviewStyles) : null));
  const readingChecked = computed(() => form.writeInReview.modalityReading || !!kanjiStyles.value?.reading);
  const answersChecked = computed(
    () => readingChecked.value || form.writeInReview.modalityMeaning || !!kanjiStyles.value?.meaning || !!kanjiStyles.value?.draw
  );
  return { readingChecked, answersChecked };
}
