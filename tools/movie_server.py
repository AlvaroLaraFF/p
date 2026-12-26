#!/usr/bin/env python3
"""Reference movie server for P!: answers GET /search from a JSON file. Protocol: README.md, "Movie servers".

  python3 tools/movie_server.py                                  # the sample catalog, only for this PC
  python3 tools/movie_server.py --catalog mine.json --host 0.0.0.0 --port 8090      # for the TV: visible to the whole network

It has no authentication: do not expose it to the Internet as it is.
"""
import argparse
import json
import pathlib
import unicodedata
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit


def words(text):
    text = "".join(c for c in unicodedata.normalize("NFD", text.lower()) if not unicodedata.combining(c))
    return "".join(c if c.isalnum() else " " for c in text).split()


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
    limit = params.get("limit", ["40"])[0]
    return found[: int(limit) if limit.isdigit() else 40]


def make_handler(path):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            url = urlsplit(self.path)
            if not url.path.endswith("/search"):
                return self.reply(404, {"error": "not found"})
            try:
                catalog = json.loads(path.read_text(encoding="utf-8"))["results"]  # read every time: it can be edited while running
            except (OSError, ValueError, KeyError, TypeError) as ex:
                self.log_error("catalog: %s", ex)
                return self.reply(500, {"error": "the catalog cannot be read"})
            self.reply(200, {"results": search(catalog, parse_qs(url.query))})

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
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8090)
    args = ap.parse_args()
    print(f"http://{args.host}:{args.port}/search?title=sintel   catalog: {args.catalog}", flush=True)
    try:
        ThreadingHTTPServer((args.host, args.port), make_handler(args.catalog)).serve_forever()
    except KeyboardInterrupt:
        pass
