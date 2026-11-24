<script setup lang="ts">
  export interface SettingsSection {
    id: string;
    label: string;
    danger?: boolean;
  }

  const props = defineProps<{ sections: readonly SettingsSection[]; navLabel: string; searchable?: boolean }>();
  const search = defineModel<string>('search', { default: '' });

  const route = useRoute();

  const activeSection = ref<string | undefined>(props.sections[0]?.id);
  const content = ref<HTMLElement | null>(null);
  const navList = ref<HTMLElement | null>(null);
  const navFadeStart = ref(false);
  const navFadeEnd = ref(false);
  let scrollFrame = 0;
  let resizeObserver: ResizeObserver | null = null;

  function updateActiveSection() {
    scrollFrame = 0;
    const atBottom = window.scrollY > 0 && window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 2;
    let current = atBottom ? props.sections.at(-1)?.id : props.sections[0]?.id;
    if (!atBottom) {
      for (const section of props.sections) {
        const el = document.getElementById(section.id);
        if (el && el.getBoundingClientRect().top <= 120) current = section.id;
      }
    }
    activeSection.value = current;
  }

  function scheduleActiveUpdate() {
    if (!scrollFrame) scrollFrame = requestAnimationFrame(updateActiveSection);
  }

  function updateNavFades() {
    const list = navList.value;
    if (!list) return;
    navFadeStart.value = list.scrollLeft > 1;
    navFadeEnd.value = list.scrollLeft + list.clientWidth < list.scrollWidth - 1;
  }

  function scrollBehavior(): ScrollBehavior {
    return window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
  }

  watch(activeSection, async () => {
    await nextTick();
    const list = navList.value;
    const link = list?.querySelector<HTMLElement>('[aria-current]');
    if (!list || !link) return;
    if (list.scrollWidth <= list.clientWidth && list.scrollHeight <= list.clientHeight) return;
    list.scrollTo({
      left: link.offsetLeft - (list.clientWidth - link.offsetWidth) / 2,
      top: link.offsetTop - (list.clientHeight - link.offsetHeight) / 2,
      behavior: scrollBehavior(),
    });
  });

  const searchOpen = ref(false);
  const searchInput = useTemplateRef<{ $el: HTMLInputElement }>('searchInput');

  async function openSearch() {
    searchOpen.value = true;
    await nextTick();
    searchInput.value?.$el.focus();
  }

  function closeSearch() {
    search.value = '';
    searchOpen.value = false;
  }

  async function goTo(id: string) {
    if (search.value) {
      search.value = '';
      await nextTick();
    }
    document.getElementById(id)?.scrollIntoView({ behavior: scrollBehavior(), block: 'start' });
    history.replaceState(history.state, '', `${route.path}${window.location.search}#${id}`);
  }

  /** For pages whose sections render after the router has already tried to scroll to the hash. */
  function scrollToHash() {
    const id = window.location.hash.slice(1);
    if (props.sections.some((section) => section.id === id)) document.getElementById(id)?.scrollIntoView({ block: 'start' });
  }

  onMounted(() => {
    window.addEventListener('scroll', scheduleActiveUpdate, { passive: true });
    updateActiveSection();
    resizeObserver = new ResizeObserver(() => {
      updateNavFades();
      scheduleActiveUpdate();
    });
    if (navList.value) resizeObserver.observe(navList.value);
    if (content.value) resizeObserver.observe(content.value);
  });

  onBeforeUnmount(() => {
    window.removeEventListener('scroll', scheduleActiveUpdate);
    cancelAnimationFrame(scrollFrame);
    resizeObserver?.disconnect();
  });

  defineExpose({ goTo, scrollToHash });
</script>

<template>
  <div class="relative">
    <div class="settings-nav" :class="{ 'settings-nav--searchable': searchable, 'settings-nav--search-open': searchOpen || search }">
      <div v-if="searchable" class="settings-nav__search">
        <Button
          type="button"
          icon="pi pi-search"
          severity="secondary"
          text
          class="settings-nav__search-toggle"
          aria-label="Find a Setting"
          @click="openSearch"
        />
        <div class="settings-nav__search-field">
          <IconField class="min-w-0 flex-1">
            <InputIcon class="pi pi-search" />
            <InputText
              ref="searchInput"
              v-model="search"
              type="search"
              placeholder="Find a setting"
              aria-label="Find a setting"
              class="w-full"
              @keydown.escape="closeSearch"
            />
          </IconField>
          <Button
            type="button"
            icon="pi pi-times"
            severity="secondary"
            text
            class="settings-nav__search-close"
            aria-label="Close Search"
            @click="closeSearch"
          />
        </div>
      </div>
      <nav :aria-label="navLabel" class="settings-nav__nav">
        <div
          ref="navList"
          class="settings-nav__list no-scrollbar"
          :class="{ 'settings-nav__list--fade-start': navFadeStart, 'settings-nav__list--fade-end': navFadeEnd }"
          @scroll.passive="updateNavFades"
        >
          <a
            v-for="section in sections"
            :key="section.id"
            :href="`#${section.id}`"
            :aria-current="activeSection === section.id ? 'location' : undefined"
            class="settings-nav__link"
            :class="{ 'settings-nav__link--danger': section.danger }"
            @click.prevent="goTo(section.id)"
          >
            {{ section.label }}
          </a>
        </div>
      </nav>
    </div>

    <div ref="content" class="min-w-0">
      <slot />
    </div>
  </div>
