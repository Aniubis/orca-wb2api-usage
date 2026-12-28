#!/usr/bin/env python3
"""
Standalone read-only WorkBuddy2API (wb2api) quota exporter for orca-wb2api-usage.

- Zero third-party dependencies (Python 3.6+ standard library only)
- Strictly read-only: reads only non-secret quota metadata (nickname, realm, credits, expiry, check-in)
- Never reads or returns accessToken / refreshToken / cookies / passwords
- Protected by constant-time Bearer token comparison + per-IP brute-force rate limiting

Environment variables:
  WB2API_USAGE_TOKEN   (required) Strong random bearer token, e.g. `openssl rand -hex 24`
  WB2API_DATA_DIR      (optional) Default: /var/lib/workbuddy2api-panel
  WB2API_HEALTHZ_URL   (optional) Default: http://127.0.0.1:7863/healthz
  WB2API_SOURCE_NAME   (optional) Display hostname shown in the popup header
  WB2API_USAGE_PATH    (optional) Default: /wb2api-usage
  WB2API_SPENDING_WINDOW_SEC (optional) Default: 1800
  LISTEN_HOST          (optional) Default: 127.0.0.1
  LISTEN_PORT          (optional) Default: 8086
"""

import glob
import hmac
import json
import os
import re
import socket
import sys
import threading
import time
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, HTTPServer
from socketserver import ThreadingMixIn

USAGE_TOKEN = os.environ.get("WB2API_USAGE_TOKEN", "").strip()
WB2API_DATA_DIR = os.environ.get("WB2API_DATA_DIR", "/var/lib/workbuddy2api-panel").strip()
HEALTHZ_URL = os.environ.get("WB2API_HEALTHZ_URL", "http://127.0.0.1:7863/healthz").strip()
SOURCE_NAME = os.environ.get("WB2API_SOURCE_NAME", "").strip() or socket.gethostname()
USAGE_PATH = os.environ.get("WB2API_USAGE_PATH", "/wb2api-usage").strip() or "/wb2api-usage"
LISTEN_HOST = os.environ.get("LISTEN_HOST", "127.0.0.1").strip()
LISTEN_PORT = int(os.environ.get("LISTEN_PORT", "8086"))

SPENDING_WINDOW_SEC = int(os.environ.get("WB2API_SPENDING_WINDOW_SEC") or 1800)
_ACTIVITY_LOCK = threading.Lock()
_ACTIVITY = {}

_CST_TZ = timezone(timedelta(hours=8))
_ISO_RE = re.compile(r"^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}:\d{2})(?:\.\d+)?(Z|[+-]\d{2}:?\d{2})$")

_FAIL_LOCK = threading.Lock()
_FAILS = {}
MAX_FAILS = 8
WINDOW_SEC = 300


def _client_ip(headers, fallback):
    xff = headers.get("X-Forwarded-For", "")
    if xff:
        return xff.split(",")[0].strip()
    return headers.get("X-Real-Ip", fallback)


def _is_rate_limited(ip):
    now = time.time()
    with _FAIL_LOCK:
        arr = [t for t in _FAILS.get(ip, []) if now - t < WINDOW_SEC]
        _FAILS[ip] = arr
        return len(arr) >= MAX_FAILS


def _record_fail(ip):
    now = time.time()
    with _FAIL_LOCK:
        arr = [t for t in _FAILS.get(ip, []) if now - t < WINDOW_SEC]
        arr.append(now)
        _FAILS[ip] = arr


def _parse_iso_ts(raw):
    if not raw or not isinstance(raw, str):
        return None
    s = raw.strip()
    if s.startswith("0001-01-01"):
        return None
    m = _ISO_RE.match(s)
    if not m:
        return None
    date_part, time_part, tz_part = m.group(1), m.group(2), m.group(3)
    try:
        dt = datetime.strptime(date_part + " " + time_part, "%Y-%m-%d %H:%M:%S")
    except Exception:
        return None
    if tz_part == "Z":
        offset = timezone.utc
    else:
        sign = 1 if tz_part[0] == "+" else -1
        tz_clean = tz_part[1:].replace(":", "")
        hh = int(tz_clean[:2])
        mm = int(tz_clean[2:4]) if len(tz_clean) >= 4 else 0
        offset = timezone(timedelta(seconds=sign * (hh * 3600 + mm * 60)))
    return dt.replace(tzinfo=offset).timestamp()


