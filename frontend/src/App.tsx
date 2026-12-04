import { useCallback, useEffect, useState } from "react";

type ServiceStat = { service: string; events: number; errors: number; avgLatencyMs: number | null };
type Stats = { totalEvents: number; pendingEvents: number; openIncidents: number; services: ServiceStat[] };
type Evt = { id: string; service: string; level: string; message: string; latencyMs: number | null; timestamp: string };
type Incident = {
  id: string; service: string; type: string; severity: string; summary: string;
  status: string; detectedAt: string; report: string | null;
};
type Hypothesis = { hypothesis: string; confidence: number; evidence: string[] };
type Report = {
  summary: string; confirmed_facts: string[]; hypotheses: Hypothesis[];
  timeline: { at: string; event: string }[]; next_steps: string[];
  missing_information: string[]; llm: { used: boolean; model: string | null };
};

async function api<T>(path: string, init?: RequestInit): Promise<T> {
  const r = await fetch("/api" + path, init);
  if (!r.ok) throw new Error(await r.text());
  return r.json();
}

export default function App() {
  const [stats, setStats] = useState<Stats | null>(null);
  const [events, setEvents] = useState<Evt[]>([]);
  const [incidents, setIncidents] = useState<Incident[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const [s, e, i] = await Promise.all([
        api<Stats>("/stats"), api<Evt[]>("/events?limit=25"), api<Incident[]>("/incidents"),
      ]);
      setStats(s); setEvents(e); setIncidents(i); setError(null);
    } catch (err) { setError(String(err)); }
  }, []);

  useEffect(() => { refresh(); const t = setInterval(refresh, 3000); return () => clearInterval(t); }, [refresh]);

  const act = async (id: string, action: "investigate" | "resolve") => {
    setBusy(true);
    try { await api(`/incidents/${id}/${action}`, { method: "POST" }); await refresh(); }
    catch (err) { setError(String(err)); }
    setBusy(false);
  };

  const sel = incidents.find((i) => i.id === selected);
  const report: Report | null = sel?.report ? JSON.parse(sel.report) : null;

  return (
    <div className="wrap">
      <h1>Pulse <span className="muted">Agentic Telemetry &amp; Operations Intelligence</span></h1>
      {error && <div className="err">API error: {error}</div>}

      <div className="cards">
        <div className="card"><b>{stats?.totalEvents ?? "–"}</b>events</div>
        <div className="card"><b>{stats?.pendingEvents ?? "–"}</b>pending</div>
        <div className={"card" + (stats?.openIncidents ? " bad" : "")}><b>{stats?.openIncidents ?? "–"}</b>open incidents</div>
      </div>

      <h2>Services (last 5 min)</h2>
      <table>
        <thead><tr><th>Service</th><th>Events</th><th>Errors</th><th>Avg latency</th></tr></thead>
        <tbody>
          {stats?.services.map((s) => (
            <tr key={s.service}>
              <td>{s.service}</td><td>{s.events}</td>
              <td className={s.errors / s.events > 0.3 ? "badtext" : ""}>{s.errors}</td>
              <td>{s.avgLatencyMs ? `${s.avgLatencyMs.toFixed(0)} ms` : "–"}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <h2>Incidents</h2>
      {incidents.length === 0 && <p className="muted">None yet. Run the generator with --incident error.</p>}
      {incidents.map((i) => (
        <div key={i.id} className={"inc " + i.status} onClick={() => setSelected(i.id)}>
          <div><span className={"pill " + i.severity}>{i.severity}</span> {i.summary}
            <div className="muted">{new Date(i.detectedAt).toLocaleTimeString()} · {i.status}</div></div>
          <div className="btns">
            <button disabled={busy} onClick={(e) => { e.stopPropagation(); setSelected(i.id); act(i.id, "investigate"); }}>
              {i.report ? "Re-investigate" : "Investigate"}</button>
            {i.status === "open" && <button disabled={busy} onClick={(e) => { e.stopPropagation(); act(i.id, "resolve"); }}>Resolve</button>}
          </div>
        </div>
      ))}

      {report && (
        <div className="report">
          <h2>Investigation report</h2>
          <p>{report.summary}</p>
          <p className="muted">LLM: {report.llm.used ? report.llm.model : "off (deterministic)"}</p>
          <h3>Confirmed facts</h3><ul>{report.confirmed_facts.map((f, k) => <li key={k}>{f}</li>)}</ul>
          <h3>Hypotheses</h3>
          <ul>{report.hypotheses.map((h, k) => (
            <li key={k}>{h.hypothesis} <span className="muted">({Math.round(h.confidence * 100)}% · {h.evidence.length} evidence events)</span></li>
          ))}</ul>
          <h3>Timeline</h3><ul>{report.timeline.map((t, k) => <li key={k}>{new Date(t.at).toLocaleTimeString()} – {t.event}</li>)}</ul>
          <h3>Next steps</h3><ul>{report.next_steps.map((n, k) => <li key={k}>{n}</li>)}</ul>
          <h3>Missing information</h3><ul>{report.missing_information.map((n, k) => <li key={k}>{n}</li>)}</ul>
        </div>
      )}

      <h2>Live events</h2>
      <table>
        <thead><tr><th>Time</th><th>Service</th><th>Level</th><th>Message</th><th>ms</th></tr></thead>
        <tbody>
          {events.map((e) => (
            <tr key={e.id}>
              <td>{new Date(e.timestamp).toLocaleTimeString()}</td><td>{e.service}</td>
              <td className={e.level === "error" ? "badtext" : ""}>{e.level}</td>
              <td>{e.message}</td><td>{e.latencyMs?.toFixed(0) ?? "–"}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
