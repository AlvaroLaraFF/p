#!/usr/bin/env python3
"""
Prueba la composición de búsqueda contra servidores de Macedonia.
Coge hasta 20 servidores con recipe search, lanza la búsqueda y analiza la ESTRUCTURA
de la respuesta (formato, número de resultados), sin mirar valores ni dominios.

Uso:
    python3 tools/probe_macedonia.py [--url 127.0.0.1:8080] [--query test] [--max 20] [--timeout 10]
"""
import argparse, json, sys, time, urllib.request, urllib.parse, urllib.error, ssl, re
from concurrent.futures import ThreadPoolExecutor, as_completed

ctx = ssl.create_default_context()
ctx.check_hostname = False
ctx.verify_mode = ssl.CERT_NONE

def fetch(url, timeout=10):
    req = urllib.request.Request(url, headers={"User-Agent": "probe/1.0", "Accept": "*/*"})
    with urllib.request.urlopen(req, timeout=timeout, context=ctx) as r:
        return r.status, r.read(2 * 1024 * 1024).decode("utf-8", errors="replace")

def classify(text):
    if not text or not text.strip():
        return "empty", 0, 0
    t = text.lstrip()
    if t[0] in "{[":
        try:
            obj = json.loads(t)
        except json.JSONDecodeError:
            return "bad_json", 0, 0
        if isinstance(obj, list):
            return "json_array", len(obj), 0
        if isinstance(obj, dict):
            for key in ("results", "items", "data", "list", "domains", "entries",
                        "channels", "torrents", "releases", "movies", "series", "streams"):
                if key in obj and isinstance(obj[key], list):
                    return f"json.{key}", len(obj[key]), 0
            return "json_object", len(obj), 0
        return "json_other", 0, 0
    if t.startswith("#EXTM3U") or t.startswith("#EXTINF"):
        lines = [l for l in t.split("\n") if l.strip() and not l.strip().startswith("#")]
        return "m3u", len(lines), 0
    if "<" in t and ">" in t:
        seen = set()
        # Direct .torrent/m3u8/magnet in href (quoted or not)
        for m in re.finditer(r'href\s*=\s*["\']?([^"\'\s>]*\.torrent[^"\'\s>]*)', t, re.I):
            seen.add(m.group(1))
        for m in re.finditer(r'(?:href|data-href|data-url|data-magnet|value)\s*=\s*["\']?(magnet:\?[^"\'\s>]+)', t, re.I):
            seen.add(m.group(1))
        # Magnets anywhere in text/JS
        for m in re.finditer(r'magnet:\?xt=urn:btih:[a-fA-F0-9]{32,40}[^"\'\s<]*', t, re.I):
            seen.add(m.group(0))
        # Detail page links with torrent/download/details paths
        for m in re.finditer(r'<a\b[^>]*href\s*=\s*["\']?(/[^"\'\s>]*(?:torrent|download|details?|release|magnet)[^"\'\s>]*)["\'\s>][^>]*>[^<]{2,120}</a>', t, re.I):
            seen.add(m.group(1))
        # Stream links
        for m in re.finditer(r'https?://[^\s"\'<>]+\.m3u8?(?:\?[^\s"\'<>]*)?', t, re.I):
            seen.add(m.group(0))
        # Heuristic: links near torrent/magnet/size keywords (same as C# adapter)
        heuristic = 0
        if len(seen) == 0 and 'torrent' in t.lower():
            skip = re.compile(r'^/(css|js|img|static|favicon)|\.(?:css|js|png|jpg|gif|ico|svg)$', re.I)
            size_re = re.compile(r'\d+(?:\.\d+)?\s*(?:GB|MB|GiB|MiB|KB|TB)', re.I)
            quality_re = re.compile(r'(?:720|1080|2160|4k|hd|bluray|dvdrip|webrip|webdl|bdrip|hdtv|cam|ts)', re.I)
            for m in re.finditer(r'<a\b[^>]*href\s*=\s*["\']?(/[^"\'\s>]+)["\'\s>][^>]*>([^<]{4,200})</a>', t, re.I):
                path = m.group(1)
                title = m.group(2).strip()
                if path == '/' or len(path) < 3 or skip.search(path):
                    continue
                ctx_start = max(0, m.start() - 300)
                ctx = t[ctx_start:m.end() + 300]
                near = ('torrent' in ctx.lower() or 'magnet' in ctx.lower()
                        or size_re.search(ctx) is not None or quality_re.search(title) is not None)
                if near and path not in seen:
                    seen.add(path)
                    heuristic += 1
        return "html", len(seen), heuristic
    lines = [l for l in t.split("\n") if l.strip()]
    return "text", len(lines), 0

