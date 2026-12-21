"""Exercise the in-game save worker with synthetic profiles and an in-memory server."""
import os
import hashlib
import struct
import time
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, call, patch

from cryptography.hazmat.primitives.ciphers.aead import AESGCM

import isolation
import mod_profile as worker
import player
import player_files
import player_slots
from player_sync import Player, Refused, digest


ENDPOINT = "192.0.2.8:31337"
PIN = "A" * 64
CODE = "0123456789ABCDEF"
JOIN = dict(op="join", server="synthetic.invalid:31337", name="访客0", cloudOff=True)
RETRY = dict(op="retry", server=JOIN["server"], name=JOIN["name"])
GUEST = b"synthetic plugin fixture, never executed"
SLOT = Path("AppData/Local/Pearl Abyss/CD/save/123/slot2")


@unittest.skipUnless(os.name == "nt", "Windows profile and file locking")
class ModProfileTests(unittest.TestCase):
    def setUp(self):
        self.local = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.local / "CrimsonCoop/Mod"
        self.kit = self.root / "0123456789ab"
        self.kit.mkdir(parents=True)
        (self.kit / "cdmp.asi").write_bytes(GUEST)
        env = {"LOCALAPPDATA": str(self.local), "SystemRoot": os.environ["SystemRoot"]}
        self.enterContext(patch.dict(os.environ, env, clear=True))
        self.enterContext(patch.multiple(isolation, ROOT=None, DATA=None))
        self.enterContext(patch.object(player_files, "_SHELL_CHECK", None))
        self.enterContext(patch.multiple(worker, HERE=self.kit, GUEST=digest(GUEST)))
        with patch.object(sys, "executable", str(self.kit / "python.exe")):
            self.assertEqual(worker.bind_root(), self.root)
        self.assertEqual(player_files._SHELL_CHECK, self.kit / "mod_profile.py")
        self.rooms = self.root / "ServerData/Rooms"

        # The package smoke test covers shell routing. Here all child processes,
        # user key storage, DNS and socket connections are forbidden.
        for target in ("subprocess.Popen", "player_sync._local_protect",
                       "socket.getaddrinfo", "socket.create_connection"):
            self.enterContext(patch(target, side_effect=AssertionError(target)))
        self.enterContext(patch.object(player_files, "checked_environment",
                                       side_effect=isolation.profile_environment))
        self.enterContext(patch("host_log.info"))
        self.resolve = self.enterContext(patch.object(worker, "resolve_server", return_value=(ENDPOINT, PIN)))
        self.identity = Player.__new__(Player)
        self.identity.cipher = AESGCM(AESGCM.generate_key(bit_length=256))
        self.identity.aad = b"synthetic"
        self.enterContext(patch.object(worker, "Player", return_value=self.identity))
        self.remote = SimpleNamespace(player=self.identity, mesh=3, exchange=Mock(side_effect=self.exchange))
        self.connect = self.enterContext(patch.object(worker, "Remote", return_value=self.remote))
        self.directory = player.identity_dir(PIN, JOIN["name"])
        self.progress = player.Progress(self.directory, self.remote)
        self.version, self.blob = None, b""
        self.messages = []
        self.enterContext(patch.object(worker, "send", side_effect=lambda **msg: self.messages.append(msg)))

    def exchange(self, operation, expected=None, blob=None):
        if operation == "pull":
            return self.version, CODE, self.blob
        self.assertEqual(operation, "push")
        self.assertEqual(expected, self.version)
        self.assertEqual(self.progress.outbox.read_bytes(), blob)
        self.version, self.blob = digest(blob), blob
        return self.version, None, b""

    def active_profile(self, mode="new"):
        ready = self.messages[-1]
        self.assertEqual(ready["status"], "ready")
        self.assertEqual((ready["mode"], ready["endpoint"], ready["pin"]), (mode, ENDPOINT, PIN))
        self.assertIs(ready["mesh"], self.remote.mesh == 3)
        self.assertRegex(ready["room"], r"^[0-9a-f]{16}$")
        self.assertNotIn(CODE, str(ready))
        folder = self.rooms / ready["room"]
        self.assertEqual((folder / "cdmp.asi").read_bytes(), GUEST)
        config = (folder / "cdmp.ini").read_text("utf-16")
        for line in ("role=guest", "public=0", "room=" + CODE, "server=" + ENDPOINT,
                     "player_name=" + JOIN["name"]):
            self.assertIn(line, config.splitlines())
        profile, expected, _ = self.progress._receipt(self.progress.pending)
        self.assertEqual(expected, self.version)
        self.assertEqual(profile, self.root / "ServerData/Players" / ready["run"] / "Profile")
        return player_files.validate_profile(profile)

    @staticmethod
    def checkpoint(profile):
        slot = profile / SLOT
        slot.mkdir(parents=True)
        (slot / "save.save").write_bytes(b"fixture: game")
        (slot / "lobby.save").write_bytes(b"fixture: lobby")

    def test_steam_starter_switch_restore_and_resume(self):
        personal = self.local / "Pearl Abyss/CD/save/123/slot102"
        personal.mkdir(parents=True)
        for leaf in ("save.save","lobby.save"):
            (personal/leaf).write_bytes(b"personal")
        body = b"CDST1"+struct.pack("<II",4,5)+b"seedlobby"
        self.remote.starter = body + hashlib.sha256(body).digest()
        self.enterContext(patch.multiple(worker, STARTER_SERVER=PIN, STARTER_DIGEST=digest(self.remote.starter)))
        game = Mock(started_ns=time.time_ns())
        self.enterContext(patch.object(worker.steam_slots,"_Game",return_value=game))
        req = dict(JOIN,steamSlots=True,gamePid=5100,deadline=time.time_ns()//1_000_000 + 45000)
        def exit_game():
            profile = self.active_profile("continue")
            self.assertTrue(self.messages[-1]["steamSlots"])
            self.assertTrue(self.remote.request_starter)
            run=self.root/"SteamSlots"/profile.parent.name
            (run/"ready-5100.flag").rename(run/"active-5100.flag")
            self.assertEqual((personal/"save.save").read_bytes(),b"seed" if not self.blob else b"game")
            (personal/"save.save").write_bytes(b"game")
            return "exit"
        for _ in range(2):
            worker.session(req, exit_game)
            self.assertEqual((personal/"save.save").read_bytes(),b"personal")
            self.assertEqual((personal/"lobby.save").read_bytes(),b"personal")
            self.assertFalse(self.progress.pending.exists())
            self.assertEqual(self.messages[-1],{"status":"saved"})
            self.remote.starter=None
        self.assertNotEqual(self.messages[0]["run"],self.messages[2]["run"])
        self.assertEqual(game.wait.call_count,2)

    def test_adventure_migration_only_for_authenticated_existing_character(self):
        personal = self.local / "Pearl Abyss/CD/save/123/slot102"
        personal.mkdir(parents=True)
        for name in ("save.save", "lobby.save"):
            (personal / name).write_bytes(b"personal")
        body = b"CDST1"+struct.pack("<II",4,5)+b"seedlobby"
        self.remote.starter = body+hashlib.sha256(body).digest()
        self.enterContext(patch.multiple(worker, STARTER_SERVER=PIN, STARTER_DIGEST=digest(self.remote.starter)))
        self.enterContext(patch.object(worker.steam_slots, "_Game", return_value=Mock(started_ns=time.time_ns())))
        request = dict(JOIN, steamSlots=True, gamePid=5100, adventure296=True,
                       deadline=time.time_ns()//1_000_000+45000)
        def finish():
            profile = self.active_profile("continue")
            run = self.root / "SteamSlots" / profile.parent.name
            (run / "ready-5100.flag").rename(run / "active-5100.flag")
            return "exit"
        worker.session(request, finish)
        self.assertEqual([m["status"] for m in self.messages], ["ready", "saved"])
        self.remote.starter = None
        first = self.version
        def abort():
            self.assertEqual(self.messages[-1]["status"], "adventure296")
            self.assertEqual((personal / "save.save").read_bytes(), b"personal")
            return "cancel"
        with self.assertRaisesRegex(Refused, "adventure296"):
            worker.session(request, abort)
        self.assertEqual(self.version, first)
        self.assertFalse(self.progress.pending.exists())
        def migrate():
            if self.messages[-1]["status"] == "adventure296":
                self.assertEqual((personal / "save.save").read_bytes(), b"personal")
                profile, expected, _ = self.progress._receipt(self.progress.pending)
                self.assertEqual(expected, first)
                isolated = profile / "AppData/Local/Pearl Abyss/CD/save/123/slot102/save.save"
                self.assertEqual(isolated.read_bytes(), b"seed")
                isolated.write_bytes(b"journal updated")
                return "verified"
            self.assertEqual((personal / "save.save").read_bytes(), b"journal updated")
            return finish()
        worker.session(request, migrate)
        self.assertNotEqual(first, self.version)
        self.assertIn(b"journal updated", self.identity.open(self.blob))
        self.assertEqual((personal / "save.save").read_bytes(), b"personal")
        self.assertEqual((personal / "lobby.save").read_bytes(), b"personal")
        self.assertEqual(self.messages[-1], {"status":"saved"})
        with patch.object(worker, "STARTER_SERVER", "B"*64):
            worker.session(request, finish)
            self.assertEqual(self.messages[-2]["status"], "ready")

    def test_starter_required_missing_does_not_touch_saves(self):
        self.enterContext(patch.object(worker,"STARTER_SERVER",PIN))
        self.enterContext(patch.object(worker.steam_slots,"desktop_account",return_value="123"))
        req=dict(JOIN,steamSlots=True,gamePid=5100,deadline=time.time_ns()//1_000_000 + 45000)
        with self.assertRaisesRegex(Refused,"starter"):
            worker.session(req,lambda:"exit")
        self.assertFalse(self.progress.pending.exists())
        self.assertFalse((self.root/"SteamSlots").exists())

    def test_first_join_exit_upload_and_continue_from_remote(self):
        def first_exit():
            profile = self.active_profile()
            self.assertTrue(player_files.empty_save(profile))
            self.checkpoint(profile)
            self.remote.exchange.assert_called_once_with("pull")
            return "exit"

        worker.session(JOIN, first_exit)
        self.connect.assert_called_once_with(ENDPOINT, JOIN["name"], (PIN, None), self.identity)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertEqual(self.remote.exchange.call_args_list, [call("pull"), call("push", None, self.blob)])
        self.assertFalse(self.progress.pending.exists())
        self.assertFalse(self.progress.outbox.exists())
        self.assertEqual(player_slots.recover(self.directory, self.identity, self.version), self.blob)
        self.assertFalse(any(self.rooms.iterdir()))
        first_run = self.messages[0]["run"]
        # No local cache hint: the next join must restore the encrypted remote checkpoint.
        self.progress.previous.unlink()
        self.remote.mesh = None

        def second_exit():
            profile = self.active_profile("continue")
            self.assertNotEqual(profile.parent.name, first_run)
            self.assertEqual((profile / SLOT / "save.save").read_bytes(), b"fixture: game")
            self.assertEqual(player_files.pack(profile), self.identity.open(self.blob))
            return "exit"

        worker.session(JOIN, second_exit)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertEqual(self.remote.exchange.call_args_list,
                         [call("pull"), call("push", None, self.blob), call("pull")])
        self.assertFalse(any(self.rooms.iterdir()))

    def test_unused_then_empty_exit_reuses_only_isolated_cache_without_upload(self):
        worker.session(JOIN, lambda: "unused")
        self.assertEqual(self.messages[-1], {"status": "cancelled"})
        self.assertFalse(self.progress.pending.exists())
        self.assertTrue(self.progress.previous.exists())
        self.assertFalse(any(self.rooms.iterdir()))
        worker.session(JOIN, lambda: "exit")
        self.assertEqual(self.messages[0]["run"], self.messages[2]["run"])
        self.assertEqual(self.messages[-1], {"status": "empty"})
        self.assertFalse(self.progress.pending.exists())
        self.assertEqual(self.remote.exchange.call_args_list, [call("pull"), call("pull")])

    def test_lost_panel_keeps_pending_until_explicit_retry(self):
        def disconnected():
            self.checkpoint(self.active_profile())
            return ""

        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, disconnected)
        before = self.progress.pending.read_bytes()
        self.assertFalse(any(self.rooms.iterdir()))
        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, self.fail)
        self.assertEqual(self.progress.pending.read_bytes(), before)
        self.remote.exchange.assert_called_once_with("pull")
        worker.session(RETRY, self.fail)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertFalse(self.progress.pending.exists())
        self.assertEqual(self.remote.exchange.call_args, call("push", None, self.blob))

    def test_failed_commit_retains_exact_envelope_and_recovery_slot(self):
        def drop_upload():
            self.checkpoint(self.active_profile())
            self.remote.exchange.side_effect = Refused("timeout")
            return "exit"

        with self.assertRaisesRegex(Refused, "^timeout$"):
            worker.session(JOIN, drop_upload)
        self.assertTrue(self.progress.pending.exists())
        self.assertEqual(len(self.messages), 1)
        self.assertFalse(any(self.rooms.iterdir()))
        envelope = self.progress.outbox.read_bytes()
        self.assertEqual(player_slots.recover(self.directory, self.identity, digest(envelope)), envelope)
        self.remote.exchange.side_effect = self.exchange
        worker.session(RETRY, self.fail)
        self.assertEqual(self.remote.exchange.call_args_list,
                         [call("pull"), call("push", None, envelope), call("push", None, envelope)])
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertFalse(self.progress.outbox.exists())
        self.assertFalse(self.progress.pending.exists())

    def interrupted_for_discard(self, *, upload=False):
        server = self.root.parent / "Servers"
        server.mkdir()
        (server / (digest(JOIN["server"].encode()) + ".sha256")).write_text(PIN, encoding="ascii")

        def disconnect():
            self.checkpoint(self.active_profile())
            if upload:
                self.remote.exchange.side_effect = Refused("timeout")
                return "exit"
            return "crash"

        with self.assertRaisesRegex(Refused, "^timeout$" if upload else "^pending$"):
            worker.session(JOIN, disconnect)
        self.remote.exchange.side_effect = self.exchange
        for mock in (self.resolve, self.connect, worker.Player, self.remote.exchange):
            mock.reset_mock()
        self.messages.clear()
        return dict(RETRY, op="discard", confirmed=True)

    def test_discard_archives_only_selected_queue_without_connecting(self):
        request = self.interrupted_for_discard(upload=True)
        receipt = self.progress.pending.read_bytes()
        envelope = self.progress.outbox.read_bytes()
        profile, _, _ = self.progress._receipt(self.progress.pending)
        keep = [self.directory / "player.dpapi", self.progress.previous,
                player.identity_dir(PIN, "访客1") / "pending.bin",
                player.identity_dir("B" * 64, JOIN["name"]) / "pending.bin"]
        for path in keep:
            path.write_bytes(b"unrelated")

        worker.session(dict(request, server=request["server"].upper()), self.fail)
        self.assertEqual(self.messages, [{"status": "discarded"}])
        self.assertFalse(self.progress.pending.exists())
        self.assertFalse(self.progress.outbox.exists())
        archived, = (self.directory / "Discarded").iterdir()
        self.assertEqual((archived / "pending.bin").read_bytes(), receipt)
        self.assertEqual((archived / "upload.bin").read_bytes(), envelope)
        self.assertEqual(player_slots.recover(self.directory, self.identity, digest(envelope)), envelope)
        self.assertEqual(player_files.pack(profile), self.identity.open(envelope))
        for path in keep:
            self.assertEqual(path.read_bytes(), b"unrelated")
        with self.assertRaisesRegex(Refused, "^missing$"):
            worker.session(request, self.fail)
        for mock in (self.resolve, self.connect, worker.Player, self.remote.exchange):
            mock.assert_not_called()
        with self.assertRaisesRegex(Refused, "^missing$"):
            worker.session(RETRY, self.fail)
        self.remote.exchange.assert_not_called()

    def test_discard_then_steam_join_uses_new_starter_and_restores_personal(self):
        request = self.interrupted_for_discard()
        previous, _, _ = self.progress._receipt(self.progress.pending)
        personal = self.local / "Pearl Abyss/CD/save/123/slot102"
        personal.mkdir(parents=True)
        for leaf in ("save.save", "lobby.save"):
            (personal / leaf).write_bytes(b"personal")
        worker.session(request, self.fail)
        self.assertEqual(self.messages, [{"status": "discarded"}])
        self.assertEqual((previous / SLOT / "save.save").read_bytes(), b"fixture: game")
        body = b"CDST1" + struct.pack("<II", 4, 5) + b"seedlobby"
        self.remote.starter = body + hashlib.sha256(body).digest()

        def play():
            profile = self.active_profile("continue")
            self.assertNotEqual(profile, previous)
            self.assertFalse((profile / SLOT).exists())
            self.assertEqual((personal / "save.save").read_bytes(), b"seed")
            self.assertEqual((personal / "lobby.save").read_bytes(), b"lobby")
            run = self.root / "SteamSlots" / profile.parent.name
            (run / "ready-5100.flag").rename(run / "active-5100.flag")
            return "exit"

        game = Mock(started_ns=time.time_ns())
        with (patch.multiple(worker, STARTER_SERVER=PIN, STARTER_DIGEST=digest(self.remote.starter)),
              patch.object(worker.steam_slots, "_Game", return_value=game)):
            worker.session(dict(JOIN, steamSlots=True, gamePid=5100,
                                deadline=time.time_ns() // 1_000_000 + 45000), play)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertEqual(self.remote.exchange.call_args_list, [call("pull"), call("push", None, self.blob)])
        for leaf in ("save.save", "lobby.save"):
            self.assertEqual((personal / leaf).read_bytes(), b"personal")

    def test_discard_requires_confirmation_and_known_local_identity(self):
        request = self.interrupted_for_discard()
        before = self.progress.pending.read_bytes()
        identities = set(self.directory.parent.iterdir())
        for change, code in ((dict(confirmed=False), "input"), (dict(confirmed=1), "input"),
                             (dict(old=str(self.local)), "input"), (dict(password=""), "input"),
                             (dict(server="synthetic.invalid:31338"), "missing"),
                             (dict(name="访客2"), "missing"), (dict(server="unknown.invalid:31337"), "missing")):
            with self.subTest(change=change), self.assertRaisesRegex(Refused, "^" + code + "$"):
                worker.session(dict(request, **change), self.fail)
        del request["confirmed"]
        with self.assertRaisesRegex(Refused, "^input$"):
            worker.session(request, self.fail)
        self.assertEqual(set(self.directory.parent.iterdir()), identities)
        self.assertEqual(self.progress.pending.read_bytes(), before)
        for mock in (self.resolve, self.connect, worker.Player, self.remote.exchange):
            mock.assert_not_called()

    def test_discard_respects_player_lock_steam_lock_and_unfinished_restore(self):
        import msvcrt
        request = self.interrupted_for_discard()
        before = self.progress.pending.read_bytes()
        for path in (self.directory / "owner.lock", self.root.parent / "steam-slots.lock"):
            with self.subTest(lock=path.name), path.open("a+b") as handle:
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
                with self.assertRaisesRegex(Refused, "^busy$"):
                    worker.session(request, self.fail)
        marker = self.root.parent / "steam-slots.pending.json"
        marker.write_bytes(b"restore")
        with self.assertRaisesRegex(Refused, "^S07$"):
            worker.session(request, self.fail)
        self.assertEqual(marker.read_bytes(), b"restore")
        self.assertEqual(self.progress.pending.read_bytes(), before)
        self.assertFalse(self.messages)

    def test_discard_rolls_back_outbox_if_pending_is_in_use(self):
        request = self.interrupted_for_discard(upload=True)
        receipt = self.progress.pending.read_bytes()
        envelope = self.progress.outbox.read_bytes()
        # Windows denies the rename until this open handle closes.
        with self.progress.pending.open("rb"), self.assertRaisesRegex(Refused, "^archive$"):
            worker.session(request, self.fail)
        self.assertFalse(self.messages)
        self.assertEqual(self.progress.pending.read_bytes(), receipt)
        self.assertEqual(self.progress.outbox.read_bytes(), envelope)
        worker.session(RETRY, self.fail)
        self.remote.exchange.assert_called_once_with("push", None, envelope)

    def test_missing_old_run_blocks_join_and_retry_without_replacing_receipt(self):
        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, lambda: "")
        profile, _, _ = self.progress._receipt(self.progress.pending)
        profile.rename(self.local / "old-profile")
        before = self.progress.pending.read_bytes()
        for request in (JOIN, RETRY):
            with self.subTest(op=request["op"]), self.assertRaisesRegex(Refused, "^old$"):
                worker.session(request, self.fail)
            self.assertEqual(self.progress.pending.read_bytes(), before)
        self.remote.exchange.assert_called_once_with("pull")
        self.assertFalse(self.progress.previous.exists())
        self.assertFalse(any(self.rooms.iterdir()))

    def test_retry_empty_profile_returns_empty_without_upload(self):
        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, lambda: "")
        worker.session(RETRY, self.fail)
        self.assertEqual(self.messages[-1], {"status": "empty"})
        self.remote.exchange.assert_called_once_with("pull")
        self.assertFalse(self.progress.pending.exists())
        self.assertTrue(self.progress.previous.exists())

    def test_explicit_old_retry_follows_only_the_authenticated_run(self):
        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, lambda: "")
        profile, _, _ = self.progress._receipt(self.progress.pending)
        receipt = self.progress.pending.read_bytes()
        old = self.local / "old"
        runs = old / "ServerData/Players"
        runs.mkdir(parents=True)
        legacy = runs / profile.parent.name / "Profile"
        legacy.parent.mkdir()
        profile.rename(legacy)
        self.checkpoint(legacy)
        decoy = runs / ("a" * 16 if profile.parent.name != "a" * 16 else "b" * 16) / "Profile"
        self.checkpoint(decoy)
        (decoy / SLOT / "save.save").write_bytes(b"unrelated")

        # Every real request runs in a new worker. Mirror its fresh root for each call.
        for request in ({**JOIN, "old": str(old)}, {**RETRY, "old": "old"},
                        {**RETRY, "old": str(runs)}):
            with (self.subTest(request=request), patch.multiple(isolation, ROOT=self.root,
                  DATA=self.root / "ServerData"), self.assertRaisesRegex(Refused, "^old$")):
                worker.session(request, self.fail)
            self.assertEqual(self.progress.pending.read_bytes(), receipt)
        self.remote.exchange.assert_called_once_with("pull")

        worker.session({**RETRY, "old": str(old)}, self.fail)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertFalse(self.progress.pending.exists())
        self.assertEqual(self.remote.exchange.call_args_list, [call("pull"), call("push", None, self.blob)])
        with patch.multiple(isolation, ROOT=old, DATA=old / "ServerData"):
            self.assertEqual(self.identity.open(self.blob), player_files.pack(legacy))
            self.assertNotEqual(self.identity.open(self.blob), player_files.pack(decoy))
        self.assertFalse(profile.exists())
        self.assertEqual((decoy / SLOT / "save.save").read_bytes(), b"unrelated")

    def test_pending_in_current_root_takes_priority_over_old_argument(self):
        def interrupted():
            self.checkpoint(self.active_profile())
            return ""

        with self.assertRaisesRegex(Refused, "^pending$"):
            worker.session(JOIN, interrupted)
        profile, _, _ = self.progress._receipt(self.progress.pending)
        worker.session({**RETRY, "old": str(self.local / "absent")}, self.fail)
        self.assertEqual(self.messages[-1], {"status": "saved"})
        self.assertEqual(self.identity.open(self.blob), player_files.pack(profile))
        self.assertFalse(self.progress.pending.exists())

    def test_cloud_and_name_rejected_before_resolving(self):
        for updates, reason in (({"cloudOff": False}, "cloud"), ({"name": "../."}, "input")):
            with self.subTest(reason=reason), self.assertRaisesRegex(Refused, "^" + reason + "$"):
                worker.session({**JOIN, **updates}, self.fail)
        self.resolve.assert_not_called()
        self.connect.assert_not_called()

    def test_room_cleanup_preserves_changed_and_unrelated_files_on_exception(self):
        with self.assertRaisesRegex(RuntimeError, "synthetic failure"):
            with worker.room_files(ENDPOINT, CODE, JOIN["name"]) as token:
                folder = self.rooms / token
                (folder / "cdmp.ini").write_bytes(b"changed")
                (folder / "unrelated.log").write_bytes(b"left by the game")
                raise RuntimeError("synthetic failure")
        self.assertFalse((folder / "cdmp.asi").exists())
        self.assertEqual((folder / "cdmp.ini").read_bytes(), b"changed")
        self.assertEqual((folder / "unrelated.log").read_bytes(), b"left by the game")
        self.assertEqual((self.kit / "cdmp.asi").read_bytes(), GUEST)

    def test_bad_guest_hash_rejected_before_creating_room(self):
        (self.kit / "cdmp.asi").write_bytes(b"changed")
        with self.assertRaisesRegex(Refused, "^kit$"):
            with worker.room_files(ENDPOINT, CODE, JOIN["name"]):
                self.fail("Invalid guest must never be made available")
        self.assertFalse(self.rooms.exists())


if __name__ == "__main__":
    unittest.main()
