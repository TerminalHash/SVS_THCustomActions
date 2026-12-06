# THCustomActions JSON generator

The ODS files have already been converted. Every list is a separate CSV in
`Working_Files/THCustomActions_JSON/csv/`. The tool only generates the ADV
scenario JSONs from those CSVs.

## Usage

```bash
Programs/SVS_CSV2Scenario/svs_csv2scenario.sh \
    --csv Working_Files/THCustomActions_JSON/csv \
    --out Working_Files/THCustomActions_JSON/out

# one list only
... --only ask_100
```

Templates are read from `<csv>/../templates` by default. Override with
`--templates <dir>` if needed.

Output mirrors the mod tree:

```
out/11_f_Ojousama/MOD/ask_100.json
out/11_f_Ojousama/MOD/bmail100_traits/chara_bmail100_masochist.json
```

## CSV files

`csv/chars.json` maps character ID to folder and `[H]`/`[M]` speaker tag.
`csv/manifest.json` is optional: it can pin an explicit CSV -> JSON/template
mapping, but new CSVs are detected automatically.

Columns:

```
id, japanese, english, zh_tw, zh_cn,
motion_args, expression_args, voice_args
```

Text args are built automatically from the language columns:

```
[speaker, japanese, english, zh_tw, zh_cn]
```

Empty Japanese/Chinese cells fall back to English. Put the actual line in its
language column; there is no separate `text_args` cell to maintain.

Motion/Expression/Voice are still full JSON arrays and are copied verbatim:

```
motion_args = ["NowID", "29", "0", "False", "0"]
voice_args  = ["NowID", "sound/data/pcm/c011/000_00/000/00.unity3d", "sv_011_ms_000_458"]
```

- Empty `voice_args` removes the Voice command.
- Rows starting with `---` are skipped.
- `…` is normalized to `...` automatically.

## Files

```
Programs/SVS_CSV2Scenario/svs_csv2scenario.py   generator
Programs/SVS_CSV2Scenario/svs_csv2scenario.sh   wrapper
Working_Files/THCustomActions_JSON/csv/    separated lists
Working_Files/THCustomActions_JSON/templates/  copied templates
Working_Files/THCustomActions_JSON/out/    generated JSONs
```

## Not-ready personalities

Every CSV keeps **all 50 character rows**, including the custom personalities
that do not have a folder yet (`c201–c209`, `c211–c223`). Their text is still
`--- NOT DONE ---`, so they are skipped during generation but are not lost.

`csv/chars.json` also has all 50 IDs, with their folder names already filled
from the game:

```json
"c201": { "folder": "201_MOD_f_Delicate (AA2)", "speaker": "[H]" }
```

When the personality pack text is ready:

1. Replace `--- NOT DONE ---` with the real lines in the CSV.
2. Run `svs_csv2scenario.sh` again.

The output will appear under
`out/201_MOD_f_Delicate (AA2)/MOD/...` together with the existing characters.


## Adding a new list / trait

No manifest edit and no code change is needed.

1. Copy an existing CSV of the same kind, e.g.
   `help100_traits_evil.csv` -> `help100_traits_greedy.csv`.
2. Copy the matching template, e.g.
   `templates/help100_traits/chara_help100_evil.json` ->
   `templates/help100_traits/chara_help100_greedy.json`.
3. Edit the new CSV/template.
4. Run `svs_csv2scenario.sh`.

The filename is the mapping:

```
help100_traits_greedy.csv
  -> templates/help100_traits/chara_help100_greedy.json
  -> out/<character>/MOD/help100_traits/chara_help100_greedy.json
```

Base lists work the same way: `ask_101.csv` uses `templates/ask_101.json`.
