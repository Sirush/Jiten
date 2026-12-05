import { watch, type Ref } from 'vue';

const START_TIMEOUT_MS = 1500;

/** Resolves once playback has started and ended, or right after the start timeout when it never starts; server audio is fetched before `playing` flips on. */
export function afterPlayback(playing: Ref<boolean>): Promise<void> {
  return new Promise((resolve) => {
    let started = false;
    const stopWatch = watch(playing, (isPlaying) => {
      if (isPlaying) {
        started = true;
      } else if (started) {
        stopWatch();
        clearTimeout(timer);
        resolve();
      }
    });
    const timer = setTimeout(() => {
      if (!started) {
        stopWatch();
        resolve();
      }
    }, START_TIMEOUT_MS);
  });
}
