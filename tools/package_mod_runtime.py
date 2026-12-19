"""Build and smoke-test the offline Windows x64 save runtime embedded by CoopPanel."""
import argparse
import base64
import csv
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[1]
WORK = ROOT / ".work"
OUTPUT = WORK / "mod-runtime.zip"
PYTHON = WORK / "host-deploy-runtime/python-3.14.11-embed-amd64.zip"
PYTHON_SHA = "52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964"
PYTHON_FILES = (
    "python.exe python314.dll python3.dll vcruntime140.dll vcruntime140_1.dll "
    "python314.zip _ctypes.pyd _decimal.pyd _hashlib.pyd _socket.pyd _ssl.pyd "
    "_uuid.pyd _bz2.pyd _lzma.pyd _zstd.pyd select.pyd unicodedata.pyd "
    "libcrypto-3.dll libssl-3.dll libffi-8.dll libtommath.dll LICENSE.txt"
).split()
SOURCES = (
    "player.py", "player_files.py", "player_sync.py", "player_slots.py",
    "coop_gameplay.py", "isolation.py", "winhost.py", "host_log.py", "mod_profile.py",
    "steam_slots.py",
)
GUEST_NOTICES = ("LICENSE", "CREDITS.md", "PRIVACY.md", "THIRD-PARTY-NOTICES.txt")

# Pin each installed RECORD before using its paths as an allowlist. Only runtime
# modules and licenses are copied, never direct_url.json, metadata or caches.
RECORDS = {
    "cryptography-50.0.0": "abbcea6bbdf1f4528ee1a62023364b429db0ef8709f7ed7e20201fb6b063ed4d",
    "cffi-2.1.1": "c4d708b48cdfe655786b63dd48696a77f0f73f6938bcfbcf193013ed8cd2a50a",
    "pycparser-3.0": "52d7142c97086643a4a72fd15f43a0e7a2e7e1b4ffc39ff9c0680ec828dd23a9",
}
# Conda's signed native extensions differ from their pre-signing RECORD hashes.
EXTENSIONS = {
    "cryptography/hazmat/bindings/_rust.pyd": "6fe1fef91ee37d8d0c436878a9ab0139d6877875c4937d3a422285bc83022b14",
    "_cffi_backend.cp314-win_amd64.pyd": "5315be8c087d47d1471fb16360c10a902e65e0fd38fe665ffaeb0ca9ca778a77",
}
OPENSSL = {
    "libcrypto-3-x64.dll": "83e02d124c675839765df4cf42bf483d239204c5d70e83232ce1cb131c6f7a4f",
    "libssl-3-x64.dll": "8cce38aefaaa530528949a9f3901c09d5578b91fe9b6a0248427c983f1b54559",
}
OPENSSL_LICENSE = "7d5450cb2d142651b8afa315b5f238efc805dad827d91ba367d8516bc9d49e7a"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def read(path, expected=None):
    if path.resolve(strict=True) != path or not path.is_file():
        raise ValueError(f"Unexpected runtime input: {path.name}")
    data = path.read_bytes()
    if not data or (expected is not None and sha(data) != expected.lower()):
        raise ValueError(f"Invalid runtime input: {path.name}")
    return data


def dependencies(prefix):
    site = prefix / "Lib/site-packages"
    for package, expected in RECORDS.items():
        info = package + ".dist-info"
        record = read(site / info / "RECORD", expected)
        for name, digest, _ in csv.reader(io.StringIO(record.decode("utf-8"))):
            if name in EXTENSIONS:
                yield name, read(site / name, EXTENSIONS[name])
                continue
            if name.startswith(info + "/licenses/"):
                target = f"licenses/{package}/{Path(name).name}"
            elif name.startswith(package.split("-")[0] + "/") and name.endswith(".py"):
                target = name
            else:
                continue
            if not digest.startswith("sha256="):
                raise ValueError("Missing dependency digest")
            yield target, read(site / name, base64.urlsafe_b64decode(digest[7:] + "=").hex())
    for name, expected in OPENSSL.items():
        yield name, read(prefix / "Library/bin" / name, expected)
    license_file = prefix / "pkgs/openssl-3.5.7-hbb43b14_0/info/licenses/LICENSE.txt"
    yield "licenses/openssl-3.5.7/LICENSE.txt", read(license_file, OPENSSL_LICENSE)


def members(test_only):
    for name in SOURCES:
        source = ROOT / name
        if test_only and name == "mod_profile.py" and not source.exists():
            continue
        yield name, read(source)
    yield "tools/blank_slots4090.py", read(ROOT / "tools/blank_slots4090.py")
    guest = ROOT / "coop/GuestKit"
    manifest = read(guest / "manifest.sha256").decode("utf-8-sig")
    matches = re.findall(r"(?im)^([a-f0-9]{64})  cdmp\.asi\r?$", manifest)
    if len(matches) != 1:
        raise ValueError("Missing or ambiguous CDMP digest")
    yield "cdmp.asi", read(guest / "cdmp.asi", matches[0])
    for name in GUEST_NOTICES:
        yield "licenses/CDMP/" + name, read(guest / name)
    with zipfile.ZipFile(io.BytesIO(read(PYTHON, PYTHON_SHA))) as embedded:
        for name in PYTHON_FILES:
            yield name, embedded.read(name)
    yield "python314._pth", b"python314.zip\r\n.\r\n"
    yield from dependencies(Path(sys.prefix).resolve())


