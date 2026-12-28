#!/usr/bin/env python3
"""Takes the list of servers and their channels that pdesk has made on this PC and leaves them in src/AceEngine/Maps, where they are compiled into the app: a fresh install has them all from the start.

Make the list first (pdesk --serve, Ajustes, Servidores, Actualizar) and then:

    python3 tools/extract_maps.py [folder of pdesk]
"""
import json
import os
import re
import sys

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "AceEngine", "Maps")
FEWEST = 100
ACCOUNT = re.compile(r"[?&](username|password)=|/get\.php|^https?://[^/]*@|^https?://[^/]+/(live/)?[^/]{4,}/[^/]{4,}/\d+(\.\w+)?$", re.I)      # as in ListFinder: they belong to somebody


def write(name, head, key, rows):
    """One row per line, so that git shows which ones change."""
    text = ",\n".join(json.dumps(r, ensure_ascii=False, separators=(",", ":"), sort_keys=True) for r in rows)
    head = json.dumps(head, separators=(",", ":"))[:-1]
    with open(os.path.join(OUT, name), "w", encoding="utf-8", newline="\n") as f:
        f.write(f'{head},"{key}":[\n{text}\n]}}\n')


def main():
    data = sys.argv[1] if len(sys.argv) > 1 else os.path.expanduser("~/.local/share/pdesk")
    with open(os.path.join(data, "macedonia-cache.json"), encoding="utf-8") as f:
        servers = json.load(f)
    with open(os.path.join(data, "server-channels.json"), encoding="utf-8") as f:
        channels = json.load(f)
    if not servers.get("complete") or len(servers["domains"]) < FEWEST:
        sys.exit("the list of servers is not whole: update it in pdesk first")
    if channels.get("of") != servers["updated_at"]:
        sys.exit("the channels are not of that list of servers: leave pdesk open until it has looked for them")
    rows = [r for r in channels["channels"] if not ACCOUNT.search(r[1])]
    os.makedirs(OUT, exist_ok=True)
    write("servidores.map", {"v": servers["v"], "updated_at": servers["updated_at"], "complete": True}, "domains", sorted(servers["domains"], key=lambda d: d["domain"]))
    write("canales.map", {"v": channels["v"], "of": channels["of"], "silent": sorted(channels["silent"])}, "channels", rows)
    print(f"{len(servers['domains'])} servers and {len(rows)} channels, of {servers['updated_at']}")


if __name__ == "__main__":
    main()
