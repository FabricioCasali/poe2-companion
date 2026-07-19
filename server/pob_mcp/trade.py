"""Path of Exile 2 trade search — the site's ``/api/trade2`` API.

This is NOT the official OAuth developer API (that has no item search). It's the
trade *site's* own API, the same one Awakened PoE Trade / PoE Overlay use:

* static data (public):    GET  /api/trade2/data/{leagues,items,stats,static}
* search (needs POESESSID): POST /api/trade2/search/poe2/<league>  -> result ids
* fetch  (needs POESESSID): GET  /api/trade2/fetch/<ids>?query=<id> -> listings

Auth is the browser **POESESSID** cookie (OAuth tokens do NOT work here); pass it
via the ``POE_SESSID`` env var or the ``sessid`` argument.

ToS-safe usage: manual-triggered price checks only. NO auto-whisper, NO auto-buy,
NO bulk scraping. GGG rate-limits hard and revokes access on abuse, so every
request goes through a limiter that honors the ``X-Rate-Limit-*`` headers and
``Retry-After``. Keep it to what a human price-checking would do.

Demo::

    set POE_SESSID=<your cookie>
    python -m pob_mcp.trade --league "Runes of Aldur" --type "Twin Crossbow" --top 5
"""

from __future__ import annotations

import json
import os
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Optional

__all__ = [
    "TradeError", "TradeClient",
    "load_sessid", "build_query", "search_url", "filter_stats", "listing_to_dict", "price_median",
]

BASE = "https://www.pathofexile.com/api/trade2"
SITE = "https://www.pathofexile.com/trade2"
REALM = "poe2"
# Ligas permanentes / não-desafio, puladas no auto-pick da liga atual.
_NON_CHALLENGE = ("standard", "hardcore", "ruthless", "solo self-found", "ssf")
# GGG wants an identifiable UA; a browser-ish one is needed to clear Cloudflare.
USER_AGENT = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
              "pob2-mcp/1.0 (+price-check; contact: pob2-mcp)")


class TradeError(RuntimeError):
    """Search/fetch/auth/network failure."""


# --------------------------------------------------------------------------
# Rate limiting
# --------------------------------------------------------------------------
@dataclass
class _Bucket:
    """One GGG rate-limit rule: at most ``hits`` per ``period`` seconds."""

    hits: int
    period: int
    restrict: int

    @classmethod
    def parse(cls, spec: str) -> "_Bucket":
        h, p, r = (int(x) for x in spec.split(":"))
        return cls(h, p, r)


class _RateLimiter:
    """Honors GGG's dynamic ``X-Rate-Limit-*`` headers plus a hard floor.

    Strategy: keep a timestamp log per rule, and before each request sleep until
    the tightest rule would allow one more hit (staying one under the cap for
    safety). A 429 with ``Retry-After`` overrides everything.
    """

    def __init__(self, min_interval: float = 1.3) -> None:
        self._rules: list[_Bucket] = []
        self._hits: list[float] = []       # monotonic timestamps of past requests
        self._min_interval = min_interval  # floor even if headers are generous
        self._blocked_until = 0.0

    def update_from_headers(self, headers: Any) -> None:
        # e.g. X-Rate-Limit-Ip: "8:10:60,15:60:120"
        rules = headers.get("X-Rate-Limit-Ip") or headers.get("X-Rate-Limit-Account")
        if rules:
            try:
                self._rules = [_Bucket.parse(s) for s in rules.split(",")]
            except ValueError:
                pass

    def note_retry_after(self, seconds: float) -> None:
        self._blocked_until = max(self._blocked_until, time.monotonic() + seconds)

    def acquire(self) -> None:
        now = time.monotonic()
        # honor an active 429 penalty
        if now < self._blocked_until:
            time.sleep(self._blocked_until - now)
            now = time.monotonic()
        # min-interval floor
        if self._hits and now - self._hits[-1] < self._min_interval:
            time.sleep(self._min_interval - (now - self._hits[-1]))
            now = time.monotonic()
        # per-rule: stay strictly under the cap within each window
        for rule in self._rules:
            window_start = now - rule.period
            recent = [t for t in self._hits if t >= window_start]
            if len(recent) >= rule.hits - 1:
                # wait until the oldest in-window hit ages out
                wait = self._hits and (self._hits[0] + rule.period - now) or 0
                if wait > 0:
                    time.sleep(wait)
                    now = time.monotonic()
        self._hits.append(now)
        # keep the log bounded to the longest window we know about
        longest = max((r.period for r in self._rules), default=120)
        self._hits = [t for t in self._hits if t >= now - longest]


