#!/usr/bin/env python3
"""Reference server for P!: films (GET /search) and channels (GET /channels) from a JSON file, and a directory of servers (GET /v1/list).
Protocol: README.md, "Movie servers" and "Server directory".

  python3 tools/movie_server.py                                  # the sample catalog, only for this PC
  python3 tools/movie_server.py --catalog mine.json --host 0.0.0.0 --port 8090      # for the TV: visible to the whole network
  python3 tools/movie_server.py --servers mine.json              # the directory lists the servers of {"domains": [...]}; without it, only this one

It has no authentication: do not expose it to the Internet as it is.
"""
import argparse
import datetime
import json
import pathlib
import unicodedata
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit


def words(text):
    text = "".join(c for c in unicodedata.normalize("NFD", text.lower()) if not unicodedata.combining(c))
    return "".join(c if c.isalnum() else " " for c in text).split()


def number(params, name, default):
    text = params.get(name, [""])[0]
    return int(text) if text.isascii() and text.isdigit() else default


def search(catalog, params):
    wanted = words(params.get("title", [""])[0])
    if not wanted:
        return []
    found = []
    for item in catalog:
        have = words(item.get("title", ""))
        if not all(w in have for w in wanted):
            continue
        if any(k in params and str(item.get(k, "")) != params[k][0] for k in ("year", "season", "episode")):
            continue
        found.append(item)
    return found[: number(params, "limit", 40)]


def channels(catalog, params):
    wanted = words(params.get("query", [""])[0])
    return [c for c in catalog if wanted and all(w in words(c.get("name", "")) for w in wanted)][:200]


def row(domain, category, path, query_param):
    """A server of the directory: "torrent" is films and "iptv", channels. The platform "p" says that it speaks the protocol of P!; the app skips the rest."""
    return {
        "domain": domain, "ip": [], "status": "alive", "seen_at": None, "categories": [category], "platform": "p",
        "entry_points": [{"type": "search", "method": "GET", "path": path, "params": [query_param], "query_param": query_param}], "proxy": None,
    }


def directory(rows, params):
    """The filters: category (torrent, iptv or all, several with commas), contains, status and entry_point."""
    wanted = params.get("category", ["all"])[0].split(",")
    text, status, entry = (params.get(k, [""])[0] for k in ("contains", "status", "entry_point"))
    found = [
        r for r in rows
        if ("all" in wanted or set(wanted) & set(r.get("categories", [])))
        and text in r.get("domain", "")
        and (not status or r.get("status") == status)
        and (not entry or any(e.get("type") == entry for e in r.get("entry_points", [])))
    ]
    return {"updated_at": datetime.datetime.now(datetime.timezone.utc).isoformat(), "total": len(found), "domains": found}


def make_handler(path, servers=None):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            url = urlsplit(self.path)
            params = parse_qs(url.query)
            try:  # the files are read every time: they can be edited while running
                if url.path.endswith("/v1/list"):
                    me = self.headers.get("Host", "")
                    rows = json.loads(servers.read_text(encoding="utf-8"))["domains"] if servers else [row(me, "torrent", "/search", "title"), row(me, "iptv", "/channels", "query")]
                    return self.reply(200, directory(rows, params))
                if url.path.endswith("/search"):
                    return self.reply(200, {"results": search(json.loads(path.read_text(encoding="utf-8"))["results"], params)})
                if url.path.endswith("/channels"):
                    return self.reply(200, {"results": channels(json.loads(path.read_text(encoding="utf-8")).get("channels", []), params)})
            except (OSError, ValueError, KeyError, TypeError, AttributeError) as ex:
                self.log_error("data: %s", ex)
                return self.reply(500, {"error": "the data cannot be read"})
            self.reply(404, {"error": "not found"})

        def reply(self, code, obj):
            body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    return Handler


if __name__ == "__main__":
    here = pathlib.Path(__file__).resolve().parent
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--catalog", type=pathlib.Path, default=here / "movies.sample.json")
    ap.add_argument("--servers", type=pathlib.Path, help="JSON file with the rows of the directory")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8090)
    args = ap.parse_args()
    print(f"http://{args.host}:{args.port}/search?title=sintel   catalog: {args.catalog}", flush=True)
    print(f"http://{args.host}:{args.port}/v1/list   directory: {args.servers or 'only this server'}", flush=True)
    try:
        ThreadingHTTPServer((args.host, args.port), make_handler(args.catalog, args.servers)).serve_forever()
    except KeyboardInterrupt:
        pass
