"""Publishes to a folder instead of GitHub and lets the real launcher install and update from there.   python test.py"""
import functools
import http.server
import json
import os
import shutil
import socket
import struct
import subprocess
import tempfile
import threading
import time
from pathlib import Path

import build
import publish

ROOT = Path(tempfile.mkdtemp(prefix="smeltio-test-"))
CLIENT, WEB, HOME, MC, SERVER = (ROOT / name for name in ("client", "web", "home", "minecraft", "server"))


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


WEB.mkdir()
web = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=str(WEB)))
threading.Thread(target=web.serve_forever, daemon=True).start()
URL = f"http://127.0.0.1:{web.server_port}"
place = publish.Folder(WEB, URL)
exe = ROOT / "player/Smeltio.exe"
publish.pieces = lambda neoforge, last: {"neoforge": neoforge}  # nothing from the internet in this test
theirs = []


def modrinth(path):  # stands in for the real one
    theirs.append(path.name)
    shutil.copy(path, WEB)
    return f"{URL}/{path.name}"


def put(path, text, root=CLIENT):
    (root / path).parent.mkdir(parents=True, exist_ok=True)
    (root / path).write_text(text)


def send(version, address="", news=""):
    last = place.last()
    work = Path(tempfile.mkdtemp(dir=ROOT))
    manifest, files = publish.plan(CLIENT, last, place, version, "21.1.268", address, work, modrinth)
    files.append(publish.write(manifest, news, work))
    place.put(manifest["build"], version, news, files)
    return publish.changes(last, manifest), [f.name for f in files]


def start(*args, source=URL + "/latest/manifest.json", home=HOME):
    env = os.environ | {"MIO_HOME": str(HOME), "MIO_SOURCE": source, "MIO_MINECRAFT": str(MC)}
    code = subprocess.run([str(exe), "--headless", *args], env=env, timeout=60).returncode
    return code, (home / "headless.log").read_text()


def have():
    game = HOME / "game"
    return {p.relative_to(game).as_posix(): p.read_text() for p in game.rglob("*") if p.is_file() and p.name != "servers.dat"}


# the folder from before the new name comes along, but not while something in it is open
OLD = ROOT / "minecraftio"
put("game/saves/world/level.dat", "my world", OLD)
# first install
put("mods/smeltio-1.jar", "one")
put("mods/sodium+x.jar", "sodium")
put("config/far.sqlite", "far")
put("README.txt", "not for the game folder")
what, up = send("1", news="Hello")
assert len(what) == 4 and theirs == ["sodium+x.jar"] and not any("sodium" in name for name in up), (what, up)
exe.parent.mkdir()
shutil.copy(WEB / "latest/Smeltio.exe", exe)
with open(OLD / "game/saves/world/level.dat"):
    assert start(home=OLD)[0] == 0 and not HOME.exists()
code, log = start()
assert not OLD.exists() and (HOME / "game/saves/world/level.dat").read_text() == "my world"
shutil.rmtree(HOME / "game/saves")
assert code == 0 and have() == {"mods/smeltio-1.jar": "one", "mods/sodium+x.jar": "sodium", "config/far.sqlite": "far"}, log

# an update: one mod replaced, one gone, the player's own things stay, and nothing else goes up again
put("mods/mine.jar", "my own", HOME / "game")
put("options.txt", "keys", HOME / "game")
(CLIENT / "mods/smeltio-1.jar").unlink()
(CLIENT / "mods/sodium+x.jar").unlink()
put("mods/smeltio-2.jar", "two")
what, up = send("2")
assert len(up) == 3 and len(theirs) == 1, up  # the mod, the launcher, the manifest
code, log = start()
assert code == 0 and have() == {"mods/smeltio-2.jar": "two", "mods/mine.jar": "my own", "options.txt": "keys", "config/far.sqlite": "far"}, (log, have())
assert "due False" in start()[1]

# a file somebody broke is found by "Check all files"
put("mods/smeltio-2.jar", "xxx", HOME / "game")
assert start("--all")[0] == 0 and have()["mods/smeltio-2.jar"] == "two"