def compose_url(entry, query):
    eps = entry.get("entry_points", [])
    for ep in eps:
        if ep.get("type") == "search" and ep.get("method", "GET") == "GET" and ep.get("query_param"):
            domain = ep.get("host") or entry["domain"]
            scheme = "https" if ":443" in domain else "http"
            if "://" not in domain:
                domain = f"{scheme}://{domain}"
            path = ep["path"].lstrip("/")
            qp = ep["query_param"]
            if "{query}" in path or "{title}" in path:
                path = path.replace("{query}", urllib.parse.quote(query)).replace("{title}", urllib.parse.quote(query))
                return f"{domain}/{path}", ep
            sep = "&" if "?" in path else "?"
            return f"{domain}/{path}{sep}{qp}={urllib.parse.quote(query)}", ep
    return None, None

def probe_one(entry, query, timeout):
    url, recipe = compose_url(entry, query)
    if not url:
        return {"error": "no recipe", "elapsed": 0}
    start = time.monotonic()
    try:
        status, text = fetch(url, timeout)
        elapsed = time.monotonic() - start
        fmt, count, heuristic = classify(text)
        return {
            "http": status, "format": fmt, "count": count, "heuristic": heuristic,
            "elapsed": round(elapsed, 2), "size": len(text),
            "recipe_path": recipe.get("path", ""), "recipe_qp": recipe.get("query_param", ""),
        }
    except Exception as ex:
        elapsed = time.monotonic() - start
        msg = str(ex)
        # Extract HTTP status from error
        http = 0
        m = re.search(r"HTTP Error (\d+)", msg)
        if m:
            http = int(m.group(1))
        return {"error": msg[:120], "http": http, "elapsed": round(elapsed, 2)}

def main():
    p = argparse.ArgumentParser(description="Probe Macedonia search endpoints")
    p.add_argument("--url", default="127.0.0.1:8080", help="Macedonia address")
    p.add_argument("--query", default="test", help="Search query to send")
    p.add_argument("--max", type=int, default=20, help="Max servers to probe")
    p.add_argument("--timeout", type=int, default=10, help="Per-request timeout in seconds")
    p.add_argument("--category", default="torrent,iptv", help="Category filter")
    args = p.parse_args()

    base = args.url if "://" in args.url else f"http://{args.url}"
    list_url = f"{base}/v1/list?category={args.category}&entry_point=search"
    print(f"Fetching list from {list_url} ...")
    try:
        _, text = fetch(list_url, 30)
        data = json.loads(text)
    except Exception as ex:
        print(f"ERROR fetching list: {ex}", file=sys.stderr)
        sys.exit(1)

    domains = data.get("domains", [])
    alive = [d for d in domains if d.get("status") == "alive"]
    searchable = [d for d in alive if any(
        ep.get("type") == "search" and ep.get("method", "GET") == "GET" and ep.get("query_param")
        for ep in d.get("entry_points", [])
    )]
    print(f"Total: {len(domains)}, alive: {len(alive)}, searchable: {len(searchable)}")
    if not searchable:
        print("No searchable servers found.")
        sys.exit(0)

    targets = searchable[:args.max]
    print(f"\nProbing {len(targets)} servers with query '{args.query}' ...")
    print("-" * 80)

    results = []
    with ThreadPoolExecutor(max_workers=min(10, len(targets))) as pool:
        futures = {pool.submit(probe_one, t, args.query, args.timeout): i for i, t in enumerate(targets)}
        for f in as_completed(futures):
            idx = futures[f]
            r = f.result()
            results.append((idx, r))

    results.sort(key=lambda x: x[0])
    ok = 0
    formats = {}
    for idx, r in results:
        tag = f"[{idx+1:2d}]"
        if "error" in r:
            print(f"{tag} ERROR http={r.get('http',0)} {r['elapsed']:.1f}s: {r['error'][:80]}")
        else:
            fmt = r["format"]
            formats[fmt] = formats.get(fmt, 0) + 1
            h = f" heur={r['heuristic']}" if r.get('heuristic', 0) > 0 else ""
            print(f"{tag} OK http={r['http']} fmt={fmt} count={r['count']}{h} size={r['size']}B {r['elapsed']:.1f}s path={r['recipe_path']} qp={r['recipe_qp']}")
            ok += 1

    print("-" * 80)
    print(f"Resumen: {ok}/{len(targets)} respondieron OK")
    print(f"Formatos: {formats}")
    if ok:
        counts = [r["count"] for _, r in results if "error" not in r]
        print(f"Resultados: min={min(counts)}, max={max(counts)}, media={sum(counts)/len(counts):.0f}")

if __name__ == "__main__":
    main()
