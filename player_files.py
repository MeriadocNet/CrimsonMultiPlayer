"""Local, disposable player profiles and exact save-pair transfers for Windows.

Private profiles include the numeric directory name and require authenticated
encryption. The optional public starter contains only the two raw files.
Only call pack after the game has fully exited.
"""
import hashlib
import io
import os
from pathlib import Path
import re
import stat
import struct
import subprocess
import sys
import tempfile
import time
import uuid

if __name__ == "__main__":
    # The shell check runs with -I, so only add this script's own directory.
    sys.path.insert(0, str(Path(__file__).resolve().parent))

import isolation


MAX_PAYLOAD = 64 * 1024**2 - 128
MAX_FILE = 16 * 1024**2
_MAX_SLOTS = 1024
_SAVE = Path("AppData/Local/Pearl Abyss/CD/save")
_FILES = ("save.save", "lobby.save")
_ACCOUNT = re.compile(rb"[0-9]{1,20}")
_SLOT = re.compile(rb"slot([0-9]{1,10})", re.I)
_RUN = re.compile(r"[0-9a-f]{16}")
_SHELL_CHECK = Path(__file__).resolve()

# Header, numeric account, then slots in lexical order. Each slot has a
# length-prefixed name and exactly two (mtime_ns, size, data) records in
# _FILES order. There is no free-form path, compression or file type field.
_MAGIC = b"CDSV\x01"
_HEADER = struct.Struct("<5sBH")
_FILE = struct.Struct("<qI")
_STARTER = struct.Struct("<5sII")
_CHECKSUM = 32
MIN_STARTER = _STARTER.size + 2 + _CHECKSUM
MAX_STARTER = _STARTER.size + 2 * MAX_FILE + _CHECKSUM


def starter_files(starter: bytes) -> tuple[memoryview, memoryview]:
    """Validate the entire public CDST1 pair before exposing either file."""
    if type(starter) is not bytes or not MIN_STARTER <= len(starter) <= MAX_STARTER:
        raise ValueError("Invalid starter length")
    magic, save_size, lobby_size = _STARTER.unpack_from(starter)
    body = memoryview(starter)[:-_CHECKSUM]
    if (magic != b"CDST1" or not 1 <= save_size <= MAX_FILE or not 1 <= lobby_size <= MAX_FILE
            or _STARTER.size + save_size + lobby_size != len(body)
            or hashlib.sha256(body).digest() != starter[-_CHECKSUM:]):
        raise ValueError("Invalid starter pair")
    middle = _STARTER.size + save_size
    return body[_STARTER.size:middle], body[middle:]


def starter_payload(starter: bytes, account: str) -> bytes:
    """Bind a verified template to the local account in a single fresh slot."""
    if type(account) is not str or not re.fullmatch(r"[0-9]{1,20}", account):
        raise ValueError("Invalid starter account")
    save, lobby = starter_files(starter)
    mtime = time.time_ns() // 100 * 100  # FILETIME precision for exact round-trips
    slot = b"slot102"
    return b"".join((_HEADER.pack(_MAGIC, len(account), 1), account.encode("ascii"),
                     bytes([len(slot)]), slot, _FILE.pack(mtime, len(save)), save,
                     _FILE.pack(mtime, len(lobby)), lobby))


def _directory(path):
    isolation.check_entry(path)
    if not path.is_dir() or path.resolve(strict=True) != path:
        raise RuntimeError("Unexpected directory")


def _players():
    root = isolation.ROOT
    if not root.is_absolute() or isolation.DATA != root / "ServerData":
        raise RuntimeError("Unexpected project layout")
    _directory(root)
    return isolation.DATA / "Players"


