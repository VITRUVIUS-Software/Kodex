"""Mirrors a library on Windows with file names a Linux container can list.

Linux takes a name of at most 255 bytes (about 127 Cyrillic letters); one longer name hides the rest of its folder from Kodex.
The mirror is made of hard links: no second copy of the files, the source is not changed. Both folders must be on one disk.

    python dev/short-names.py <library> <mirror>

Run again after files were added; it only adds. The catalogue in _meta (get.json, recovered.json) is rewritten to the new names.
"""
import hashlib
import json
import os
import sys

LIMIT = 240


def short(name: str) -> str:
    if len(name.encode()) <= LIMIT:
        return name
    stem, ext = os.path.splitext(name)
    # The hash of the whole name keeps two names that differ only in their tails apart.
    tail = " " + hashlib.sha256(name.encode()).hexdigest()[:8] + ext
    return stem.encode()[: LIMIT - len(tail.encode())].decode(errors="ignore").rstrip() + tail


def short_path(path: str) -> str:
    return "\\".join(short(part) for part in path.replace("/", "\\").split("\\"))


def long(path: str) -> str:
    # Full paths here pass 260 characters.
    return "\\\\?\\" + os.path.abspath(path)


def main(source: str, target: str) -> None:
    source, target = long(source), long(target)
    if not os.path.isdir(source):
        sys.exit("No such folder: " + sys.argv[1])
    if os.path.commonpath([source, target]) == source:
        sys.exit("The mirror cannot be inside the library.")
    added = renamed = 0
    for folder, _, names in os.walk(source):
        relative = os.path.relpath(folder, source)
        into = target if relative == "." else os.path.join(target, short_path(relative))
        os.makedirs(into, exist_ok=True)
        for name in names:
            path = os.path.join(into, short(name))
            if relative == "_meta" and name in ("get.json", "recovered.json"):
                with open(os.path.join(folder, name), encoding="utf-8-sig") as f:
                    data = json.load(f)
                for entry in data if isinstance(data, list) else [data]:
                    if isinstance(entry.get("file"), str):
                        entry["file"] = short_path(entry["file"])
                with open(path, "w", encoding="utf-8") as f:
                    json.dump(data, f, ensure_ascii=False)
                continue
            if not os.path.exists(path):
                os.link(os.path.join(folder, name), path)
                added += 1
                renamed += short(name) != name
    print(f"{added} files linked, {renamed} of them under a shorter name")


if __name__ == "__main__":
    assert len(short("я" * 200 + ".pdf").encode()) <= LIMIT and short("я" * 200 + "а.pdf") != short("я" * 200 + "б.pdf")
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
