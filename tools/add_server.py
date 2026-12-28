#!/usr/bin/env python3
"""Adds a movie server to the configuration ("movieServers"), or changes its address if one with that name is already there. The rest of the file is left as it is.

  python3 tools/add_server.py <name> <address>        # address: host:port or URL, without /search. Saved in ~/p-config.json
  python3 tools/add_server.py <name> --remove

It only writes the file: nothing is asked to the server. From a TV or a phone, 127.0.0.1 is the device itself: use the address of the PC on the home network.
"""
import argparse
import pathlib
import sys
import urllib.parse

from setup_keys import REPO, read, save


def valid(address):
    """The same that ServerMovieSource.TryParseAddress takes: without a scheme it is http."""
    try:
        url = urllib.parse.urlsplit(address if "://" in address else "http://" + address)
        url.port                                                         # raises if it is not a number or is out of range
    except ValueError:
        return False
    return url.scheme in ("http", "https") and bool(url.hostname) and not any(c.isspace() or c in "<>" for c in address)


def main():
    parser = argparse.ArgumentParser(description="Servidores de películas de P!")
    parser.add_argument("name", help="nombre con el que sale en la app")
    parser.add_argument("address", nargs="?", help="host:puerto o URL, sin /search")
    parser.add_argument("--remove", action="store_true", help="quitarlo de la configuración")
    parser.add_argument("--config", type=pathlib.Path, default=pathlib.Path.home() / "p-config.json", help="archivo de configuración (por defecto, ~/p-config.json)")
    args = parser.parse_args()
    path = args.config.expanduser().resolve()
    if path == REPO or REPO in path.parents:
        sys.exit("El archivo no puede estar dentro del repositorio: usa otra carpeta")
    if args.remove == bool(args.address):
        sys.exit("Indica la dirección del servidor, o --remove para quitarlo")
    if args.address and not valid(args.address):
        sys.exit("Dirección no válida: %s" % args.address)

    config = read(path)
    servers = config.get("movieServers", [])
    if not isinstance(servers, list):
        sys.exit("\"movieServers\" no es una lista en %s: corrígelo antes" % path)
    servers = [s for s in servers if not (isinstance(s, dict) and s.get("name") == args.name)]
    if args.address:
        servers.append({"name": args.name, "url": args.address})
    config["movieServers"] = servers
    save(path, config)
    print("%s: %s" % (path, "quitado " + args.name if args.remove else args.name + " -> " + args.address))


if __name__ == "__main__":
    main()