def validate_profile(profile: Path) -> Path:
    """Accept only existing, link-free player save trees under this project."""
    try:
        players = _players()
        if (not isinstance(profile, Path) or profile.parent.parent != players
                or profile.name != "Profile" or not _RUN.fullmatch(profile.parent.name)):
            raise ValueError
        save = profile / _SAVE
        if len(str(save).encode("utf-8")) > 155:
            raise ValueError
        current = isolation.ROOT
        for part in save.relative_to(current).parts:
            current /= part
            _directory(current)
        isolation.safe_tree(save)
        return profile
    except (ValueError, OSError, RuntimeError):
        raise RuntimeError("Invalid player profile or unsafe save path.") from None


def empty_save(profile: Path) -> bool:
    """Only known 4090 first-run preferences can exist before the first slot."""
    save = validate_profile(profile) / _SAVE
    preferences = {"user_engine_option_save.xml","initialize_input.save"}
    files = set()
    accounts = []
    for entry in save.iterdir():
        if entry.is_file() and entry.name in preferences:
            files.add(entry.name)
        elif entry.is_dir() and re.fullmatch(r"[0-9]{1,20}",entry.name):
            accounts.append(entry)
        else:
            return False
    # Build 4090 also creates the empty account directory before the title.
    # A slot directory, even an empty one, still blocks the automatic retry.
    return not accounts or (files == preferences and len(accounts) == 1 and not any(accounts[0].iterdir()))


def checked_environment(profile: Path) -> dict:
    """Check shell routing again before every launch, even for a warm profile."""
    env = isolation.profile_environment(profile)
    validate_profile(profile)
    subprocess.run([sys.executable, "-I", "-B", str(_SHELL_CHECK), "--verify-shell", profile.parent.name],
                   cwd=isolation.ROOT, env=env, timeout=15, check=True, stdin=subprocess.DEVNULL,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return env


def reopen_profile(profile: Path, original: bytes | None) -> dict | None:
    """Retain this identity's local caches only when server and local slots agree."""
    validate_profile(profile)
    if original is None and not empty_save(profile):
        return None
    if pack(profile) != original:
        return None
    env = checked_environment(profile)
    if pack(profile) != original or (original is None and not empty_save(profile)):
        raise RuntimeError("Player profile changed during the shell check.")
    return env


def new_profile() -> tuple[Path, dict]:
    """Reserve one fresh run directory. Existing runs are never reused."""
    try:
        players = _players()
        isolation.ensure_directory(players)
        run = uuid.uuid4().hex[:16]
        profile = players / run / "Profile"
        profile.parent.mkdir()
        env = checked_environment(profile)
        if any((validate_profile(profile) / _SAVE).iterdir()):
            raise RuntimeError("Player profile was not empty")
        return profile, env
    except (OSError, RuntimeError, ValueError, subprocess.SubprocessError):
        raise RuntimeError("Cannot create an empty isolated player profile or verify shell paths.") from None


def _stamp(info):
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or not 0 < info.st_size <= MAX_FILE
            or not 0 <= info.st_mtime_ns < 2**63):
        raise ValueError
    return info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns


def _inventory(save):
    accounts = [p for p in save.iterdir() if re.fullmatch(r"[0-9]+", p.name)]
    if not accounts:
        return None
    if len(accounts) != 1 or not _ACCOUNT.fullmatch(accounts[0].name.encode("ascii")):
        raise ValueError
    account, = accounts
    _directory(account)
    slots = {}
    indices = set()
    for slot in account.iterdir():
        if not re.fullmatch(r"slot[0-9]+", slot.name, re.ASCII | re.I):
            continue
        name = slot.name.encode("ascii")
        match = _SLOT.fullmatch(name)
        if not match or int(match[1]) in indices or len(slots) >= _MAX_SLOTS:
            raise ValueError
        _directory(slot)
        indices.add(int(match[1]))
        entries = []
        for file in _FILES:
            path = slot / file
            isolation.check_entry(path)
            entries.append(_stamp(path.lstat()))
        slots[name] = entries
    return (account, slots) if slots else None


