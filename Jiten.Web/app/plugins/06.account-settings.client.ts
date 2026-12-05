import { useAuthStore } from '~/stores/authStore';
import { useJitenStore } from '~/stores/jitenStore';
import { useDisplayProfileStore } from '~/stores/displayProfileStore';
import { useAudioSettingsStore } from '~/stores/audioSettingsStore';
import { WORD_STATE_COLOUR_KEYS } from '~/utils/wordState';

/** Word colours used to live in the watch page's local prefs; carry them over the first time the profile has none, and a corrupt entry leaves the defaults. */
function migrateWatchColours(jiten: ReturnType<typeof useJitenStore>) {
  if (jiten.stateColours !== null) return;
  try {
    const stored = JSON.parse(localStorage.getItem('jiten-watch-prefs') ?? 'null');
    const colours = stored?.colours;
    if (!colours || typeof colours !== 'object') return;
    const picked = Object.fromEntries(WORD_STATE_COLOUR_KEYS.filter((k) => k in colours).map((k) => [k, colours[k]]));
    if (Object.keys(picked).length > 0) jiten.stateColours = { ...jiten.resolvedStateColours, ...picked };
  } catch {}
}

export default defineNuxtPlugin((nuxtApp) => {
  /** The offer itself lives on the display page; the toast makes sure the reader learns their settings just changed. */
  function announceProfileTakeover(profileName: string | undefined) {
    nuxtApp.vueApp.config.globalProperties.$toast?.add({
      severity: 'info',
      summary: `Your “${profileName ?? 'account'}” display profile is now in use`,
      detail: 'This browser had different display settings. You can keep them as a new profile in Settings → Display.',
      life: 12000,
    });
  }

  nuxtApp.hook('app:mounted', () => {
    const auth = useAuthStore();
    const jiten = useJitenStore();
    const profiles = useDisplayProfileStore();
    const audio = useAudioSettingsStore();
    const { reloadOwn } = useTtsVoices();

    migrateWatchColours(jiten);

    watch(
      () => auth.signedInKey,
      (signedIn, previous) => {
        if (signedIn) {
          if (previous && previous !== signedIn) profiles.reset();
          profiles.init().then((offerMade) => {
            if (offerMade) announceProfileTakeover(profiles.activeProfile?.name);
          });
        } else if (previous) {
          profiles.reset();
        }

        if (previous && previous !== signedIn) audio.reset();
        if (signedIn) audio.init();
        if (previous !== undefined && previous !== signedIn) reloadOwn();
      },
      { immediate: true }
    );

    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState !== 'visible') return;
      profiles.refresh();
      audio.refresh();
    });
  });
});
