"""Builds the web font for kanji components that Noto Sans JP lacks.

Needs fonttools and brotli, plus two OFL fonts given on the command line:
  NotoSansCJKjp-Regular.otf   https://github.com/notofonts/noto-cjk/tree/main/Sans/OTF/Japanese
  PlangothicP1-Regular.ttf    https://github.com/Fitzgerald-Porthmouth-Koenigsegg/Plangothic_Project/releases

  python scripts/kanji_parts_font/build.py NotoSansCJKjp-Regular.otf PlangothicP1-Regular.ttf

After a KanjiVG import brings in new components, add them to COMPONENTS, rebuild, and paste the printed
unicode-range into Jiten.Web/app/assets/css/main.css.
"""

import sys
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.cu2quPen import Cu2QuPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont

COMPONENTS = (
    "㐄㐫㐭㑒㒸㕚㕡㡭㲋㳟䏍䙳䩗䩻业乡亚亩倠吅堇夃处夗巂戋显歨炏电遀駦龰龶龷龹"
    "𠂇𠔼𠩺𠫯𡕰𡰪𢆉𢆶𣬉𣶒𤆍𤍾𤕻𤴡𥝢𦍒𦔮𧘇𩾏𪪷𬀷"
)
FAMILY = "Jiten Kanji Parts"
OUTPUT = Path(__file__).resolve().parents[2] / "Jiten.Web/app/assets/fonts/jiten-kanji-parts.woff2"


def main(paths):
    sources = [TTFont(path) for path in paths]
    if any(font["head"].unitsPerEm != 1000 for font in sources):
        sys.exit("Every source font must use 1000 units per em.")

    glyphs, metrics, cmap = {}, {}, {}
    empty = TTGlyphPen(None)
    glyphs[".notdef"], metrics[".notdef"] = empty.glyph(), (1000, 0)

    for char in sorted(set(COMPONENTS)):
        source = next((font for font in sources if ord(char) in font.getBestCmap()), None)
        if source is None:
            sys.exit(f"No source font has {char} (U+{ord(char):04X}).")
        outline = source.getGlyphSet()[source.getBestCmap()[ord(char)]]
        pen = TTGlyphPen(None)
        outline.draw(Cu2QuPen(pen, max_err=0.5, reverse_direction="CFF " in source))
        name = f"u{ord(char):04X}"
        glyphs[name], cmap[ord(char)] = pen.glyph(), name
        metrics[name] = (round(outline.width), 0)

    builder = FontBuilder(1000, isTTF=True)
    builder.setupGlyphOrder(list(glyphs))
    builder.setupCharacterMap(cmap)
    builder.setupGlyf(glyphs)
    builder.setupHorizontalMetrics({name: (width, builder.font["glyf"][name].xMin if glyphs[name].numberOfContours else 0) for name, (width, _) in metrics.items()})
    builder.setupHorizontalHeader(ascent=1160, descent=-288)
    builder.setupNameTable(
        {
            "copyright": " ".join(font["name"].getDebugName(0) for font in sources),
            "familyName": FAMILY,
            "styleName": "Regular",
            "uniqueFontIdentifier": f"{FAMILY} Regular",
            "fullName": f"{FAMILY} Regular",
            "version": "Version 1.000",
            "psName": "JitenKanjiParts-Regular",
            "licenseDescription": "This Font Software is licensed under the SIL Open Font License, Version 1.1.",
            "licenseInfoURL": "https://openfontlicense.org",
        }
    )
    builder.setupOS2(sTypoAscender=880, sTypoDescender=-120, usWinAscent=1160, usWinDescent=288)
    builder.setupPost()
    builder.font.flavor = "woff2"
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    builder.save(OUTPUT)

    print(f"{len(cmap)} characters, {OUTPUT.stat().st_size} bytes")
    print("unicode-range: " + ",".join(f"U+{code:04X}" for code in sorted(cmap)) + ";")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1:])
