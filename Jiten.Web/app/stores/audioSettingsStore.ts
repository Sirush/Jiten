import { defineStore } from 'pinia';
import { useJitenStore } from '~/stores/jitenStore';
import { createAccountSyncedSettings } from '~/utils/accountSyncedSettings';
import { DEFAULT_AUDIO_SETTINGS, audioSettingsEqual, sanitiseAudioSettings, type AudioSettings } from '~/utils/audioSettings';

const ENDPOINT = 'user/settings/audio';

type AudioSettingsDto = { [K in keyof AudioSettings]: AudioSettings[K] | null } & { updatedAt: number };

export const useAudioSettingsStore = defineStore('audioSettings', () => {
  const jiten = useJitenStore();
  const { $api } = useNuxtApp();

  let lastUpdatedAt = 0;

  function read(): AudioSettings {
    return {
      ttsVoice: jiten.ttsVoice,
      ttsWordVoices: jiten.ttsWordVoices ? [...jiten.ttsWordVoices] : null,
      ttsSentenceVoices: jiten.ttsSentenceVoices ? [...jiten.ttsSentenceVoices] : null,
    };
  }

  function apply(settings: AudioSettings) {
    jiten.ttsVoice = settings.ttsVoice;
    jiten.ttsWordVoices = settings.ttsWordVoices ? [...settings.ttsWordVoices] : null;
    jiten.ttsSentenceVoices = settings.ttsSentenceVoices ? [...settings.ttsSentenceVoices] : null;
  }

  const sync = createAccountSyncedSettings<AudioSettingsDto>({
    label: 'audio settings',
    snapshotKey: () => JSON.stringify(read()),
    fetch: () => $api<AudioSettingsDto>(ENDPOINT),
    put: async () => {
      const saved = await $api<AudioSettingsDto>(ENDPOINT, { method: 'PUT', body: read() });
      lastUpdatedAt = saved.updatedAt;
    },
  });

  function applyRemote(remote: AudioSettingsDto) {
    apply(sanitiseAudioSettings(remote));
    lastUpdatedAt = remote.updatedAt;
    sync.markSynced();
  }

  /** An account that never saved voices takes this browser's, which is how voices once kept in display profiles carry over. */
  async function init() {
    await sync.init(async (remote) => {
      if (remote.updatedAt > 0) applyRemote(remote);
      else if (!audioSettingsEqual(read(), DEFAULT_AUDIO_SETTINGS)) await sync.saveNow();
      else sync.markSynced();
    });
  }

  async function refresh() {
    await sync.refresh((remote) => {
      if (remote.updatedAt > lastUpdatedAt && !sync.hasPendingSave()) applyRemote(remote);
    });
  }

  function reset() {
    sync.reset();
    lastUpdatedAt = 0;
  }

  return { status: sync.status, saveState: sync.saveState, init, refresh, reset, saveNow: sync.saveNow };
});