</template>

<style scoped>
  .settings-nav {
    position: sticky;
    top: 0;
    z-index: 10;
    margin-bottom: 0.5rem;
    padding-block: 0.5rem;
    background: var(--jiten-page-bg);
  }

  .settings-nav__list {
    --fade-start: 0rem;
    --fade-end: 0rem;
    position: relative;
    display: flex;
    gap: 0.25rem;
    overflow-x: auto;
    mask-image: linear-gradient(to right, transparent, #000 var(--fade-start), #000 calc(100% - var(--fade-end)), transparent);
  }

  .settings-nav__list--fade-start {
    --fade-start: 2.5rem;
  }

  .settings-nav__list--fade-end {
    --fade-end: 2.5rem;
  }

  .settings-nav {
    display: flex;
    align-items: center;
    gap: 0.5rem;
  }

  .settings-nav__nav {
    min-width: 0;
    flex: 1;
  }

  .settings-nav__search-field {
    display: none;
    align-items: center;
    width: 100%;
  }

  .settings-nav__search-toggle,
  .settings-nav__search-close {
    width: 2.75rem;
    height: 2.75rem;
    flex-shrink: 0;
  }

  @media (max-width: 639px) {
    .settings-nav--search-open .settings-nav__search {
      flex: 1;
    }

    .settings-nav--search-open .settings-nav__search-field {
      display: flex;
    }

    .settings-nav--search-open .settings-nav__search-toggle,
    .settings-nav--search-open .settings-nav__nav {
      display: none;
    }
  }

  @media (min-width: 640px) {
    .settings-nav__search {
      width: 14rem;
      flex-shrink: 0;
    }

    .settings-nav__search-field {
      display: flex;
    }

    .settings-nav__search-toggle,
    .settings-nav__search-close {
      display: none;
    }
  }

  /* Container width plus a 12rem rail and its gap on both sides, so the rail never overlaps the page edge. */
  @media (min-width: 1580px) {
    .settings-nav {
      position: absolute;
      top: 0;
      right: 100%;
      width: 12rem;
      height: 100%;
      margin: 0 1.5rem 0 0;
      padding: 0;
      background: none;
      display: flex;
      flex-direction: column;
      align-items: stretch;
    }

    .settings-nav__search {
      position: sticky;
      top: 1rem;
      z-index: 1;
      width: 100%;
    }

    .settings-nav--searchable .settings-nav__list {
      top: 4.5rem;
      max-height: calc(100vh - 5.5rem);
    }

    .settings-nav__list {
      position: sticky;
      top: 1rem;
      flex-direction: column;
      max-height: calc(100vh - 2rem);
      overflow-x: visible;
      overflow-y: auto;
      mask-image: none;
    }
  }

  .settings-nav__link {
    flex-shrink: 0;
    padding: 0.4rem 0.65rem;
    border-radius: var(--radius-lg);
    font-size: 0.875rem;
    white-space: nowrap;
    text-decoration: none;
    color: var(--p-surface-600);
  }

  .settings-nav__link:hover {
    background: var(--p-surface-100);
    color: var(--p-surface-900);
  }

  .settings-nav__link[aria-current] {
    background: var(--p-primary-50);
    color: var(--p-primary-700);
    font-weight: 600;
  }

  .settings-nav__link--danger:not([aria-current]) {
    color: var(--p-red-700);
  }
</style>

<style>
  .settings-section {
    scroll-margin-top: 3.5rem;
  }

  @media (min-width: 1580px) {
    .settings-section {
      scroll-margin-top: 1rem;
    }
  }

  .dark-mode .settings-nav a.settings-nav__link {
    color: var(--p-surface-300);
  }

  .dark-mode .settings-nav a.settings-nav__link:hover {
    background: var(--p-surface-800);
    color: var(--p-surface-0);
  }

  .dark-mode .settings-nav a.settings-nav__link[aria-current] {
    background: var(--p-primary-950);
    color: var(--p-primary-200);
  }

  .dark-mode .settings-nav a.settings-nav__link--danger:not([aria-current]) {
    color: var(--p-red-400);
  }
</style>
