#!/usr/bin/env python3
"""Gets the keys of the films (posters: TMDB; subtitles: OpenSubtitles) into the configuration, once for all the devices.

  python3 tools/setup_keys.py                     # asks for what is missing and saves it in ~/p-config.json
  python3 tools/setup_keys.py --android           # and builds the apk with them inside (deploy-android.sh --embed-config)
  python3 tools/setup_keys.py --tv <tv-ip>        # and installs on the TV with them (deploy.sh --config)

It opens the page of each service: log in there, copy the key and paste it here. The keys are checked with the service, never shown, and saved in a file only its owner can read, outside
the repository. What has already been saved is not asked for again, so the same command serves for every build. --replace asks for them anyway.

Whoever uses the app does nothing: it goes with the keys and with the address ("keysUrl") of a file, p-keys.json, that it reads by itself to have them up to date. To change a key, change
that file (this command says how): the installed apps pick it up. --no-url leaves the address out: then a new key needs a new installation.
"""
import argparse
import getpass
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
import webbrowser

REPO = pathlib.Path(__file__).resolve().parent.parent
GOOD, BAD, UNKNOWN = "good", "bad", "unknown"


class NoRedirect(urllib.request.HTTPRedirectHandler):
    """The key does not travel to another server."""

    def redirect_request(self, *args):
        return None


def ask(url, headers):
    """GOOD, BAD (the service itself refuses the key) or UNKNOWN (it could not be checked)."""
    request = urllib.request.Request(url, headers={"User-Agent": "setup-keys v1.0", "Accept": "application/json", **headers})
    try:
        with urllib.request.build_opener(NoRedirect).open(request, timeout=20) as answer:
            json.loads(answer.read(1 << 20))
            return GOOD
    except urllib.error.HTTPError as error:
        try:
            refused = error.code in (401, 403) and isinstance(json.loads(error.read(1 << 16)), dict)       # and not the page of a firewall
        except (ValueError, OSError):
            refused = False
        return BAD if refused else UNKNOWN
    except (OSError, ValueError):
        return UNKNOWN


def check_tmdb(key):
    url = "https://api.themoviedb.org/3/configuration"
    return ask(url, {"Authorization": "Bearer " + key}) if "." in key else ask(url + "?api_key=" + key, {})


def check_opensubtitles(key):
    return ask("https://api.opensubtitles.com/api/v1/subtitles?languages=es&query=nosferatu", {"Api-Key": key})


SERVICES = [
    ("tmdbKey", "TMDB (opcional: el catálogo funciona sin ella)", "https://www.themoviedb.org/settings/api", "en tu cuenta, Ajustes > API", check_tmdb),
    ("openSubtitlesKey", "OpenSubtitles (subtítulos)", "https://www.opensubtitles.com/en/consumers", "en tu cuenta, API consumers", check_opensubtitles),
]


def read(path):
    if not path.exists():
        return {}
    try:
        config = json.loads(path.read_text(encoding="utf-8"))
    except ValueError:
        config = None
    if not isinstance(config, dict):
        sys.exit("%s no es un JSON válido: corrígelo o indica otro archivo con --config" % path)
    return config


def save(path, config):
    """All or nothing, and readable only by its owner (mkstemp makes it so)."""
    handle, temporary = tempfile.mkstemp(prefix=".p-config-", dir=path.parent)
    try:
        with os.fdopen(handle, "w", encoding="utf-8") as f:
            json.dump(config, f, ensure_ascii=False, indent=2)
            f.write("\n")
        os.replace(temporary, path)
    except BaseException:
        os.unlink(temporary)
        raise


def get_key(name, page, where, check):
    """The key that the user pastes, or None if it is left for another time."""
    print("  Se abre %s\n  Inicia sesión (o crea la cuenta), pide la clave si aún no la tienes y cópiala.\n  Si la página no es esa: %s." % (page, where))
    webbrowser.open(page)
    while True:
        key = getpass.getpass("  Pega aquí la clave (no se verá) y pulsa Intro; vacío = más tarde: ").strip()
        if not key:
            return None
        if not re.fullmatch(r"[A-Za-z0-9._-]{16,1024}", key):          # the same as TmdbClient.IsKey
            print("  Eso no parece una clave: cópiala entera, sin espacios.")
            continue
        state = check(key)
        if state == BAD:
            print("  %s no acepta esa clave. Prueba otra vez." % name)
            continue
        print("  Clave comprobada: funciona." if state == GOOD else "  Guardada, pero no se ha podido comprobar: el servicio no responde bien ahora mismo.")
        return key


