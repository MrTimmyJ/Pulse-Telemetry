"""Pulse agent runtime.

Three agents (analysis, investigation, reporting) share one incident context and use
READ-ONLY, audited tools. They never invent telemetry: every hypothesis carries the
event_ids that support it. The LLM (Ollama) is optional and only phrases the summary
from the evidence; with no LLM the reports are still fully generated.
"""
import os
from collections import Counter
from datetime import datetime, timedelta, timezone

import httpx
import psycopg
from fastapi import FastAPI, HTTPException
from psycopg.rows import dict_row
from pydantic import BaseModel

DSN = os.environ.get("DATABASE_URL", "postgresql://pulse:pulse@localhost:5432/pulse")
OLLAMA_URL = os.environ.get("OLLAMA_URL", "").rstrip("/")
OLLAMA_MODEL = os.environ.get("OLLAMA_MODEL", "llama3.1:8b")

app = FastAPI(title="Pulse Agent Runtime")


class InvestigateRequest(BaseModel):
    incident_id: str


def utcnow() -> datetime:
    return datetime.now(timezone.utc)


class Tools:
    """Controlled, read-only tools with an audit trail (permissions + limits live here)."""

    MAX_ROWS = 300

    def __init__(self, conn):
        self.conn = conn
        self.audit: list[dict] = []

    def _run(self, name: str, args: dict, sql: str, params: tuple):
        with self.conn.cursor() as cur:
            cur.execute(sql, params)
            rows = cur.fetchall()
        self.audit.append({"tool": name, "args": args, "rows": len(rows), "at": utcnow().isoformat()})
        return rows

    def get_incident(self, incident_id: str):
        rows = self._run("get_incident", {"id": incident_id},
                         "SELECT * FROM incidents WHERE id = %s::uuid", (incident_id,))
        return rows[0] if rows else None

    def query_events(self, service: str, start: datetime, end: datetime):
        return self._run(
            "query_events", {"service": service, "start": start.isoformat(), "end": end.isoformat()},
            'SELECT event_id, service, level, message, latency_ms, "timestamp" FROM events '
            'WHERE service = %s AND "timestamp" >= %s AND "timestamp" < %s '
            'ORDER BY "timestamp" LIMIT %s',
            (service, start, end, self.MAX_ROWS))

    def service_stats(self, service: str, start: datetime, end: datetime) -> dict:
        rows = self._run(
            "service_stats", {"service": service, "start": start.isoformat(), "end": end.isoformat()},
            "SELECT count(*) AS total, count(*) FILTER (WHERE level = 'error') AS errors, "
            "avg(latency_ms) AS avg_latency FROM events "
            'WHERE service = %s AND "timestamp" >= %s AND "timestamp" < %s',
            (service, start, end))
        return rows[0]

    def list_services(self, start: datetime, end: datetime) -> list[str]:
        rows = self._run(
            "list_services", {"start": start.isoformat(), "end": end.isoformat()},
            'SELECT DISTINCT service FROM events WHERE "timestamp" >= %s AND "timestamp" < %s',
            (start, end))
        return [r["service"] for r in rows]


def ratio(stats: dict) -> float:
    return (stats["errors"] / stats["total"]) if stats["total"] else 0.0


def analysis_agent(t: Tools, inc: dict, win: tuple[datetime, datetime]) -> dict:
    """Compares the incident window with a historical baseline."""
    svc, det = inc["service"], inc["detected_at"]
    now_s = t.service_stats(svc, *win)
    base_s = t.service_stats(svc, det - timedelta(minutes=20), win[0])
    lat_now, lat_base = now_s["avg_latency"], base_s["avg_latency"]
    return {
        "events_in_window": now_s["total"],
        "error_ratio_now": round(ratio(now_s), 3),
        "error_ratio_baseline": round(ratio(base_s), 3),
        "avg_latency_ms_now": round(lat_now, 1) if lat_now is not None else None,
        "avg_latency_ms_baseline": round(lat_base, 1) if lat_base is not None else None,
        "latency_ratio": round(lat_now / lat_base, 2) if lat_now and lat_base else None,
        "baseline_events": base_s["total"],
    }


