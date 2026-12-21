"""Launch the licensed Steam game with an isolated, per-player co-op save."""
import argparse
import json
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
import time
import uuid

import coop_gameplay
import host_log
import isolation
import player_files
import player_slots
from player_sync import Player, Remote, Refused, digest, resolve_server, HEX, LIMIT


def _write(path, data):
    tmp = path.with_name(uuid.uuid4().hex + ".tmp")
    with coop_gameplay._create(tmp) as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(tmp,path)


def _load(path, limit):
    coop_gameplay._checked(path)
    if path.stat().st_size > limit:
        raise ValueError("Invalid pending save")
    return path.read_bytes()


class Progress:
    """An unacknowledged local version must survive crashes and a lost commit response."""
    PENDING = "pending.bin"
    OUTBOX = "upload.bin"

    def __init__(self, directory, remote):
        self.remote = remote
        self.player = remote.player
        self.pending = directory / self.PENDING
        self.outbox = directory / self.OUTBOX
        self.previous = directory / "last-profile.bin"

    @classmethod
    def archive_pending(cls, directory):
        """Caller holds both locks. Retire the queue, leaving all game saves in place."""
        pending, outbox = directory / cls.PENDING, directory / cls.OUTBOX
        if not os.path.lexists(pending):
            raise Refused("missing")
        try:
            coop_gameplay._directory(directory)
            coop_gameplay._checked(pending)
            queued = os.path.lexists(outbox)
            if queued:
                coop_gameplay._checked(outbox)
            base = directory / "Discarded"
            base.mkdir(exist_ok=True)
            coop_gameplay._directory(base)
            archive = base / (time.strftime("%Y%m%d-%H%M%S-") + uuid.uuid4().hex[:12])
            archive.mkdir()
            coop_gameplay._directory(archive)
            # Same-volume renames preserve the original files and ACLs. The
            # pending receipt is the join gate, so move it last, never first.
            if queued:
                outbox.rename(archive / cls.OUTBOX)
            try:
                pending.rename(archive / cls.PENDING)
            except OSError:
                if queued:
                    (archive / cls.OUTBOX).rename(outbox)
                raise
        except (OSError, RuntimeError, ValueError):
            raise Refused("archive") from None

    def begin(self, *, solo=False, desktop_account=None):
        if os.path.lexists(self.pending):
            raise Refused("pending")
        version, code, blob = self.remote.exchange("pull")
        if not code and not solo:
            raise Refused("full" if getattr(self.remote, "full", False) is True else "offline")
        original = self.player.open(blob) if blob else None
        starter = getattr(self.remote, "starter", None) if desktop_account else None
        accepted = getattr(self.remote, "required_starter", None) if desktop_account else None
        if accepted and original is None and (not starter or digest(starter) != accepted):
            raise Refused("starter")
        if starter is not None:
            if original is not None or version is not None or not desktop_account:
                raise Refused("starter")
            try:
                original = player_files.starter_payload(starter, desktop_account)
            except ValueError:
                raise Refused("starter") from None
        if desktop_account and original is not None and player_files._decode(original)[0] != desktop_account:
            raise Refused("account")
        env = None
        # A physical swap always needs its own one-use permit and backup.
        if not desktop_account and os.path.lexists(self.previous):
            profile, _, _ = self._receipt(self.previous)
            if profile.is_dir():
                env = player_files.reopen_profile(profile,original)
        if env is None:
            profile, env = player_files.new_profile()
            if original is not None:
                player_files.unpack(profile,original)
                if player_files.pack(profile) != original:
                    raise Refused("damaged")
        else:
            host_log.info("Reusing this player's isolated graphics cache after checking server progress.")
        record = dict(run=profile.parent.name,expected=version,initial=digest(original) if original else None)
        _write(self.pending,self.player.seal(b"RUN1"+json.dumps(record).encode()))
        return env, code, original is not None

    def _receipt(self, path):
        if not os.path.lexists(path):
            raise Refused("missing")
        body = self.player.open(_load(path,4096))
        if body[:4] != b"RUN1":
            raise ValueError("Invalid receipt")
        record = json.loads(body[4:])
        run, expected, initial = record["run"],record["expected"],record["initial"]
        if not re.fullmatch("[a-f0-9]{16}",run) or any(
                value is not None and not HEX.fullmatch(value) for value in (expected,initial)):
            raise ValueError("Invalid receipt")
        profile = isolation.DATA / "Players" / run / "Profile"
        return profile, expected, initial

    def _remember_profile(self):
        if os.path.lexists(self.previous):
            coop_gameplay._checked(self.previous)
        os.replace(self.pending,self.previous)

    def release_empty_start(self):
        """Only called under the player lock, after checking that the game is closed."""
        if not os.path.lexists(self.pending) or os.path.lexists(self.outbox):
            return
        profile, expected, initial = self._receipt(self.pending)
        if expected is None and initial is None and player_files.empty_save(profile):
            # Steam may have stopped at online verification before the first save.
            # Never remove the profile, a partial slot or a pending upload.
            self._remember_profile()
            host_log.info("Previous launch ended before the first save. No player progress to upload.")

    def finish(self):
        profile, expected, initial = self._receipt(self.pending)
        data = player_files.pack(profile)
        if not data and initial:
            raise Refused("damaged")
        if data and (digest(data) != initial or expected is None):
            # If the last receipt was lost, retry the identical ciphertext.
            blob = None
            if os.path.lexists(self.outbox):
                prior = _load(self.outbox,LIMIT)
                if self.player.open(prior) == data:
                    blob = prior
            if blob is None:
                blob = self.player.seal(data)
                _write(self.outbox,blob)
            player_slots.snapshot(self.pending.parent, self.player, blob)
            host_log.info("Saved a separate encrypted recovery slot for this checkpoint.")
            saved,_,_ = self.remote.exchange("push",expected,blob)
            if saved != digest(blob):
                raise Refused("damaged")
            host_log.info("Player checkpoint confirmed by the server.")
        else:
            host_log.info("No new complete save. Server progress unchanged.")
        self._remember_profile()
        if os.path.lexists(self.outbox):
            coop_gameplay._checked(self.outbox)
            self.outbox.unlink()
        return bool(data)