# no connection: what was there still works
code, log = start(source="http://127.0.0.1:9/manifest.json")
assert code == 0 and "reached False" in log, log

# a download that is not what it should be, or a path that leads elsewhere, changes nothing
good = (WEB / "latest/manifest.json").read_text("utf-8")
for change in (lambda f: f.update(sha256="0" * 64, size=1), lambda f: f.update(path="mods/../../../evil.txt"), lambda f: f.update(path="C:/evil.txt"), lambda f: f.update(sha256="../../evil", size=1)):
    bad = json.loads(good)
    change(bad["files"][-1])
    (WEB / "latest/manifest.json").write_text(json.dumps(bad), "utf-8")
    before = have()
    code, log = start()
    assert code == 1 and "Trouble" in log and have() == before, log
(WEB / "latest/manifest.json").write_text(good, "utf-8")
assert not list(ROOT.rglob("evil*"))

# the launcher replaces itself, once
real = build.source
build.source = lambda: "something else"
send("2")
assert "launcher 1 " in start()[1]
for _ in range(100):
    time.sleep(.1)
    try:
        log = (HOME / "headless.log").read_text()
    except OSError:
        continue
    if "launcher 2 " in log and "server" in log:
        break
else:
    raise AssertionError(log)
time.sleep(.5)
assert "launcher 2 " in start()[1] and "renewed" not in start()[1]

# the entry in Minecraft's launcher, the server in the list, and the server's answer
java = MC / "runtime/java-runtime-delta/windows-x64/java-runtime-delta/bin/java.exe"  # stands in for NeoForge's installer, which adds an entry too
java.parent.mkdir(parents=True)
(ROOT / "java.cs").write_text("""using System.IO;
class Java { static void Main(string[] args) {
    string version = Path.Combine(args[3], "versions", "neoforge-21.1.268");
    Directory.CreateDirectory(version);
    File.WriteAllText(Path.Combine(version, "neoforge-21.1.268.json"), "{}");
    foreach (string file in Directory.GetFiles(args[3], "launcher_profiles*.json")) {
        string text = File.ReadAllText(file);
        if (!text.Contains("NeoForge")) File.WriteAllText(file, text.Insert(text.IndexOf("{", text.IndexOf("profiles")) + 1, "\\"NeoForge\\":{\\"name\\":\\"NeoForge\\"},"));
    }
} }""")
subprocess.run([str(build.NET / "csc.exe"), "/nologo", f"/out:{java}", str(ROOT / "java.cs")], check=True)
(WEB / "installer.jar").write_text("installer")
publish.pieces = lambda neoforge, last: {"neoforge": neoforge, "installer": {"url": URL + "/installer.jar", "sha256": publish.digest(WEB / "installer.jar"), "size": 9}}
(MC / "launcher_profiles_microsoft_store.json").write_text('{"profiles": {"b": {"name": "b"}, "minecraftio": {"name": "Minecraftio"}}}')
(MC / "launcher_profiles.json").write_text(json.dumps({"profiles": {"a": {"name": "Größe <1>", "type": "custom"}}, "settings": {"x": [1, True, None, 2.5]}, "version": 3}), "utf-8")


def answer(listener):
    while True:
        line = listener.accept()[0]
        line.recv(1000)
        text = json.dumps({"players": {"online": 3, "max": 20}, "description": "é" * 200}).encode()
        size = lambda n: bytes([n & 127 | 128, n >> 7]) if n > 127 else bytes([n])
        body = b"\0" + size(len(text)) + text
        for part in (size(len(body)) + body[:50], body[50:]):  # in two pieces, as networks do
            line.sendall(part)
            time.sleep(.05)
        line.close()


listener = socket.create_server(("127.0.0.1", 0))
threading.Thread(target=answer, args=(listener,), daemon=True).start()
first = f"127.0.0.1:{listener.getsockname()[1]}"
send("2", first)
code, log = start("--prepare")
assert code == 0 and "server 3/20" in log, log
text = lambda s: struct.pack(">H", len(s)) + s.encode()
assert (HOME / "game/servers.dat").read_bytes() == b"\x0a\0\0\x09" + text("servers") + b"\x0a\0\0\0\x01\x08" + text("ip") + text(first) + b"\x08" + text("name") + text("Smeltio") + b"\0\0"

