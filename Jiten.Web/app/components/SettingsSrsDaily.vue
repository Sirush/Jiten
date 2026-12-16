<script setup lang="ts">
  import type { ComponentGate, StudyReviewSortOrder } from '~/types';

  const { form, inline, gridClass } = useSrsSettingsForm();

  const newCardGatheringOptions = [
    { label: 'Top deck', value: 'TopDeck', help: 'draws all new cards from your highest-priority deck first before moving to the next.' },
    { label: 'All decks equally', value: 'RoundRobin', help: 'rotates between decks so you get new cards from each one.' },
    {
      label: 'Cross-deck frequency',
      value: 'CrossDeckFrequency',
      help: "draw words by total occurrence count across all your study decks, picking the words you'll see the most first.",
    },
  ];

  const reviewFromOptions = [
    { label: 'All tracked', value: 'AllTracked', help: "reviews every word you've ever studied, even if it's no longer in an active deck." },
    {
      label: 'Study decks only',
      value: 'StudyDecksOnly',
      help: 'reviews words and kanji from your active study decks only. A word or kanji added to unlock a deck word is reviewed until it unlocks that word.',
    },
  ];

  const componentGateOptions: { label: string; value: ComponentGate; help: string }[] = [
    { label: 'Off', value: 'Off', help: 'new words are offered whatever words they are built from.' },
    { label: 'Young', value: 'Young', help: 'a new word stays locked until each of its component words has left its learning steps.' },
    { label: 'Mature', value: 'Mature', help: 'a new word stays locked until each of its component words has become mature.' },
  ];

  const interleavingOptions = [
    { label: 'Mixed', value: 'Mixed', help: 'mixes new and review cards together.' },
    { label: 'New first', value: 'NewFirst', help: 'shows all new cards before reviews.' },
    { label: 'Reviews first', value: 'ReviewsFirst', help: 'clears your review backlog before introducing new cards.' },
  ];

  const reviewSortOrderOptions: { label: string; value: StudyReviewSortOrder; help: string }[] = [
    { label: 'Most forgotten first', value: 'RetrievabilityAscending', help: "prioritises the cards you're most likely to have forgotten (default)." },
    { label: 'Most remembered first', value: 'RetrievabilityDescending', help: "prioritises the cards you're most likely to still remember." },
    { label: 'Hardest first', value: 'DifficultyDescending', help: 'by card difficulty.' },
    { label: 'Easiest first', value: 'DifficultyAscending', help: 'by card difficulty.' },
    { label: 'Most common first', value: 'FrequencyRankAscending', help: 'by the frequency source chosen in your vocabulary settings.' },
    { label: 'Least common first', value: 'FrequencyRankDescending', help: 'by the frequency source chosen in your vocabulary settings.' },
    { label: 'Random', value: 'Random', help: 'no particular order.' },
  ];

  function getUtcOffsetMinutes(zone: string): number {
    const parts = new Intl.DateTimeFormat('en-US', { timeZone: zone, hour: 'numeric', hour12: false, timeZoneName: 'shortOffset' }).formatToParts(new Date());
    const offsetStr = parts.find((p) => p.type === 'timeZoneName')?.value ?? 'GMT';
    const match = offsetStr.match(/GMT([+-]?\d+)?(?::(\d+))?/);
    const hours = match?.[1] ? parseInt(match[1]) : 0;
    const minutes = match?.[2] ? parseInt(match[2]) : 0;
    return hours * 60 + (hours >= 0 ? minutes : -minutes);
  }

  function formatUtcOffset(totalMinutes: number): string {
    if (totalMinutes === 0) return 'UTC';
    const sign = totalMinutes > 0 ? '+' : '-';
    const abs = Math.abs(totalMinutes);
    const h = Math.floor(abs / 60);
    const m = abs % 60;
    return m > 0 ? `UTC${sign}${h}:${m.toString().padStart(2, '0')}` : `UTC${sign}${h}`;
  }

  function formatZoneName(zone: string): string {
    return zone.split('/').pop()!.replace(/_/g, ' ');
  }

  const nowMinute = ref(Date.now());
  const tickInterval = setInterval(() => {
    nowMinute.value = Date.now();
  }, 60_000);
  onUnmounted(() => clearInterval(tickInterval));

  const timezoneOptions = computed(() => {
    const now = new Date(nowMinute.value);
    const items = Intl.supportedValuesOf('timeZone')
      .filter((z) => !z.startsWith('Etc/'))
      .map((zone) => {
        const offsetMinutes = getUtcOffsetMinutes(zone);
        const localTime = now.toLocaleTimeString('en-GB', { timeZone: zone, hour: '2-digit', minute: '2-digit', hour12: false });
        return { label: `(${formatUtcOffset(offsetMinutes)}) ${formatZoneName(zone)}, currently ${localTime}`, value: zone, offsetMinutes };
      });
    return items.sort((a, b) => a.offsetMinutes - b.offsetMinutes || a.label.localeCompare(b.label));
  });

  function applyDetectedTimezone() {
    try {
      const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
      if (timezoneOptions.value.some((o) => o.value === zone)) form.timezone = zone;
    } catch {
      return;
    }
  }

  onMounted(() => {
    if (!form.timezone) applyDetectedTimezone();
  });
