# The descriptions' translation tables

`desc_<CODE>.txt` (FR IT DE ES JP KR SC TC): one table a language, `FP<TAB>translation`, FP = the FNV-1a 64 fingerprint of the
ENGLISH line (Native/DescTable; P5R's design). UTF-8 without a BOM, sorted by FP, written only by
`database/tools/lang/desc_lines.py --add` (which refuses a failing file). English has no table: it is the source.

Released flat in the mod folder (Components/Describe/DescWords loads `desc_<CODE>.txt` for the game's language; a missing table =
English). **Empty on purpose until the English descriptions are finished and checked** (Haru, 2026-12-15: no translation before
that, to save tokens). Plan: `database/plans/2026-12-15-descriptions-foundation.md`.
