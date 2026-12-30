---
title: Using the API
summary: Create a key, call the public endpoints, and stay inside the rate limits
category: 'Advanced & tools'
level: advanced
order: 20
icon: material-symbols-light:api
draft: false
updated: 2026-12-30
---

Jiten's API is public. Almost all actions that you can do on the website can also be done programmatically: searching the media library, a title's vocabulary, dictionary search, kanji details, frequency lists. Personal projects, hobby tools and small research scripts are welcome, within the rules in [Can I use the API or scrape the site?](/guides/api-and-scraping).

## The reference docs

The interactive reference is at the root of the API host, [api.jiten.moe](https://api.jiten.moe). Every path below is relative to `https://api.jiten.moe`.

## Most used endpoints

All of these are `GET` and all of them answer without a key.

- `/api/media-deck/get-media-decks` browses the library with the same filters as the site. Every parameter is optional and pages are fixed at 50 results.
- `/api/media-deck/{id}/detail` returns one title's stats. Its subdecks come back 25 at a time.
- `/api/media-deck/{id}/vocabulary` returns its word list. `limit` defaults to 100 and caps at 200, and `sortBy` takes `globalFreq`, `deckFreq` or `chrono`.
- `/api/frequency-list/download` returns the global or per-media-type frequency list. `downloadType` takes `yomitan`, which is the default, or `csv`. See [Yomitan frequency dictionaries](/guides/yomitan-frequency-dictionaries).
- `/api/kanji/{character}` returns readings, meanings, stroke count, JLPT level and the 20 most common words using it.

`/detail` and `/vocabulary` answer an unknown deck id with a 200 and an empty payload rather than a 404, so check the body and not the status on those two.

```bash
curl -G "https://api.jiten.moe/api/vocabulary/parse" \
  --data-urlencode "text=猫が好き"
```

## Getting a key

Anything tied to your account needs authentication: your known words, your SRS, the reader endpoints. An API key covers those.

::warning
The API key gives complete access to your account. Keep it private and only enter it in applications you trust. You can click the regenerate button at any time to deactivate your old key.
::

Generate a key from your [settings page](/settings), in the **Advanced** section, on the **API Key** tile. Press **Generate API key**, confirm, and copy it out of the panel that appears.

- The key is shown **once**. Reload the page and it is gone for good.
- You get **one** key at a time. **Regenerate** revokes the current one immediately, so anything using it breaks the moment you press it.
- The key carries every permission your account has, including the calls that rewrite your known words and delete cards. Treat it like your password.

## Using it as a developer

Send it as a header:

```bash
curl "https://api.jiten.moe/api/media-deck/12345/detail" \
  -H "X-Api-Key: ak_your_key_here"
```

`Authorization: ApiKey ak_...` works as well. `Authorization: Bearer ak_...` does not.

That call also works without the key, and returns the same title with the coverage figures missing. A wrong or revoked key behaves the same way on most public endpoints: it is not an error, you are treated as anonymous. You get a 401 on endpoints that require an account, and on the ones that return full lists: deck and franchise vocabulary, deck kanji, and downloads.

## Rate limits

- **Standard endpoints:** **120 requests per minute** while anonymous or **300 requests per minute** with an API key.
- **Heavy query endpoints** (example sentence lookups, description search, bulk stats): **20 requests per minute** while anonymous or **45 requests per minute** with an API key.
- **Downloads** (deck downloads, frequency lists): **10 requests per minute**.
- **Account imports and exports**: **30 requests per minute** (**300 requests per minute**, 3 concurrent, for chunked Anki imports).
- **Custom deck parser** (`/api/media-deck/parse-custom-deck`): **3 requests per minute** (1 concurrent).
- **Reader parser** (`/api/reader/parse`): **200,000 characters per minute** per account (minimum charge 1,000 characters per call, maximum 81,000 characters per request).
- **Daily deck quota:** **50 distinct decks per UTC day** while anonymous or **100 per UTC day** when signed in across vocabulary, kanji, and downloads. Study decks, franchises and media lists count the titles they are made of, or count once when they merge more than 5. Paging through or re-downloading an already counted deck does not consume additional quota. The quota is a technical limit, and staying under it does not make [bulk downloading](/guides/api-and-scraping) allowed.
- **Daily word limit:** **5,000 list entries per UTC day** while anonymous, **20,000** with an API key, or **60,000** when signed in on the site. Every word or kanji in a page of a deck, franchise or study deck list counts, including pages you have already read. Downloads don't count towards it.

Going over returns a **429** with a `Retry-After` header. Standard policy rejections return this body in plain text:

```
Too many requests. Please try again later.
```

Specialized quotas (such as the daily deck quota and word limit) return a more specific message in the response body.

## What to expect from it

While the endpoints are generally stable, they are not versioned and can change at any moment without notice.

What you can do with the data you pull is covered by [What can I use the data for?](/guides/deck-licensing).

If you are unsure whether your use case is fine, ask on [Discord](https://discord.gg/cZWM7b4wzk).