def identity_dir(pin, name, *, create=True):
    # A different pin, a different player name, or another Windows profile
    # creates a different local identity. No secret is derived from the name.
    base = Path(os.environ["LOCALAPPDATA"])
    coop_gameplay._directory(base)
    for child in ("CrimsonCoop","Players",digest((pin + "/" + name.casefold()).encode())):
        base /= child
        if create:
            base.mkdir(exist_ok=True)
        elif not os.path.lexists(base):
            raise Refused("missing")
        coop_gameplay._directory(base)
    return base


def check_client(folder, *, require_steam=True):
    # A Sandboxie host may already be running from the project installation.
    # Only the selected Steam installation must be idle for staging and packing.
    from winhost import entries
    if folder == isolation.EXE.parent or folder == isolation.MOD_EXE.parent:
        raise Refused("folder")
    if coop_gameplay._game_running(folder):
        raise Refused("running")
    if require_steam and not any(p.exe.casefold() == "steam.exe" for p in entries(False)):
        raise Refused("steam")


def load_stage(local, started):
    """Read only numeric loading markers from this run. Never forward raw log data."""
    try:
        directory = coop_gameplay._directory(local/"Pearl Abyss/log")
        latest = max(directory.glob("Launcher_*.log"), key=lambda p: p.lstat().st_mtime_ns)
        coop_gameplay._checked(latest)
        if latest.lstat().st_mtime_ns < started:
            return -1
        with latest.open("rb") as stream:
            block = stream.read(512 * 1024)
        return max((int(n) for n in re.findall(rb"\(([0-9]|1[0-2])/12\)",block)),default=-1)
    except (OSError,ValueError,RuntimeError):
        return -1


def wait_for_game(game, local, started):
    last = -1
    seconds = 0
    while True:
        try:
            return game.wait(timeout=4)
        except subprocess.TimeoutExpired:
            seconds += 4
            stage = load_stage(local,started)
            if stage > last:
                host_log.info(f"Game data loading: {stage}/12.")
                last = stage
            if last == 12:
                host_log.info("Data loaded. First-time graphics setup may still take several minutes. "
                              "Allow the window to recover and finish any setup prompts before pressing F8 at the main menu.")
                return game.wait()
            if seconds % 40 == 0:
                host_log.info(f"Game still running after {seconds}s. Allow graphics initialization to finish. "
                              "Check for an official Steam prompt before retrying.")
            if seconds >= 300:
                return game.wait()


