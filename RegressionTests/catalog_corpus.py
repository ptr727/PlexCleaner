"""
catalog_corpus.py - derive a reproducible, machine-readable issue catalog for a media corpus
from a versioned PlexCleaner regression run.

Generated, never hand-maintained: re-run it and it re-derives every file's issue set from the
actual tool output of a chosen run. Output is `catalog.json` ONLY (automation; no human README);
it is the source of truth for what each file must reproduce and the target the reduced (quickscan)
corpus is validated against. Shared parsing/classification lives in corpus_common.py.

Usage: catalog_corpus.py [--run <version-dir>] [--out catalog.json]
"""

import argparse
import json
import os
import sys
from collections import Counter
from pathlib import Path
from typing import TypedDict

from corpus_common import (
    MEDIA_EXTS,
    IdetCounts,
    LogRecord,
    Track,
    buckets_for,
    classify_signature,
    find_run,
    log_segments,
    parse_log,
    src_dir,
    state_flags,
    stem_of,
)

sys.path.insert(0, str(Path(__file__).resolve().parent / "synthetic"))

from interrupts import atomic_write_text, run_main


class CatalogEntry(TypedDict):
    file: str
    buckets: list[str]
    state: list[str]
    result: bool | None
    modified: bool | None
    in_errors: bool
    in_verifyfailed: bool
    detections: list[str]
    verify_errors: list[str]
    decode_subtypes: list[str]
    tracks: list[Track]
    idet: IdetCounts | None


class Catalog(TypedDict):
    schema: int
    source_run: str
    application: str | None
    tools: dict[str, str | None]
    file_count: int
    files: list[CatalogEntry]


def tool_versions(tools: list[dict[str, str]]) -> dict[str, str | None]:
    versions: dict[str, str | None] = {}
    for tool in tools:
        name = tool["Tool"]
        if name in versions:
            sys.exit(f"ERROR: the results file lists the tool {name} more than once")
        versions[name] = tool.get("Version")
    return versions


def build(run: Path) -> Catalog:
    res = json.loads((run / "Results_process.json").read_text())
    versions = res.get("Versions", {})
    log = parse_log(*log_segments(run))
    err_files = {stem_of(x) for x in res["Results"]["Errors"]["Files"]}
    vf_files = {stem_of(x) for x in res["Results"]["VerifyFailed"]["Files"]}

    entries: list[CatalogEntry] = []
    for r in res["Results"]["Results"]:
        name = os.path.basename(r["OriginalFileName"])
        if Path(name).suffix.lower() not in MEDIA_EXTS:
            continue
        stem = stem_of(name)
        state = state_flags(r.get("State"))
        lg: LogRecord = log.get(
            stem, {"detections": set(), "errors": set(), "tracks": [], "idet": None}
        )
        sig = classify_signature(lg["errors"])
        buckets = buckets_for(state, lg["detections"], sig, stem in err_files)
        # FileDeleted / consumed samples yield no derivable output; fall back to a marker bucket
        if not buckets and not state:
            buckets = {"FileDeleted"}
        entries.append(
            {
                "file": name,
                "buckets": sorted(buckets),
                "state": sorted(state),
                "result": r.get("Result"),
                "modified": r.get("Modified"),
                "in_errors": stem in err_files,
                "in_verifyfailed": stem in vf_files,
                "detections": sorted(lg["detections"]),
                "verify_errors": sorted(lg["errors"]),
                "decode_subtypes": sorted(sig),
                "tracks": lg["tracks"],
                "idet": lg["idet"],
            }
        )
    entries.sort(key=lambda e: e["file"])
    return {
        "schema": 1,
        "source_run": run.name,
        "application": versions.get("Application"),
        "tools": tool_versions(versions.get("Tools", [])),
        "file_count": len(entries),
        "files": entries,
    }


def main() -> None:
    ap = argparse.ArgumentParser(allow_abbrev=False)
    ap.add_argument("--run", help="version dir (default newest full-corpus develop run)")
    ap.add_argument(
        "--out", help="catalog file (default: $REGRESSION_CORPUS_DIR/full/catalog.json)"
    )
    args = ap.parse_args()
    out = Path(args.out) if args.out else src_dir() / "catalog.json"

    run = find_run(args.run)
    catalog = build(run)
    atomic_write_text(out, json.dumps(catalog, indent=2, ensure_ascii=False))

    print(f"run={run.name} app={catalog['application']} files={catalog['file_count']}")
    print(f"catalog -> {out}")
    bc = Counter(b for e in catalog["files"] for b in e["buckets"])
    print("bucket distribution:")
    for b, n in bc.most_common():
        print(f"  {n:3}  {b}")


if __name__ == "__main__":
    run_main(main)
