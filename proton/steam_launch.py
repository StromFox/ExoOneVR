"""Steam library discovery and per-launch activation of Doorstop on Proton."""

from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

import install


OVERRIDE_RECORD = f"{install.MOD_DIR}/wine-override.json"
REGISTRY_KEY = br"[Software\\Wine\\AppDefaults\\EXO ONE.exe\\DllOverrides]"
WINHTTP = b'"winhttp"="native,builtin"'


def steam_clients():
    home = Path.home()
    steam = shutil.which("steam")
    if steam:
        roots = (home / ".steam/root", home / ".steam/steam",
                 Path(os.environ.get("XDG_DATA_HOME", home / ".local/share")) / "Steam")
        for root in dict.fromkeys(path.resolve() for path in roots if path.is_dir()):
            yield root, [steam]
    flatpak = shutil.which("flatpak")
    root = home / ".var/app/com.valvesoftware.Steam/.local/share/Steam"
    if flatpak and root.is_dir():
        yield root.resolve(), [flatpak, "run", "com.valvesoftware.Steam"]


def game_libraries(root):
    yield root
    folders = root / "steamapps/libraryfolders.vdf"
    if folders.is_file():
        for path in re.findall(r'^\s*"path"\s+"((?:[^"\\]|\\.)*)"', folders.read_text(encoding="utf-8-sig"), re.M):
            yield Path(path.replace(r"\\", "\\").replace(r'\"', '"'))


def installed_games(app_id):
    for root, command in steam_clients():
        for library in game_libraries(root):
            manifest = library / "steamapps" / f"appmanifest_{app_id}.acf"
            if not manifest.is_file():
                continue
            matches = re.findall(r'^\s*"installdir"\s+"([^"/\\]+)"', manifest.read_text(encoding="utf-8-sig"), re.M)
            if len(matches) == 1 and matches[0] not in (".", ".."):
                game = (manifest.parent / "common" / matches[0]).resolve()
                if (game / "EXO ONE.exe").is_file():
                    yield game, command


def steam_command(game, app_id):
    for installed, command in installed_games(app_id):
        if game == installed:
            return command
    raise ValueError("Steam could not find this game folder in its library list. Open Steam and check the installed game location.")


def compatdata(game, app_id):
    return game.parent.parent / "compatdata" / app_id


def registry_file(game, app_id):
    return compatdata(game, app_id) / "pfx/user.reg"


def require_prefix_idle(prefix):
    install.require_game_closed()
    if not sys.platform.startswith("linux"):
        return
    expected = os.fsencode(prefix.resolve())
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            if not (proc / "comm").read_bytes().startswith(b"wine"):
                continue
            entries = (proc / "environ").read_bytes().split(b"\0")
        except OSError:
            continue
        if any(value.startswith(b"WINEPREFIX=") and os.path.realpath(value[11:]) == expected for value in entries):
            raise ValueError("Exo One's Proton session is still shutting down. Wait a few seconds and try again.")


@contextmanager
def prefix_lock(game, app_id):
    registry = registry_file(game, app_id)
    for path in (compatdata(game, app_id), registry.parent, registry):
        install.check_link(path)
    if not registry.is_file():
        raise ValueError("Steam has not finished preparing Exo One's Proton prefix.")
    require_prefix_idle(registry.parent)
    if sys.platform.startswith("linux"):
        import fcntl

        lock_path = compatdata(game, app_id) / "pfx.lock"
        install.check_link(lock_path)
        with lock_path.open("a+b") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError as error:
                raise ValueError("Steam is still preparing Proton. Try again when Steam finishes.") from error
            require_prefix_idle(registry.parent)
            yield registry
    else:
        yield registry


