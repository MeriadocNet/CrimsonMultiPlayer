"""Synthetic same-volume save sets only. Never use a desktop or game path."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from tools import blank_slots4090 as slots


def tree(path):
    return {p.relative_to(path): (p.stat().st_ino, p.stat().st_mtime_ns, p.read_bytes())
            for p in path.rglob("*") if p.is_file()}


@unittest.skipUnless(os.name == "nt", "requires Windows non-replacing directory renames")
class BlankSlotTests(unittest.TestCase):
    def setUp(self):
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.base / "synthetic/save"
        self.account = self.root / "123456789"
        self.backup = self.base / "backup"
        self.work = self.base / "trial/Slots"
        self.work.mkdir(parents=True)
        self.names = ("slot1", "slot02", "slot3", "slot4", "slot05", "slot60")
        for i, name in enumerate(self.names):
            folder = self.account / name
            folder.mkdir(parents=True)
            (folder / "save.save").write_bytes(bytes([i]) + b"synthetic progress")
            (folder / "lobby.save").write_bytes(bytes([i]) + b"synthetic lobby")
        (self.root / "initialize_input.save").write_bytes(b"input")
        (self.root / "user_engine_option_save.xml").write_bytes(b"options")
        (self.account / "steam_autocloud.vdf").write_bytes(b"cloud marker")
        self.rows = []
        for i, path in enumerate(p for p in self.root.rglob("*") if p.is_file()):
            stamp = 1_700_000_000_123_456_700 + i * 100
            os.utime(path, ns=(stamp, stamp))
            copy = self.backup / "Steam" / path.relative_to(self.root)
            copy.parent.mkdir(exist_ok=True, parents=True)
            copy.write_bytes(path.read_bytes())
            os.utime(copy, ns=(stamp, stamp))
            self.rows.append(dict(Name=str(path.relative_to(self.root)),
                                  Sha=hashlib.sha256(path.read_bytes()).hexdigest().upper(),
                                  Length=path.stat().st_size, Ticks=621355968000000000 + stamp // 100))
        self.inventory = self.backup / "inventory.json"
        self.inventory.write_text(json.dumps(self.rows), encoding="utf-8-sig")
        self.source_state = tree(self.root)
        self.backup_state = tree(self.backup)
        self.args = self.root, self.backup, self.work

    def refused(self, func):
        before = tree(self.base)
        with self.assertRaises((OSError, ValueError, RuntimeError)):
            func(*self.args)
        self.assertEqual(tree(self.base), before)

    def test_empty_then_restore_and_retry_without_overwriting_anything(self):
        self.assertEqual(slots.prepare(*self.args), {"slots": 6})
        self.assertEqual({p.name for p in self.account.iterdir()}, {"steam_autocloud.vdf"})
        self.assertEqual({p.name for p in (self.work / "Original").iterdir()}, set(self.names))
        self.assertEqual(tree(self.backup), self.backup_state)
        self.refused(slots.prepare)
        for _ in range(2):
            self.assertEqual(slots.restore(*self.args), {"slots": 6, "new_slots": 0})
            self.assertEqual(tree(self.root), self.source_state)
            self.assertEqual(tree(self.backup), self.backup_state)

    def test_snapshot_matches_the_existing_windows_inventory_and_cannot_replace_a_backup(self):
        backup = self.base / "new-backup"
        self.assertEqual(slots.snapshot(self.root, backup), {"slots": 6, "files": 15})
        rows = json.loads((backup / "inventory.json").read_text("utf-8"))
        self.assertEqual(rows, sorted(self.rows, key=lambda row: row["Name"]))
        self.assertEqual(tree(self.root), self.source_state)
        for path, (identity, stamp, content) in tree(backup / "Steam").items():
            source = self.source_state[path]
            self.assertNotEqual(identity, source[0])
            self.assertEqual((stamp, content), source[1:])
        before = tree(backup)
        with self.assertRaises(ValueError):
            slots.snapshot(self.root, backup)
        self.assertEqual(tree(backup), before)
        args = self.root, backup, self.work
        slots.prepare(*args)
        self.assertEqual(slots.restore(*args), {"slots": 6, "new_slots": 0})
        self.assertEqual(tree(self.root), self.source_state)

    def make_flexible(self, count, *, preferences=False):
        self.root = self.base / "alternate" / "save"
        self.account = self.root / "87654"
        self.account.mkdir(parents=True)
        self.backup = self.base / "snapshot"
        self.backup.mkdir()
        self.args = self.root, self.backup, self.work
        for index in range(count):
            folder = self.account / f"slot{index:03d}"
            folder.mkdir()
            for name in ("save.save", "lobby.save"):
                (folder / name).write_bytes(name.encode() + bytes([index]))
        if preferences:
            (self.root / "initialize_input.save").write_bytes(b"input")
            (self.root / "user_engine_option_save.xml").write_bytes(b"options")
            (self.account / "steam_autocloud.vdf").write_bytes(b"cloud")
        self.source_state = tree(self.root)

    def test_empty_digital_folder_is_preserved_and_first_new_save_retained(self):
        self.make_flexible(0)
        with self.assertRaises(ValueError):
            slots.snapshot(self.root, self.backup)
        self.assertEqual(slots.snapshot(self.root, self.backup, flexible=True), {"slots": 0, "files": 0})
        self.assertTrue((self.backup / "Steam" / self.account.name).is_dir())
        self.assertEqual(json.loads((self.backup / "inventory.json").read_bytes()), [])
        with self.assertRaises(ValueError):
            slots.prepare(*self.args)
        self.assertEqual(slots.prepare(*self.args, flexible=True), {"slots": 0})
        (self.account / "slot5").mkdir()
        (self.account / "slot5/lobby.save").write_bytes(b"incomplete")
        (self.root / "user_engine_option_save.xml").write_bytes(b"live")
        for _ in range(2):
            self.assertEqual(slots.restore(*self.args, flexible=True), {"slots": 0, "new_slots": 1})
        self.assertFalse(any(self.account.iterdir()))
        self.assertEqual((self.work / "New/slot5/lobby.save").read_bytes(), b"incomplete")
        self.assertEqual((self.root / "user_engine_option_save.xml").read_bytes(), b"live")

    def test_empty_inventory_still_must_match_the_account(self):
        self.make_flexible(0)
        slots.snapshot(self.root, self.backup, flexible=True)
        self.account.rename(self.root / "1234")
        with self.assertRaisesRegex(ValueError, "account_changed"):
            slots.prepare(*self.args, flexible=True)
        self.assertFalse(any(self.work.iterdir()))

    def test_128_complete_slots_with_optional_files(self):
        self.make_flexible(128, preferences=True)
        self.assertEqual(slots.snapshot(self.root, self.backup, flexible=True), {"slots": 128, "files": 259})
        self.assertEqual(slots.prepare(*self.args, flexible=True), {"slots": 128})
        self.assertEqual({p.name for p in self.account.iterdir()}, {"steam_autocloud.vdf"})
        self.assertEqual(slots.restore(*self.args, flexible=True), {"slots": 128, "new_slots": 0})
        self.assertEqual(tree(self.root), self.source_state)

    def test_flexible_still_rejects_extra_accounts_excess_slots_and_incomplete_pairs(self):
        self.make_flexible(129)
        for change in ("oversized", "multiple", "incomplete", "empty"):
            with self.subTest(change=change):
                if change == "multiple":
                    (self.account / "slot128").rename(self.root / "9876")
                if change == "incomplete":
                    (self.root / "9876").rename(self.base / "extra")
                    (self.account / "slot000/save.save").unlink()
                if change == "empty":
                    (self.account / "slot000/save.save").touch()
                before = tree(self.root)
                with self.assertRaises(ValueError):
                    slots.snapshot(self.root, self.backup, flexible=True)
                self.assertFalse(any(self.backup.iterdir()))
                self.assertEqual(tree(self.root), before)

    def test_snapshot_failure_never_changes_source_or_publishes_an_incomplete_inventory(self):
        self.make_flexible(3)
        with patch.object(slots.shutil, "copyfileobj", side_effect=OSError("simulated full disk")):
            with self.assertRaises(OSError):
                slots.snapshot(self.root, self.backup, flexible=True)
        self.assertEqual(tree(self.root), self.source_state)
        self.assertFalse((self.backup / "inventory.json").exists())
        with self.assertRaises(ValueError):
            slots.snapshot(self.root, self.backup, flexible=True)

    def test_snapshot_rechecks_copy_before_publishing(self):
        self.make_flexible(1)
        copy = slots._copy
        def corrupt(src, dst, expected):
            copy(src, dst, expected)
            dst.write_bytes(b"bad")
        with patch.object(slots, "_copy", corrupt), self.assertRaises(ValueError):
            slots.snapshot(self.root, self.backup, flexible=True)
        self.assertEqual(tree(self.root), self.source_state)
        self.assertFalse((self.backup / "inventory.json").exists())

    def test_snapshot_rejects_nested_paths_and_linked_files(self):
        self.make_flexible(1)
        with self.assertRaises(ValueError):
            slots.snapshot(self.root, self.root / "inside", flexible=True)
        self.assertFalse((self.root / "inside").exists())
        os.link(self.account / "slot000/save.save", self.base / "hard-link")
        with self.assertRaises(ValueError):
            slots.snapshot(self.root, self.backup, flexible=True)
        self.assertFalse(any(self.backup.iterdir()))

    def test_one_optional_setting_and_flexible_prepare_rollback(self):
        self.make_flexible(2)
        (self.root / "initialize_input.save").write_bytes(b"custom")
        self.assertEqual(slots.snapshot(self.root, self.backup, flexible=True), {"slots": 2, "files": 5})
        before = tree(self.root)
        move = slots._move
        def fail(source, dest):
            if source == self.account / "slot001":
                raise PermissionError("locked")
            move(source, dest)
        with patch.object(slots, "_move", fail), self.assertRaises(PermissionError):
            slots.prepare(*self.args, flexible=True)
        self.assertEqual(tree(self.root), before)
        self.assertFalse(any((self.work / "Original").iterdir()))

    def test_new_slot_same_name_empty_and_partial_are_retained_and_settings_stay_live(self):
        slots.prepare(*self.args)
        for name in ("slot1", "slot60", "slot999"):
            (self.account / name).mkdir()
        (self.account / "slot1/save.save").write_bytes(b"new save")
        (self.account / "slot1/lobby.save").write_bytes(b"new lobby")
        (self.account / "slot60/temp").mkdir()
        (self.account / "slot60/temp/file.tmp").write_bytes(b"")
        changes = [self.root / "initialize_input.save", self.root / "user_engine_option_save.xml",
                   self.account / "steam_autocloud.vdf"]
        for path in changes:
            path.write_bytes(b"updated by synthetic client")
        for _ in range(2):
            self.assertEqual(slots.restore(*self.args), {"slots": 6, "new_slots": 3})
            for path in changes:
                self.assertEqual(path.read_bytes(), b"updated by synthetic client")
            self.assertTrue((self.work / "New/slot999").is_dir())
            self.assertTrue((self.work / "New/slot60/temp/file.tmp").is_file())
            self.assertEqual((self.work / "New/slot1/save.save").read_bytes(), b"new save")
            result = tree(self.root)
            for name, data in self.source_state.items():
                if len(name.parts) == 3:
                    self.assertEqual(result[name], data)
            self.assertEqual(tree(self.backup), self.backup_state)

    def test_inventory_or_source_byte_or_one_tick_change_stops_before_moves(self):
        for key, value in (("Sha", "0"*64), ("Length", 999), ("Ticks", self.rows[0]["Ticks"] + 1),
                           ("Name", "..\\fake"), ("Name", self.rows[-1]["Name"])):
            self.inventory.write_text(json.dumps([self.rows[0] | {key: value}, *self.rows[1:]]))
            self.refused(slots.prepare)
        self.inventory.write_text(json.dumps(self.rows))
        file = self.account / "slot02/save.save"
        stamp = file.stat().st_mtime_ns
        os.utime(file, ns=(stamp, stamp + 100))
        self.refused(slots.prepare)
        file.write_bytes(b"X" * file.stat().st_size)
        os.utime(file, ns=(stamp, stamp))
        self.refused(slots.prepare)
        self.assertFalse(any(self.work.iterdir()))

    def test_damaged_backup_is_rejected_before_touching_originals(self):
        (self.backup / "Steam" / self.account.name / "slot3/lobby.save").write_bytes(b"damaged")
        self.refused(slots.prepare)
        self.assertFalse(any(self.work.iterdir()))

    def test_prepare_failure_rolls_back_partial_sequence(self):
        move = slots._move
        def fail(source, dest):
            if source.parent == self.account and source.name == "slot3":
                raise PermissionError("simulated locked slot")
            move(source, dest)
        with patch.object(slots, "_move", fail), self.assertRaises(PermissionError):
            slots.prepare(*self.args)
        self.assertEqual(tree(self.root), self.source_state)
        self.assertEqual(tree(self.backup), self.backup_state)
        self.assertFalse(any((self.work / "Original").iterdir()))

    def test_restore_can_resume_after_each_phase(self):
        slots.prepare(*self.args)
        for name in ("slot1", "slot3"):
            (self.account / name).mkdir()
            (self.account / name / "save.save").write_bytes(b"new")
        move = slots._move
        for src in (self.account / "slot3", self.work / "Original/slot3"):
            def fail(source, dest):
                if source == src:
                    raise PermissionError("simulated interrupted rename")
                move(source, dest)
            with patch.object(slots, "_move", fail), self.assertRaises(PermissionError):
                slots.restore(*self.args)
        self.assertEqual(slots.restore(*self.args)["new_slots"], 2)
        self.assertEqual(tree(self.root), self.source_state)
        for name in ("slot1", "slot3"):
            self.assertEqual((self.work / "New" / name / "save.save").read_bytes(), b"new")

    def test_identical_replacement_account_or_slot_is_rejected(self):
        slots.prepare(*self.args)
        for path in (self.account, self.work / "Original/slot1"):
            other = self.base / "moved"
            path.rename(other)
            shutil.copytree(other, path)
            self.refused(slots.restore)
            path.rename(self.base / ("copy-" + path.name))
            other.rename(path)

    def test_identical_replacement_file_is_rejected_even_with_matching_time(self):
        slots.prepare(*self.args)
        path = self.work / "Original/slot1/save.save"
        other = self.base / "preserved"
        path.rename(other)
        path.write_bytes(other.read_bytes())
        stamp = other.stat().st_mtime_ns
        os.utime(path, ns=(stamp, stamp))
        self.refused(slots.restore)

    def test_damaged_or_retimed_held_file_stops_before_archiving_new_progress(self):
        slots.prepare(*self.args)
        (self.account / "slot1").mkdir()
        (self.account / "slot1/save.save").write_bytes(b"incomplete new slot")
        path = self.work / "Original/slot60/lobby.save"
        stamp = path.stat().st_mtime_ns
        os.utime(path, ns=(stamp, stamp + 100))
        self.refused(slots.restore)
        path.write_bytes(b"?" * path.stat().st_size)
        os.utime(path, ns=(stamp, stamp))
        self.refused(slots.restore)
        self.assertFalse(any((self.work / "New").iterdir()))

    def test_new_slot_collision_does_not_overwrite_or_discard(self):
        slots.prepare(*self.args)
        for parent in (self.account, self.work / "New"):
            (parent / "slot1").mkdir()
            (parent / "slot1/save.save").write_bytes(parent.name.encode())
        self.refused(slots.restore)

    def test_untrusted_links_and_unrelated_work_are_refused(self):
        (self.work / "unrelated").mkdir()
        self.refused(slots.prepare)
        (self.work / "unrelated").rmdir()
        os.link(self.account / "slot1/save.save", self.base / "linked-save")
        self.refused(slots.prepare)
        (self.base / "linked-save").unlink()
        slots.prepare(*self.args)
        (self.account / "slot9").mkdir()
        os.link(self.account / "steam_autocloud.vdf", self.account / "slot9/temporary")
        self.refused(slots.restore)

    @unittest.skipUnless(shutil.which("pwsh"), "uses PowerShell to make a temporary junction")
    def test_new_slot_junction_is_never_followed(self):
        slots.prepare(*self.args)
        target = self.base / "unrelated"
        target.mkdir()
        link = self.account / "slot99"
        subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command",
                        "$ErrorActionPreference='Stop'; New-Item -ItemType Junction "
                        "-Path $env:LINK_TEST -Target $env:TARGET_TEST | Out-Null"],
                       env=dict(os.environ, LINK_TEST=str(link), TARGET_TEST=str(target)), check=True, timeout=15)
        with self.assertRaises(ValueError):
            slots.restore(*self.args)
        self.assertFalse(any(target.iterdir()))
        self.assertEqual(len(list((self.work / "Original").iterdir())), 6)
        link.rmdir()


if __name__ == "__main__":
    unittest.main()