# --------------------------------------------------------------------------
# Client
# --------------------------------------------------------------------------
@dataclass
class Listing:
    """One trade result, trimmed to what matters for price-checking."""

    price: Optional[str]
    account: Optional[str]
    whisper: Optional[str]
    item_name: str
    raw: dict = field(repr=False, default_factory=dict)


class TradeClient:
    def __init__(self, sessid: Optional[str] = None, min_interval: float = 1.3) -> None:
        self.sessid = sessid or load_sessid()
        self._rl = _RateLimiter(min_interval=min_interval)

    # -- low-level HTTP -----------------------------------------------------
    def _request(self, method: str, url: str, body: Optional[dict] = None,
                 need_auth: bool = False) -> dict:
        if need_auth and not self.sessid:
            raise TradeError("POESESSID required — set POE_SESSID env or pass sessid=")
        headers = {"User-Agent": USER_AGENT, "Accept": "application/json"}
        if body is not None:
            headers["Content-Type"] = "application/json"
        if self.sessid:
            headers["Cookie"] = f"POESESSID={self.sessid}"
        data = json.dumps(body).encode() if body is not None else None
        req = urllib.request.Request(url, data=data, headers=headers, method=method)

        self._rl.acquire()
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                self._rl.update_from_headers(resp.headers)
                return json.loads(resp.read().decode("utf-8"))
        except urllib.error.HTTPError as exc:
            self._rl.update_from_headers(exc.headers)
            detail = exc.read().decode("utf-8", "replace")[:300]
            if exc.code == 429:
                retry = float(exc.headers.get("Retry-After", "10"))
                self._rl.note_retry_after(retry)
                raise TradeError(f"rate limited (429) — retry after {retry:g}s") from exc
            if exc.code in (401, 403):
                raise TradeError(f"auth/forbidden ({exc.code}) — POESESSID missing/expired "
                                 f"or Cloudflare block: {detail}") from exc
            raise TradeError(f"HTTP {exc.code}: {detail}") from exc
        except (urllib.error.URLError, OSError, ValueError) as exc:
            raise TradeError(f"request failed: {exc}") from exc

    # -- static data (public, no auth) --------------------------------------
    def leagues(self) -> list[dict]:
        return self._request("GET", f"{BASE}/data/leagues")["result"]

    def stats(self) -> list[dict]:
        """The stat vocabulary (explicit.*/implicit.* ids) used to build filters."""
        return self._request("GET", f"{BASE}/data/stats")["result"]

    def items(self) -> list[dict]:
        """Item/base-type vocabulary."""
        return self._request("GET", f"{BASE}/data/items")["result"]

    # -- search + fetch (need POESESSID) ------------------------------------
    def search(self, query: dict, league: str) -> dict:
        """POST a query; returns {id, result:[listingId...], total}."""
        url = f"{BASE}/search/{REALM}/{urllib.parse.quote(league)}"
        return self._request("POST", url, body=query, need_auth=True)

    def fetch(self, ids: list[str], query_id: str) -> list[Listing]:
        """GET listings for up to 10 result ids at a time."""
        out: list[Listing] = []
        for chunk_start in range(0, len(ids), 10):
            chunk = ids[chunk_start:chunk_start + 10]
            url = (f"{BASE}/fetch/{','.join(chunk)}"
                   f"?query={urllib.parse.quote(query_id)}&realm={REALM}")
            res = self._request("GET", url, need_auth=True)
            for r in res.get("result") or []:
                out.append(_to_listing(r))
        return out

    # -- convenience --------------------------------------------------------
    def search_type(self, base_type: str, league: str, top: int = 5,
                    online_only: bool = True) -> list[Listing]:
        """Cheapest listings of a base type — the simplest useful query."""
        query = {
            "query": {
                "status": {"option": "online" if online_only else "any"},
                "type": base_type,
            },
            "sort": {"price": "asc"},
        }
        res = self.search(query, league)
        ids = (res.get("result") or [])[:top]
        if not ids:
            return []
        return self.fetch(ids, res["id"])

    def resolve_league(self, league: Optional[str] = None) -> str:
        """Liga a usar: arg > env POE_LEAGUE > auto-pick da liga de desafio atual."""
        if league:
            return league
        env = os.environ.get("POE_LEAGUE")
        if env and env.strip():
            return env.strip()
        picked = pick_current_league(self.leagues())
        if not picked:
            raise TradeError("não consegui descobrir a liga atual; passe league= explicitamente")
        return picked

    def search_filtered(self, filters: dict, league: Optional[str] = None, top: int = 6) -> dict:
        """Busca de alto nível: monta a query, pega uma amostra dos mais baratos ONLINE, calcula a
        MEDIANA (preço real de mercado — o mais barato costuma ser isca) e devolve pronto para o
        agente/painel ({search_url, league, total, median, listings})."""
        lg = self.resolve_league(league)
        query = build_query(filters)
        res = self.search(query, lg)
        # amostra maior para a mediana ser significativa; a apresentação usa só as 'top'.
        sample = min(20, max(top, 12))
        ids = (res.get("result") or [])[:sample]
        fetched = [listing_to_dict(x) for x in self.fetch(ids, res["id"])] if ids else []
        return {
            "search_url": search_url(lg, res.get("id", "")),
            "league": lg,
            "total": res.get("total", len(res.get("result") or [])),
            "median": price_median(fetched),   # {amount, currency, sample} ou None
            "listings": fetched[:max(1, top)], # os mais baratos (já ordenado asc pela query)
        }


