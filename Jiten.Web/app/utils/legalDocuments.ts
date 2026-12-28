// Version identifiers shown on the legal documents. The version accepted at purchase
// governs that purchase (CGV art. 5.3/12.4), so bump these only for material changes
// (CGU art. 13.2), and keep superseded versions reachable in the archive. Non-material
// clarifications (art. 13.4) set lastUpdated instead, which a version bump clears.
// Must be bumped in step with LegalDocumentsOptions (Jiten.Api), which the acceptance
// flow records; these values only label the published pages.
export const LEGAL_DOCUMENTS = {
  cgu: {
    version: '2026-08-08',
    effectiveDate: '8 August 2026',
    effectiveDateFr: '8 août 2026',
    lastUpdated: '28 December 2026',
    lastUpdatedFr: '28 décembre 2026',
  },
  cgv: { version: '2026-08-08', effectiveDate: '8 August 2026', effectiveDateFr: '8 août 2026' },
} as const;
