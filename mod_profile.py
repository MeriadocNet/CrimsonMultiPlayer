"""Private stdio worker of the Steam MOD. It never starts or closes a game."""
from contextlib import contextmanager, nullcontext, redirect_stdout
import hashlib
import io
import json
import os
from pathlib import Path
import re
import sys
import time
import uuid

import coop_gameplay as files
import isolation
import player
import player_files
import steam_slots
from player_sync import Player, Refused, Remote, cached_server_pin, resolve_server


GUEST = "57F249B7FD91724A6BB11CAB85345201571F0D2871C740BAB80812D6C274558E"
HERE = Path(__file__).resolve().parent
# Public certificate fingerprint of the 4090 room. The hostname and direct
# IPv4 address negotiate the same feature. Other CD/2 listeners stay compatible.
STARTER_SERVER = "B5C8F21C01A6475A8B308CA3B97205CCA2EFB952E7F6B6FF9A8116841FACE799"
STARTER_DIGEST = "4F3A0A8F41A543A4119EA5B63DAE27B32C0BE19D3A9B9C8DE6598037AF38A6F8"


def bind_root():
    # The executable cache changes with every release. The save root must not.
    root = files._directory(HERE).parent
    if (root.name != "Mod" or root.parent.name != "CrimsonCoop" or
            not re.fullmatch("[0-9a-f]{12}", HERE.name) or
            Path(sys.executable).parent != HERE):
        raise Refused("layout")
    isolation.ROOT = root
    isolation.DATA = root / "ServerData"
    player_files._SHELL_CHECK = HERE / "mod_profile.py"
    return root


def send(**fields):
    print(json.dumps(fields, ensure_ascii=True, separators=(",", ":")), file=sys.__stdout__, flush=True)


@contextmanager
def room_files(endpoint, room, name):
    config = files.configuration(host=False, endpoint=endpoint, room=room, nickname=name)
    guest = HERE / "cdmp.asi"
    files._checked(guest)
    binary = guest.read_bytes()
    if hashlib.sha256(binary).hexdigest().upper() != GUEST:
        raise Refused("kit")
    rooms = isolation.DATA / "Rooms"
    isolation.ensure_directory(rooms)
    folder = rooms / uuid.uuid4().hex[:16]
    folder.mkdir()
    installed = []
    try:
        for leaf, raw in (("cdmp.ini",config),("cdmp.asi",binary)):
            path = folder / leaf
            with files._create(path) as stream:
                stream.write(raw)
            installed.append((path,files._checked(path),raw))
        yield folder.name
    finally:
        # Remove only our own unchanged files. Never recurse through a game's logs.
        for path, identity, raw in installed:
            try:
                files._directory(folder)
                if files._checked(path)==identity and path.stat().st_size==len(raw) and path.read_bytes()==raw:
                    path.unlink()
            except (OSError, RuntimeError, ValueError):
                pass
        try:
            folder.rmdir()
        except OSError:
            pass


@contextmanager
def _exclusive(marker):
    import msvcrt
    if os.path.lexists(marker):
        files._checked(marker)
    with marker.open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
        except OSError:
            raise Refused("busy") from None
        yield


def _discard(request):
    if set(request) != {"op", "name", "server", "confirmed"} or request["confirmed"] is not True:
        raise Refused("input")
    # Use only an address and identity already known to this computer. Never
    # establish a connection, create a key, or open the old save for upload.
    address = request["server"]
    pin = cached_server_pin(address)
    if address.lower() == "crimson.meriadoc.net:31337" and pin != STARTER_SERVER:
        raise Refused("pin")
    directory = player.identity_dir(pin, request["name"], create=False)
    base = files._directory(isolation.ROOT.parent)
    with _exclusive(directory / "owner.lock"), _exclusive(base / "steam-slots.lock"):
        if os.path.lexists(base / "steam-slots.pending.json"):
            raise Refused("S07")
        player.Progress.archive_pending(directory)
    send(status="discarded")


