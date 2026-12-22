import { WordSetStateType } from '~/types';

export function getWordSetStateLabel(state: WordSetStateType): string {
  return state === WordSetStateType.Blacklisted ? 'Blacklisted' : 'Mastered';
}

export function getWordSetStateSeverity(state: WordSetStateType): 'secondary' | 'success' {
  return state === WordSetStateType.Blacklisted ? 'secondary' : 'success';
}
