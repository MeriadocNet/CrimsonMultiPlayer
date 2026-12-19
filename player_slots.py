"""Write-once recovery copies of a player's exact encrypted 4090 uploads.

The launcher holds the player lock and only supplies a completed outbox after
player_files.pack has checked the isolated profile. No game path, receipt,
network operation or plaintext file is involved in this module.
"""
import os
from pathlib import Path
import uuid

from cryptography.exceptions import InvalidTag

from coop_gameplay import _checked, _create, _directory
import player_files
from player_sync import HEX, LIMIT, Player, digest


_ERRORS = (OSError, ValueError, RuntimeError, InvalidTag)


def _folder(directory: Path, *, create=False) -> Path:
    folder = _directory(directory) / "Slots"
    if create:
        folder.mkdir(exist_ok=True)
    return _directory(folder)


def _validate(player: Player, blob: bytes) -> None:
    if not isinstance(blob, bytes) or not 32 < len(blob) <= LIMIT or not blob.startswith(b"CDP1"):
        raise ValueError
    # Reuse the exact parser for restore. This also rejects a sealed receipt,
    # a partial pair, duplicate slot numbers and invalid sizes or timestamps.
    _, slots = player_files._decode(player.open(blob))
    if os.name == "nt" and any(mtime % 100 for pair in slots.values() for _, mtime, _ in pair):
        # Windows cannot preserve sub-FILETIME timestamps on unpack.
        raise ValueError


def _read(path: Path) -> bytes:
    identity = _checked(path)
    with path.open("rb") as source:
        before = os.fstat(source.fileno())
        if ((before.st_dev, before.st_ino) != identity or before.st_nlink != 1
                or not 32 < before.st_size <= LIMIT):
            raise ValueError
        blob = source.read(before.st_size + 1)
        after = os.fstat(source.fileno())
    if (len(blob) != before.st_size or after.st_size != before.st_size
            or after.st_mtime_ns != before.st_mtime_ns or _checked(path) != identity):
        raise ValueError
    return blob


def _publish(path: Path, blob: bytes) -> None:
    # The private temporary file must be fully flushed before it becomes a
    # candidate. An interrupted publication cannot truncate a prior version.
    tmp = path.with_name(uuid.uuid4().hex + ".tmp")
    stream = _create(tmp)
    try:
        with stream:
            if stream.write(blob) != len(blob):
                raise OSError
            stream.flush()
            os.fsync(stream.fileno())
        _directory(path.parent)
        if _read(tmp) != blob:
            raise ValueError
        try:
            if os.name == "nt":
                tmp.rename(path)  # Windows rename fails if the target exists.
            else:
                os.link(tmp, path)
        except FileExistsError:
            if _read(path) != blob:
                raise ValueError
    finally:
        tmp.unlink(missing_ok=True)


def snapshot(directory: Path, player: Player, blob: bytes) -> str:
    """Archive the authenticated upload before push. Return its server version."""
    try:
        _validate(player, blob)
        version = digest(blob)
        path = _folder(directory, create=True) / (version + ".bin")
        if os.path.lexists(path):
            if _read(path) != blob:
                raise ValueError
        else:
            _publish(path, blob)
        return version
    except _ERRORS:
        raise RuntimeError("Cannot verify or store the local player recovery slot.") from None


def versions(directory: Path) -> tuple[str, ...]:
    """List candidate IDs newest first. Only recover() authenticates a copy."""
    try:
        if not os.path.lexists(_directory(directory) / "Slots"):
            return ()
        candidates = []
        for path in _folder(directory).iterdir():
            if path.suffix == ".bin" and HEX.fullmatch(path.stem):
                _checked(path)
                candidates.append((path.lstat().st_mtime_ns, path.stem))
        return tuple(version for _, version in sorted(candidates, reverse=True))
    except _ERRORS:
        raise RuntimeError("Cannot list the local player recovery slots.") from None


def recover(directory: Path, player: Player, version: str) -> bytes:
    """Return exact ciphertext for retry or player_files.unpack on a fresh profile."""
    try:
        if not isinstance(version, str) or not HEX.fullmatch(version):
            raise ValueError
        blob = _read(_folder(directory) / (version + ".bin"))
        if digest(blob) != version:
            raise ValueError
        _validate(player, blob)
        return blob
    except _ERRORS:
        raise RuntimeError("Cannot verify the local player recovery slot.") from None
