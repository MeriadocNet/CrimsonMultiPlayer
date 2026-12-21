"""Offline Windows save handoff. The caller owns game lifetime and exclusive access.

Snapshots copy into a separate empty backup. Switching and restoring slots use
only same-volume directory renames. No automatic entry point, profile discovery,
content writes to the save tree, or fallback to restoring from a copy.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat


_EPOCH = 621355968000000000
_PREFS = {"initialize_input.save", "user_engine_option_save.xml"}
_AUTO = "steam_autocloud.vdf"
_PAIR = {"save.save", "lobby.save"}
_SLOT = re.compile(r"slot([0-9]{1,10})", re.ASCII | re.I)
_MAX_SLOTS = 128


def _require(ok, reason):
    if not ok:
        raise ValueError(reason)


def _stat(path, directory=False):
    st = path.lstat()
    _require(not (getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)
             and (stat.S_ISDIR(st.st_mode) if directory else stat.S_ISREG(st.st_mode) and st.st_nlink == 1),
             "unsafe_entry")
    return st


def _id(st):
    return [st.st_dev, st.st_ino, getattr(st, "st_birthtime_ns", 0)]


def _directory(path):
    _require(path.is_absolute() and ".." not in path.parts, "invalid_path")
    for parent in reversed(path.parents):
        _stat(parent, True)
    return _id(_stat(path, True))


def _read(path, *, document=False, limit=65536):
    before = _stat(path)
    if document:
        _require(before.st_size <= limit, "oversized_record")
    with path.open("rb") as source:
        _require(os.path.samestat(before, os.fstat(source.fileno())), "file_changed")
        payload = source.read(limit + 1) if document else hashlib.file_digest(source, "sha256").hexdigest().upper()
    after = _stat(path)
    _require(_id(before) == _id(after) and before.st_size == after.st_size
             and before.st_mtime_ns == after.st_mtime_ns, "file_changed")
    if document:
        _require(len(payload) == before.st_size, "record_changed")
        return json.loads(payload.decode("utf-8-sig"))
    return _id(before), (payload, before.st_size, _EPOCH + before.st_mtime_ns // 100)


def _inventory(backup, *, flexible=False):
    rows = _read(backup / "inventory.json", document=True, limit=262144 if flexible else 65536)
    _require(type(rows) is list and (len(rows) <= 2 * _MAX_SLOTS + 3 if flexible else len(rows) == 15),
             "inventory_count")
    expected = {}
    for row in rows:
        _require(isinstance(row, dict) and {"Name", "Sha", "Length", "Ticks"} <= row.keys(),
                 "inventory_fields")
        name, sha, size, ticks = (row[k] for k in ("Name", "Sha", "Length", "Ticks"))
        _require(type(name) is str and name not in expected and type(sha) is str
                 and re.fullmatch("[A-F0-9]{64}", sha) and type(size) is int and size >= 0
                 and type(ticks) is int and ticks > 0, "inventory_entry")
        expected[name] = sha, size, ticks
    return expected


def _desktop_entries(account, names):
    # Shell metadata stays in place. Never include it in a backup or guest profile.
    names = set(names)
    for name in sorted(names):
        if name.casefold() in {"desktop.ini", "thumbs.db", ".ds_store", _AUTO}:
            _stat(account / name)
            names.remove(name)
        elif not _SLOT.fullmatch(name):
            is_dir = stat.S_ISDIR((account / name).lstat().st_mode)
            _stat(account / name, is_dir)
            raise ValueError("desktop_extra_dir" if is_dir else "desktop_extra_file")
    _require(len({int(n[4:]) for n in names}) == len(names), "desktop_duplicate")
    return names


def _layout(save, *, initial=False, flexible=False, selected=None):
    _directory(save)
    names = {p.name for p in save.iterdir()}
    accounts = names - _PREFS
    if flexible:
        # Leave unrelated desktop metadata and backups outside the swap.
        for name in accounts.copy():
            if not re.fullmatch(r"[0-9]+", name):
                item = save / name
                _stat(item, stat.S_ISDIR(item.lstat().st_mode))
                accounts.remove(name)
        if selected is not None:
            _require(selected in accounts, "account_changed")
            for other in accounts - {selected}:
                _stat(save / other, True)
            accounts = {selected}
    _require(len(accounts) == 1 and (not initial or _PREFS <= names), "save_layout")
    account = save / next(iter(accounts))
    _require(re.fullmatch(r"[0-9]{1,20}", account.name), "account_name")
    _stat(account, True)
    for name in names & _PREFS:
        _stat(save / name)
    children = {p.name for p in account.iterdir()}
    if _AUTO in children:
        _stat(account / _AUTO)
    elif initial:
        raise ValueError("missing_cloud_marker")
    slots = (_desktop_entries(account, children) if flexible and selected is not None
             else children - {_AUTO})
    _require(all(_SLOT.fullmatch(s) for s in slots)
             and len({int(s[4:]) for s in slots}) == len(slots), "account_layout")
    for name in slots:
        _stat(account / name, True)
    return account, slots


def _slot(path):
    identity = _directory(path)
    _require({p.name for p in path.iterdir()} == _PAIR, "slot_contents")
    ids, values = {}, {}
    for name in _PAIR:
        ids[name], values[name] = _read(path / name)
        _require(values[name][1] > 0, "empty_original")
    _require(_id(_stat(path, True)) == identity, "slot_changed")
    return [identity, ids], values


def _originals(save, expected=None, *, flexible=False, selected=None):
    _require(type(flexible) is bool, "invalid_mode")
    account, slots = _layout(save, initial=not flexible, flexible=flexible, selected=selected)
    _require(len(slots) <= _MAX_SLOTS if flexible else len(slots) == 6, "original_count")
    values = {}
    for path in [save / name for name in _PREFS] + [account / _AUTO]:
        if not flexible or os.path.lexists(path):
            values[str(path.relative_to(save))] = _read(path)[1]
    ids, contents = {}, {}
    for name in sorted(slots):
        ids[name], contents[name] = _slot(account / name)
        for file, value in contents[name].items():
            values[str((account / name / file).relative_to(save))] = value
    _require(expected is None or values == expected, "inventory_mismatch")
    return account, ids, contents, values


def _separate(*paths):
    _require(os.name == "nt" and all(not a.is_relative_to(b) for i, a in enumerate(paths)
                                    for j, b in enumerate(paths) if i != j), "separate_windows_folders")


def _paths(root, backup, work):
    paths = tuple(Path(p) for p in (root, backup, work))
    _separate(*paths)
    source, _, target = map(_directory, paths)
    _require(source[0] == target[0], "same_volume_required")
    return paths


def _record(path, value):
    with path.open("xb") as stream:
        stream.write(json.dumps(value, separators=(",", ":"), sort_keys=True).encode("ascii"))
        stream.flush()
        os.fsync(stream.fileno())
    _require(_read(path, document=True) == value, "record_write")


def _anchors(root, account, backup, work):
    return [_directory(path) for path in (root, account, backup, backup / "Steam",
                                          work, work / "Original", work / "New")]


def _move(source, destination):
    # On Windows Path.rename fails if its destination exists, even for an
    # empty directory. Never replace, merge, remove or copy a slot.
    _require(not os.path.lexists(destination), "destination_occupied")
    identity = _directory(source)
    _directory(destination.parent)
    source.rename(destination)
    _require(identity == _directory(destination), "renamed_slot_changed")


def _new_slot(path):
    # Preserve incomplete slots (including empty ones) as opaque units. Inspect
    # names and file metadata only, never require a game-generated save pair.
    digest = hashlib.sha256()

    def visit(folder):
        before = _stat(folder, True)
        digest.update(repr(_id(before)).encode())
        for child in sorted(folder.iterdir()):
            digest.update(child.name.encode("utf-8") + b"\0")
            if stat.S_ISDIR(child.lstat().st_mode):
                visit(child)
            else:
                info = _stat(child)
                digest.update(repr((_id(info), info.st_size, info.st_mtime_ns)).encode())
        after = _stat(folder, True)
        _require(_id(before) == _id(after) and before.st_mtime_ns == after.st_mtime_ns, "new_slot_changed")

    visit(path)
    return digest.hexdigest()


def _copy(source, destination, expected):
    import ctypes
    from ctypes import wintypes
    import msvcrt

    _directory(source.parent)
    _directory(destination.parent)
    before = _stat(source)
    _require(before.st_size == expected[1] and _EPOCH + before.st_mtime_ns // 100 == expected[2],
             "source_changed")
    with source.open("rb") as src, destination.open("xb") as dst:
        _require(os.path.samestat(before, os.fstat(src.fileno())), "source_changed")
        shutil.copyfileobj(src, dst, 1024 * 1024)
        dst.flush()
        os.fsync(dst.fileno())
        # Windows os.utime cannot reject symlinks. Set the exact FILETIME on
        # the still-open newly created copy, never by reopening a pathname.
        set_time = ctypes.WinDLL("kernel32", use_last_error=True).SetFileTime
        set_time.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 3
        set_time.restype = wintypes.BOOL
        ticks = 116444736000000000 + before.st_mtime_ns // 100
        modified = wintypes.FILETIME(ticks & 0xffffffff, ticks >> 32)
        if not set_time(msvcrt.get_osfhandle(dst.fileno()), None, None, ctypes.byref(modified)):
            raise ctypes.WinError(ctypes.get_last_error())
        copied = os.fstat(dst.fileno())
    _require(os.path.samestat(copied, _stat(destination)) and _id(_stat(source)) == _id(before),
             "snapshot_changed")


def snapshot(root: Path, backup: Path, *, flexible=False, selected=None):
    """Create a verified backup. The inventory is the last file published.

    The destination must be new or empty. Keep interrupted copies uncommitted
    rather than removing any files. Windows-relative names come exclusively
    from the validated source tree, never from a supplied JSON document.
    """
    root, backup = Path(root), Path(backup)
    _separate(root, backup)
    source_id = _directory(root)
    _directory(backup.parent)
    if os.path.lexists(backup):
        _directory(backup)
        _require(not any(backup.iterdir()), "backup_not_empty")
    source = _originals(root, flexible=flexible, selected=selected)
    account, originals, _, values = source
    account_id = _directory(account)
    if not os.path.lexists(backup):
        backup.mkdir()
    backup_id = _directory(backup)
    _require(not any(backup.iterdir()), "backup_not_empty")
    copy = backup / "Steam"
    copy.mkdir()
    target = copy / account.name
    target.mkdir()
    target_id = _directory(target)
    for name in originals:
        (target / name).mkdir()
    rows = []
    for name, value in sorted(values.items()):
        _require(_directory(account) == account_id and _directory(target) == target_id, "snapshot_changed")
        _copy(root / name, copy / name, value)
        rows.append(dict(Name=name, Sha=value[0], Length=value[1], Ticks=value[2]))
    _require(_originals(copy, values, flexible=flexible)[0] == target and
             _originals(root, values, flexible=flexible, selected=selected) == source and
             _directory(root) == source_id and _directory(account) == account_id and
             _directory(backup) == backup_id and _directory(target) == target_id and
             {p.name for p in backup.iterdir()} == {"Steam"}, "snapshot_changed")
    pending = backup / "inventory.pending"
    _record(pending, rows)
    pending.rename(backup / "inventory.json")
    _require(_inventory(backup, flexible=flexible) == values, "inventory_write")
    return {"slots": len(originals), "files": len(rows)}


def prepare(root: Path, backup: Path, work: Path, *, flexible=False, selected=None):
    """Check both complete trees before moving the original slots aside."""
    root, backup, work = _paths(root, backup, work)
    _require(not any(work.iterdir()), "work_not_empty")
    expected = _inventory(backup, flexible=flexible)
    saved, _, contents, _ = _originals(backup / "Steam", expected, flexible=flexible)
    account, originals, _, _ = _originals(root, expected, flexible=flexible, selected=selected)
    # The inventory can be empty. It alone cannot identify an empty account.
    _require(saved.name == account.name, "account_changed")
    old = work / "Original"
    old.mkdir()
    (work / "New").mkdir()
    anchors = _anchors(root, account, backup, work)
    _record(work / "slots.json", dict(anchors=anchors, originals=originals, flexible=flexible,
                                      inventory=hashlib.sha256(json.dumps(expected, sort_keys=True).encode()).hexdigest()))
    try:
        for name in originals:
            _require(_anchors(root, account, backup, work) == anchors and
                     _slot(account / name) == (originals[name], contents[name]), "original_changed")
            _move(account / name, old / name)
        _require(_layout(root, initial=not flexible, flexible=flexible, selected=selected) == (account, set()) and
                 _anchors(root, account, backup, work) == anchors and
                 all(_slot(old / n) == (originals[n], contents[n]) for n in originals), "prepare_check")
    except BaseException:
        # No game has launched. Restore only intact originals to free names.
        for name in reversed(originals):
            if os.path.lexists(old / name):
                _require(_anchors(root, account, backup, work) == anchors and
                         _slot(old / name) == (originals[name], contents[name]), "rollback_conflict")
                _move(old / name, account / name)
        raise
    return {"slots": len(originals)}


def restore(root: Path, backup: Path, work: Path, *, flexible=False, selected=None):
    """After game exit, retain any new slots, then return the exact old directories."""
    root, backup, work = _paths(root, backup, work)
    receipt = _read(work / "slots.json", document=True)
    expected = _inventory(backup, flexible=flexible)
    account, active = _layout(root, flexible=flexible, selected=selected)
    anchors = _anchors(root, account, backup, work)
    _require(isinstance(receipt, dict) and receipt.get("anchors") == anchors and
             receipt.get("flexible", False) is flexible and
             receipt.get("inventory") == hashlib.sha256(json.dumps(expected, sort_keys=True).encode()).hexdigest(),
             "trial_identity")
    saved, _, contents, _ = _originals(backup / "Steam", expected, flexible=flexible)
    originals = receipt.get("originals")
    _require(account.name == saved.name and isinstance(originals, dict) and originals.keys() == contents.keys(),
             "account_changed")
    old, new = work / "Original", work / "New"
    held = {p.name for p in old.iterdir()}
    _require(held <= originals.keys(), "unexpected_original")
    # A retry may find some original directories already restored. Never
    # mistake those for newly generated progress, even when names coincide.
    for name, identity in originals.items():
        location = old if name in held else account
        _require(_slot(location / name) == (identity, contents[name]), "original_changed")
    incoming = active - (originals.keys() - held)
    retained = {p.name for p in new.iterdir()}
    _require(all(_SLOT.fullmatch(s) for s in retained) and not incoming.intersection(retained)
             and (not incoming or held == originals.keys()), "new_slot_conflict")
    before = {name: _new_slot(account / name) for name in incoming}
    before.update({name: _new_slot(new / name) for name in retained})
    for name in sorted(incoming):
        _require(_anchors(root, account, backup, work) == anchors and
                 _new_slot(account / name) == before[name], "new_slot_changed")
        _move(account / name, new / name)
    for name in sorted(held):
        _require(_anchors(root, account, backup, work) == anchors and
                 _slot(old / name) == (originals[name], contents[name]), "original_changed")
        _move(old / name, account / name)
    _require(_anchors(root, account, backup, work) == anchors and not any(old.iterdir())
             and _layout(root, flexible=flexible, selected=selected) == (account, set(originals))
             and all(_slot(account / n) == (originals[n], contents[n]) for n in originals)
             and {p.name: _new_slot(p) for p in new.iterdir()} == before, "restore_check")
    return {"slots": len(originals), "new_slots": len(before)}
