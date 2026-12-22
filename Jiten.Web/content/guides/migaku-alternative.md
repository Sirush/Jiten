---
title: Jiten vs Migaku
seoTitle: 'Migaku Alternative: Jiten vs Migaku for Japanese Immersion (2027)'
summary: Jiten as an alternative to Migaku, what each does best, and where they overlap.
category: 'Coming from another app?'
level: beginner
order: 20
icon: material-symbols-light:compare-arrows
draft: false
updated: 2026-12-22
published: 2026-07-28
verified: 2026-12-22
---

Migaku and Jiten both help you learn Japanese through immersion, but they are different kinds of product and can even be complementary to each other. This page explains how they compare so you can decide which fits your workflow, or whether to use them together.

## The short version

Jiten is a **free, open platform** built for Japanese around a browsable library of 20,000+ real media titles: you come here to decide _what_ to read or watch next, see how hard it will be for you, and study its vocabulary and kanji for free (with optional [Jiten+](/jiten-plus) extras like card images/audio, AI subtitle transcription, neural TTS, and Smart Decks). Migaku is a **paid, multi-language immersion suite** (11 languages): browser tools and mobile apps that turn content **you already have** (Netflix, YouTube, EPUBs, manga, local files) into interactive study material, along with beginner courses and AI explanations.

The main practical difference: **Migaku is easier to set up and supports multiple languages; Jiten focuses on Japanese, keeps the core features free, and gives you much more control over your SRS and data.**

## Feature comparison