# a list the game wrote before there was a server, empty or not, gets it too, and only once
ours = b"\x08" + text("ip") + text(first) + b"\x08" + text("name") + text("Smeltio") + b"\0"
theirs = b"\x08" + text("ip") + text("a.example.org") + b"\0"
for before, after in ((b"\0\0\0\0\0", b"\x0a\0\0\0\x01" + ours), (b"\x0a\0\0\0\x01" + theirs, b"\x0a\0\0\0\x02" + ours + theirs), (b"\x0a\0\0\0\x01" + ours, b"\x0a\0\0\0\x01" + ours)):
    (HOME / "game/servers.dat").write_bytes(b"\x0a\0\0\x09" + text("servers") + before + b"\0")
    (HOME / "server.txt").unlink()
    code, log = start("--prepare")
    assert (HOME / "game/servers.dat").read_bytes() == b"\x0a\0\0\x09" + text("servers") + after + b"\0", log
kept = json.loads((MC / "launcher_profiles.json").read_text("utf-8"))
assert set(kept["profiles"]) == {"a", "smeltio"} and set(json.loads((MC / "launcher_profiles_microsoft_store.json").read_text("utf-8"))["profiles"]) == {"b", "smeltio"}, kept
assert kept["settings"] == {"x": [1, True, None, 2.5]} and kept["profiles"]["a"]["name"] == "Größe <1>" and kept["profiles"]["smeltio"]["gameDir"] == str(HOME / "game"), kept

# a NeoForge entry that was there before is the player's own, and stays
kept["profiles"]["NeoForge"] = {"name": "mine"}
(MC / "launcher_profiles.json").write_text(json.dumps(kept), "utf-8")
shutil.rmtree(MC / "versions")
code, log = start("--prepare")
assert code == 0 and (MC / "versions").exists() and json.loads((MC / "launcher_profiles.json").read_text("utf-8"))["profiles"]["NeoForge"] == {"name": "mine"}, log
send("2", "play.example.org")
code, log = start("--prepare")
assert b"play.example.org" in (HOME / "game/servers.dat").read_bytes() and first.encode() not in (HOME / "game/servers.dat").read_bytes() and "server silent" in log, log

# on the PC that hosts, the public address may lead nowhere: the local one does, also later when the server is off
near = f"localhost:{listener.getsockname()[1]}"
send("2", f"127.0.0.2:{listener.getsockname()[1]}")
code, log = start("--prepare")
assert "server 3/20" in log and near.encode() in (HOME / "game/servers.dat").read_bytes(), log
build.source = real

# the server folder
for path, words in {"mods/smeltio-1.jar": "one", "mods/admin.jar": "mine", "world/level.dat": "world", "server.properties": "port"}.items():
    put(path, words, SERVER)
put("mods/smeltio-2.jar", "two", ROOT / "pack")
put("config/far.sqlite", "far", ROOT / "pack")
assert not publish.running(SERVER)
backup = publish.serve(ROOT / "pack", SERVER, 5)
assert sorted(p.name for p in (SERVER / "mods").iterdir()) == ["admin.jar", "smeltio-2.jar"] and (SERVER / "server.properties").read_text() == "port"
assert (backup / "world/level.dat").read_text() == "world" and (backup / "mods/smeltio-1.jar").read_text() == "one"
import msvcrt
(SERVER / "world").mkdir(exist_ok=True)
(SERVER / "world/session.lock").write_bytes(b"lock")
assert not publish.running(SERVER)
with open(SERVER / "world/session.lock", "r+b") as held:  # as the game holds it
    msvcrt.locking(held.fileno(), msvcrt.LK_NBLCK, 4)
    assert publish.running(SERVER)

web.shutdown()
shutil.rmtree(ROOT, ignore_errors=True)
print("all good")