def registry_edit(data, remove=False, created_key=False):
    """Edit only the winhttp value for EXO ONE.exe in a Wine user registry."""
    if not data.startswith(b"WINE REGISTRY Version 2"):
        raise ValueError("Exo One's Proton user registry has an unknown format.")
    lines = data.splitlines(keepends=True)
    key = REGISTRY_KEY.lower()
    headers = [i for i, line in enumerate(lines) if line.startswith(b"[")]
    matches = [i for i in headers if lines[i].strip().partition(b"]")[0].lower() + b"]" == key]
    if len(matches) > 1:
        raise ValueError("Exo One has duplicate Wine DLL override sections.")
    newline = b"\r\n" if b"\r\n" in data else b"\n"
    if not matches:
        if remove:
            return data, False
        timestamp = str(int(time.time())).encode("ascii")
        return data.rstrip(b"\r\n") + newline * 2 + REGISTRY_KEY + b" " + timestamp + newline + WINHTTP + newline, True
    start = matches[0]
    end = next((i for i in headers if i > start), len(lines))
    values = [i for i in range(start + 1, end)
              if re.match(br'^\s*"winhttp(?:\.dll)?"\s*=', lines[i], flags=re.I)]
    if len(values) > 1:
        raise ValueError("Exo One has duplicate winhttp DLL overrides.")
    if remove:
        if values and lines[values[0]].strip() == WINHTTP:
            del lines[values[0]]
            if created_key and all(not line.strip() or line.startswith(b"#time=") for line in lines[start + 1:end - 1]):
                del lines[start:end - 1]
        return b"".join(lines), False
    if values:
        order = lines[values[0]].partition(b"=")[2].strip().lower().strip(b'"')
        if order.replace(b" ", b"") not in (b"native", b"native,builtin"):
            raise ValueError("Exo One already has a conflicting winhttp DLL override in its Proton prefix.")
        return data, False
    index = start + 1
    if index < end and lines[index].startswith(b"#time="):
        index += 1
    lines.insert(index, WINHTTP + newline)
    return b"".join(lines), False


def ensure_override(game, app_id):
    record = install.game_path(game, OVERRIDE_RECORD)
    with prefix_lock(game, app_id) as registry:
        original = registry.read_bytes()
        updated, created_key = registry_edit(original)
        if original == updated:
            return
        if not record.exists():
            install.write_file(record, json.dumps({"created_key": created_key}).encode("ascii"))
        if registry.read_bytes() != original:
            raise ValueError("Proton changed the registry during setup. Try again after the game closes.")
        install.write_file(registry, updated)


def remove_override(game, app_id):
    record = install.game_path(game, OVERRIDE_RECORD)
    if not record.exists():
        return
    if registry_file(game, app_id).exists():
        with prefix_lock(game, app_id) as registry:
            original = registry.read_bytes()
            created_key = json.loads(record.read_text(encoding="ascii")).get("created_key") is True
            updated, _ = registry_edit(original, remove=True, created_key=created_key)
            if updated != original:
                if registry.read_bytes() != original:
                    raise ValueError("Proton changed the registry during uninstall. Try again after the game closes.")
                install.write_file(registry, updated)
    record.unlink()


def launch(game, metadata):
    app_id = metadata["AppId"]
    client = steam_command(game, app_id)
    install.validate_game(game, metadata)
    if not registry_file(game, app_id).exists():
        install.require_game_closed()
        subprocess.Popen([*client, "-applaunch", app_id], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        return "Steam is preparing Proton. Close the game once it opens, then select Launch VR again."
    with install.installation_lock(game):
        shared = install.normalize(metadata["SharedFiles"])
        state = install.read_state(game, shared)
        if state.get(install.PLUGIN) != [metadata["PluginHash"].lower()] or install.PRELOADER not in state:
            raise ValueError("Install this version of Exo One VR first.")
        expected = {name: hashes[-1] for name, hashes in state.items()}
        expected.update(shared)
        for name, fingerprint in expected.items():
            path = install.game_path(game, name)
            if not path.is_file() or install.file_hash(path) != fingerprint:
                raise ValueError(f"The installed VR file needs repair: {name}")
        ensure_override(game, app_id)
        subprocess.Popen([*client, "-applaunch", app_id, *install.VR_ARGUMENTS],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return "Launch sent to Steam."