def _format_duration_zh(seconds):
    s = max(0, int(seconds))
    days = s // 86400
    hours = (s % 86400) // 3600
    mins = (s % 3600) // 60
    if days > 0:
        return "%d天 %d小时" % (days, hours)
    if hours > 0:
        return "%d小时 %d分钟" % (hours, mins)
    return "%d分钟" % max(1, mins)


def _activity_timestamp(raw):
    try:
        value = _parse_iso_ts(raw) or float(raw)
        if value > 0:
            return int(value if value >= 1e12 else value * 1000)
    except (ValueError, TypeError, OverflowError, OSError):
        pass
    return None


def _balance(st):
    remaining = max(0.0, float(st.get("credits") or 0))
    total = max(remaining, float(st.get("credits_total") or 0))
    return remaining, total


def _active_model_cooldowns(st, now_ts):
    """Return [(model, until_ts)] for per-model cooldowns still in effect."""
    active = {}
    sources = []
    mc = st.get("model_cooldowns")
    if isinstance(mc, dict):
        for model, entry in mc.items():
            if isinstance(entry, dict):
                sources.append((str(model or "").strip(), entry))
    rl = st.get("rate_limited_models")
    if isinstance(rl, list):
        for entry in rl:
            if isinstance(entry, dict):
                sources.append((str(entry.get("model") or "").strip(), entry))
    for model, entry in sources:
        until_ts = _parse_iso_ts(entry.get("until")) or _parse_iso_ts(entry.get("reset_at"))
        if not until_ts or until_ts <= now_ts:
            continue
        name = model or "未知模型"
        if name not in active or until_ts > active[name]:
            active[name] = until_ts
    return sorted(active.items())


def _track_activity(uid, st, remaining, total, now_ms):
    prev_rem, prev_total, prev_daily_day, prev_daily_spent, spent_at, delta = _ACTIVITY.get(
        uid, (remaining, total, None, None, None, None)
    )
    increase = (total - remaining) - (prev_total - prev_rem)
    decrease = prev_rem - remaining if total >= prev_total - 0.001 else 0

    daily_day = str(st.get("daily_credit_day") or "").strip() or None
    daily_spent = None
    try:
        if st.get("daily_credit_spent") is not None:
            daily_spent = max(0.0, float(st.get("daily_credit_spent")))
    except (ValueError, TypeError):
        daily_spent = None

    daily_inc = 0.0
    if daily_day and daily_spent is not None and prev_daily_day == daily_day and prev_daily_spent is not None:
        if daily_spent - prev_daily_spent > 0.001:
            daily_inc = daily_spent - prev_daily_spent

    if increase > 0.001 or decrease > 0.001 or daily_inc > 0.001:
        spent_at = now_ms
        delta = round(max(increase, decrease, daily_inc), 2)

    token_usage = st.get("token_usage") if isinstance(st.get("token_usage"), dict) else {}
    ts_candidates = [
        token_usage.get("last_used_at"),
        st.get("last_used_at"),
        st.get("last_request_at"),
        st.get("last_success_at"),
        st.get("last_success"),
        st.get("last_call_at"),
    ]
    for raw_ts in ts_candidates:
        timestamp = _activity_timestamp(raw_ts)
        if timestamp and timestamp > (spent_at or 0):
            spent_at = timestamp
            if daily_inc <= 0.001 and increase <= 0.001 and decrease <= 0.001:
                delta = None

    _ACTIVITY[uid] = (remaining, total, daily_day, daily_spent, spent_at, delta)
    active = spent_at is not None and now_ms - spent_at <= SPENDING_WINDOW_SEC * 1000
    return active, spent_at, delta


