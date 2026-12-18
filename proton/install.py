"""Install the Windows Exo One VR mod for Steam Proton."""

import argparse
from contextlib import contextmanager, nullcontext
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import sys
import tarfile
import tempfile
from urllib.request import urlopen
import zipfile


PACKAGE = Path(__file__).resolve().parent
MOD_DIR = "ExoOneVR-Proton"
BEP_ROOT = f"{MOD_DIR}/BepInEx"
STATE = f"{MOD_DIR}/install.json"
CORE = f"{BEP_ROOT}/core/"
PLUGIN = f"{BEP_ROOT}/plugins/ExoOneVR/ExoOneVR.dll"
CORE_NAME = re.compile(r"[A-Za-z0-9_.-]+\.(dll|xml)\Z")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
MAX_ARCHIVE = 64 * 1024 * 1024
PRELOADER = CORE + "BepInEx.Preloader.dll"
VR_ARGUMENTS = ("--doorstop-enabled", "true", "--doorstop-target-assembly", PRELOADER)
VR_OPTIONS = f'WINEDLLOVERRIDES="winhttp=n,b" %command% --doorstop-enabled true --doorstop-target-assembly "{PRELOADER}"'
INSTALL_ERRORS = (OSError, ValueError, KeyError, tarfile.TarError, zipfile.BadZipFile)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_hash(path):
    h = hashlib.sha256()
    with path.open("rb") as file:
        for chunk in iter(lambda: file.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def check_link(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return
    if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
        raise ValueError(f"Path crosses a symbolic link or junction: {path}")


def game_path(game, relative):
    parts = PurePosixPath(relative).parts
    if not parts or relative.startswith("/") or "\\" in relative or ".." in parts:
        raise ValueError(f"Invalid package path: {relative}")
    for part in parts:
        parent = game
        game = game / part
        check_link(game)
        if not game.exists() and parent.is_dir():
            for existing in parent.iterdir():
                if existing.name.casefold() == part.casefold():
                    raise ValueError(f"File or folder has different casing: {existing}")
    return game


def normalize(files):
    return {name.replace("\\", "/"): value.lower() for name, value in files.items()}


def validate_game(game, metadata):
    if game.parent.name.casefold() != "common":
        raise ValueError("Select the Exo One game folder under steamapps/common.")
    app_id = metadata["AppId"]
    manifest = game.parent.parent / f"appmanifest_{app_id}.acf"
    check_link(manifest)
    contents = manifest.read_text(encoding="utf-8-sig")
    expected = {"appid": app_id, "buildid": metadata["SteamBuild"], "installdir": game.name}
    for key, value in expected.items():
        if re.findall(rf'^\s*"{key}"\s+"([^"]+)"', contents, flags=re.M) != [value]:
            raise ValueError(f"Steam manifest does not match Exo One build {metadata['SteamBuild']}.")
    for name, expected_hash in normalize(metadata["GameFiles"]).items():
        path = game_path(game, name)
        if not path.is_file() or file_hash(path) != expected_hash:
            raise ValueError(f"{name} does not match Steam build {metadata['SteamBuild']}.")


def require_game_closed():
    if not sys.platform.startswith("linux"):
        return
    for process in Path("/proc").glob("[0-9]*"):
        try:
            name = (process / "comm").read_text(errors="replace").strip()
        except OSError:
            continue
        if name.casefold() == "exo one.exe":
            raise ValueError("Close Exo One before changing the VR installation.")


@contextmanager
def installation_lock(game):
    path = game_path(game, f"{MOD_DIR}/.install.lock")
    path.parent.mkdir(exist_ok=True)
    with path.open("a+b") as lock:
        try:
            if os.name == "nt":
                import msvcrt

                lock.seek(0)
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl

                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            raise ValueError("Another Exo One VR setup is running.") from error
        yield


def archive_path(name, spec, directory, download, report):
    path = directory / name
    if download:
        report(f"Downloading {name}...")
        with urlopen(spec["Url"], timeout=30) as response, path.open("wb") as output:
            if not response.geturl().startswith("https://"):
                raise ValueError(f"Unexpected download URL for {name}.")
            data = response.read(MAX_ARCHIVE + 1)
            if len(data) > MAX_ARCHIVE:
                raise ValueError(f"Archive is too large: {name}")
            output.write(data)
    if file_hash(path) != spec["Hash"].lower():
        raise ValueError(f"SHA-256 check failed for {name}.")
    return path


def prepare_files(metadata, archives, report):
    plugin = (PACKAGE / "ExoOneVR.dll").read_bytes()
    if digest(plugin) != metadata["PluginHash"].lower():
        raise ValueError("SHA-256 check failed for the bundled ExoOneVR.dll.")
    source_dir = nullcontext(archives) if archives is not None else tempfile.TemporaryDirectory(prefix="exo-one-vr-")
    with source_dir as source:
        source = Path(source)
        specs = metadata["Dependencies"]
        bep_name = next(name for name in specs if name.startswith("BepInEx_"))
        xr_name = next(name for name in specs if name.startswith("com.unity.xr.openxr-"))
        bep_path = archive_path(bep_name, specs[bep_name], source, archives is None, report)
        xr_path = archive_path(xr_name, specs[xr_name], source, archives is None, report)
        with zipfile.ZipFile(bep_path) as bep, tarfile.open(xr_path, "r:gz") as xr:
            disabled = bep.read("doorstop_config.ini")
            disabled, count = re.subn(rb"(?m)^enabled[ \t]*=[ \t]*true[ \t]*(?=\r?$)", b"enabled = false", disabled)
            if count != 1:
                raise ValueError("Could not disable Doorstop for flatscreen launches.")
            shared = {
                "doorstop_config.ini": disabled,
                "EXO ONE_Data/Plugins/x86_64/UnityOpenXR.dll":
                    xr.extractfile("package/Runtime/windows/x64/UnityOpenXR.dll").read(),
                "EXO ONE_Data/Plugins/x86_64/openxr_loader.dll":
                    xr.extractfile("package/RuntimeLoaders/windows/x64/openxr_loader.dll").read(),
                "EXO ONE_Data/UnitySubsystems/UnityOpenXR/UnitySubsystemsManifest.json":
                    xr.extractfile("package/Runtime/UnitySubsystemsManifest.json").read(),
                "winhttp.dll": bep.read("winhttp.dll"),
            }
            managed = {
                CORE + name.removeprefix("BepInEx/core/"): bep.read(name)
                for name in bep.namelist()
                if name.startswith("BepInEx/core/") and CORE_NAME.fullmatch(name.removeprefix("BepInEx/core/"))
            }
    if PRELOADER not in managed:
        raise ValueError("BepInEx preloader is missing from the dependency.")
    if {name: digest(data) for name, data in shared.items()} != normalize(metadata["SharedFiles"]):
        raise ValueError("The prepared game files do not match the release.")
    managed[PLUGIN] = plugin
    return managed, shared


def write_file(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    file = tempfile.NamedTemporaryFile(dir=path.parent, delete=False)
    staging = Path(file.name)
    try:
        with file:
            file.write(data)
        staging.replace(path)
    finally:
        staging.unlink(missing_ok=True)


def managed_name(name):
    return name == PLUGIN or (name.startswith(CORE) and CORE_NAME.fullmatch(name[len(CORE):]))


def read_state(game, shared):
    path = game_path(game, STATE)
    if not path.exists():
        return {}
    state = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(state, dict):
        raise ValueError("Invalid Proton installation record.")
    for name, hashes in state.items():
        if not (name in shared or managed_name(name)) or not isinstance(hashes, list) or not hashes:
            raise ValueError("Invalid file entry in the Proton installation record.")
        if any(not isinstance(value, str) or not SHA256.fullmatch(value) for value in hashes):
            raise ValueError("Invalid file hash in the Proton installation record.")
        if name in shared and hashes != [shared[name]]:
            raise ValueError("Invalid shared file record.")
    return state


def install(game, metadata, archives=None, report=print):
    report("Verifying the Steam build...")
    validate_game(game, metadata)
    managed, shared = prepare_files(metadata, archives, report)
    report("Installing VR files...")
    shared_hashes = normalize(metadata["SharedFiles"])
    with installation_lock(game):
        require_game_closed()
        previous = read_state(game, shared_hashes)
        pending = dict(previous)
        updates = {}
        for name, data in {**managed, **shared}.items():
            path = game_path(game, name)
            expected = digest(data)
            current = file_hash(path) if path.exists() else None
            if current is not None and current != expected and current not in previous.get(name, ()):
                raise ValueError(f"An existing file differs from the mod payload: {path}")
            if name in shared and current == expected and name not in previous:
                continue
            pending[name] = sorted({expected, *previous.get(name, ())})
            if current != expected:
                updates[name] = data
        state = game_path(game, STATE)
        # Record ownership first so an interruption can be repaired or uninstalled.
        write_file(state, json.dumps(pending, indent=2).encode("utf-8"))
        for name, data in updates.items():
            write_file(game_path(game, name), data)
        final = dict(previous)
        final.update({name: [digest(data)] for name, data in {**managed, **shared}.items() if name in pending})
        write_file(state, json.dumps(final, indent=2).encode("utf-8"))
def uninstall(game, metadata, before_remove=None):
    if not game_path(game, STATE).is_file():
        raise ValueError("No Exo One VR Proton installation record was found in this game folder.")
    with installation_lock(game):
        require_game_closed()
        state = read_state(game, normalize(metadata["SharedFiles"]))
        owned = [(game_path(game, name), hashes) for name, hashes in state.items()]
        for path, hashes in owned:
            if path.exists() and file_hash(path) not in hashes:
                raise ValueError(f"Uninstall found a changed file and left it in place: {path}")
        if before_remove is not None:
            before_remove()
        proxy = game / "winhttp.dll"
        for path, _ in sorted(owned, key=lambda entry: entry[0] != proxy):
            path.unlink(missing_ok=True)
        game_path(game, STATE).unlink()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("install", "uninstall"))
    parser.add_argument("game", type=Path, help="Exo One's Steam game folder")
    parser.add_argument("--archives", type=Path, help="use local copies of the two pinned dependency archives")
    args = parser.parse_args()
    try:
        metadata = json.loads((PACKAGE / "payload.json").read_text(encoding="utf-8-sig"))
        game = args.game.resolve(strict=True)
        if not game.is_dir():
            raise ValueError("Select Exo One's Steam game directory.")
        if args.action == "install":
            install(game, metadata, args.archives)
            print(f"Exo One VR {metadata['Version']} is installed. Set these Steam Launch Options and start the game:")
            print(VR_OPTIONS)
        else:
            # The graphical and command-line installers share the same installation record.
            if game_path(game, f"{MOD_DIR}/wine-override.json").exists():
                from steam_launch import remove_override

                uninstall(game, metadata, lambda: remove_override(game, metadata["AppId"]))
            else:
                uninstall(game, metadata)
            print("Exo One VR Proton files were removed. Remove any manual VR arguments from Steam Launch Options.")
            print(f"Settings and logs are retained in {game / BEP_ROOT}.")
        return 0
    except INSTALL_ERRORS as error:
        print(f"Exo One VR setup: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