# --------------------------------------------------------------------------
# Auth + helpers (puros — testáveis sem rede)
# --------------------------------------------------------------------------
def _sessid_file() -> Path:
    base = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    return Path(base) / "pob2-mcp" / "poesessid.txt"


def _last_trade_file() -> Path:
    base = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
    return Path(base) / "pob2-mcp" / "last-trade.json"


def write_last_trade(result: dict, ts: str, filters: Optional[dict] = None) -> None:
    """Grava o último resultado de busca num arquivo-ponte, para o painel Trade (lido pelo C#).

    Best-effort: uma falha aqui nunca deve atrapalhar a resposta ao agente.
    """
    try:
        payload = {
            "ts": ts,
            "filters": filters or {},
            "search_url": result.get("search_url"),
            "league": result.get("league"),
            "listings": result.get("listings", []),
        }
        path = _last_trade_file()
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
    except OSError:
        pass


def load_sessid() -> Optional[str]:
    """POESESSID via env ``POE_SESSID`` ou arquivo ``%LOCALAPPDATA%/pob2-mcp/poesessid.txt``.

    O cookie é um segredo de sessão que o jogador cola manualmente no arquivo — nunca é pedido
    nem manuseado pelo agente. Retorna None se não configurado.
    """
    env = os.environ.get("POE_SESSID")
    if env and env.strip():
        return env.strip()
    try:
        txt = _sessid_file().read_text(encoding="utf-8").strip()
        return txt or None
    except OSError:
        return None


def pick_current_league(leagues: list[dict]) -> Optional[str]:
    """Escolhe a liga de desafio atual (a 1ª que não é Standard/Hardcore/Ruthless/SSF)."""
    for lg in leagues:
        lid = str(lg.get("id", ""))
        low = lid.lower()
        if lid and not any(tag in low for tag in _NON_CHALLENGE):
            return lid
    return leagues[0]["id"] if leagues else None


def search_url(league: str, query_id: str) -> str:
    """URL da busca no site (abre a mesma busca filtrada no navegador)."""
    return f"{SITE}/search/{REALM}/{urllib.parse.quote(league)}/{query_id}"


def build_query(filters: dict) -> dict:
    """Monta a query da API trade2 a partir de um filtro simples.

    filters: {
      "type": str|None,            # base type exato, ex.: "Sapphire Ring"
      "term": str|None,            # texto livre (nome/base), ex.: "Twin Crossbow"
      "category": str|None,        # opção de categoria, ex.: "accessory.ring", "weapon.crossbow"
      "stats": [{"id": str, "min": num?, "max": num?}],
      "price_max": {"amount": num, "currency": str?} | None,
      "online_only": bool = True,
    }
    """
    q: dict[str, Any] = {"status": {"option": "online" if filters.get("online_only", True) else "any"}}
    if filters.get("type"):
        q["type"] = filters["type"]
    if filters.get("term"):
        q["term"] = filters["term"]

    inner_filters: dict[str, Any] = {}
    if filters.get("category"):
        inner_filters["type_filters"] = {"filters": {"category": {"option": filters["category"]}}}
    price_max = filters.get("price_max")
    if price_max and price_max.get("amount") is not None:
        price: dict[str, Any] = {"max": price_max["amount"]}
        if price_max.get("currency"):
            price["option"] = price_max["currency"]
        inner_filters["trade_filters"] = {"filters": {"price": price}}
    if inner_filters:
        q["filters"] = inner_filters

    stat_filters = []
    for s in filters.get("stats") or []:
        if not s.get("id"):
            continue
        value = {}
        if s.get("min") is not None:
            value["min"] = s["min"]
        if s.get("max") is not None:
            value["max"] = s["max"]
        entry: dict[str, Any] = {"id": s["id"], "disabled": False}
        if value:
            entry["value"] = value
        stat_filters.append(entry)
    stats = [{"type": "and", "filters": stat_filters}] if stat_filters else []

    return {"query": {**q, "stats": stats}, "sort": {"price": "asc"}}


