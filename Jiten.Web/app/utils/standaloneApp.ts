/** True when Jiten runs as a home screen app, where the browser's back button and tabs are missing. */
export function isStandaloneApp(): boolean {
  if (typeof window === 'undefined') return false;
  return (window.navigator as Navigator & { standalone?: boolean }).standalone === true || window.matchMedia('(display-mode: standalone)').matches;
}