</script>

<template>
  <SettingsSrsSection title="Daily Limits" :inline="inline">
    <div :class="gridClass">
      <SettingsRow
        label="New cards per day"
        for="newCardsPerDay"
        description="Maximum number of new words introduced each day. Set to 0 to pause learning new words while still reviewing."
        keywords="limit daily words"
      >
        <InputNumber v-model="form.newCardsPerDay" input-id="newCardsPerDay" :min="0" :max="9999" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
      <SettingsRow
        label="Max reviews per day"
        for="maxReviewsPerDay"
        description="Maximum number of review cards shown each day. Reviews that exceed this limit carry over to the next day."
        keywords="limit daily maximum"
      >
        <InputNumber v-model="form.maxReviewsPerDay" input-id="maxReviewsPerDay" :min="0" :max="9999" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
      <SettingsRow
        label="New cards from"
        :choices="newCardGatheringOptions"
        :choice="form.newCardGathering"
        keywords="new card gathering order source priority"
      >
        <SelectButton
          v-model="form.newCardGathering"
          :options="newCardGatheringOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="New cards from"
          class="flex-wrap"
        />
      </SettingsRow>
      <SettingsRow label="Review cards from" :choices="reviewFromOptions" :choice="form.reviewFrom" keywords="source decks">
        <SelectButton
          v-model="form.reviewFrom"
          :options="reviewFromOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Review cards from"
          class="flex-wrap"
        />
      </SettingsRow>
      <SettingsRow
        label="Timezone"
        for="timezone"
        description="Your daily card limits and streaks reset at midnight in this timezone."
        keywords="timezone day boundary reset midnight"
      >
        <div class="flex flex-col gap-2 sm:flex-row">
          <Select
            v-model="form.timezone"
            input-id="timezone"
            :options="timezoneOptions"
            option-label="label"
            option-value="value"
            filter
            class="min-w-0 flex-1"
          />
          <Button type="button" severity="secondary" size="small" label="Detect my timezone" class="shrink-0" @click="applyDetectedTimezone" />
        </div>
      </SettingsRow>
      <SettingsRow
        label="Count failed reviews toward daily limit"
        for="countFailedReviews"
        description="When enabled, every review of a card you already knew counts toward the daily review limit, including repeats after you got it wrong. When disabled, only unique cards count, so failing a card multiple times won't eat into your daily budget."
        keywords="again daily limit"
        inline
      >
        <ToggleSwitch v-model="form.countFailedReviews" input-id="countFailedReviews" />
      </SettingsRow>
      <SettingsRow
        label="Pause new cards when reviews exceed the daily limit"
        for="pauseNewCardsOverReviewLimit"
        description="When enabled, no new cards are introduced while more reviews are due than the daily limit allows."
        keywords="stop new cards backlog overdue due limit"
        inline
      >
        <ToggleSwitch v-model="form.pauseNewCardsOverReviewLimit" input-id="pauseNewCardsOverReviewLimit" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>

  <SettingsSrsSection title="Session" :inline="inline">
    <div :class="gridClass">
      <SettingsRow
        label="New and review cards"
        :choices="interleavingOptions"
        :choice="form.interleaving"
        keywords="card interleaving mix new first reviews first"
      >
        <SelectButton
          v-model="form.interleaving"
          :options="interleavingOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="New and review cards"
          class="flex-wrap"
        />
      </SettingsRow>
      <SettingsRow
        label="Review order"
        for="reviewSortOrder"
        description="The order of today's reviews, without changing which cards are due or how many."
        :choices="reviewSortOrderOptions"
        :choice="form.reviewSortOrder"
        keywords="sort hardest easiest forgotten remembered common random"
      >
        <Select
          v-model="form.reviewSortOrder"
          input-id="reviewSortOrder"
          :options="reviewSortOrderOptions"
          option-label="label"
          option-value="value"
          class="w-full"
        />
      </SettingsRow>
      <SettingsRow
        label="Card batch size"
        for="batchSize"
        description="Number of cards loaded at a time during a study session. Smaller batches keep sessions focused, larger batches reduce loading pauses."
        keywords="card batch size"
      >
        <InputNumber v-model="form.batchSize" input-id="batchSize" :min="1" :max="999" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
      <SettingsRow
        label="Pause at the end of each batch"
        for="pauseBetweenBatches"
        description="When enabled, finishing a full batch shows a checkpoint so you can stop or keep going, instead of loading the next batch automatically."
        keywords="checkpoint batch"
        inline
      >
        <ToggleSwitch v-model="form.pauseBetweenBatches" input-id="pauseBetweenBatches" />
      </SettingsRow>
      <SettingsRow
        label="Group reviews by day"
        for="dayBoundaryScheduling"
        description="When enabled, all reviews scheduled for today become available at the start of the day instead of at their exact time."
        keywords="day boundary scheduling"
        inline
      >
        <ToggleSwitch v-model="form.dayBoundaryScheduling" input-id="dayBoundaryScheduling" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>

  <SettingsSrsSection
    title="Lock New Words"
    description="Words that are Composed Of smaller component words will be locked until you have learned the components, and the components will be automatically added to your studies."
    keywords="component gate composed of compound prerequisite"
    :inline="inline"
  >
    <div :class="gridClass">
      <SettingsRow
        label="Until their component words are learned"
        :choices="componentGateOptions"
        :choice="form.componentGate ?? 'Off'"
        keywords="component gate composed of compound prerequisite hold wait unlock subword"
      >
        <SelectButton
          :model-value="form.componentGate ?? 'Off'"
          :options="componentGateOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Lock new words until their component words are learned"
          class="flex-wrap"
          @update:model-value="form.componentGate = $event"
        />
      </SettingsRow>
      <SettingsRow
        label="Skip components rarer than rank"
        for="componentGateMaxRank"
        keywords="component gate frequency rank rare common twice limit threshold"
      >
        <InputNumber
          v-model="form.componentGateMaxRank"
          input-id="componentGateMaxRank"
          :min="0"
          :max="1000000"
          :step="1000"
          :disabled="(form.componentGate ?? 'Off') === 'Off'"
          show-buttons
          class="w-full [&_input]:w-full"
        />
        <p class="text-xs text-surface-600 dark:text-surface-400">
          Limit how rare components can be to be learned, if they are rarer than the word itself. Set to 0 to count every component.
        </p>
      </SettingsRow>
    </div>
  </SettingsSrsSection>

  <SettingsSrsKanjiLimits
    v-model:enabled="form.kanjiStudyEnabled"
    v-model:new-cards-per-day="form.kanjiNewCardsPerDay"
    v-model:max-reviews-per-day="form.kanjiMaxReviewsPerDay"
    v-model:gate="form.kanjiGate"
  />
</template>
