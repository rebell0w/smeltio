"""Sends the pack as it is in build/client to everybody who has the launcher, and build/server to the server.

"Publish update.bat" runs this. Settings are in publish.json. What it does, in this order:
  1. compares build/client with what was published last,
  2. waits until the server is stopped,
  3. puts the changed files in a new GitHub release, which stays hidden until it is complete,
  4. copies the new mods to the server folder, after a backup.
The pack is built before that, in its own project: gradlew jar, then python tools/pack.py.
"""
import datetime
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path

import build

HERE = Path(__file__).parent
FOLDERS = ("mods", "config", "shaderpacks", "resourcepacks")
OURS = ("mods/minecraftio-", "config/")  # everything else belongs to somebody else and is fetched from Modrinth
GH = shutil.which("gh") or "C:/Program Files/GitHub CLI/gh.exe"


class Stop(Exception):
    """A reason to go no further, in words for the person at the keyboard."""


def digest(path, kind="sha256"):
    with open(path, "rb") as file:
        return hashlib.file_digest(file, kind).hexdigest()


def fetch(url):
    return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "minecraftio-publish/1"}), timeout=30).read()


def gh(*args):
    run = subprocess.run([GH, *map(str, args)], capture_output=True, text=True, encoding="utf-8")
    if run.returncode:
        raise Stop("GitHub said: " + run.stderr.strip())
    return run.stdout


class GitHub:
    """Every update is a release. Older ones must stay: files that did not change are still downloaded from there."""

    def __init__(self, repo):
        self.repo = repo

    def last(self):
        if not json.loads(gh("release", "list", "-R", self.repo, "--exclude-drafts", "--limit", 1, "--json", "tagName")):
            return {}
        return json.loads(gh("release", "download", "-R", self.repo, "--pattern", "manifest.json", "--output", "-"))

    def url(self, number, name):
        return f"https://github.com/{self.repo}/releases/download/v{number}/{name}"

    def put(self, number, title, notes, files):
        tag = f"v{number}"
        try:
            gh("release", "create", tag, *files, "-R", self.repo, "--draft", "--title", title, "--notes", notes)
            gh("release", "edit", tag, "-R", self.repo, "--draft=false", "--latest")
        except BaseException:
            subprocess.run([GH, "release", "delete", tag, "-R", self.repo, "--yes"], capture_output=True)
            raise


class Folder:
    """The same in a folder, for tests."""

    def __init__(self, root, web):
        self.root, self.web = Path(root), web

    def last(self):
        path = self.root / "latest/manifest.json"
        return json.loads(path.read_text("utf-8")) if path.exists() else {}

    def url(self, number, name):
        return f"{self.web}/v{number}/{name}"

    def put(self, number, title, notes, files):
        for to in (self.root / f"v{number}", self.root / "latest"):
            to.mkdir(parents=True, exist_ok=True)
            for file in files:
                shutil.copy(file, to)


def modrinth(path):
    try:
        found = json.loads(fetch("https://api.modrinth.com/v2/version_file/" + digest(path, "sha1")))
    except urllib.error.HTTPError as error:
        if error.code == 404:
            raise Stop(f"{path.name} is not on Modrinth. Only our own files are uploaded, so take it out of the pack or use the Modrinth version.")
        raise
    return next(file["url"] for file in found["files"] if file["hashes"]["sha1"] == digest(path, "sha1"))


def pieces(neoforge, last):
    """NeoForge's installer, and the Java to run it with for people who have none."""
    if last.get("neoforge") == neoforge:
        return {key: last[key] for key in ("neoforge", "installer", "java")}
    jar = f"https://maven.neoforged.net/releases/net/neoforged/neoforge/{neoforge}/neoforge-{neoforge}-installer.jar"
    data = fetch(jar)
    if hashlib.sha256(data).hexdigest() != fetch(jar + ".sha256").decode().strip():
        raise Stop("The NeoForge installer did not download properly. Try again.")
    java = json.loads(fetch("https://api.adoptium.net/v3/assets/latest/21/hotspot?architecture=x64&image_type=jre&os=windows"))[0]["binary"]["package"]
    return {"neoforge": neoforge, "installer": {"url": jar, "sha256": hashlib.sha256(data).hexdigest(), "size": len(data)},
            "java": {"url": java["link"], "sha256": java["checksum"], "size": java["size"]}}


def plan(client, last, place, version, neoforge, address, work, link=modrinth):
    """The new manifest, and the files that have to go up with it."""
    number = last.get("build", 0) + 1
    known = {file["sha256"]: file["url"] for file in last.get("files", [])}
    files, upload = [], []
    for path in sorted(p for folder in FOLDERS for p in (client / folder).rglob("*") if p.is_file()):
        name, size, sha = path.relative_to(client).as_posix(), path.stat().st_size, digest(path)
        if sha not in known:
            if name.startswith(OURS):
                asset = work / f"{sha[:8]}-{re.sub('[^A-Za-z0-9._-]', '_', path.name)}"
                try:
                    os.link(path, asset)
                except OSError:  # another drive
                    shutil.copy(path, asset)
                upload.append(asset)
                known[sha] = place.url(number, asset.name)
            else:
                known[sha] = link(path)
        files.append({"path": name, "size": size, "sha256": sha, "url": known[sha]})
    if not any(file["path"].startswith(OURS) for file in files):
        raise Stop(f"The pack's own mod is missing in {client}. Build the pack first.")

    old, code = last.get("launcher", {}), build.source()
    launcher = {"version": old.get("version", 0) + (old.get("source") != code), "source": code}
    exe = Path(build.build(work / "Minecraftio.exe", launcher["version"]))
    launcher |= {"sha256": digest(exe), "size": exe.stat().st_size, "url": place.url(number, exe.name)}
    upload.append(exe)  # always, so that the link to the newest one keeps working

    manifest = {"build": number, "version": version, "server": address, "launcher": launcher, **pieces(neoforge, last), "files": files, "news": last.get("news", [])}
    return manifest, upload


