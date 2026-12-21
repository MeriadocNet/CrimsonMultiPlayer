"""Scoped 4090 Steam save handoff. The caller gates startup and confirms Cloud is off."""
from contextlib import ExitStack
import ctypes
import json
from ctypes import wintypes
import os
from pathlib import Path
import re
import time

import isolation
import player_files
from tools import blank_slots4090 as slots


def _require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def _local():
    path = Path(os.environ["LOCALAPPDATA"])
    slots._directory(path)
    _require(path.resolve(strict=True) == path and "serverdata" not in (p.lower() for p in path.parts),
             "unexpected_local_profile")
    return path


def _desktop():
    return _local() / "Pearl Abyss/CD/save"


def _active_user():
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam\ActiveProcess") as key:
            value, kind = winreg.QueryValueEx(key, "ActiveUser")
            if kind == winreg.REG_DWORD and value:
                return str(value)
    except (OSError, ImportError):
        pass
    return None


def desktop_account() -> str:
    """Resolve multiple local directories only by exact Steam account ID."""
    root = _desktop()
    if not os.path.lexists(root):
        raise RuntimeError("desktop_missing")
    slots._directory(root)
    accounts = [p for p in root.iterdir() if re.fullmatch("[0-9]+", p.name)]
    _require(bool(accounts), "desktop_missing")
    if len(accounts) > 1:
        active = _active_user()
        accounts = [p for p in accounts if p.name == active]
    _require(len(accounts) == 1 and len(accounts[0].name) <= 20, "desktop_account")
    slots._directory(accounts[0])
    return accounts[0].name


def _games():
    import winhost
    return {p.pid for p in winhost.entries(False) if p.exe.casefold() == "crimsondesert.exe"}


def _before_launcher(local, pid, started_ns):
    """A current Launcher log means the startup gate has already been passed."""
    folder = local / "Pearl Abyss/log"
    slots._directory(folder.parent)
    if not os.path.lexists(folder):
        return
    slots._directory(folder)
    for entry in folder.iterdir():
        name = entry.name.lower()
        if not (name.startswith("launcher_") and name.endswith(f"_{pid}.log")):
            continue
        info = slots._stat(entry)
        stamp = time.strptime(name, f"launcher_%Y_%m_%d_%H_%M_%S_{pid}.log")
        recent = max(info.st_mtime_ns, info.st_birthtime_ns, int(time.mktime(stamp)) * 10**9)
        _require(recent < started_ns - 2 * 10**9, "game_already_loading")