def raw_address(text, name):
    """The address of the last version of the file, from what the browser shows for a gist (its page, or the "Raw" button, which is tied to one version)."""
    gist = re.fullmatch(r"https://gist\.github(?:usercontent)?\.com/([A-Za-z0-9-]+)/([0-9a-f]{20,40})(?:[/#?].*)?", text)
    return "https://gist.githubusercontent.com/%s/%s/raw/%s" % (gist.group(1), gist.group(2), name) if gist else text


def published(url):
    """The keys in that address, or None if they cannot be read."""
    try:
        with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "setup-keys v1.0", "Cache-Control": "no-cache"}), timeout=20) as answer:
            keys = json.loads(answer.read(1 << 14))
            return keys if isinstance(keys, dict) else None
    except (OSError, ValueError):
        return None


def share(path, config):
    """The file that the installed apps read, and its address."""
    keys = {field: config[field] for field, *_ in SERVICES if config.get(field)}
    print("\nActualización automática")
    if not keys:
        print("  Aún no hay ninguna clave que publicar.")
        return
    url = config.get("keysUrl")
    if url and published(url) == keys:
        print("  Las aplicaciones ya leen estas claves solas.")
        return
    file = path.parent / "p-keys.json"
    save(file, keys)
    if url:
        print("  Las claves publicadas no son estas. Edita tu gist y sustituye su contenido por el de %s\n  (si acabas de hacerlo, tarda unos minutos en verse)." % file)
        return
    print("  Para que las aplicaciones cojan solas las claves nuevas, el archivo %s\n  tiene que estar en una dirección que solo conozcan ellas. Se abre gist.github.com: arrastra" % file)
    print("  ahí el archivo, pulsa «Create secret gist» (secreto, no público) y copia la dirección de la página.")
    webbrowser.open("https://gist.github.com/")
    while True:
        text = input("  Pega aquí la dirección y pulsa Intro; vacío = más tarde: ").strip()
        if not text:
            return
        url = raw_address(text, file.name)
        if not url.startswith("https://"):
            print("  Tiene que empezar por https://")
        elif published(url) != keys:
            print("  Ahí no están las claves. Comprueba que el archivo se llama %s." % file.name)
        else:
            config["keysUrl"] = url
            save(path, config)
            print("  Listo: las aplicaciones leerán las claves de ahí.")
            return


def main():
    parser = argparse.ArgumentParser(description="Claves de TMDB y OpenSubtitles para P!")
    parser.add_argument("--config", type=pathlib.Path, default=pathlib.Path.home() / "p-config.json", help="archivo de configuración (por defecto, ~/p-config.json)")
    parser.add_argument("--replace", action="store_true", help="pedir las claves aunque ya estén")
    parser.add_argument("--no-url", action="store_true", help="no preparar la actualización automática de las claves")
    parser.add_argument("--android", action="store_true", help="generar después el apk con las claves dentro")
    parser.add_argument("--tv", metavar="IP", help="instalar después en la tele Samsung")
    args = parser.parse_args()
    path = args.config.expanduser().resolve()
    if path == REPO or REPO in path.parents:
        sys.exit("El archivo no puede estar dentro del repositorio, que es público: usa otra carpeta")
    if not path.parent.is_dir():
        sys.exit("No existe la carpeta %s" % path.parent)
    config = read(path)

    for field, name, page, where, check in SERVICES:
        print("\n" + name)
        saved = config.get(field)
        if saved and isinstance(saved, str) and not args.replace:
            state = check(saved.strip())
            if state != BAD:
                print("  Ya está guardada" + (" y funciona." if state == GOOD else "; ahora no se ha podido comprobar."))
                continue
            print("  La clave guardada ya no vale.")
        key = get_key(name, page, where, check)
        if key:
            config[field] = key
            save(path, config)                                           # one by one: stopping halfway does not lose the first one

    if not args.no_url:
        share(path, config)
    missing = [name for field, name, *_ in SERVICES if not config.get(field)]
    print("\nConfiguración: %s%s" % (path, "" if not missing else "\nSin clave, de momento: " + ", ".join(missing)))
    if args.android:
        subprocess.run([str(REPO / "deploy-android.sh"), "--build-only", "--embed-config", str(path)], check=True)
    if args.tv:
        subprocess.run([str(REPO / "deploy.sh"), args.tv, "--config", str(path)], check=True)
    if not args.android and not args.tv:
        print("Para llevarla a la app: python3 tools/setup_keys.py --android   o   --tv <ip-de-la-tele>")


if __name__ == "__main__":
    try:
        main()
    except (KeyboardInterrupt, EOFError):
        sys.exit("\nCancelado. Lo que ya se había comprobado está guardado.")
    except subprocess.CalledProcessError as error:
        sys.exit("No se ha podido terminar la instalación (código %d): mira el mensaje de arriba." % error.returncode)
