#!/usr/bin/env python3
"""Check staged Unity folder, meta, GUID and case conventions without Unity."""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "UnityProject/Assets"
REQUIRED = (
    "Nova/Scenes", "Nova/Runtime", "Nova/Editor", "Nova/Tests/EditMode",
    "Nova/Tests/PlayMode", "Nova/Content/Shared/Ui/Prefabs",
    "Nova/Content/Shared/Ui/Sprites", "Nova/Content/Shared/Fonts",
    "Nova/Content/Shared/Audio/Music", "Nova/Content/Shared/Audio/Sfx",
    "Nova/Content/Shared/Audio/Voice", "Nova/Content/Shared/Config",
    "Nova/Content/Shared/Materials", "Nova/Content/Themes",
    "Nova/Content/Modes", "ThirdParty",
)


def main():
    errors = [f"missing folder: {name}" for name in REQUIRED if not (ROOT / name).is_dir()]
    paths = {}
    guids = {}
    for path in sorted(ROOT.rglob("*")):
        relative = path.relative_to(ROOT)
        if any(part.startswith(".") for part in relative.parts):
            continue
        key = relative.as_posix().casefold()
        if key in paths:
            errors.append(f"case collision: {relative} and {paths[key]}")
        paths[key] = relative
        if path.is_symlink():
            errors.append(f"symlink inside Assets: {relative}")
        elif path.suffix == ".meta" and path.is_file():
            target = path.with_suffix("")
            if not target.exists():
                errors.append(f"orphan meta: {relative}")
            body = path.read_text(encoding="utf-8")
            if target.is_dir() and not re.search(r"^folderAsset: yes$", body, re.M):
                errors.append(f"missing folderAsset flag: {relative}")
            match = re.search(r"^guid: ([a-f0-9]{32})$", body, re.M)
            if not match:
                errors.append(f"bad GUID: {relative}")
            elif match[1] in guids:
                errors.append(f"duplicate GUID: {relative} and {guids[match[1]]}")
            else:
                guids[match[1]] = relative
        elif not Path(str(path) + ".meta").is_file():
            errors.append(f"missing meta: {relative}")
    if errors:
        raise SystemExit("\n".join(errors))
    print(f"{len(REQUIRED)} required folders, {len(guids)} unique Unity GUIDs: OK")


if __name__ == "__main__":
    main()