def play(args):
    import msvcrt
    if not re.fullmatch(r"[\w-]{1,20}",args.name):
        raise Refused("name")
    if not args.retry and not args.cloud_off:
        raise Refused("cloud")
    folder = coop_gameplay._directory(Path(args.game) / "bin64")
    check_client(folder,require_steam=not args.retry)
    endpoint, cert = resolve_server(args.server)
    directory = identity_dir(cert,args.name)
    marker = directory / "owner.lock"
    if os.path.lexists(marker):
        coop_gameplay._checked(marker)
    with marker.open("a+b") as lock:
        msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
        client = Remote(endpoint,args.name,(cert,None),Player(directory,cert))
        progress = Progress(directory,client)
        check_client(folder,require_steam=not args.retry)
        if args.retry:
            progress.finish()
            return 0
        exe = folder / "CrimsonDesert.exe"
        isolation.verify_build(exe)
        kit = isolation.ROOT / "coop/GuestKit"
        progress.release_empty_start()
        host_log.info("Checking the server for this player's latest save.")
        env, room, resume = progress.begin(solo=args.solo)
        env.pop("CRIMSON_WORLD_RUN",None)
        env.pop("CRIMSON_MESH",None)
        env.pop("CRIMSON_JOIN_MODE",None)
        if not args.solo and getattr(client, "mesh", None) == 3:
            env["CRIMSON_MESH"] = "3"
            host_log.info("Dedicated room. Waiting for the hidden host and up to seven other players.")
        env.update(CRIMSON_PLAYER_NAME=args.name,CRIMSON_PLAYER_ADDRESS=args.server,
                   CRIMSON_PLAYER_ENDPOINT=endpoint, CRIMSON_SERVER_PIN=cert,
                   CRIMSON_WORLD_ROLE="solo" if args.solo else "guest")
        if args.solo:
            host_log.info("Choose Continue for the downloaded player save." if resume else
                          "This player has no server save. Choose New Game in the isolated profile.")
        else:
            env["CRIMSON_JOIN_MODE"] = "continue" if resume else "new"
            host_log.info("At the title press F8 and connect to the lobby. World entry is automatic. " +
                          ("The server save is ready to continue." if resume else
                           "A new game will be requested in an empty isolated profile."))
        exited = False
        try:
            if args.solo:
                from contextlib import nullcontext
                if any(os.path.lexists(folder/f) for f in ("cdmp.ini","cdmp.asi","cdmp.user.ini")):
                    raise Refused("staged")
                host_log.info("Solo save test. After the main menu appears press F8 to open the lobby panel.")
                staging = nullcontext(coop_gameplay.Lease())
            else:
                staging = coop_gameplay.stage(folder,kit,host=False,endpoint=endpoint,room=room,nickname=args.name)
            with staging as lease:
                check_client(folder)
                # The title uses Steam's normal ownership check and activation.
                started = time.time_ns()
                game = subprocess.Popen([str(exe),"PlatformServiceType=Steam"],env=env,
                    cwd=folder,stdin=subprocess.DEVNULL)
                lease.watch(game)
                prior = signal.signal(signal.SIGINT,signal.SIG_IGN)
                try:
                    code = wait_for_game(game,Path(env["LOCALAPPDATA"]),started)
                    exited = True
                finally:
                    signal.signal(signal.SIGINT,prior)
                if code:
                    host_log.warning(f"Game process exit code: 0x{code & 0xffffffff:08X}. "
                                     "If Steam requested online verification, reconnect the desktop client first.")
                    raise Refused("crash")
        except BaseException:
            if not exited and "game" not in locals():
                # No game was started. No progress can have been created here.
                progress.pending.unlink(missing_ok=True)
            raise
        time.sleep(1)
        check_client(folder,require_steam=False)
        if not progress.finish():
            host_log.warning("No player slot was created. Verify Steam launch routing and finish the first save.")
            return 3
        return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server",default="crimson.meriadoc.net:31337")
    parser.add_argument("--name",required=True)
    parser.add_argument("--game",type=Path,required=True)
    parser.add_argument("--cloud-off",action="store_true",help="I disabled Steam Cloud for this game.")
    parser.add_argument("--retry",action="store_true",help="Retry the last pending save without starting a game.")
    parser.add_argument("--solo",action="store_true",help="Test lobby and persistent saves without another game instance.")
    try:
        return play(parser.parse_args())
    except Refused as error:
        host_log.error({
            "cloud":"Confirm that Steam Cloud is disabled for this game before starting.",
            "running":"Close the Steam game client before staging or syncing its saves.",
            "folder":"Select the Steam installation, not the server game directory.",
            "steam":"Sign in with a licensed Steam desktop account first.",
            "staged":"Existing CDMP files detected. No solo session was started.",
            "name":"Use 1 to 20 letters, digits, underscores or hyphens.",
            "pending":"A session is still pending. Close the game and retry the upload first.",
            "missing":"No pending session for this server and player.",
            "offline":"The server has no available world. Check host loading, pause and storage-only mode.",
            "full":"The server is full. Wait for a free slot before launching the game.",
            "dns":"Cannot resolve the server hostname. Check the DNS record or use its IPv4 address.",
            "damaged":"The isolated player save failed verification. No server data was overwritten.",
            "crash":"Game exited abnormally. Check local progress before retrying the upload.",
            "auth":"Server refused open access or the player signature. Check the server version and OpenJoin.",
            "pin":"Server certificate changed or expired. Check the address and certificate with the administrator.",
            "version":"Incompatible server protocol.", "disabled":"Start the server with --players.",
            "conflict":"A newer server save exists. The local copy is retained. No overwrite.",
            "busy":"Player storage is busy. Try again after the current transfer finishes."
        }.get(str(error),"Server refused the transfer."))
        if str(error) == "full":
            return 4
        if str(error) == "pin":
            return 5
        if str(error) == "auth":
            return 6
        if str(error) == "dns":
            return 7
    except Exception as error:
        host_log.error(f"Player launch or transfer failed ({type(error).__name__}). "
                       "Check Steam, game version, network and staged files. Pending progress is retained.")
    return 1


if __name__ == "__main__":
    sys.exit(main())
