"""CD/2 TLS and signed, versioned player saves. No game or Steam login data."""
import base64
from contextlib import contextmanager
import ctypes as c
from ctypes import wintypes as w
from datetime import datetime, timezone
import hashlib
import hmac
import ipaddress
import json
import os
from pathlib import Path
import re
import socket
import ssl
import struct
import time
import uuid

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from coop_gameplay import _checked, _create, _directory
import player_files


HEADER = struct.Struct("<2sBHII")
PART = 12288
LIMIT = 64 * 1024**2
HEX = re.compile("[0-9A-F]{64}")
CHALLENGE, OPEN, PROOF, STATUS, DATA = 0, 0x70, 0x71, 0x72, 0x73


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def _server_address(address):
    host, port = address.rsplit(":", 1)
    if not re.fullmatch("[0-9]{1,5}", port) or not 1 <= int(port) <= 65535:
        raise ValueError("Invalid port")
    try:
        ip = ipaddress.IPv4Address(host)
    except ipaddress.AddressValueError:
        labels = host.split(".")
        if (len(host) > 253 or len(labels) < 2 or labels[-1].isdigit() or not all(
                re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?", s) for s in labels)):
            raise ValueError("Invalid host") from None
        ip = None
    return host, int(port), ip


def endpoint(address):
    host, port, ip = _server_address(address)
    if ip is not None:
        addresses = [ip]
    else:
        # Resolve once per launch. Use that same address for the save transfer,
        # TCP lobby and UDP gameplay even if the DNS name has multiple records.
        try:
            addresses = [ipaddress.IPv4Address(sa[0]) for *_, sa in
                         socket.getaddrinfo(host, int(port), socket.AF_INET, socket.SOCK_STREAM)]
        except socket.gaierror:
            raise Refused("dns") from None
    for ip in addresses:
        if not (ip.is_unspecified or ip.is_multicast or str(ip) == "255.255.255.255"):
            return str(ip), int(port)
    raise ValueError("No valid IPv4 endpoint")


def _local_protect(raw, *, unlock=False):
    """DPAPI, current Windows user only."""
    class Blob(c.Structure):
        _fields_ = [("size", w.DWORD),("data", c.c_void_p)]
    api = c.WinDLL("crypt32", use_last_error=True)
    func = api.CryptUnprotectData if unlock else api.CryptProtectData
    func.argtypes = (c.POINTER(Blob),c.c_void_p,c.c_void_p,c.c_void_p,c.c_void_p,w.DWORD,c.POINTER(Blob))
    func.restype = w.BOOL
    buf = c.create_string_buffer(raw)
    src, out = Blob(len(raw),c.addressof(buf)), Blob()
    if not func(c.byref(src),None,None,None,None,1,c.byref(out)):
        raise RuntimeError("Cannot unlock the local player identity.")
    try:
        return c.string_at(out.data,out.size)
    finally:
        c.memset(out.data,0,out.size)
        free = c.WinDLL("kernel32").LocalFree
        free.argtypes, free.restype = [c.c_void_p],c.c_void_p
        free(out.data)


class Player:
    def __init__(self, directory, pin):
        _directory(directory)
        path = directory / "player.dpapi"
        if not os.path.lexists(path):
            key = ec.generate_private_key(ec.SECP256R1())
            private = key.private_bytes(serialization.Encoding.DER,
                serialization.PrivateFormat.PKCS8,serialization.NoEncryption())
            blob = _local_protect(os.urandom(32) + private)
            with _create(path) as stream:
                stream.write(blob)
                stream.flush()
                os.fsync(stream.fileno())
        _checked(path)
        if path.stat().st_size > 8192:
            raise RuntimeError("Invalid local identity")
        raw = _local_protect(path.read_bytes(),unlock=True)
        self.key = serialization.load_der_private_key(raw[32:],password=None)
        self.public = self.key.public_key().public_bytes(serialization.Encoding.DER,
            serialization.PublicFormat.SubjectPublicKeyInfo)
        self.cipher = AESGCM(raw[:32])
        self.aad = b"CD-profile-4090-v1" + bytes.fromhex(pin) + self.public

    def seal(self, data):
        nonce = os.urandom(12)
        return b"CDP1" + nonce + self.cipher.encrypt(nonce,data,self.aad)

    def open(self, blob):
        if len(blob) < 32 or blob[:4] != b"CDP1":
            raise ValueError("Invalid save package")
        return self.cipher.decrypt(blob[4:16],blob[16:],self.aad)


class Wire:
    def __init__(self, channel):
        self.channel = channel
        self.outgoing = self.incoming = 0

    def send(self, kind, **values):
        body = json.dumps(values,separators=(",",":")).encode()
        if len(body) > 24576:
            raise ValueError("Frame too large")
        packet = HEADER.pack(b"CD",kind,len(body),self.outgoing,int(time.monotonic()*1000)&0xffffffff)
        self.channel.sendall(packet + body)
        self.outgoing += 1

    def _read(self, size):
        buf = bytearray()
        while len(buf) < size:
            data = self.channel.recv(size-len(buf))
            if not data:
                raise ConnectionError("Incomplete player transfer")
            buf += data
        return buf

    def read(self, expected):
        mark, kind, size, seq, _ = HEADER.unpack(self._read(HEADER.size))
        if (mark,kind,seq) != (b"CD",expected,self.incoming) or not 0 < size <= 24576:
            raise ValueError("Invalid CD/2 response")
        self.incoming += 1
        value = json.loads(self._read(size))
        if not isinstance(value,dict):
            raise ValueError("Invalid frame")
        return value


class Refused(RuntimeError):
    pass


def b64(data):
    return base64.b64encode(data).decode("ascii")


@contextmanager
def _channel(addr, expected=None):
    # Deployment certificates are self-signed. First contact only obtains a
    # public certificate and a CD/2 greeting. Pin before sending any identity.
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    with socket.create_connection(addr,timeout=10) as raw, ctx.wrap_socket(raw) as tls:
        leaf = tls.getpeercert(binary_form=True)
        pin = digest(leaf)
        if expected is not None and not hmac.compare_digest(pin,expected):
            raise Refused("pin")
        cert = x509.load_der_x509_certificate(leaf)
        if not cert.not_valid_before_utc <= datetime.now(timezone.utc) < cert.not_valid_after_utc:
            raise Refused("pin")
        yield Wire(tls), pin


def _challenge(wire):
    hello = wire.read(CHALLENGE)
    nonce = hello.get("Nonce")
    if (type(hello.get("Version")) is not int or hello["Version"] != 2 or
            not isinstance(nonce, str) or not HEX.fullmatch(nonce)):
        raise Refused("version")
    return nonce


def _read_pin(path):
    try:
        _checked(path)
        with path.open("rb") as stream:
            pin = stream.read(65).decode("ascii")
    except (ValueError, OSError, RuntimeError):
        raise Refused("pin") from None
    if not HEX.fullmatch(pin):
        raise Refused("pin")
    return pin


def _pin_file(folder, host, port):
    key = digest(f"{host.lower()}:{port}".encode("ascii"))
    return folder / (key + ".sha256")


def cached_server_pin(address):
    """Look up an existing server for local maintenance. Never resolve or enroll one."""
    try:
        host, port, _ = _server_address(address)
    except (ValueError, AttributeError):
        raise Refused("input") from None
    try:
        folder = _directory(Path(os.environ["LOCALAPPDATA"]) / "CrimsonCoop" / "Servers")
    except FileNotFoundError:
        raise Refused("missing") from None
    path = _pin_file(folder, host, port)
    if not os.path.lexists(path):
        raise Refused("missing")
    return _read_pin(path)


def server_pin(address, addr):
    """Remember the public certificate for the typed name, not a rotating DNS answer."""
    folder = _directory(Path(os.environ["LOCALAPPDATA"]))
    for part in ("CrimsonCoop","Servers"):
        folder = folder / part
        folder.mkdir(exist_ok=True)
        _directory(folder)
    path = _pin_file(folder, address.rsplit(":", 1)[0], addr[1])
    if os.path.lexists(path):
        return _read_pin(path)
    with _channel(addr) as (wire, pin):
        _challenge(wire)
    tmp = folder / (uuid.uuid4().hex + ".tmp")
    with _create(tmp) as stream:
        stream.write(pin.encode("ascii"))
        stream.flush()
        os.fsync(stream.fileno())
    try:
        if os.name == "nt":
            tmp.rename(path)  # No replacement on Windows, including concurrent first visits.
        else:
            os.link(tmp,path)
    except FileExistsError:
        pass
    finally:
        tmp.unlink(missing_ok=True)
    if not hmac.compare_digest(_read_pin(path),pin):
        raise Refused("pin")
    return pin


def resolve_server(address):
    addr = endpoint(address)
    return f"{addr[0]}:{addr[1]}", server_pin(address,addr)


def _read_blob(wire, length, expected):
    blob = bytearray()
    while len(blob) < length:
        part = wire.read(DATA)
        if type(part["Offset"]) is not int or part["Offset"] != len(blob) or type(part["Data"]) is not str:
            raise ValueError("Invalid chunk")
        chunk = base64.b64decode(part["Data"],validate=True)
        if len(chunk) != min(PART,length-len(blob)):
            raise ValueError("Invalid chunk")
        blob += chunk
    if blob and digest(blob) != expected:
        raise ValueError("Invalid save digest")
    return bytes(blob)


def _read_starter(wire, result):
    """Accept only an invited first pull with no encrypted revision."""
    try:
        length, checksum, room = result["Size"], result["Starter"], result["Room"]
        mesh = result.get("Mesh")
        if (result["Version"] is not None or type(length) is not int or
                not player_files.MIN_STARTER <= length <= player_files.MAX_STARTER or
                type(checksum) is not str or not HEX.fullmatch(checksum) or
                type(room) is not str or not re.fullmatch("[0-9A-HJKMNP-TV-Z]{16}",room) or
                result.get("Full",False) is not False or
                mesh is not None and (type(mesh) is not int or mesh != 3)):
            raise ValueError
        data = _read_blob(wire,length,checksum)
        player_files.starter_files(data)
        return data
    except (KeyError, TypeError, ValueError, OSError, EOFError) as exc:
        raise Refused("starter") from exc


class Remote:
    def __init__(self, address, name, pair, player):
        self.addr, self.name = endpoint(address), name
        self.pin, self.paired_key = pair
        self.player = player
        self.mesh = None
        self.full = False
        self.request_starter = False
        self.password = None
        self.ticket = None
        self.registered = None
        self.starter = None

    def exchange(self, op, expected=None, data=b""):
        if op == "pull":
            self.starter = None  # Also clear a previous template if TLS setup fails.
        with _channel(self.addr,self.pin) as (wire, _):
            return self._transfer(wire,op,expected,data)

    def _transfer(self, wire, op, expected, data):
        if op == "pull":
            self.mesh, self.full, self.starter = None, False, None
        nonce = _challenge(wire)
        proof = "OPEN"
        if self.paired_key is not None:
            target = f"CD/2/{self.pin}/{nonce}/{self.name}/world/1/{OPEN}/4090".encode()
            proof = hmac.digest(self.paired_key,target,"sha256").hex().upper()
        wire.send(OPEN,Version=2,Name=self.name,Proof=proof,ClientBuild=4090)
        tag = digest(data) if data else None
        message = f"CD/2/player/4090/{nonce}/{op}/{expected or '-'}/{tag or '-'}/{len(data)}"
        signature = self.player.key.sign(message.encode("ascii"),ec.ECDSA(hashes.SHA256()))
        # Old servers reject unknown JSON fields, including a zero flag.
        starter_request = op == "pull" and self.request_starter is True
        wire.send(PROOF,PublicKey=b64(self.player.public),Signature=b64(signature),Operation=op,
                  Expected=expected,Digest=tag,Size=len(data),**({"Password":self.password} if self.password else {}),**({"Starter":1} if starter_request else {}))
        result = wire.read(STATUS)
        if self.password is not None:
            if result.get("Result") not in ("registered", "authenticated"):
                code = result.get("Result")
                raise Refused(code if code in ("auth","banned","password","busy","full") else "version")
            if result["Result"] == "registered" and self.registered:
                self.registered()
            if op == "pull":
                ticket = result.get("Ticket")
                if not isinstance(ticket, str) or not HEX.fullmatch(ticket):
                    raise Refused("auth")
                self.ticket = ticket
            result = wire.read(STATUS)
        if "Starter" in result and (not starter_request or result.get("Result") != "ok"):
            raise Refused("starter")
        if op == "push" and result["Result"] == "send":
            for pos in range(0,len(data),PART):
                wire.send(DATA,Offset=pos,Data=b64(data[pos:pos+PART]))
            result = wire.read(STATUS)
            if "Starter" in result:
                raise Refused("starter")
        if result["Result"] != ("saved" if op == "push" else "ok"):
            raise Refused(result["Result"] if result["Result"] in
                          ("busy","auth","disabled","conflict","version","starter") else "unknown")
        if "Starter" in result:
            self.starter = _read_starter(wire,result)
            self.mesh = result.get("Mesh")
            # A public pair must never be decrypted or used as the expected
            # revision of the first private upload.
            return None, result["Room"], b""
        version, length = result["Version"],result["Size"]
        if starter_request and version is None and length != 0:
            raise Refused("starter")
        if version is not None and not HEX.fullmatch(version):
            raise ValueError("Invalid revision")
        if type(length) is not int or not 0 <= length <= LIMIT:
            raise ValueError("Invalid length")
        if op == "push" and version != tag:
            raise ValueError("Missing commit receipt")
        if length and op != "pull" or op == "pull" and bool(length) != bool(version):
            raise ValueError("Inconsistent revision")
        blob = _read_blob(wire,length,version)
        if op == "pull":
            mesh = result.get("Mesh")
            full = result.get("Full", False)
            if type(full) is not bool or (full and result.get("Room") is not None):
                raise Refused("version")
            if mesh is not None and (type(mesh) is not int or mesh != 3 or not result.get("Room")):
                raise Refused("version")
            self.mesh, self.full = mesh, full
        return version, result["Room"], blob