def write(manifest, news, work):
    if news:
        today = datetime.date.today()
        manifest["news"] = [{"version": manifest["version"], "date": f"{today.day} {today:%B}", "text": news}, *manifest["news"]][:10]
    path = work / "manifest.json"
    path.write_text(json.dumps(manifest, indent=1, ensure_ascii=False), "utf-8")
    return path


def changes(last, manifest):
    old, new = ({f["path"]: f["sha256"] for f in m.get("files", [])} for m in (last, manifest))
    lines = [("new      " if path not in old else "changed  ") + path for path in new if old.get(path) != new[path]] + ["removed  " + path for path in old if path not in new]
    if last.get("launcher", {}).get("version") != manifest["launcher"]["version"]:
        lines.append(f"changed  the launcher itself (now {manifest['launcher']['version']})")
    if last.get("server", "") != manifest["server"]:
        lines.append(f"changed  server address: {manifest['server'] or 'none'}")
    return lines


def running(server):
    """Java keeps its mods open, and Windows does not let an open one be renamed."""
    for jar in (server / "mods").glob("*.jar"):
        try:
            os.rename(jar, jar)
        except OSError:
            return True
    return False


def serve(pack, server, build_number):
    """Gives the server the same mods. Mods that are only the server's stay."""
    backup = server / "backups" / f"before-update-{build_number}-{time.strftime('%Y%m%d-%H%M%S')}"
    backup.mkdir(parents=True)
    for folder in ("mods", "world"):
        if (server / folder).exists():
            shutil.copytree(server / folder, backup / folder, ignore=shutil.ignore_patterns("session.lock"))
    note = server / "published.json"
    before = json.loads(note.read_text("utf-8")) if note.exists() else [jar.name for jar in (server / "mods").glob("minecraftio-*.jar")]
    now = [jar.name for jar in (pack / "mods").glob("*.jar")]
    (server / "mods").mkdir(exist_ok=True)
    for name in before:
        if name not in now:
            (server / "mods" / name).unlink(missing_ok=True)
    for name in now:
        shutil.copy(pack / "mods" / name, server / "mods" / name)
    for path in (pack / "config").rglob("*"):
        to = server / "config" / path.relative_to(pack / "config")
        if path.is_file() and not (to.exists() and to.stat().st_size == path.stat().st_size and digest(to) == digest(path)):
            to.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(path, to)
    note.write_text(json.dumps(now), "utf-8")
    return backup


def main():
    settings = json.loads((HERE / "publish.json").read_text("utf-8"))
    game, server = Path(settings["game"]), Path(settings["server_folder"]) if settings["server_folder"] else None
    client = game / "build/client"
    jars = list((client / "mods").glob("minecraftio-*.jar"))
    if len(jars) != 1:
        raise Stop(f"There should be exactly one minecraftio mod in {client / 'mods'}, there are {len(jars)}. Build the pack again.")
    made = jars[0].stat().st_mtime
    version = re.fullmatch(r"minecraftio-(.+)\.jar", jars[0].name)[1]
    neoforge = re.search(r"^neo_version=(\S+)", (game / "gradle.properties").read_text("utf-8"), re.M)[1]
    print(f"MINECRAFTIO {version}, built {time.strftime('%d %B %H:%M', time.localtime(made))}")
    if any(path.stat().st_mtime > made for path in (game / "src/main").rglob("*") if path.is_file()):
        print("Note: the code has changed since then. Those changes are not in this update until the pack is built again.")
    place = GitHub(settings["repo"])
    print("Comparing with what everybody has now...")
    last = place.last()
    with tempfile.TemporaryDirectory(dir=game / "build") as work:  # same drive, so big files need no copy
        work = Path(work)
        manifest, files = plan(client, last, place, version, neoforge, settings["server_address"] or last.get("server", ""), work)
        what = changes(last, manifest)
        if what:
            print("\nIn this update:\n  " + "\n  ".join(what))
            print(f"To upload: {sum(f.stat().st_size for f in files) / 1e6:.0f} MB")
            news = input("\nWhat is new, in a sentence or two (players see this in the launcher, empty for nothing):\n> ").strip()
        else:
            print("\nEverybody has this version already.")
        if server and input(f"Also update the server in {server}? [y/n] ").strip().lower() != "y":
            server = None
        if not (what or server) or input("Go ahead? [y/n] ").strip().lower() != "y":
            raise Stop("Nothing was changed.")
        while server and running(server):
            input("The server is still running. Type stop in its window, wait until it has closed, then press Enter here.")
        if what:
            files.append(write(manifest, news, work))
            print("Uploading...")
            place.put(manifest["build"], f"{version} (update {manifest['build']})", news or "Small changes.", files)
            print("Published. Open launchers get it within five minutes, all others when they are started.")
        if server:
            backup = serve(game / "build/server", server, manifest["build"] if what else last["build"])
            print(f"The server has it too. The old mods and a copy of the world are in {backup}\nStart the server again when you like.")


if __name__ == "__main__":
    try:
        main()
    except Stop as reason:
        sys.exit(f"\n{reason}")
    except (KeyboardInterrupt, EOFError):
        sys.exit("\nStopped.")
    except OSError as problem:
        sys.exit(f"\nThat did not work: {problem}")
