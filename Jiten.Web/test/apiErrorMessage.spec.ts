import { describe, expect, it } from 'vitest';
import { apiErrorMessage, isGuestCheckRequired, withParsedBlobBody } from '~/utils/apiErrorMessage';

describe('apiErrorMessage', () => {
  it('uses a plain string body', () => {
    expect(apiErrorMessage({ data: 'Maximum of 10 study decks reached.' }, 'fallback')).toBe('Maximum of 10 study decks reached.');
  });

  it('uses a message field', () => {
    expect(apiErrorMessage({ data: { message: 'Nope' } }, 'fallback')).toBe('Nope');
  });

  it('uses the error_message of a conflict response', () => {
    expect(apiErrorMessage({ data: { error_message: 'A review for this kanji was just recorded. Duplicate ignored.' } }, 'fallback')).toBe(
      'A review for this kanji was just recorded. Duplicate ignored.'
    );
  });

  it('uses the detail of a problem response', () => {
    expect(apiErrorMessage({ data: { title: 'Bad Request', detail: 'Deck is locked.' } }, 'fallback')).toBe('Deck is locked.');
  });

  it('uses an error field', () => {
    expect(apiErrorMessage({ data: { error: 'Limit reached' } }, 'fallback')).toBe('Limit reached');
  });

  it('ignores a long plain body such as an error page', () => {
    expect(apiErrorMessage({ data: 'x'.repeat(500) }, 'fallback')).toBe('fallback');
  });

  it('joins the messages of a validation problem response', () => {
    const data = { title: 'One or more validation errors occurred.', status: 400, errors: { Name: ['Name is required.'], Size: ['Size is too large.'] } };
    expect(apiErrorMessage({ data }, 'fallback')).toBe('Name is required. Size is too large.');
  });

  it('uses the title of a validation problem response', () => {
    const data = { title: 'One or more validation errors occurred.', status: 400, errors: { '$.decks[0].words[0].wordId': ['bad'] } };
    expect(apiErrorMessage({ data }, 'fallback')).toBe('One or more validation errors occurred.');
  });

  it('falls back when a problem response has neither detail nor errors', () => {
    expect(apiErrorMessage({ data: { title: 'Not Found', status: 404 } }, 'fallback')).toBe('fallback');
    expect(apiErrorMessage(null, 'fallback')).toBe('fallback');
  });
});

describe('isGuestCheckRequired', () => {
  const body = { message: 'Complete the captcha', guestCheck: true };

  it('recognises the captcha answer only', () => {
    expect(isGuestCheckRequired({ statusCode: 403, data: body })).toBe(true);
    expect(isGuestCheckRequired({ statusCode: 403, data: { jitenPlus: true } })).toBe(false);
    expect(isGuestCheckRequired({ statusCode: 429, data: 'Daily limit reached.' })).toBe(false);
    expect(isGuestCheckRequired(undefined)).toBe(false);
  });

  it('reads it from a failed file download', async () => {
    const failure = await withParsedBlobBody({ statusCode: 403, data: new Blob([JSON.stringify(body)]) });
    expect(isGuestCheckRequired(failure)).toBe(true);
  });

  it('keeps the plain text of a quota message', async () => {
    const failure = await withParsedBlobBody({ statusCode: 429, data: new Blob(['Daily limit reached.']) });
    expect(apiErrorMessage(failure, 'fallback')).toBe('Daily limit reached.');
  });
});
