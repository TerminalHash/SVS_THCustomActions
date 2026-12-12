#!/usr/bin/env python3
"""Generate SVS_THCustomActions ADV scenario JSONs from the separated CSVs.

The ODS spreadsheets have already been converted to one CSV per list in
``Working_Files/THCustomActions_JSON/csv/``.  That CSV folder is the source
of truth.  This script only does the JSON generation step:

    svs_csv2scenario.py --csv <csv dir> --out <output dir>

Each CSV row has one column per language.  Text args are built from those
columns, in this order: speaker, japanese, english, zh_tw, zh_cn.  Empty
Japanese/Chinese cells fall back to English.

Motion, Expression and Voice keep their args as JSON arrays:

    motion_args      ["NowID","83","0","False","0"]
    expression_args  ["NowID","","14"]
    voice_args       ["NowID","sound/data/pcm/c011/000_00/000/00.unity3d","sv_011_ms_000_458"]

Those arrays are copied into the JSON verbatim.  An empty ``voice_args``
removes the Voice command.  The original mod tree is only read.
"""

from __future__ import annotations

import argparse
import csv
import difflib
import json
import re
import sys
from dataclasses import dataclass
from pathlib import Path


@dataclass
class Character:
    ident: str
    folder: str
    speaker: str


def load_characters(csv_dir: Path) -> dict[str, Character]:
    path = csv_dir / "chars.json"
    data = json.loads(path.read_text(encoding="utf-8"))
    return {
        ident: Character(ident, value["folder"], value["speaker"])
        for ident, value in data.items()
    }


def load_commands(path: Path) -> list[dict] | None:
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError):
        return None
    return data if isinstance(data, list) else None


def find_command(commands: list[dict], name: str) -> dict | None:
    for command in commands:
        if command.get("Command") == name:
            return command
    return None


def parse_args_cell(record: dict[str, str], key: str) -> list | None:
    """Read an args column written exactly as a JSON array."""
    raw = record.get(key, "").strip()
    if not raw:
        return None
    try:
        value = json.loads(raw)
    except json.JSONDecodeError as exc:
        raise ValueError(f"{record.get('id', '?')}: {key} is not valid JSON: {exc}") from exc
    if not isinstance(value, list):
        raise ValueError(f"{record.get('id', '?')}: {key} must be a JSON array")
    return value


def normalize_ellipsis(value: str) -> str:
    return value.replace("…", "...")


def text_args(record: dict[str, str], character: Character) -> list[str]:
    english = normalize_ellipsis(record.get("english", "").strip())
    japanese = normalize_ellipsis(record.get("japanese", "").strip()) or english
    zh_tw = normalize_ellipsis(record.get("zh_tw", "").strip()) or english
    zh_cn = normalize_ellipsis(record.get("zh_cn", "").strip()) or english
    return [character.speaker, japanese, english, zh_tw, zh_cn]


def pretty_scenario(commands: list[dict]) -> str:
    """Match the compact tab-indented style used by the mod's JSON files."""
    lines = ["["]
    for idx, command in enumerate(commands):
        lines.append("\t{")
        keys = list(command.keys())
        for pos, key in enumerate(keys):
            comma = "," if pos < len(keys) - 1 else ""
            value = command[key]
            if key == "Args" and isinstance(value, list):
                rendered = "[" + ",".join(json.dumps(v, ensure_ascii=False) for v in value) + "]"
            else:
                rendered = json.dumps(value, ensure_ascii=False)
            lines.append(f"\t\t{json.dumps(key, ensure_ascii=False)}: {rendered}{comma}")
        lines.append("\t}" + ("," if idx < len(commands) - 1 else ""))
    lines.append("]")
    return "\n".join(lines) + "\n"


def _key(value: str) -> str:
    value = value.lower()
    value = re.sub(r"^chara_", "", value)
    return re.sub(r"[^a-z0-9]", "", value)


def _pick_trait(directory: Path, trait: str) -> Path | None:
    scored: list[tuple[float, Path]] = []
    for candidate in directory.glob("*.json"):
        candidate_trait = candidate.stem.rsplit("_", 1)[-1]
        if candidate_trait.lower() == trait.lower():
            score = 2.0
        elif trait.lower() in candidate_trait.lower() or candidate_trait.lower() in trait.lower():
            score = 1.5
        else:
            score = difflib.SequenceMatcher(None, trait.lower(), candidate_trait.lower()).ratio()
        scored.append((score, candidate))
    if not scored:
        return None
    scored.sort(key=lambda item: (-item[0], item[1].name))
    best_score, best = scored[0]
    if best_score < 0.75:
        return None
    if len(scored) > 1 and scored[1][0] == best_score:
        return None
    return best