class _Game:
    """Bind one existing game for queries and exit notification only."""
    def __init__(self, pid):
        import winhost
        self.api = winhost
        _require(type(pid) is int and 0 < pid < 2**32 and _games() == {pid}, "ambiguous_game")
        self.pid = pid
        open_process = winhost.bind(winhost.k, "OpenProcess", wintypes.HANDLE,
                                    wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
        self.handle = open_process(0x100000 | 0x1000, False, pid)  # SYNCHRONIZE | QUERY_LIMITED_INFORMATION
        _require(self.handle, "game_unavailable")
        try:
            times = winhost.bind(winhost.k, "GetProcessTimes", wintypes.BOOL, wintypes.HANDLE,
                                 *([ctypes.POINTER(wintypes.FILETIME)] * 4))
            stamps = [wintypes.FILETIME() for _ in range(4)]
            _require(times(self.handle, *(ctypes.byref(t) for t in stamps)), "game_time")
            birth = stamps[0]
            self.started_ns = ((birth.dwHighDateTime << 32) + birth.dwLowDateTime - 116444736000000000) * 100
            self.check()
        except BaseException:
            self.close()
            raise

    def check(self):
        path = ctypes.create_unicode_buffer(32768)
        size = wintypes.DWORD(len(path))
        _require(self.api.process_id(self.handle) == self.pid and _games() == {self.pid} and
                 self.api.process_image(self.handle, 0, path, ctypes.byref(size)), "game_identity")
        exe = Path(path.value)
        _require(exe.is_absolute() and exe.name.lower() == "crimsondesert.exe" and
                 exe.parent.name.lower() == "bin64" and exe.parent.parent.name.lower() == "crimson desert"
                 and self.api.wait_for(self.handle, 0) == 258, "game_identity")

    def wait(self):
        _require(self.api.wait_for(self.handle, 0xffffffff) == 0, "game_exit_unconfirmed")
        _require(not (_games() - {self.pid}), "another_game_started")

    def close(self):
        self.api.handle_close(self.handle)


def _slot_set(folder, *, profile=False, desktop=False):
    """Require one complete, bounded save pair per slot, with unambiguous indices."""
    identity = slots._directory(folder)
    names = {p.name for p in folder.iterdir()}
    if desktop:
        names = slots._desktop_entries(folder, names)
    if profile and slots._AUTO in names:
        slots._stat(folder / slots._AUTO)
        names.remove(slots._AUTO)
    _require(len(names) <= 128 and all(slots._SLOT.fullmatch(n) for n in names)
             and len({int(n[4:]) for n in names}) == len(names), "invalid_slot_set")
    result = {}
    size = player_files._HEADER.size + 20
    for name in sorted(names):
        record = slots._slot(folder / name)
        size += 1 + len(name)
        for _, length, ticks in record[1].values():
            _require(length <= player_files.MAX_FILE and 0 <= (ticks-slots._EPOCH)*100 < 2**63,
                     "invalid_slot_file")
            size += player_files._FILE.size + length
        _require(size <= player_files.MAX_PAYLOAD, "player_save_too_large")
        result[name] = record
    return identity, result


def _profile(profile, account):
    save = player_files.validate_profile(profile) / player_files._SAVE
    extra = {p.name for p in save.iterdir()} - slots._PREFS
    _require(not extra or extra == {account}, "different_player_account")
    for name in slots._PREFS:
        if os.path.lexists(save / name):
            slots._stat(save / name)
    state = _slot_set(save / account, profile=True) if extra else (None, {})
    return save, slots._directory(save), state


def _copy_pairs(source, target, records):
    target.mkdir()
    slots._directory(target)
    for name, (identity, values) in records.items():
        _require(slots._slot(source / name) == (identity, values), "source_changed")
        dest = target / name
        dest.mkdir()
        for leaf, expected in values.items():
            slots._copy(source / name / leaf, dest / leaf, expected)
        _require(slots._slot(dest)[1] == values, "copy_failed")
    return _slot_set(target)


class Swap:
    """One fresh isolated profile per attempt. Never launch or close the game."""
    def __init__(self, profile: Path, pid: int, *, on_wait_failure=None, expected_account=None):
        self.expected_account = expected_account
        self.profile, self.pid = profile, pid
        self.on_wait_failure = on_wait_failure
        self.active = self.restored = False
        self._attempted = self._prepared = False
        self._marker_id = None
        self._handles = ExitStack()

    def _lock(self):
        import msvcrt
        base = self.local / "CrimsonCoop"
        base.mkdir(exist_ok=True)
        slots._directory(base)
        path = base / "steam-slots.lock"
        if os.path.lexists(path):
            slots._stat(path)
        lock = self._handles.enter_context(path.open("a+b"))
        _require(os.path.samestat(slots._stat(path), os.fstat(lock.fileno())), "lock_changed")
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        self.marker = base / "steam-slots.pending.json"
        _require(not os.path.lexists(self.marker), "restore_pending")

    def _gate(self):
        self.game.check()
        _before_launcher(self.local, self.pid, self.game.started_ns)
        _require(slots._directory(self.run) == self._run_id and
                 slots._directory(self.desktop / self.account) == self._account_id, "account_changed")

    def _clear(self):
        slots._directory(self.marker.parent)
        _require(slots._id(slots._stat(self.marker)) == self._marker_id and
                 slots._read(self.marker, document=True) == self._receipt, "restore_marker_changed")
        self.marker.unlink()

    def _prepare(self):
        self.desktop = _desktop()
        self.account = desktop_account()
        _require(self.expected_account in (None, self.account), "desktop_account")
        self._account_id = slots._directory(self.desktop / self.account)
        self.original = _profile(self.profile, self.account)
        self.save, _, (_, records) = self.original
        slots._separate(self.save, self.desktop)
        parent = isolation.ROOT / "SteamSlots"
        slots._directory(isolation.ROOT)
        parent.mkdir(exist_ok=True)
        slots._directory(parent)
        self.run = parent / self.profile.parent.name
        self.run.mkdir()
        self._run_id = slots._directory(self.run)
        self.backup, self.work = self.run / "Backup", self.run / "Slots"
        self.work.mkdir()
        self.ready = self.run / f"ready-{self.pid}.flag"
        self.activated = self.run / f"active-{self.pid}.flag"
        self._gate()
        incoming = self.run / "Incoming"
        _, copied = _copy_pairs(self.save / self.account, incoming, records)
        slots.snapshot(self.desktop, self.backup, flexible=True, selected=self.account)
        _require(_profile(self.profile, self.account) == self.original, "profile_changed")
        self._gate()
        self._receipt = dict(run=self.run.name, pid=self.pid)
        slots._record(self.marker, self._receipt)
        self._marker_id = slots._id(slots._stat(self.marker))
        self._attempted = True
        slots.prepare(self.desktop, self.backup, self.work, flexible=True, selected=self.account)
        self._prepared = True
        self._gate()
        target = self.desktop / self.account
        for name in copied:
            slots._move(incoming / name, target / name)
        _require(_slot_set(target, desktop=True) == (self._account_id, copied), "handoff_changed")
        pending = self.run / "preparing.flag"
        with pending.open("xb") as stream:
            stream.write(b"ready")
            stream.flush()
            os.fsync(stream.fileno())
        self._flag = slots._read(pending)
        _require(not os.path.lexists(self.activated), "unexpected_activation")
        self._gate()
        pending.rename(self.ready)

    def __enter__(self):
        _require(not hasattr(self, "game"), "already_used")
        try:
            self.game = _Game(self.pid)
            self._handles.callback(self.game.close)
            self.local = _local()
            self._lock()
            self._prepare()
            return self
        except BaseException:
            try:
                if self._attempted:
                    if self._prepared or os.path.lexists(self.work / "slots.json"):
                        try:
                            if self.on_wait_failure:
                                self.on_wait_failure()
                        finally:
                            self._restore()
                    else:
                        # No receipt is not proof that no slot was moved.
                        # Release only if the entire original tree is still present.
                        expected = slots._inventory(self.backup, flexible=True)
                        _require(slots._directory(self.desktop / self.account) == self._account_id,
                                 "restore_identity")
                        slots._originals(self.desktop, expected, flexible=True, selected=self.account)
                        self._clear()
            finally:
                self._handles.close()
            raise

    def _restore(self):
        self.game.wait()
        _require(slots._directory(self.run) == self._run_id and
                 slots._directory(self.desktop / self.account) == self._account_id, "restore_identity")
        slots.restore(self.desktop, self.backup, self.work, flexible=True, selected=self.account)
        self.restored = True
        self._clear()

    def _exit_receipt(self, records):
        # Content differs from login. A regular checkpoint can also cause this.
        before = self.original[2][1]
        changed = [name for name, (_, values) in records.items()
                   if name not in before or
                   values["save.save"][0] != before[name][1]["save.save"][0]]
        try:
            with (self.run / "exit-save.json").open("x", encoding="ascii") as out:
                json.dump({"changed_since_login": changed}, out)
        except OSError:
            pass  # Optional diagnostics must never interrupt progress upload.

    def _sync(self):
        new = self.work / "New"
        state = _slot_set(new)
        _require(_profile(self.profile, self.account) == self.original, "profile_changed")
        if not state[1]:
            _require(not self.original[2][1], "missing_progress")
            self._exit_receipt({})
            return
        staged = self.run / "Returned"
        copied = _copy_pairs(new, staged, state[1])
        _require(_slot_set(new) == state and _profile(self.profile, self.account) == self.original,
                 "progress_changed")
        destination = self.save / self.account
        previous = self.run / "ProfileOriginal"
        had_account = self.original[2][0] is not None
        if had_account:
            slots._move(destination, previous)
        try:
            slots._move(staged, destination)
            _require(_profile(self.profile, self.account)[2] == copied and
                     player_files.pack(self.profile) is not None, "profile_verification")
        except BaseException:
            if os.path.lexists(destination) and _slot_set(destination) == copied:
                slots._move(destination, staged)
            if had_account and not os.path.lexists(destination):
                slots._move(previous, destination)
            raise
        self._exit_receipt(copied[1])

    def __exit__(self, *_):
        try:
            self._restore()
            if os.path.lexists(self.activated):
                _require(not os.path.lexists(self.ready) and slots._read(self.activated) == self._flag,
                         "invalid_activation")
                self.active = True
                self._sync()
        finally:
            self._handles.close()
