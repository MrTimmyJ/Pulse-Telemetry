#!/usr/bin/env python3
"""Synthetic telemetry generator (stdlib only).

  python tools/generate_events.py                       # healthy traffic, 4 minutes
  python tools/generate_events.py --incident error      # baseline, then checkout failures
  python tools/generate_events.py --incident latency    # baseline, then slow checkout
"""
import argparse, json, random, time, urllib.request, uuid
from datetime import datetime, timezone

SERVICES = ["gateway", "checkout", "payments", "inventory"]


def post(url, events):
    req = urllib.request.Request(url + "/events/batch", json.dumps(events).encode(),
                                 {"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=10) as r:
        return r.status


def make(service, fault):
    level, msg = random.choices(["info", "warn", "error"], [90, 8, 2])[0], "request ok"
    lat = max(5.0, random.gauss(120, 30))
    if level == "warn": msg = "slow response"
    if level == "error": msg = "unexpected error"
    if fault and service == "checkout":
        if fault == "error" and random.random() < 0.6:
            level, msg = "error", random.choice(["db connection timeout"] * 3 + ["connection pool exhausted"])
        if fault == "latency":
            lat = random.gauss(900, 150)
    elif fault == "error" and service == "payments" and random.random() < 0.15:
        level, msg = "error", "upstream checkout unavailable"
    return {"eventId": uuid.uuid4().hex, "service": service, "level": level, "message": msg,
            "latencyMs": round(lat, 1), "timestamp": datetime.now(timezone.utc).isoformat()}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--url", default="http://localhost:5080")
    ap.add_argument("--rate", type=int, default=3, help="events/sec/service")
    ap.add_argument("--duration", type=int, default=240)
    ap.add_argument("--incident", choices=["error", "latency"])
    ap.add_argument("--baseline", type=int, default=90, help="healthy seconds before the fault")
    a = ap.parse_args()

    start = time.time()
    while (elapsed := time.time() - start) < a.duration:
        fault = a.incident if a.incident and elapsed > a.baseline else None
        batch = [make(s, fault) for s in SERVICES for _ in range(a.rate)]
        try:
            post(a.url, batch)
        except Exception as e:
            print("send failed:", e)
        print(f"t={elapsed:5.0f}s sent {len(batch)} events{' [FAULT]' if fault else ''}")
        time.sleep(1)


if __name__ == "__main__":
    main()