def investigation_agent(t: Tools, inc: dict, win: tuple[datetime, datetime]) -> dict:
    """Finds ranked, evidence-linked hypotheses and correlated services."""
    svc = inc["service"]
    events = t.query_events(svc, *win)
    errors = [e for e in events if e["level"] == "error"]
    hypotheses = []

    if errors:
        for msg, count in Counter(e["message"] for e in errors).most_common(3):
            ids = [e["event_id"] for e in errors if e["message"] == msg][:5]
            hypotheses.append({
                "hypothesis": f"Repeated error '{msg}' ({count} of {len(errors)} errors)",
                "confidence": round(count / len(errors), 2),
                "evidence": ids,
            })

    related = []
    for other in t.list_services(*win):
        if other == svc:
            continue
        s = t.service_stats(other, *win)
        if s["errors"] > 0:
            related.append({"service": other, "errors": s["errors"], "total": s["total"]})
    if related:
        hypotheses.append({
            "hypothesis": "Errors also present in " + ", ".join(r["service"] for r in related)
                          + "; a shared dependency or upstream failure is plausible",
            "confidence": 0.4,
            "evidence": [],
        })

    slow = sorted((e for e in events if e["latency_ms"]), key=lambda e: -e["latency_ms"])[:5]
    if inc["type"] == "latency_spike" and slow:
        hypotheses.append({
            "hypothesis": f"Slowest requests reached {slow[0]['latency_ms']:.0f}ms",
            "confidence": 0.5,
            "evidence": [e["event_id"] for e in slow],
        })

    hypotheses.sort(key=lambda h: -h["confidence"])
    return {
        "events_examined": len(events),
        "error_count": len(errors),
        "first_error_at": errors[0]["timestamp"].isoformat() if errors else None,
        "last_error_at": errors[-1]["timestamp"].isoformat() if errors else None,
        "hypotheses": hypotheses,
        "related_services": related,
        "missing_information": [
            "No deploy/change history is available to Pulse",
            "No infrastructure metrics (CPU/memory) are ingested yet",
        ],
    }


def llm_summary(evidence: dict) -> str | None:
    if not OLLAMA_URL:
        return None
    prompt = (
        "You are an SRE assistant. Using ONLY the JSON evidence below, write a 3-sentence "
        "incident summary. Do not invent causes not present in the evidence. If unsure, say so.\n\n"
        f"{evidence}"
    )
    try:
        r = httpx.post(f"{OLLAMA_URL}/api/generate",
                       json={"model": OLLAMA_MODEL, "prompt": prompt, "stream": False}, timeout=90)
        r.raise_for_status()
        return r.json().get("response", "").strip() or None
    except Exception:
        return None  # platform keeps working without the model


def reporting_agent(inc: dict, analysis: dict, investigation: dict, audit: list[dict]) -> dict:
    top = investigation["hypotheses"][0] if investigation["hypotheses"] else None
    facts = [
        f"{inc['service']} triggered a {inc['type']} incident ({inc['severity']}) at {inc['detected_at'].isoformat()}",
        f"Error ratio {analysis['error_ratio_now']:.0%} vs baseline {analysis['error_ratio_baseline']:.0%}",
    ]
    if analysis["latency_ratio"]:
        facts.append(f"Average latency {analysis['avg_latency_ms_now']}ms is {analysis['latency_ratio']}x baseline")

    timeline = []
    if investigation["first_error_at"]:
        timeline.append({"at": investigation["first_error_at"], "event": "First error in window"})
    timeline.append({"at": inc["detected_at"].isoformat(), "event": "Pulse detection rule fired"})
    if investigation["last_error_at"]:
        timeline.append({"at": investigation["last_error_at"], "event": "Last error in window"})
    timeline.sort(key=lambda x: x["at"])

    next_steps = ["Check recent deployments or config changes for " + inc["service"]]
    if investigation["related_services"]:
        next_steps.append("Inspect the shared dependency of: "
                          + ", ".join(r["service"] for r in investigation["related_services"]))
    if inc["type"] == "latency_spike":
        next_steps.append("Check resource saturation (CPU, connections, queue depth) on " + inc["service"])
    else:
        next_steps.append("Review the evidence events linked to the top hypothesis")

    evidence = {"facts": facts, "analysis": analysis, "hypotheses": investigation["hypotheses"][:3]}
    llm_text = llm_summary(evidence)
    summary = llm_text or (
        f"{inc['service']} shows {inc['type'].replace('_', ' ')}. "
        + (f"Leading hypothesis: {top['hypothesis']} (confidence {top['confidence']})." if top
           else "No error evidence found in the window.")
    )
    return {
        "incident_id": str(inc["id"]),
        "service": inc["service"],
        "type": inc["type"],
        "generated_at": utcnow().isoformat(),
        "summary": summary,
        "confirmed_facts": facts,
        "hypotheses": investigation["hypotheses"],
        "related_services": investigation["related_services"],
        "timeline": timeline,
        "next_steps": next_steps,
        "missing_information": investigation["missing_information"],
        "analysis": analysis,
        "tool_calls": audit,
        "llm": {"used": llm_text is not None, "model": OLLAMA_MODEL if llm_text else None},
    }


@app.get("/health")
def health():
    return {"status": "ok"}


@app.post("/investigate")
def investigate(req: InvestigateRequest):
    try:
        with psycopg.connect(DSN, row_factory=dict_row, autocommit=True,
                             options="-c default_transaction_read_only=on") as conn:
            tools = Tools(conn)
            inc = tools.get_incident(req.incident_id)
            if not inc:
                raise HTTPException(404, "incident not found")
            det = inc["detected_at"]
            win = (det - timedelta(seconds=90), det + timedelta(seconds=30))
            analysis = analysis_agent(tools, inc, win)
            investigation = investigation_agent(tools, inc, win)
            return reporting_agent(inc, analysis, investigation, tools.audit)
    except psycopg.Error as e:
        raise HTTPException(503, f"database error: {e.__class__.__name__}")
