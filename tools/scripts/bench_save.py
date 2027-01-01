"""Copy one private save, including Linux platoon filenames that cannot be created on Windows."""
import contextlib
import json
import os
from pathlib import Path, PureWindowsPath
import shutil
import stat
import tarfile
import zipfile


def checked_name(name):
    if name.startswith("./"):
        name = name[2:]
    parts = name.split("/")
    if "\\" in name or any(part in ("", ".", "..") for part in parts) or PureWindowsPath(name).drive:
        raise ValueError("Unsafe path in benchmark save")
    return name


@contextlib.contextmanager
def entries(source):
    if source.is_dir():
        def walk():
            for folder, dirs, names in os.walk(source, onerror=raise_error):
                for name in dirs + names:
                    path = Path(folder) / name
                    if path.is_symlink() or getattr(path, "is_junction", lambda: False)():
                        raise ValueError("Linked entries are not supported in a benchmark save")
                for name in names:
                    path = Path(folder) / name
                    if not path.is_file():
                        raise ValueError("Expected regular save files")
                    yield checked_name(path.relative_to(source).as_posix()), path.stat().st_size, path
        yield walk(), lambda path: path.open("rb")
    elif zipfile.is_zipfile(source):
        with zipfile.ZipFile(source) as archive:
            def zipped():
                for item in archive.infolist():
                    if stat.S_ISLNK(item.external_attr >> 16):
                        raise ValueError("Linked archive entry")
                    if not item.is_dir():
                        yield checked_name(item.filename), item.file_size, item
            yield zipped(), archive.open
    else:
        with tarfile.open(source, "r:*") as archive:
            def packed():
                for item in archive:
                    if item.isdir():
                        continue
                    if not item.isfile():
                        raise ValueError("Expected a regular file in save archive")
                    yield checked_name(item.name), item.size, item
            yield packed(), archive.extractfile


def raise_error(error):
    raise error


def reserved(part):
    if hasattr(os.path, "isreserved"):
        return os.path.isreserved(part)
    return PureWindowsPath(part).is_reserved()


def portable(name):
    return not any(part.endswith((" ", ".")) or reserved(part)
                   or any(c in '<>:"|?*' or ord(c) < 32 for c in part) for part in name.split("/"))


def clone(source, target, remap):
    """Never start a server on the source. Never extract links, absolute paths or duplicate names."""
    if source.is_dir() and source in target.resolve().parents:
        raise ValueError("Benchmark output cannot be inside the source save")
    target.mkdir(mode=0o700, parents=True)
    total = 0
    count = 0
    aliases = {}
    seen = set()
    with entries(source) as (files, open_entry):
        for name, length, item in files:
            count += 1
            total += length
            if count > 500000 or total > 16 * 1024**3:
                raise ValueError("Save exceeds benchmark extraction limits")
            if name in seen:
                raise ValueError("Duplicate save entry")
            seen.add(name)
            destination = target / name
            if os.name == "nt" and (not portable(name) or destination.exists()):
                if not remap or not name.startswith(("platoon/", "meitou-factions/platoon/")) or not name.endswith(".platoon"):
                    raise ValueError("Nonportable or conflicting filename in save. Linux platoons need --remap")
                directory = "meitou-factions/" if name.startswith("meitou-factions/") else ""
                alias = f"{directory}platoon/bench-portable-{count}.platoon"
                aliases[name] = alias
                destination = target / alias
            destination.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            with open_entry(item) as src, destination.open("xb") as dst:
                shutil.copyfileobj(src, dst, 1024 * 256)
                if dst.tell() != length:
                    raise ValueError("Save changed or archive is incomplete")
    if not (target / "quick.save").is_file():
        raise ValueError("Expected quick.save at the root of the supplied save")
    if aliases:
        with (target.parent / "bench-files.json").open("x", encoding="utf-8") as file:
            json.dump(aliases, file)
    return dict(files=count, bytes=total, portableAliases=len(aliases))
