"""Testes das funções puras do cliente de trade (sem rede)."""

from __future__ import annotations

import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))

from pob_mcp import trade  # noqa: E402


def test_build_query_full():
    q = trade.build_query({
        "type": "Sapphire Ring",
        "category": "accessory.ring",
        "stats": [{"id": "explicit.life", "min": 70}, {"id": "explicit.fire", "min": 30, "max": 45}],
        "price_max": {"amount": 5, "currency": "exalted"},
    })
    assert q["query"]["type"] == "Sapphire Ring"
    assert q["query"]["status"]["option"] == "online"
    assert q["query"]["filters"]["type_filters"]["filters"]["category"]["option"] == "accessory.ring"
    assert q["query"]["filters"]["trade_filters"]["filters"]["price"] == {"max": 5, "option": "exalted"}
    stats = q["query"]["stats"][0]
    assert stats["type"] == "and"
    assert stats["filters"][0] == {"id": "explicit.life", "disabled": False, "value": {"min": 70}}
    assert stats["filters"][1]["value"] == {"min": 30, "max": 45}
    assert q["sort"] == {"price": "asc"}


def test_build_query_minimal_has_no_empty_sections():
    q = trade.build_query({"term": "Twin Crossbow", "online_only": False})
    assert q["query"]["term"] == "Twin Crossbow"
    assert q["query"]["status"]["option"] == "any"
    assert q["query"]["stats"] == []          # sem stats → grupo vazio, não um filtro quebrado
    assert "filters" not in q["query"]         # sem category/price → sem seção filters


def test_build_query_skips_stats_without_id():
    q = trade.build_query({"stats": [{"min": 10}, {"id": "explicit.x"}]})
    ids = [f["id"] for f in q["query"]["stats"][0]["filters"]]
    assert ids == ["explicit.x"]


def test_filter_stats_substring_case_insensitive_and_limit():
    voc = [{"entries": [
        {"id": "s1", "text": "# to maximum Life", "type": "explicit"},
        {"id": "s2", "text": "#% increased Attack Speed", "type": "explicit"},
        {"id": "s3", "text": "#% increased Cast Speed", "type": "explicit"},
    ]}]
    hits = trade.filter_stats(voc, "SPEED")
    assert [h["id"] for h in hits] == ["s2", "s3"]
    assert trade.filter_stats(voc, "speed", limit=1) == [{"id": "s2", "text": "#% increased Attack Speed", "type": "explicit"}]


def test_pick_current_league_skips_permanent():
    assert trade.pick_current_league(
        [{"id": "Standard"}, {"id": "Hardcore"}, {"id": "Rise of the Abyssal"}]
    ) == "Rise of the Abyssal"
    assert trade.pick_current_league([{"id": "Standard"}]) == "Standard"  # fallback: só há permanentes
    assert trade.pick_current_league([]) is None


def test_search_url():
    assert trade.search_url("Rise of the Abyssal", "abc123") == \
        "https://www.pathofexile.com/trade2/search/poe2/Rise%20of%20the%20Abyssal/abc123"


def test_listing_to_dict_pulls_price_and_mods():
    lst = trade.Listing(
        price="5 exalted", account="Someone", whisper="@Someone hi",
        item_name="Sapphire Ring",
        raw={"item": {"explicitMods": ["+70 to maximum Life", "+35% to Fire Resistance"],
                      "implicitMods": ["+20% to Fire Resistance"]}},
    )
    d = trade.listing_to_dict(lst)
    assert d["price"] == "5 exalted"
    assert d["item_name"] == "Sapphire Ring"
    assert d["whisper"] == "@Someone hi"
    assert "+70 to maximum Life" in d["mods"]
    assert "+20% to Fire Resistance" in d["mods"]  # implicit também entra


def test_load_sessid_prefers_env(monkeypatch):
    monkeypatch.setenv("POE_SESSID", "  cookievalue  ")
    assert trade.load_sessid() == "cookievalue"


def test_price_median_uses_dominant_currency():
    listings = [
        {"price_amount": 1, "price_currency": "exalted"},
        {"price_amount": 5, "price_currency": "exalted"},
        {"price_amount": 3, "price_currency": "exalted"},
        {"price_amount": 999, "price_currency": "divine"},  # moeda minoritária: ignorada
        {"price_amount": None, "price_currency": "exalted"},  # sem preço: ignorada
    ]
    med = trade.price_median(listings)
    assert med["currency"] == "exalted"
    assert med["amount"] == 3          # mediana de [1,3,5]
    assert med["sample"] == 3


def test_price_median_none_when_no_prices():
    assert trade.price_median([{"item_name": "x"}]) is None


def test_write_last_trade_round_trip(tmp_path, monkeypatch):
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path))
    result = {
        "search_url": "https://www.pathofexile.com/trade2/search/poe2/Std/abc",
        "league": "Std",
        "listings": [{"price": "5 exalted", "item_name": "Sapphire Ring", "whisper": "@x hi", "mods": ["+70 life"]}],
    }
    trade.write_last_trade(result, ts="2026-07-18T12:00:00Z", filters={"type": "Sapphire Ring"})

    import json
    saved = json.loads((tmp_path / "pob2-mcp" / "last-trade.json").read_text(encoding="utf-8"))
    assert saved["ts"] == "2026-07-18T12:00:00Z"
    assert saved["search_url"].endswith("/abc")
    assert saved["filters"] == {"type": "Sapphire Ring"}
    assert saved["listings"][0]["item_name"] == "Sapphire Ring"