def write_zip(target, items):
    hashes = {}
    with zipfile.ZipFile(target, "w") as archive:
        for name, data in items:
            if (not re.fullmatch(r"[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*", name)
                    or any(p in (".", "..") or p.endswith(".") for p in name.split("/"))
                    or name.lower() in hashes or name.lower() == "manifest.sha256"):
                raise ValueError("Invalid or duplicate package member")
            hashes[name.lower()] = f"{sha(data).upper()}  {name}\n"
            archive.writestr(zipfile.ZipInfo(name), data, zipfile.ZIP_DEFLATED)
        manifest = "".join(sorted(hashes.values())).encode("ascii")
        archive.writestr(zipfile.ZipInfo("manifest.sha256"), manifest, zipfile.ZIP_DEFLATED)


SMOKE = r"""
from pathlib import Path
import os, subprocess, sys

root = Path(sys.executable).parent
assert sys.version_info[:3] == (3, 14, 11)
assert sys.flags.isolated and sys.flags.utf8_mode and sys.dont_write_bytecode
assert [Path(p) for p in sys.path] == [root / "python314.zip", root]

def offline(event, args):
    if event.startswith("socket.") and event != "socket.__new__":
        raise RuntimeError("Network unavailable in package test")
    if event == "subprocess.Popen":
        exe, cmd, *_ = args
        expected = subprocess.list2cmdline([sys.executable, "-I", "-B", str(player_files._SHELL_CHECK),
                                           "--verify-shell"]) + " "
        if exe not in (None, sys.executable) or not cmd.startswith(expected):
            raise RuntimeError("Unexpected child process")

sys.addaudithook(offline)
import player, player_files, player_sync, player_slots, coop_gameplay, isolation, winhost, host_log
if (root / "mod_profile.py").exists():
    import mod_profile
    import hashlib
    assert mod_profile.GUEST == hashlib.sha256((root / "cdmp.asi").read_bytes()).hexdigest().upper()
    assert mod_profile.bind_root() == root.parent
    root = root.parent
import cffi, pycparser
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

assert cffi.FFI().sizeof("unsigned int") == 4
key = ec.generate_private_key(ec.SECP256R1())
algorithm = ec.ECDSA(hashes.SHA256())
message = b"isolated smoke test"
key.public_key().verify(key.sign(message, algorithm), message, algorithm)
cipher = AESGCM(AESGCM.generate_key(bit_length=256))
nonce = os.urandom(12)
assert cipher.decrypt(nonce, cipher.encrypt(nonce, message, b"test"), b"test") == message
assert isolation.ROOT == root and isolation.DATA == root / "ServerData"
profile, env = player_files.new_profile()
assert profile.is_relative_to(root)
assert player_files.validate_profile(profile) == profile
assert player_files.empty_save(profile) and player_files.pack(profile) is None
print("OFFLINE_OK")
"""


def smoke_test(archive, folder):
    # No inherited Python paths, Conda DLLs, Steam variables, account or game settings.
    runtime = folder / "CrimsonCoop/Mod" / sha(archive.read_bytes())[:12]
    with zipfile.ZipFile(archive) as package:
        package.extractall(runtime)
    user = folder
    system = os.environ["SystemRoot"]
    env = dict(SystemRoot=system, WINDIR=system, PATH=str(Path(system) / "System32"),
               USERPROFILE=str(user), LOCALAPPDATA=str(user), APPDATA=str(user),
               TMP=str(user), TEMP=str(user))
    command = [runtime / "python.exe", "-I", "-B", "-X", "utf8"]
    opts = dict(env=env, cwd=runtime, capture_output=True, encoding="utf-8", timeout=45,
                creationflags=subprocess.CREATE_NO_WINDOW)
    result = subprocess.run([*command, "-c", SMOKE], stdin=subprocess.DEVNULL, **opts)
    if result.returncode or result.stdout.strip() != "OFFLINE_OK":
        raise RuntimeError(f"Offline package check failed ({result.returncode}): {result.stderr}")
    if (runtime / "mod_profile.py").is_file():
        result = subprocess.run([*command, "mod_profile.py"], input="\n", **opts)
        if (result.returncode != 1 or result.stderr or json.loads(result.stdout) not in
                ({"status": "error", "error": "input"}, {"status": "error", "error": "profile"})):
            raise RuntimeError("Worker did not reject empty input cleanly")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--test", action="store_true",
                        help="Temporary check only. Allows missing mod_profile.py.")
    args = parser.parse_args(argv)
    if sys.platform != "win32" or sys.version_info[:2] != (3, 14) or sys.maxsize <= 2**32:
        parser.error("Use the pinned local Windows x64 Python 3.14 environment.")
    with tempfile.TemporaryDirectory(dir=WORK, prefix="mr_") as tmp:
        folder = Path(tmp)
        archive = folder / "runtime.zip"
        write_zip(archive, members(args.test))
        smoke_test(archive, folder)
        with zipfile.ZipFile(archive) as package:
            files = package.infolist()
            complete = "mod_profile.py" in package.namelist()
        summary = (f"{len(files)} files, {archive.stat().st_size} compressed bytes, "
                   f"{sum(i.file_size for i in files)} extracted bytes, SHA256 {sha(archive.read_bytes())}")
        if args.test:
            print("Test only" + ("" if complete else " (no mod_profile.py)") + ": " + summary)
        else:
            archive.replace(OUTPUT)
            print(f"{OUTPUT.name}: {summary}")


if __name__ == "__main__":
    main()