def filter_stats(stats_result: list[dict], text: str, limit: int = 15) -> list[dict]:
    """Procura no vocabulário de stats (``/data/stats``) as entradas cujo texto casa (substring)."""
    needle = (text or "").strip().lower()
    out: list[dict] = []
    for group in stats_result:
        for entry in group.get("entries", []):
            etext = str(entry.get("text", ""))
            if needle in etext.lower():
                out.append({"id": entry.get("id"), "text": etext, "type": entry.get("type")})
                if len(out) >= limit:
                    return out
    return out


def listing_to_dict(lst: "Listing", max_mods: int = 6) -> dict:
    """Achata uma Listing para o agente: preço, item, conta, whisper e mods principais."""
    item = (lst.raw or {}).get("item") or {}
    price = ((lst.raw or {}).get("listing") or {}).get("price") or {}
    mods = []
    for key in ("explicitMods", "runeMods", "implicitMods"):
        for m in item.get(key) or []:
            mods.append(m)
    return {
        "price": lst.price,
        "price_amount": price.get("amount"),
        "price_currency": price.get("currency"),
        "item_name": lst.item_name,
        "account": lst.account,
        "whisper": lst.whisper,
        "mods": mods[:max_mods],
    }


def price_median(listings: list[dict]) -> Optional[dict]:
    """Mediana de preço robusta: pega a MOEDA dominante entre as listagens e devolve a mediana das
    que estão nela — a mediana representa o preço real de mercado (o 'mais barato' costuma ser isca).
    """
    by_cur: dict[str, list[float]] = {}
    for x in listings:
        amt, cur = x.get("price_amount"), x.get("price_currency")
        if isinstance(amt, (int, float)) and cur:
            by_cur.setdefault(cur, []).append(float(amt))
    if not by_cur:
        return None
    cur = max(by_cur, key=lambda c: len(by_cur[c]))  # moeda mais comum
    vals = sorted(by_cur[cur])
    n = len(vals)
    med = vals[n // 2] if n % 2 else (vals[n // 2 - 1] + vals[n // 2]) / 2
    return {"amount": round(med, 2), "currency": cur, "sample": n}


def _to_listing(r: dict) -> Listing:
    listing = r.get("listing") or {}
    price = listing.get("price") or {}
    price_str = None
    if price:
        price_str = f"{price.get('amount')} {price.get('currency')}"
    item = r.get("item") or {}
    return Listing(
        price=price_str,
        account=(listing.get("account") or {}).get("name"),
        whisper=listing.get("whisper"),
        item_name=(item.get("name") or item.get("typeLine") or "?").strip(),
        raw=r,
    )


def _main() -> None:
    import argparse

    ap = argparse.ArgumentParser(description="PoE2 trade price-check (manual, rate-limited).")
    ap.add_argument("--league", default="Runes of Aldur")
    ap.add_argument("--type", dest="base_type", help="base type to search, e.g. 'Twin Crossbow'")
    ap.add_argument("--top", type=int, default=5)
    ap.add_argument("--leagues", action="store_true", help="just list leagues (public, no auth)")
    args = ap.parse_args()

    client = TradeClient()
    if args.leagues or not args.base_type:
        print("Ligas PoE2:")
        for lg in client.leagues():
            print(" -", lg["id"])
        if not args.base_type:
            return
    print(f"\nBuscando '{args.base_type}' em {args.league} (mais baratos)...")
    try:
        for i, lst in enumerate(client.search_type(args.base_type, args.league, top=args.top), 1):
            print(f" {i}. {lst.price or '?':>18}  {lst.item_name}  (@{lst.account})")
    except TradeError as exc:
        print("ERRO:", exc)


if __name__ == "__main__":
    _main()
