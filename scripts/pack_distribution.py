"""Manage local-only character packs and export public packs (Python stdlib + Git).

A .private file at a pack's root marks it private. Old packs without it are public.
The managed .gitignore block also protects private paths on public-only checkouts.
This tool never commits, pushes, deletes local media, or rewrites Git history.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile

REPO = Path(__file__).resolve().parents[1]
MARKER = ".private"
BEGIN = "# BEGIN HAP PRIVATE PACKS"
END = "# END HAP PRIVATE PACKS"
DIRECTORY = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\Z")
PACK_ID = re.compile(r"[a-z0-9][a-z0-9-]{1,63}\Z")
WORK_DIRS = {".originals", ".web", "normalized", "__pycache__", ".git", "qa", "reference"}
SOURCE_ARCHIVES = {".zip", ".7z", ".rar", ".tar", ".gz", ".xz", ".bz2", ".tgz"}


class PolicyError(ValueError):
    pass


def git(repo: Path, *args: str) -> bytes:
    result = subprocess.run(["git", "-C", str(repo), *args], capture_output=True)
    if result.returncode:
        raise PolicyError(result.stderr.decode("utf-8", errors="replace").strip())
    return result.stdout


def require_repo(repo: Path) -> None:
    actual = Path(os.fsdecode(git(repo, "rev-parse", "--show-toplevel")).strip()).resolve()
    if actual != repo.resolve():
        raise PolicyError("--repo must be the repository root")


def linked(path: Path) -> bool:
    if path.is_symlink():
        return True
    try:
        return bool(getattr(path.lstat(), "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400))
    except FileNotFoundError:
        return False


def ignore_policy(repo: Path) -> tuple[str, set[str]]:
    path = repo / ".gitignore"
    content = path.read_text(encoding="utf-8-sig") if path.exists() else ""
    lines = content.splitlines()
    if BEGIN not in lines and END not in lines:
        return content, set()
    if lines.count(BEGIN) != 1 or lines.count(END) != 1 or lines.index(BEGIN) >= lines.index(END):
        raise PolicyError("Malformed HAP PRIVATE PACKS block in .gitignore")
    private = set()
    for line in lines[lines.index(BEGIN) + 1:lines.index(END)]:
        if not line.strip() or line.startswith("#"):
            continue
        if not line.startswith("/packs/") or not line.endswith("/"):
            raise PolicyError("Private block accepts only /packs/<directory>/ entries")
        name = line[len("/packs/"):-1]
        if not DIRECTORY.fullmatch(name):
            raise PolicyError(f"Unsafe private pack directory: {name!r}")
        private.add(name)
    return content, private


def write_policy(repo: Path, content: str, private: set[str]) -> None:
    block = "\n".join([BEGIN, *[f"/packs/{n}/" for n in sorted(private, key=str.casefold)], END])
    lines = content.splitlines()
    if BEGIN in lines:
        start, end = lines.index(BEGIN), lines.index(END)
        updated = "\n".join([*lines[:start], *block.splitlines(), *lines[end + 1:]]) + "\n"
    else:
        updated = content.rstrip("\n") + "\n\n" + block + "\n"
    if updated != content:
        (repo / ".gitignore").write_text(updated, encoding="utf-8")


def installed(repo: Path) -> list[tuple[Path, dict]]:
    root = repo / "packs"
    if not root.is_dir() or linked(root):
        raise PolicyError("Expected an ordinary repository packs directory")
    result = []
    ids = set()
    for folder in sorted(root.iterdir(), key=lambda p: p.name.casefold()):
        if linked(folder):
            raise PolicyError(f"Pack roots cannot be links/junctions: {folder.name}")
        if not folder.is_dir() or not (folder / "pack.json").is_file():
            continue
        if not DIRECTORY.fullmatch(folder.name) or linked(folder / "pack.json"):
            raise PolicyError(f"Unsafe pack directory/manifest: {folder.name}")
        try:
            manifest = json.loads((folder / "pack.json").read_text(encoding="utf-8-sig"))
        except (OSError, ValueError) as exc:
            raise PolicyError(f"{folder.name}/pack.json: {exc}") from exc
        if not isinstance(manifest, dict) or not isinstance(manifest.get("id"), str):
            raise PolicyError(f"{folder.name}: pack.json must have a string id")
        pid = manifest["id"]
        if not PACK_ID.fullmatch(pid) or pid in ids:
            raise PolicyError(f"Invalid/duplicate pack id: {pid!r}")
        ids.add(pid)
        result.append((folder, manifest))
    return result


def check(repo: Path) -> dict:
    require_repo(repo)
    _, private = ignore_policy(repo)
    entries = installed(repo)
    blocked = {name.casefold() for name in private}
    errors = []
    for folder in (repo / "packs").iterdir():
        if not folder.is_dir():
            continue
        marker = folder / MARKER
        marked = marker.is_file() and not linked(marker)
        declared = folder.name.casefold() in blocked
        if marked != declared:
            errors.append(f"{folder.name}: .private and managed .gitignore entry must agree")
        if marker.exists() and not marked:
            errors.append(f"{folder.name}: .private must be an ordinary file")
    # --no-index tests the ignore rule itself, even if a file was force-added.
    for name in private:
        result = subprocess.run(["git", "-C", str(repo), "check-ignore", "--no-index",
                                 "-q", "--", f"packs/{name}/{MARKER}"], capture_output=True)
        if result.returncode != 0:
            errors.append(f"{name}: private path is not effectively Git-ignored")
    indexed = git(repo, "ls-files", "-z").decode("utf-8").split("\0")
    leaked = [p for p in indexed if len(p.split("/")) >= 3
              and p.split("/")[0].casefold() == "packs" and p.split("/")[1].casefold() in blocked]
    if leaked:
        errors.append(f"{len(leaked)} private pack files are still in the Git index; run set-visibility ... private")
    if errors:
        raise PolicyError("\n".join(errors))
    return {"public": [m["id"] for p, m in entries if p.name.casefold() not in blocked],
            "private": [m["id"] for p, m in entries if p.name.casefold() in blocked],
            "private_tracked_files": 0}


def set_visibility(repo: Path, pack: str, visibility: str) -> dict:
    if visibility not in ("public", "private"):
        raise PolicyError("Visibility must be public or private")
    require_repo(repo)
    candidate = Path(pack)
    # Accept a pack directory name, repository-relative path, or absolute path.
    folder = (candidate if candidate.is_absolute() else repo / candidate).absolute()
    if not candidate.is_absolute() and len(candidate.parts) == 1:
        folder = repo / "packs" / candidate
    if linked(folder) or folder.resolve().parent != (repo / "packs").resolve():
        raise PolicyError("Choose one direct, ordinary child directory of repository packs")
    folder = folder.resolve()
    if folder not in {p for p, _ in installed(repo)}:
        raise PolicyError("Choose an installed pack with a valid pack.json")
    content, private = ignore_policy(repo)
    relative = folder.relative_to(repo).as_posix()
    # Never silently discard a separately staged version of a private file.
    staged = git(repo, "diff", "--cached", "--name-status", "-z", "--", relative).decode("utf-8").split("\0")[:-1]
    only_untracked = (folder / MARKER).is_file() and folder.name in private and all(
        staged[i] == "D" for i in range(0, len(staged), 2))
    if staged and not only_untracked:
        raise PolicyError("This pack has staged changes. Preserve or commit that index state before changing visibility.")
    indexed_before = git(repo, "ls-files", "-z", "--", relative).count(b"\0")
    private = {name for name in private if name.casefold() != folder.name.casefold()}
    marker = folder / MARKER
    if linked(marker) or (marker.exists() and not marker.is_file()):
        raise PolicyError(".private must be an ordinary file")
    if visibility == "private":
        private.add(folder.name)
        if not marker.exists():
            marker.write_text("Local-only Agent Presence pack. Exclude from Git and public exports.\n",
                              encoding="utf-8")
        write_policy(repo, content, private)
        # --cached keeps every working-tree file, including modified originals.
        git(repo, "rm", "-r", "--cached", "--ignore-unmatch", "--", relative)
    else:
        write_policy(repo, content, private)
        marker.unlink(missing_ok=True)
    return {"pack": folder.name, "visibility": visibility,
            "untracked_from_index": indexed_before if visibility == "private" else 0,
            "local_files_preserved": True}


def public_plan(repo: Path) -> list[tuple[Path, dict]]:
    state = check(repo)
    public_ids = set(state["public"])
    entries = [(p, m) for p, m in installed(repo) if m["id"] in public_ids]
    for folder, manifest in entries:
        target = manifest.get("extends")
        if target and target not in public_ids:
            raise PolicyError(f"{folder.name}: public pack depends on private/missing pack {target!r}")
    return entries


def public_files(folder: Path):
    for current, dirs, files in os.walk(folder, followlinks=False):
        base = Path(current)
        if (base / MARKER).exists():
            raise PolicyError(f"Private marker inside public pack: {base}")
        for name in dirs + files:
            if linked(base / name):
                raise PolicyError(f"Public exports refuse links/junctions: {base / name}")
        dirs[:] = [name for name in dirs if name not in WORK_DIRS]
        for name in files:
            path = base / name
            lower = name.casefold()
            if (path.suffix.casefold() in SOURCE_ARCHIVES or lower.endswith("_preparation.json")
                    or lower == "preparation.json"):
                continue
            yield path


def export_public(repo: Path, output: Path, dry_run: bool = False) -> dict:
    entries = public_plan(repo)
    # Complete preflight before writing any deliverable.
    file_lists = [(folder, manifest, list(public_files(folder))) for folder, manifest in entries]
    output = output.absolute()
    resolved = output.resolve()
    source = (repo / "packs").resolve()
    if source.is_relative_to(resolved) or resolved.is_relative_to(source):
        raise PolicyError("Export output must be outside the source packs tree")
    if output.exists() or output.is_symlink():
        raise PolicyError("Export output must be a new directory (prevents stale private files)")
    plan = {"public": [m["id"] for _, m in entries], "files": sum(len(fs) for _, _, fs in file_lists),
            "output": str(output), "dry_run": dry_run}
    if dry_run:
        return plan
    output.parent.mkdir(parents=True, exist_ok=True)
    staging = Path(tempfile.mkdtemp(prefix=".hap-public-", dir=output.parent))
    try:
        for folder, _, files in file_lists:
            for file in files:
                target = staging / folder.name / file.relative_to(folder)
                target.parent.mkdir(parents=True, exist_ok=True)
                if linked(file):
                    raise PolicyError(f"Source became a link/junction during export: {file}")
                shutil.copy2(file, target)
        (staging / "pack-distribution.json").write_text(json.dumps({
            "schema": "ap-public-packs/1", "visibility": "public",
            "packs": [{"directory": p.name, "id": m["id"], "version": m.get("version", "")}
                      for p, m in entries]}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        if [(p.name, m["id"]) for p, m in public_plan(repo)] != [(p.name, m["id"]) for p, m in entries]:
            raise PolicyError("Pack visibility changed during export; discard this attempt")
        if output.exists():
            raise PolicyError("Export output appeared during copy; refusing to replace it")
        staging.rename(output)
    finally:
        if staging.exists():
            shutil.rmtree(staging)
    return plan


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, default=REPO)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("check", help="Fail if a private pack could enter the Git index")
    sub.add_parser("list", help="List effective repository pack visibility")
    setting = sub.add_parser("set-visibility", help="Keep local files; synchronize marker and Git policy")
    setting.add_argument("pack")
    setting.add_argument("visibility", choices=("public", "private"))
    export = sub.add_parser("export", help="Copy only public packs to a new directory")
    export.add_argument("output", type=Path)
    export.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    repo = args.repo.resolve()
    try:
        if args.command in ("check", "list"):
            result = check(repo)
        elif args.command == "set-visibility":
            result = set_visibility(repo, args.pack, args.visibility)
        else:
            result = export_public(repo, args.output, args.dry_run)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except (PolicyError, OSError) as exc:
        print(f"FAIL: {exc}")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