def pack(profile: Path) -> bytes | None:
    """Read stable complete slots only. Never include settings or unrelated files."""
    try:
        save = validate_profile(profile) / _SAVE
        inventory = _inventory(save)
        if inventory is None:
            return None
        account, slots = inventory
        output = io.BytesIO()
        name = account.name.encode("ascii")
        output.write(_HEADER.pack(_MAGIC, len(name), len(slots)))
        output.write(name)
        for slot, entries in sorted(slots.items()):
            output.write(bytes([len(slot)]) + slot)
            for file, before in zip(_FILES, entries):
                _, _, size, mtime = before
                if output.tell() + _FILE.size + size > MAX_PAYLOAD:
                    raise ValueError
                path = account / slot.decode("ascii") / file
                isolation.check_entry(path)
                with path.open("rb") as source:
                    if _stamp(os.fstat(source.fileno())) != before:
                        raise ValueError
                    data = source.read(size + 1)
                    if len(data) != size or _stamp(os.fstat(source.fileno())) != before:
                        raise ValueError
                output.write(_FILE.pack(mtime, size))
                output.write(data)
        if _inventory(validate_profile(profile) / _SAVE) != inventory:
            raise ValueError
        return output.getvalue()
    except (OSError, RuntimeError, ValueError):
        # Do not include account names, slot names or local paths in diagnostics.
        raise RuntimeError("Cannot package player progress. Check completeness, size and stability.") from None


def _decode(payload):
    if not isinstance(payload, bytes) or len(payload) > MAX_PAYLOAD:
        raise ValueError
    view = memoryview(payload)
    cursor = 0

    def take(length):
        nonlocal cursor
        end = cursor + length
        if end > len(view):
            raise ValueError
        chunk = view[cursor:end]
        cursor = end
        return chunk

    magic, width, count = _HEADER.unpack(take(_HEADER.size))
    account = bytes(take(width))
    if magic != _MAGIC or not _ACCOUNT.fullmatch(account) or not 1 <= count <= _MAX_SLOTS:
        raise ValueError
    slots = {}
    indices = set()
    previous = b""
    for _ in range(count):
        name = bytes(take(take(1)[0]))
        match = _SLOT.fullmatch(name)
        if not match or name <= previous or int(match[1]) in indices:
            raise ValueError
        previous = name
        indices.add(int(match[1]))
        entries = []
        for file in _FILES:
            mtime, size = _FILE.unpack(take(_FILE.size))
            if mtime < 0 or not 0 < size <= MAX_FILE:
                raise ValueError
            entries.append((file, mtime, take(size)))
        slots[name.decode("ascii")] = entries
    if cursor != len(view):
        raise ValueError
    return account.decode("ascii"), slots


def unpack(profile: Path, payload: bytes) -> None:
    """Validate the entire input first, then publish the account in one rename."""
    try:
        save = validate_profile(profile) / _SAVE
        if any(save.iterdir()):
            raise ValueError
        account, slots = _decode(payload)
        with tempfile.TemporaryDirectory(prefix=".pending-", dir=save) as tmp:
            stage = Path(tmp)
            root = stage / account
            root.mkdir()
            for name, entries in slots.items():
                slot = root / name
                slot.mkdir()
                for file, mtime, data in entries:
                    path = slot / file
                    with path.open("xb") as stream:
                        if stream.write(data) != len(data):
                            raise ValueError
                    isolation.check_entry(path)
                    os.utime(path, ns=(mtime, mtime))
                    if _stamp(path.lstat())[2:] != (len(data), mtime):
                        raise ValueError
            validate_profile(profile)
            if list(save.iterdir()) != [stage]:
                raise ValueError
            # Windows rename refuses an existing destination.
            root.rename(save / account)
    except (OSError, RuntimeError, ValueError, OverflowError):
        raise RuntimeError("Cannot restore player progress. Check payload, storage and empty profile.") from None


if __name__ == "__main__":
    if len(sys.argv) != 3 or sys.argv[1] != "--verify-shell" or not _RUN.fullmatch(sys.argv[2]):
        sys.exit(2)
    isolation.verify_shell(validate_profile(_players() / sys.argv[2] / "Profile"))