def session(request, receive):
    name = request["name"]
    if not re.fullmatch(r"[\w-]{1,20}",name) or request["op"] not in ("join","retry","discard"):
        raise Refused("input")
    if request["op"] == "discard":
        return _discard(request)
    if request["op"]=="join" and request.get("cloudOff") is not True:
        raise Refused("cloud")
    endpoint, pin = resolve_server(request["server"])
    directory = player.identity_dir(pin,name)
    with _exclusive(directory / "owner.lock"):
        client = Remote(endpoint,name,(pin,None),Player(directory,pin))
        if "password" in request:
            password = request["password"]
            if type(password) is not str or not 8 <= len(password) <= 64:
                raise Refused("password")
            client.password = password
            client.registered = lambda: send(status="registered")
        progress = player.Progress(directory,client)
        if request["op"]=="retry":
            profile, _, _ = progress._receipt(progress.pending)
            if not profile.is_dir():
                # Only a directory explicitly chosen for a retry may supply
                # legacy data. Resolve only the authenticated run identifier.
                old=request.get("old")
                if not old or not Path(old).is_absolute():
                    raise Refused("old")
                root=files._directory(Path(old))
                isolation.ROOT=root
                isolation.DATA=root/"ServerData"
                profile, _, _ = progress._receipt(progress.pending)
                if not profile.is_dir():
                    raise Refused("old")
                player_files.validate_profile(profile)
            send(status="saved" if progress.finish() else "empty")
            return
        if os.path.lexists(progress.pending):
            profile, _, _ = progress._receipt(progress.pending)
            if not profile.is_dir():
                raise Refused("old")
        progress.release_empty_start()
        # Keep the default endpoint pinned. Other hosts can supply a digest
        # that the player explicitly installs outside the downloaded profile.
        switch = request.get("steamSlots") is True
        if switch and request["server"].lower()=="crimson.meriadoc.net:31337" and pin != STARTER_SERVER:
            raise Refused("pin")
        def window_open():
            # Leave time to stage the slots and complete the ASI handshake.
            return type(request.get("deadline")) is int and time.time_ns()//1_000_000 < request["deadline"]
        if switch:
            pid = request.get("gamePid")
            if type(pid) is not int or pid<=0 or not window_open():
                raise Refused("late")
            account = steam_slots.desktop_account()
            client.request_starter = True
            client.required_starter = STARTER_DIGEST
            if pin != STARTER_SERVER:
                trust = Path(os.environ["LOCALAPPDATA"]) / "CrimsonCoop" / "TrustedStarters" / (pin + ".sha256")
                if trust.exists():
                    files._checked(trust)
                    if trust.stat().st_size > 68:
                        raise Refused("starter")
                    expected = trust.read_text("ascii").strip().upper()
                    if not re.fullmatch("[0-9A-F]{64}", expected):
                        raise Refused("starter")
                    client.required_starter = expected
            env,room,resume = progress.begin(desktop_account=account)
        else:
            env,room,resume = progress.begin()
        profile = player_files.validate_profile(Path(env["USERPROFILE"]))
        # Only the authenticated pull's new isolated working copy. Never run
        # on the desktop save, retry outbox, or a different server.
        if (switch and resume and pin == STARTER_SERVER and request.get("adventure296") is True
                and getattr(client,"starter",None) is None):
            send(status="adventure296",run=profile.parent.name)
            if receive()!="verified":
                progress._remember_profile()
                raise Refused("adventure296")
            player_files.validate_profile(profile)
        with room_files(endpoint,room,name) as directory_id:
            if switch and not window_open():
                progress._remember_profile()
                raise Refused("late")
            handoff = (steam_slots.Swap(profile,pid,expected_account=account,on_wait_failure=lambda: send(status="error",error="waitRestore"))
                       if switch else nullcontext())
            announced = False
            try:
                with handoff as guard:
                    announced=True
                    send(status="ready", endpoint=endpoint, pin=pin, run=profile.parent.name, room=directory_id,
                         mode="continue" if resume else "new", mesh=client.mesh==3,steamSlots=switch,ticket=getattr(client,"ticket",None))
                    result = receive()
            except Exception:
                if switch and not announced and not os.path.lexists(isolation.ROOT.parent/"steam-slots.pending.json"):
                    progress._remember_profile()
                raise
            # Never upload personal saves or publish an aborted handoff.
            if switch and not guard.active:
                result="unused"
            if switch and guard.active and result=="unused":
                raise Refused("pending")
            if result=="unused":
                progress._remember_profile()
                send(status="cancelled")
            elif result=="exit":
                send(status="saved" if progress.finish() else "empty")
            else:
                raise Refused("pending")


def diagnostic(exc):
    # Only fixed codes and source locations cross the pipe. No user paths,
    # account numbers, save bytes or arbitrary exception text.
    codes = {
        "desktop_missing":"S01","desktop_account":"S02","save_layout":"S03",
        "account_name":"S03","desktop_extra_dir":"S04D","desktop_extra_file":"S04F","desktop_duplicate":"S04N",
        "account_layout":"S04","slot_contents":"S05",
        "empty_original":"S05","unsafe_entry":"S06","restore_pending":"S07",
        "game_already_loading":"S08","ambiguous_game":"S09","game_identity":"S10",
        "unexpected_local_profile":"S11","different_player_account":"account",
        "original_count":"S12","slot_changed":"S13","inventory_mismatch":"S13",
        "file_changed":"S13","game_unavailable":"S14","invalid_slot_set":"S04",
        "Cannot create an empty isolated player profile or verify shell paths.":"S15",
        "Invalid player profile or unsafe save path.":"S16",
    }
    if str(exc) in codes:
        return codes[str(exc)]
    if isinstance(exc,PermissionError):
        return "S17"
    if isinstance(exc,OSError) and getattr(exc,"winerror",None)==112:
        return "S18"
    import traceback
    names={"mod_profile":"M","steam_slots":"S","blank_slots4090":"B","player":"P",
           "player_files":"F","player_sync":"N","coop_gameplay":"G","isolation":"I"}
    for frame in reversed(traceback.extract_tb(exc.__traceback__)):
        component=names.get(Path(frame.filename).stem)
        if component:
            return "E"+component+str(frame.lineno)
    return "io" if isinstance(exc,OSError) else "profile"


def main():
    bind_root()
    if len(sys.argv)==3 and sys.argv[1]=="--verify-shell" and re.fullmatch("[0-9a-f]{16}",sys.argv[2]):
        profile = isolation.DATA / "Players" / sys.argv[2] / "Profile"
        isolation.verify_shell(player_files.validate_profile(profile))
        return
    if len(sys.argv)!=1 or Path(os.environ["LOCALAPPDATA"]) / "CrimsonCoop" / "Mod" != isolation.ROOT:
        raise Refused("layout")
    raw = sys.stdin.buffer.readline(2049)
    if len(raw)>2048 or not raw.endswith(b"\n"):
        raise Refused("input")
    with redirect_stdout(io.StringIO()):
        try:
            request = json.loads(raw)
        except json.JSONDecodeError:
            raise Refused("input") from None
        session(request, lambda: sys.stdin.buffer.readline(32).strip().decode("ascii"))


if __name__=="__main__":
    try:
        main()
    except Refused as exc:
        send(status="error",error=str(exc))
        sys.exit(1)
    except Exception as exc:
        send(status="error",error=diagnostic(exc))
        sys.exit(1)
