"""Temporary game and MOD profiles. Window, process and wait APIs are all simulated."""
import json
import os
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

import isolation
import player_files
import steam_slots as swap


def write(path, data, stamp=1_700_000_000_123_456_700):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    os.utime(path, ns=(stamp, stamp))


def pair(path, data):
    write(path / "save.save", data)
    write(path / "lobby.save", b"lobby " + data)


def tree(folder):
    return {p.relative_to(folder): (p.stat().st_ino, p.stat().st_mtime_ns, p.read_bytes())
            for p in folder.rglob("*") if p.is_file()}


@unittest.skipUnless(os.name == "nt", "requires Windows handles and file locking")
class SwapTests(unittest.TestCase):
    def setUp(self):
        self.local = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.base = self.local / "CrimsonCoop"
        self.root = self.base / "Mod"
        self.desktop = self.local / "Pearl Abyss/CD/save"
        self.account = self.desktop / "12345"
        pair(self.account / "slot1", b"personal")
        pair(self.account / "slot2", b"personal 2")
        write(self.account / "steam_autocloud.vdf", b"marker")
        write(self.desktop / "initialize_input.save", b"local settings")
        self.personal = tree(self.desktop)
        self.profile = self.root / "ServerData/Players/0123456789abcdef/Profile"
        self.save = self.profile / player_files._SAVE
        self.save.mkdir(parents=True)
        self.player = self.save / self.account.name
        self.pid = 9213
        self.run = self.root / "SteamSlots" / self.profile.parent.name
        self.pending = self.base / "steam-slots.pending.json"
        self.ready = self.run / f"ready-{self.pid}.flag"
        self.active = self.run / f"active-{self.pid}.flag"
        self.enterContext(patch.dict(os.environ, LOCALAPPDATA=str(self.local)))
        self.enterContext(patch.multiple(isolation, ROOT=self.root, DATA=self.root / "ServerData"))
        self.game = Mock(started_ns=time.time_ns() - 1_000_000_000)
        self.game_class = self.enterContext(patch.object(swap, "_Game", return_value=self.game))

    def guard(self, **kwargs):
        return swap.Swap(self.profile, self.pid, **kwargs)

    def recovered(self):
        self.assertEqual(tree(self.desktop), self.personal)
        self.assertFalse(self.pending.exists())
        self.game.wait.assert_called_once()
        self.game.close.assert_called_once()

    def test_account_shell_metadata_stays_local(self):
        for name in ("desktop.ini", "Thumbs.db", ".DS_Store"):
            write(self.account / name, b"untouched")
        self.personal = tree(self.desktop)
        pair(self.player / "slot102", b"download")
        with self.guard():
            self.ready.rename(self.active)
            self.assertEqual((self.account / "desktop.ini").read_bytes(), b"untouched")
        self.recovered()
        self.assertEqual({p.name for p in self.player.iterdir()}, {"slot102"})

    def test_desktop_extras_stay_local_during_swap(self):
        write(self.desktop / "desktop.ini", b"keep")
        pair(self.desktop / "SomeBackup/slot7", b"backup")
        self.personal = tree(self.desktop)
        pair(self.player / "slot102", b"download")
        with self.guard():
            self.ready.rename(self.active)
            self.assertEqual((self.desktop / "desktop.ini").read_bytes(), b"keep")
            self.assertEqual((self.desktop / "SomeBackup/slot7/save.save").read_bytes(), b"backup")
            self.assertEqual((self.account / "slot102/save.save").read_bytes(), b"download")
        self.recovered()
        self.assertFalse((self.save / "SomeBackup").exists())
        self.assertFalse((self.save / "desktop.ini").exists())

    def test_same_slot_number_restores_desktop_and_publishes_verified_guest_after_exit(self):
        pair(self.player / "slot1", b"download")
        write(self.save / "user_engine_option_save.xml", b"other settings")
        previous = tree(self.player)
        with self.guard() as guard:
            self.assertFalse(guard.active)
            self.assertEqual(self.ready.read_bytes(), b"ready")
            self.assertTrue(self.pending.exists())
            self.assertEqual((self.account / "slot1/save.save").read_bytes(), b"download")
            self.assertFalse((self.account / "slot2").exists())
            self.assertEqual((self.desktop / "initialize_input.save").read_bytes(), b"local settings")
            self.assertFalse((self.desktop / "user_engine_option_save.xml").exists())
            self.assertEqual((self.account / "steam_autocloud.vdf").read_bytes(), b"marker")
            self.ready.rename(self.active)
            pair(self.account / "slot1", b"changed")
            pair(self.account / "slot8", b"more")
            self.game.wait.side_effect = lambda: self.assertEqual(
                (self.account / "slot1/save.save").read_bytes(), b"changed")
        self.recovered()
        self.assertTrue(guard.active and guard.restored)
        self.assertEqual(tree(self.run / "ProfileOriginal"), previous)
        self.assertEqual(json.loads((self.run / "exit-save.json").read_text()),
                         {"changed_since_login": ["slot1", "slot8"]})
        self.assertEqual((self.player / "slot1/save.save").read_bytes(), b"changed")
        self.assertEqual((self.player / "slot8/save.save").stat().st_mtime_ns, 1_700_000_000_123_456_700)
        self.assertEqual((self.run / "Slots/New/slot1/save.save").read_bytes(), b"changed")
        self.assertTrue(player_files.pack(self.profile))

    def test_exit_receipt_ignores_timestamp_only(self):
        pair(self.player / "slot1", b"download")
        with self.guard():
            self.ready.rename(self.active)
            os.utime(self.account / "slot1/save.save", None)
        self.recovered()
        self.assertEqual(json.loads((self.run / "exit-save.json").read_text()),
                         {"changed_since_login": []})

    def test_blank_first_game_and_eof_still_wait_and_preserve_progress(self):
        with self.assertRaises(EOFError):
            with self.guard() as guard:
                self.assertEqual({p.name for p in self.account.iterdir()}, {"steam_autocloud.vdf"})
                self.ready.rename(self.active)
                pair(self.account / "slot5", b"first")
                raise EOFError
        self.recovered()
        self.assertTrue(guard.active)
        self.assertEqual((self.player / "slot5/save.save").read_bytes(), b"first")

    def test_original_empty_steam_directory_and_no_new_save(self):
        for slot in ("slot1", "slot2"):
            (self.account / slot).rename(self.local / slot)
        self.personal = tree(self.desktop)
        with self.guard() as guard:
            self.ready.rename(self.active)
        self.recovered()
        self.assertTrue(guard.active)
        self.assertIsNone(player_files.pack(self.profile))

    def test_no_activation_never_imports_new_data(self):
        with self.guard() as guard:
            pair(self.account / "slot1", b"unused")
        self.recovered()
        self.assertFalse(guard.active)
        self.assertFalse(self.player.exists())
        self.assertEqual((self.run / "Slots/New/slot1/save.save").read_bytes(), b"unused")

    def test_copied_activation_does_not_authorize_import(self):
        with self.assertRaisesRegex(RuntimeError, "invalid_activation"):
            with self.guard() as guard:
                self.ready.rename(self.run / "other")
                self.active.write_bytes(b"ready")
                pair(self.account / "slot1", b"unused")
        self.recovered()
        self.assertFalse(guard.active)
        self.assertFalse(self.player.exists())

    def test_incomplete_new_pair_retained_after_restoring_originals(self):
        pair(self.player / "slot9", b"download")
        before = tree(self.player)
        with self.assertRaises(ValueError):
            with self.guard() as guard:
                self.ready.rename(self.active)
                write(self.account / "slot4/save.save", b"partial")
        self.recovered()
        self.assertTrue(guard.active and guard.restored)
        self.assertEqual(tree(self.player), before)
        self.assertEqual((self.run / "Slots/New/slot4/save.save").read_bytes(), b"partial")

    def test_unconfirmed_game_exit_blocks_later_attempts(self):
        self.game.wait.side_effect = RuntimeError("uncertain")
        with self.assertRaisesRegex(RuntimeError, "uncertain"):
            with self.guard():
                pass
        self.assertTrue(self.pending.exists())
        self.assertEqual((self.run / "Slots/Original/slot1/save.save").read_bytes(), b"personal")
        with self.assertRaisesRegex(RuntimeError, "restore_pending"):
            with self.guard():
                self.fail()

    def test_lost_restore_receipt_after_prepare_keeps_user_interlock(self):
        def late_failure():
            receipt = self.run / "Slots/slots.json"
            if receipt.is_file():
                receipt.rename(self.run / "lost")
                raise RuntimeError("handoff interrupted")
        self.game.check.side_effect = late_failure
        notify = Mock()
        with self.assertRaises(FileNotFoundError):
            with self.guard(on_wait_failure=notify):
                self.fail()
        notify.assert_called_once_with()
        self.game.wait.assert_called_once()
        self.assertTrue(self.pending.exists())
        self.assertEqual((self.run / "Slots/Original/slot2/save.save").read_bytes(), b"personal 2")

    def test_user_lock_excludes_second_worker(self):
        with self.guard():
            self.game_class.return_value = Mock(started_ns=self.game.started_ns)
            with self.assertRaises((OSError, RuntimeError)):
                with self.guard():
                    self.fail()
        self.recovered()

    def test_multiple_accounts_only_active_is_swapped_and_restored_even_after_logout(self):
        other = self.desktop / "67890"
        pair(other / "slot102", b"private")
        self.personal = tree(self.desktop)
        pair(self.player / "slot102", b"download")
        with patch.object(swap, "_active_user", return_value="12345") as user:
            with self.guard(expected_account="12345"):
                self.ready.rename(self.active)
                self.assertEqual((other / "slot102/save.save").read_bytes(), b"private")
                self.assertEqual((self.account / "slot102/save.save").read_bytes(), b"download")
                self.assertFalse((self.run / "Backup/Steam/67890").exists())
                user.return_value = None
        self.recovered()
        self.assertFalse((self.save / "67890").exists())

    def test_other_accounts_duplicate_slots_and_extras_do_not_affect_current_player(self):
        other = self.desktop / "67890"
        pair(other / "slot1", b"other personal")
        pair(other / "slot01", b"other duplicate")
        pair(other / "Backup/slot1", b"other backup")
        write(other / "extra.txt", b"other notes")
        write(self.account / "Thumbs.db", b"shell metadata")
        self.personal = tree(self.desktop)
        untouched = tree(other)
        pair(self.player / "slot1", b"download")
        with patch.object(swap, "_active_user", return_value=self.account.name):
            with self.guard(expected_account=self.account.name):
                self.assertEqual(tree(other), untouched)
                self.assertFalse((self.run / "Backup/Steam" / other.name).exists())
                self.assertEqual((self.account / "slot1/save.save").read_bytes(), b"download")
                self.ready.rename(self.active)
                pair(self.account / "slot1", b"live update")
        self.recovered()
        self.assertEqual({p.name for p in self.save.iterdir()}, {self.account.name})
        self.assertEqual({p.name for p in self.player.iterdir()}, {"slot1"})
        self.assertEqual((self.player / "slot1/save.save").read_bytes(), b"live update")

    def test_duplicate_in_selected_account_never_falls_back_to_clean_sibling(self):
        pair(self.account / "slot01", b"duplicate")
        pair(self.desktop / "67890/slot1", b"other personal")
        pair(self.player / "slot1", b"download")
        before = tree(self.desktop), tree(self.save)
        with patch.object(swap, "_active_user", return_value=self.account.name):
            with self.assertRaisesRegex(ValueError, "desktop_duplicate"):
                with self.guard(expected_account=self.account.name):
                    self.fail("ambiguous selected slots must not be switched")
        self.assertEqual((tree(self.desktop), tree(self.save)), before)
        self.assertFalse(self.pending.exists())
        self.assertFalse(self.ready.exists())
        self.game.wait.assert_not_called()

    def test_account_changed_after_download_or_missing(self):
        (self.desktop / "67890").mkdir()
        for active in ("67890", "98765", None):
            with patch.object(swap, "_active_user", return_value=active):
                with self.assertRaisesRegex(RuntimeError, "desktop_account"):
                    with self.guard(expected_account="12345"):
                        self.fail()
            self.assertFalse(self.pending.exists())
            self.assertEqual(tree(self.desktop), self.personal)

    def test_different_player_or_ambiguous_desktop_rejected_before_switch(self):
        self.assertEqual(swap.desktop_account(), self.account.name)
        pair(self.save / "8877/slot1", b"different account")
        with self.assertRaisesRegex(RuntimeError, "different_player_account"):
            with self.guard():
                self.fail()
        self.assertEqual(tree(self.desktop), self.personal)
        self.assertFalse(self.run.exists())
        self.assertFalse(self.pending.exists())
        (self.desktop / "67890").mkdir()
        with self.assertRaises(RuntimeError):
            swap.desktop_account()
        (self.desktop / "67890").rmdir()
        self.account.rename(self.local / "moved")
        with self.assertRaises(RuntimeError):
            swap.desktop_account()

    def launcher(self):
        now = time.strftime("%Y_%m_%d_%H_%M_%S")
        write(self.local / f"Pearl Abyss/log/Launcher_{now}_{self.pid}.log", b"not read")

    def test_launcher_already_present_before_prepare(self):
        self.launcher()
        with self.assertRaisesRegex(RuntimeError, "game_already_loading"):
            with self.guard():
                self.fail()
        self.assertEqual(tree(self.desktop), self.personal)
        self.game.wait.assert_not_called()

    def test_launcher_appears_during_prepare_waits_and_restores_before_error(self):
        prepare = swap.slots.prepare
        def mark(*args, **options):
            prepare(*args, **options)
            self.launcher()
        notify = Mock()
        self.game.wait.side_effect = lambda: notify.assert_called_once_with()
        with patch.object(swap.slots, "prepare", mark), self.assertRaisesRegex(RuntimeError, "game_already_loading"):
            with self.guard(on_wait_failure=notify):
                self.fail()
        self.assertFalse(self.ready.exists())
        self.recovered()

    def test_failed_partial_handoff_rolls_back_even_if_panel_has_disconnected(self):
        pair(self.player / "slot1", b"first")
        pair(self.player / "slot8", b"second")
        original = swap.slots._move
        def fail(src, dst):
            if src == self.run / "Incoming/slot8":
                raise OSError("disk unavailable")
            original(src, dst)
        notify = Mock(side_effect=BrokenPipeError())
        with patch.object(swap.slots, "_move", fail), self.assertRaises(OSError):
            with self.guard(on_wait_failure=notify):
                self.fail()
        notify.assert_called_once_with()
        self.recovered()
        self.assertFalse(self.ready.exists())
        self.assertEqual((self.run / "Slots/New/slot1/save.save").read_bytes(), b"first")

    def test_sync_postcheck_failure_keeps_previous_profile_and_both_versions(self):
        pair(self.player / "slot1", b"download")
        previous = tree(self.player)
        with patch.object(player_files, "pack", side_effect=RuntimeError("failure")), self.assertRaises(RuntimeError):
            with self.guard():
                self.ready.rename(self.active)
                pair(self.account / "slot1", b"updated")
        self.recovered()
        self.assertEqual(tree(self.player), previous)
        self.assertEqual((self.run / "Slots/New/slot1/save.save").read_bytes(), b"updated")