def read_wb2api_usage():
    now_ts = time.time()
    today_cst = datetime.fromtimestamp(now_ts, _CST_TZ).strftime("%Y-%m-%d")

    keepalive_enabled = None
    cfg_path = os.path.join(WB2API_DATA_DIR, "config.json")
    try:
        with open(cfg_path, "r", encoding="utf-8") as f:
            wb_cfg = json.load(f)
        sched = wb_cfg.get("schedule")
        if isinstance(sched, dict) and "keepalive_enabled" in sched:
            keepalive_enabled = bool(sched.get("keepalive_enabled"))
    except Exception:
        pass

    # Only read non-secret display metadata (uid, nickname, realm)
    auth_meta = {}
    auth_glob = os.path.join(WB2API_DATA_DIR, "auths", "*.json")
    for p in sorted(glob.glob(auth_glob)):
        try:
            with open(p, "r", encoding="utf-8") as f:
                doc = json.load(f)
            acc = doc.get("account") if isinstance(doc.get("account"), dict) else {}
            auth_info = doc.get("auth") if isinstance(doc.get("auth"), dict) else {}
            uid = str(acc.get("uid") or "").strip()
            if not uid:
                continue
            auth_meta[uid] = {
                "nickname": str(acc.get("nickname") or uid[:8]).strip(),
                "realm": str(auth_info.get("realm") or "cn").strip(),
            }
        except Exception:
            continue

    state_path = os.path.join(WB2API_DATA_DIR, "data", "state.json")
    # Serialize reads with updates so concurrent requests cannot replay older balances.
    with _ACTIVITY_LOCK:
        with open(state_path, "r", encoding="utf-8") as f:
            state_doc = json.load(f)
        raw_accounts = state_doc.get("accounts") if isinstance(state_doc.get("accounts"), dict) else {}
        now_ms = int(time.time() * 1000)
        activity = {}
        for uid, st in raw_accounts.items():
            if isinstance(st, dict):
                remaining, total = _balance(st)
                activity[uid] = _track_activity(uid, st, remaining, total, now_ms)
        for uid in _ACTIVITY.keys() - raw_accounts.keys():
            del _ACTIVITY[uid]
    all_uids = sorted(set(list(raw_accounts.keys()) + list(auth_meta.keys())))

    accounts = []
    agg_remaining = 0.0
    agg_total = 0.0
    agg_used = 0.0
    healthy_count = 0

    for uid in all_uids:
        st = raw_accounts.get(uid) if isinstance(raw_accounts.get(uid), dict) else {}
        meta = auth_meta.get(uid, {})
        short_id = uid[:8] if len(uid) >= 8 else uid
        name = meta.get("nickname") or short_id
        domain = meta.get("realm") or "cn"

        remaining, total = _balance(st)
        used = max(0.0, total - remaining)
        rem_pct = round((remaining / total) * 100.0, 1) if total > 0 else 0.0
        used_pct = round((used / total) * 100.0, 1) if total > 0 else 0.0

        disabled = bool(st.get("disabled", False))
        until_ts = _parse_iso_ts(st.get("until"))
        account_until = until_ts if (until_ts and until_ts > now_ts) else None
        model_cooling = _active_model_cooldowns(st, now_ts)
        cool_until = account_until
        for _, model_until in model_cooling:
            if cool_until is None or model_until > cool_until:
                cool_until = model_until
        in_cooldown = cool_until is not None
        dead_fails = int(st.get("session_dead_fails") or 0)
        consec_fails = int(st.get("consecutive_fails") or 0)

        last_error = None
        if disabled:
            status = "disabled"
            last_error = "账号已禁用，可能需重新登录"
        elif in_cooldown:
            status = "cooldown"
            remaining_text = _format_duration_zh(cool_until - now_ts)
            if model_cooling and account_until is None:
                models = "、".join(name for name, _ in model_cooling)
                last_error = "模型冷却中（%s），剩余 %s" % (models, remaining_text)
            else:
                last_error = "冷却中，剩余 %s" % remaining_text
        elif dead_fails > 0 or consec_fails >= 3:
            status = "error"
            last_error = "连续失败 %d 次" % max(dead_fails, consec_fails)
        else:
            status = "healthy"
            healthy_count += 1

        exp_ts = _parse_iso_ts(st.get("credits_earliest_expiry"))
        exp_rem = st.get("credits_earliest_remaining")
        reset_text = None
        reset_at = None
        if exp_ts and exp_ts > now_ts:
            reset_at = int(exp_ts * 1000)
            dur = _format_duration_zh(exp_ts - now_ts)
            if exp_rem is not None and float(exp_rem) > 0:
                reset_text = "%s后过期 %d 积分" % (dur, int(round(float(exp_rem))))
            else:
                reset_text = "%s后部分积分过期" % dur

        last_checkin_day = str(st.get("last_checkin_day") or "").strip()
        checkin_today = (last_checkin_day == today_cst) if last_checkin_day else None

        agg_remaining += remaining
        agg_total += total
        agg_used += used

        active, spent_at, delta = activity.get(uid, (False, None, None))
        accounts.append({
            "is_spending": active,
            "last_spent_at": spent_at,
            "last_spent_delta": delta,
            "id": short_id,
            "name": name,
            "domain": domain,
            "status": status,
            "enabled": not disabled,
            "cooling_models": [name for name, _ in model_cooling],
            "cooldown_until": int(cool_until * 1000) if cool_until is not None else None,
            "remaining": round(remaining, 2),
            "total": round(total, 2),
            "used": round(used, 2),
            "remaining_percent": rem_pct,
            "used_percent": used_pct,
            "reset_text": reset_text,
            "reset_at": reset_at,
            "checkin_today": checkin_today,
            "checkin_streak": None,
            "keepalive_enabled": keepalive_enabled,
            "last_error": last_error,
        })

    sum_rem_pct = round((agg_remaining / agg_total) * 100.0, 1) if agg_total > 0 else 0.0
    sum_used_pct = round((agg_used / agg_total) * 100.0, 1) if agg_total > 0 else 0.0

    service_ok = False
    if HEALTHZ_URL:
        try:
            with urllib.request.urlopen(HEALTHZ_URL, timeout=2) as r:
                service_ok = (r.status == 200)
        except Exception:
            service_ok = False

    return {
        "ok": True,
        "service_healthy": service_ok,
        "fetched_at": int(now_ts * 1000),
        "source": SOURCE_NAME,
        "summary": {
            "total_accounts": len(accounts),
            "spending_accounts": sum(a["is_spending"] for a in accounts),
            "healthy_accounts": healthy_count,
            "remaining": round(agg_remaining, 2),
            "total": round(agg_total, 2),
            "used": round(agg_used, 2),
            "remaining_percent": sum_rem_pct,
            "used_percent": sum_used_pct,
        },
        "accounts": accounts,
    }


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        pass

    def _send_json(self, code, obj):
        body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        path = urllib.parse.urlparse(self.path).path
        if path != USAGE_PATH:
            self._send_json(404, {"ok": False, "error": "not found"})
            return

        ip = _client_ip(self.headers, self.client_address[0])
        if _is_rate_limited(ip):
            self._send_json(429, {"ok": False, "error": "too many attempts"})
            return

        auth_hdr = self.headers.get("Authorization", "").strip()
        if not auth_hdr.lower().startswith("bearer "):
            _record_fail(ip)
            self._send_json(401, {"ok": False, "error": "unauthorized"})
            return

        supplied = auth_hdr[7:].strip()
        if not USAGE_TOKEN or not hmac.compare_digest(supplied, USAGE_TOKEN):
            _record_fail(ip)
            self._send_json(401, {"ok": False, "error": "unauthorized"})
            return

        try:
            self._send_json(200, read_wb2api_usage())
        except Exception as exc:
            self._send_json(502, {"ok": False, "error": "read wb2api usage failed: " + str(exc)})


class ThreadingHTTPServer(ThreadingMixIn, HTTPServer):
    daemon_threads = True
    allow_reuse_address = True


if __name__ == "__main__":
    if not USAGE_TOKEN:
        sys.stderr.write("ERROR: WB2API_USAGE_TOKEN environment variable is required.\n")
        sys.exit(1)
    srv = ThreadingHTTPServer((LISTEN_HOST, LISTEN_PORT), Handler)
    print("wb2api-usage-server listening on http://%s:%d%s" % (LISTEN_HOST, LISTEN_PORT, USAGE_PATH), flush=True)
    srv.serve_forever()
