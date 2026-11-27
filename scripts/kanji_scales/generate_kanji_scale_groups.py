"""Regenerates Shared/resources/kanji_scale_groups.tsv from the lists in Jiten.Web/app/data; run from the repository root."""
import re
import sys

SCALES = ["jlpt", "kanken", "wanikani", "rtk", "klc", "tmw"]
GROUP = re.compile(r"name:\s*'([^']*)',\s*characters:\s*'([^']*)'")

sys.stdout.reconfigure(encoding="utf-8")
lines = ["Scale\tGroup\tCharacters"]
for scale in SCALES:
    with open(f"Jiten.Web/app/data/{scale}.ts", encoding="utf-8") as source:
        groups = GROUP.findall(source.read())
    if not groups:
        sys.exit(f"No groups found in {scale}.ts")
    lines.extend(f"{scale}\t{name}\t{characters}" for name, characters in groups)
    print(f"{scale}: {len(groups)} groups")

with open("Shared/resources/kanji_scale_groups.tsv", "w", encoding="utf-8", newline="\n") as target:
    target.write("\n".join(lines) + "\n")