@unittest.skipUnless(os.name == "nt", "Windows API stubs")
class ProcessTests(unittest.TestCase):
    def setUp(self):
        self.host = Mock()
        self.host.process_id.return_value = 42
        self.host.wait_for.return_value = 258
        self.image = r"C:\fake\Crimson Desert\bin64\CrimsonDesert.exe"
        def image(handle, flags, buffer, size):
            buffer.value = self.image
            return True
        self.host.process_image.side_effect = image
        self.open = Mock(return_value=77)
        self.host.bind.side_effect = lambda _, name, *args: self.open if name == "OpenProcess" else Mock(return_value=1)
        self.enterContext(patch.dict(sys.modules, {"winhost": self.host}))
        self.pids = self.enterContext(patch.object(swap, "_games", return_value={42}))

    def test_wait_uses_same_read_only_handle(self):
        game = swap._Game(42)
        self.open.assert_called_once_with(0x101000, False, 42)
        self.host.wait_for.return_value = 0
        self.pids.return_value = set()
        game.wait()
        self.host.wait_for.assert_called_with(77, 0xffffffff)
        game.close()
        self.host.handle_close.assert_called_once_with(77)

    def test_duplicate_pid_wrong_path_and_changed_identity_are_rejected(self):
        self.pids.return_value = {42, 97}
        with self.assertRaises(RuntimeError):
            swap._Game(42)
        self.open.assert_not_called()
        self.pids.return_value = {42}
        self.host.process_id.return_value = 50
        with self.assertRaises(RuntimeError):
            swap._Game(42)
        self.host.process_id.return_value = 42
        self.image = r"C:\other\CrimsonDesert.exe"
        with self.assertRaises(RuntimeError):
            swap._Game(42)
        self.assertEqual(self.host.handle_close.call_count, 2)


if __name__ == "__main__":
    unittest.main()