def infer_scenario(csv_name: str, template_root: Path) -> dict | None:
    """Match a CSV filename to its JSON template without hardcoded names."""
    stem = Path(csv_name).stem

    exact = template_root / f"{stem}.json"
    if exact.is_file():
        return {"csv": csv_name, "file": f"{stem}.json", "template": f"{stem}.json"}

    # Base lists.  Normalising ignores chara_ prefixes and underscores, so
    # bmail_100 finds chara_bmail100.json without an alias table.
    key = _key(stem)
    base_matches = [
        path
        for path in template_root.rglob("*.json")
        if "_traits" not in path.parts and _key(path.stem) == key
    ]
    if len(base_matches) == 1:
        relative = str(base_matches[0].relative_to(template_root))
        return {"csv": csv_name, "file": relative, "template": relative}

    # Trait lists: <group>_traits_<trait>.csv
    match = re.match(r"(.+)_traits_(.+)$", stem)
    if match:
        group, trait = match.groups()
        wanted_dir = _key(group) + "traits"
        for directory in template_root.iterdir():
            if not directory.is_dir() or _key(directory.name) != wanted_dir:
                continue
            picked = _pick_trait(directory, trait)
            if picked is not None:
                relative = str(picked.relative_to(template_root))
                return {"csv": csv_name, "file": relative, "template": relative}
    return None


def discover_scenarios(csv_dir: Path, template_root: Path) -> list[dict]:
    """Use manifest.json entries when present, and auto-detect new CSVs."""
    scenarios: dict[str, dict] = {}
    manifest_path = csv_dir / "manifest.json"
    if manifest_path.is_file():
        for entry in json.loads(manifest_path.read_text(encoding="utf-8")).get(
            "scenarios", []
        ):
            if entry.get("csv"):
                scenarios[entry["csv"]] = entry

    for csv_path in sorted(csv_dir.glob("*.csv")):
        if csv_path.name in scenarios:
            continue
        inferred = infer_scenario(csv_path.name, template_root)
        if inferred:
            scenarios[csv_path.name] = inferred
        else:
            print(f"warning: no template for {csv_path.name}", file=sys.stderr)

    return [
        scenarios[name]
        for name in sorted(scenarios)
        if (csv_dir / name).is_file()
    ]


def matches_only(scenario: dict, wanted: set[str]) -> bool:
    if not wanted:
        return True
    csv_stem = Path(scenario["csv"]).stem.lower()
    file_stem = Path(scenario["file"]).stem.lower()
    return any(
        value == csv_stem or value == file_stem or csv_stem.startswith(value)
        for value in wanted
    )


def cmd_csv_to_json(args: argparse.Namespace) -> int:
    csv_dir = Path(args.csv)
    out_dir = Path(args.out)
    template_root = (
        Path(args.templates) if args.templates else csv_dir.parent / "templates"
    )
    chars = load_characters(csv_dir)
    scenarios = discover_scenarios(csv_dir, template_root)

    wanted = {value.lower() for value in (args.only or [])}
    written = 0
    skipped = 0
    not_ready = 0
    for scenario in scenarios:
        if not matches_only(scenario, wanted):
            continue

        csv_path = csv_dir / scenario["csv"]
        if not csv_path.is_file():
            print(f"warning: missing {csv_path}", file=sys.stderr)
            continue

        template = scenario.get("template")
        template_commands = load_commands(template_root / template) if template else None
        if template_commands is None:
            print(f"warning: no template for {scenario['csv']}", file=sys.stderr)
            continue

        with csv_path.open(encoding="utf-8-sig", newline="") as fh:
            rows = list(csv.DictReader(fh))

        for record in rows:
            if (
                record.get("english", "").strip().startswith("---")
                or record.get("japanese", "").strip().startswith("---")
            ):
                skipped += 1
                continue
            character = chars.get(record["id"])
            if character is None:
                skipped += 1
                continue
            if not character.folder:
                not_ready += 1
                continue

            commands = json.loads(json.dumps(template_commands))  # deep copy

            try:
                motion_args = parse_args_cell(record, "motion_args")
                expression_args = parse_args_cell(record, "expression_args")
                voice_args = parse_args_cell(record, "voice_args")
            except ValueError as exc:
                print(f"error: {exc}", file=sys.stderr)
                return 2

            motion = find_command(commands, "Motion")
            if motion is not None and motion_args is not None:
                motion["Args"] = motion_args

            expression = find_command(commands, "Expression")
            if expression is not None and expression_args is not None:
                expression["Args"] = expression_args

            voice = find_command(commands, "Voice")
            if voice is not None:
                if voice_args is None:
                    commands.remove(voice)
                else:
                    voice["Args"] = voice_args

            text_command = find_command(commands, "Text")
            if text_command is not None:
                text_command["Args"] = text_args(record, character)

            target = out_dir / character.folder / "MOD" / scenario["file"]
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(pretty_scenario(commands), encoding="utf-8")
            written += 1

    print(f"svs_csv2scenario: {written} JSON file(s) -> {out_dir}")
    if skipped:
        print(f"  skipped {skipped} placeholder/unknown row(s)")
    if not_ready:
        print(f"  skipped {not_ready} row(s) with no character folder yet")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--csv", required=True, help="CSV folder with manifest.json")
    parser.add_argument("--out", required=True, help="output root (mod tree mirror)")
    parser.add_argument(
        "--templates",
        default=None,
        help="template folder (default: <csv>/../templates)",
    )
    parser.add_argument(
        "--only",
        action="append",
        default=None,
        help="only lists whose CSV/file name matches (repeatable)",
    )
    return cmd_csv_to_json(parser.parse_args())


if __name__ == "__main__":
    raise SystemExit(main())
