export function getFormTypeLabel(formType: number): string {
  return formType === 0 ? 'Kanji' : 'Kana';
}

export function getFormTypeSeverity(formType: number): string {
  return formType === 0 ? 'info' : 'secondary';
}
