import { debounce } from 'perfect-debounce';
import { SortOrder, type DeckKanjiQuery } from '~/types';
import { clampKanjiPageSize, kanjiDeckJlptQuery, kanjiDeckStatusQuery, parseKanjiJouyouFilter } from '~/utils/kanjiDeck';
import { parseStringArray } from '~/utils/queryParams';

/** Search, sort, filters and page of a kanji list, kept in the route query; `withStatus` false leaves the status filter out of the request. */
export function useKanjiListQuery(defaultSort: string, withStatus: () => boolean = () => true) {
  const route = useRoute();
  const router = useRouter();

  const offset = computed(() => Math.max(0, Number(route.query.offset) || 0));
  const limit = computed(() => clampKanjiPageSize(route.query.limit));

  /** Any change to the search, sort or filters starts again from the first page. */
  function setListQuery(patch: Record<string, string | number | undefined>) {
    router.replace({ query: { ...route.query, ...patch, offset: undefined } });
  }

  const appliedSearch = computed(() => route.query.search?.toString() ?? '');
  const search = ref(appliedSearch.value);
  const applySearch = debounce((value: string) => {
    if (value.trim() !== appliedSearch.value) setListQuery({ search: value.trim() || undefined });
  }, 300);
  watch(search, applySearch);

  const sortBy = computed({
    get: () => route.query.sortBy?.toString() || defaultSort,
    set: (value) => setListQuery({ sortBy: value === defaultSort ? undefined : value, sortOrder: undefined }),
  });
  const sortDescending = computed({
    get: () => (route.query.sortOrder ? route.query.sortOrder === String(SortOrder.Descending) : sortBy.value === 'occurrences'),
    set: (value) => setListQuery({ sortOrder: value ? SortOrder.Descending : SortOrder.Ascending }),
  });
  const statuses = computed({
    get: () => parseStringArray(route.query.status),
    set: (value) => setListQuery({ status: value.join(',') || undefined }),
  });
  const jlptLevels = computed({
    get: () => parseStringArray(route.query.jlpt),
    set: (value) => setListQuery({ jlpt: value.join(',') || undefined }),
  });
  const jouyou = computed({
    get: () => parseKanjiJouyouFilter(route.query.jouyou),
    set: (value) => setListQuery({ jouyou: value || undefined }),
  });

  const listQuery = computed<DeckKanjiQuery>(() => ({
    offset: offset.value,
    limit: limit.value,
    search: appliedSearch.value || undefined,
    sortBy: sortBy.value,
    sortOrder: sortDescending.value ? SortOrder.Descending : SortOrder.Ascending,
    status: withStatus() ? kanjiDeckStatusQuery(statuses.value) : undefined,
    jlpt: kanjiDeckJlptQuery(jlptLevels.value),
    jouyou: jouyou.value || undefined,
  }));
  const isNarrowed = computed(() => !!(listQuery.value.search || listQuery.value.status || listQuery.value.jlpt || listQuery.value.jouyou));

  function clearNarrowing() {
    search.value = '';
    setListQuery({ search: undefined, status: undefined, jlpt: undefined, jouyou: undefined });
  }

  return { limit, search, sortBy, sortDescending, statuses, jlptLevels, jouyou, listQuery, isNarrowed, clearNarrowing };
}
