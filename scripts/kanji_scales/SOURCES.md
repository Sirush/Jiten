# Kanji scale lists

Where each list under `Jiten.Web/app/data/` comes from. `generate_kanji_scale_groups.py` copies them
into `Shared/resources/kanji_scale_groups.tsv`.

| File | Scale | Source | Licence | Added |
|---|---|---|---|---|
| `kanken.ts` | Kanji Kentei levels | [Kanji Grid](https://github.com/Kuuuube/kanjigrid), `data/kanji_kentei_level.json` | AGPL-3.0 | 2026-05-28 |
| `wanikani.ts` | WaniKani levels | Kanji Grid, `data/wanikani_levels.json` | AGPL-3.0 | 2026-05-28 |
| `rtk.ts` | Remembering the Kanji, 6th edition | Kanji Grid, `data/remembering_the_kanji.json` | AGPL-3.0 | 2026-05-28 |
| `klc.ts` | The Kodansha Kanji Learner's Course | Kanji Grid, `data/the_kodansha_kanji_learners_course_klc.json` | AGPL-3.0 | 2026-05-28 |
| `jlpt.ts` | JLPT N5 to N1 | [JLPT Resources](https://www.tanos.co.uk/jlpt/) by Jonathan Waller | CC BY | 2026-06-06 |
| `tmw.ts` | TMW ranks | [TheMoeWay](https://learnjapanese.moe) Discord server | none stated | 2026-05-28 |

The four Kanji Grid lists were compared with its files on 2026-11-28: every group has the same
kanji in the same order. Kanji Grid names its own sources in each file's `source` field:

- Kanji Kentei: the level list published by the Japan Kanji Aptitude Testing Foundation, and kanji.jitenon.jp.
- WaniKani: a list posted on the WaniKani community forum.
- Remembering the Kanji: lists posted on r/LearnJapanese, and hochanh.github.io for RTK3.
- KLC: the book.

The JLPT list is not Kanji Grid's. Its group sizes (79, 166, 367, 367, 1,232) are those of the
Tanos lists, which are unofficial: the JLPT has published no kanji list since the 2010 revision.

School grades are not a list here: they come from KANJIDIC.