| Feature | Jiten | Migaku |
| --- | --- | --- |
| Languages | Japanese | **11 languages** (Japanese, Chinese, Korean, Spanish, French, German, etc.) |
| Price | **Core features free**, optional [Jiten+](/jiten-plus) subscription | Paid only (short trial / 10-day guarantee), no free tier |
| Cost | Optional subscription, 5€/month or 50€/year | $10/mo ($96/yr) Standard, $15/mo ($144/yr) Early Access, $499 Lifetime / $799 Lifetime Plus |
| Setup | Website & YouTube Watch work instantly; reader/MPV/manga tools take a few minutes | **Very easy**: one Chrome extension + mobile app, guided onboarding |
| Customisation | **Deep**: FSRS-7 tuning, deck filters, Yomitan dictionaries, card layout editor, display options | Limited, mostly fixed pipeline |
| Media library | **Browsable library** of 20,000+ titles with stats, difficulty, franchises, and decks | No media library, bring your own content |
| Media tracking & community | **Full progress log** (status, **character & episode/volume progress**, scores, stats), **public profiles**, [community lists](/lists), and media discussions | No per-title progress tracker or on-site community |
| Difficulty | Algorithmic score + **community votes** + personal coverage (+ Jiten+ sentence readability) | Personal comprehension score relative to your known words |
| Known-word tracking | Yes | Yes |
| Known-word import | **Anki & AnkiConnect**, **JPDB**, **WaniKani** (free, all 60 levels), word sets, text lists | Import from **Anki** |
| Ready-made decks & courses | **Yes**, one click per title, series, or frequency list (free) | Beginner courses (Fundamentals, Academy, Kanji), but **no per-title media decks** |
| Kanji study | **Full kanji SRS** (FSRS-7, vocabulary gating, drawing) + [Kanji Writing Practice](/kanji-practice) | Built-in Kanji Course (~800 kanji) |
| Read web pages & books | **[Jiten Reader](/reader)** (free & open source; **Chrome, Firefox, Firefox for Android**): parsing, colouring, lookups & mining | Migaku extension (paid, **Chrome only**): parsing, built-in EPUB/Manga OCR reader, lookups, AI explanations |
| Sentence mining from video | **YouTube Watch mode**, free **[JitenMPV](https://github.com/Sirush/JitenMPV/releases)** (screenshot & audio with Jiten+), or [Jiten Reader](/reader) + asbplayer | One-click cards (screenshot + audio) from Netflix, YouTube, Disney+, Viki, and local files |
| AI subtitles | **[Audio/Video Transcription](/transcribe)** (Jiten+, no monthly quota, downloadable SRT/VTT) | On-the-fly AI subtitle generation for uncaptioned videos |
| Built-in SRS | **FSRS-7** (or FSRS-6), stable & free for everyone | Migaku Memory (proprietary default; **FSRS in Early Access / beta**) |
| SRS control | **Full tuning**: retention target, workload curve, parameter optimiser | Minimal tuning even with Early Access FSRS |
| Custom dictionaries | **Yes**, native **Yomitan `.zip`** import (browser-local; site & exports) | Built-in + custom imports in Migaku's proprietary JSON format |
| Anki support | **Full `.apkg` export** & AnkiConnect/file import + community **[Jiten Suite](https://ankiweb.net/shared/info/1125348728)** add-on (review sync, deck importer, coverage) | Official add-on to send **newly mined** cards to Anki |
| Data export | **Everything**: one-click full JSON backup (cards + review logs), Anki decks, CSV, Public API | Newly mined cards to Anki; **no simple native Anki export** for existing Migaku Memory cards |
| Public API | **[Yes](/guides/using-the-api)** | No |
| Mobile apps | Mobile-friendly web (swipe SRS) + Firefox for Android reader | **Native iOS + Android apps** |
| Open source / open data | **[Yes](https://github.com/Sirush/Jiten)** (Apache 2.0 code, [CC BY-SA 4.0](/guides/deck-licensing) data) | Closed platform |

This list is not exhaustive; if you see important things to add here or wrong facts, please contact me. Migaku pricing and features verified from [migaku.com/pricing](https://migaku.com/pricing) and public release notes as of December 2026.

## Setup and learning curve

**Migaku is easier to start with.** You install one Chrome extension, log in, and everything (dictionary, word tracking, mining, SRS, EPUB/Manga OCR, beginner courses) is bundled together with guided onboarding. Within ten minutes you can be mining cards from Netflix. That all-in-one experience is a big part of what you pay for.

**Jiten is easy to _study_ on, while the full immersion setup takes a bit more work.** Browsing the library, checking difficulty, watching indexed YouTube videos in Watch mode, and studying vocabulary or kanji decks work right away with just an account. For everything else, you combine a few free tools: [Jiten Reader](/reader) (Chrome, Firefox, Firefox for Android) for web pages, [JitenMPV](https://github.com/Sirush/JitenMPV/releases) or [asbplayer](https://github.com/killergerbah/asbplayer) for video, and [mokuro](https://reader.mokuro.app) for manga. See the [Browser extension](/guides/browser-extension) and [Sentence mining](/guides/sentence-mining) guides to get set up.

Each of those tools is open, works across browsers, and keeps working even if you stop using Jiten.

## Customisation and control

The extra setup gives you control that Migaku doesn't offer:

- **An SRS you can tune.** Jiten includes stable **FSRS-7** (plus FSRS-6 as an option, matching Anki) for every user for free. You can set your retention target, preview the workload curve before changing it, optimise parameters from your own review history, and use load balancing or Easy Days. See [Tuning FSRS](/guides/tuning-fsrs) and [Using the SRS](/guides/using-the-srs). On Migaku, FSRS is currently an **Early Access / beta** option on the higher tier, with fewer tuning controls.
- **Filtered decks.** Generate a deck from any title, series, frequency list, or pasted text, and filter it by frequency, known status, word sets, and more so you can pre-study vocabulary before starting. See [Generating Anki decks](/guides/generating-anki-decks).
- **Custom dictionaries.** Load your own Yomitan `.zip` dictionaries (including monolingual JP-JP dictionaries) directly without converting formats. See [Custom Yomitan dictionaries](/guides/custom-yomitan-dictionaries).
- **Custom meanings, sentences, and card layouts.** Add custom definitions, mnemonics, or example sentences to any word, and arrange your SRS cards with a drag-and-drop layout editor. See [Custom meanings and sentences](/guides/custom-meanings-and-sentences).
- **Display customisation.** Control furigana, word colouring, and how Japanese text is displayed across the site. See [Customising the display](/guides/customising-display).
- **Flexible imports and word sets.** Bring your known words from [Anki](/guides/importing-known-words-from-anki), [JPDB](/guides/import-from-jpdb), WaniKani (free for all 60 levels), frequency ranges, or plain word lists, and fill gaps with [word sets](/guides/word-sets). See [Tracking known words](/guides/tracking-known-words).
- **A full public API.** Everything on the site is available for developers to build tools and plugins. See [Using the API](/guides/using-the-api).

## Your data stays yours

With a subscription product, it's worth asking what happens to your cards and review history if you stop paying.

On Jiten, cancelling [Jiten+](/jiten-plus) never deletes your cards, lists, or uploaded media, and you can export everything from settings or via the API: Anki `.apkg` decks, CSV/TXT word lists, Yomitan frequency lists, and a **complete JSON backup** with every word/kanji card, timestamped review log, FSRS state, and custom note. Because Jiten uses FSRS and gives you your full review log, you can migrate or replay your history into other FSRS tools like Anki without starting from zero. On Migaku, the official Anki add-on only sends newly mined cards to Anki, so getting existing cards and scheduling out of Migaku Memory requires workarounds or community scripts.
