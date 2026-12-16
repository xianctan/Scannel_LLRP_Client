import { useEffect, useRef, useState } from "react";
import type { GpioState, ReaderEvent, RfidApi } from "./api";

interface IoPanelProps {
  api: RfidApi | null;
  readerId: string;
  connected: boolean;
  inputCount: number;
  outputCount: number;
}

function describe(event: ReaderEvent): string {
  switch (event.kind) {
    case "gpi": return `Input ${event.port} went ${event.high ? "high" : "low"}`;
    case "rospec": return `Inventory ${event.name ?? "event"} (ROSpec ${event.roSpecId})`;
    default: return `AISpec ${event.name ?? "event"} (ROSpec ${event.roSpecId}, spec ${event.specIndex})`;
  }
}

/** Shown only for a reader that reports inputs or outputs. Inputs follow the reader's events; an output asks before it is switched on. */
export function IoPanel({ api, readerId, connected, inputCount, outputCount }: IoPanelProps) {
  const [gpio, setGpio] = useState<GpioState | null>(null);
  const [events, setEvents] = useState<{ id: number; text: string }[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [asking, setAsking] = useState<number | null>(null);
  const nextEventId = useRef(1);

  async function refresh() {
    if (!api) return;
    try {
      setGpio(await api.gpio(readerId));
      setError(null);
    } catch (value) {
      setError(value instanceof Error ? value.message : String(value));
    }
  }

  useEffect(() => {
    if (!api || !connected || inputCount + outputCount === 0) return;
    const controller = new AbortController();
    void (async () => {
      try {
        await api.enableEvents(readerId);
        await refresh();
        await api.streamEvents(readerId, controller.signal, (incoming) => {
          setEvents((current) => [
            ...incoming.slice().reverse().map((event) => ({ id: nextEventId.current++, text: describe(event) })),
            ...current,
          ].slice(0, 6));
          if (incoming.some((event) => event.kind === "gpi")) void refresh();
        });
      } catch (value) {
        if (!controller.signal.aborted) setError(value instanceof Error ? value.message : String(value));
      }
    })();
    return () => controller.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, readerId, connected, inputCount, outputCount]);

  async function switchOutput(port: number, on: boolean) {
    if (!api) return;
    setBusy(true);
    try {
      setGpio(await api.setOutput(readerId, port, on));
      setError(null);
    } catch (value) {
      setError(value instanceof Error ? value.message : String(value));
    } finally {
      setBusy(false);
      setAsking(null);
    }
  }

  return (
    <div className="io-section">
      <div className="antenna-heading">
        <p className="field-label">INPUTS AND OUTPUTS</p>
        <button className="antenna-refresh" onClick={() => void refresh()} disabled={!connected || busy}>Refresh</button>
      </div>
      {inputCount > 0 && (
        <div className="io-row" aria-label="Inputs">
          {Array.from({ length: inputCount }, (_, index) => index + 1).map((port) => {
            const input = gpio?.inputs.find((entry) => entry.port === port);
            const state = input?.state ?? "unknown";
            return (
              <div key={port} className={`io-badge ${state}`} aria-label={`Input ${port} is ${state}`}>
                <span>IN {port}</span><strong>{state}</strong>
              </div>
            );
          })}
        </div>
      )}
      {outputCount > 0 && (
        <div className="io-row" aria-label="Outputs">
          {Array.from({ length: outputCount }, (_, index) => index + 1).map((port) => {
            const on = gpio?.outputs.find((entry) => entry.port === port)?.on ?? false;
            return (
              <button
                key={port}
                role="switch"
                aria-checked={on}
                aria-label={`Output ${port}`}
                className={`io-switch ${on ? "on" : ""}`}
                disabled={!connected || busy}
                onClick={() => (on ? void switchOutput(port, false) : setAsking(port))}
              >
                <span>OUT {port}</span><strong>{on ? "on" : "off"}</strong>
              </button>
            );
          })}
        </div>
      )}
      {error && <p className="tid-error" role="alert">{error}</p>}
      {events.length > 0 && (
        <ul className="io-events" aria-label="Recent reader events">
          {events.map((event) => <li key={event.id}>{event.text}</li>)}
        </ul>
      )}
      {asking !== null && (
        <div className="tool-dialog-backdrop">
          <div className="tool-dialog" role="alertdialog" aria-modal="true" aria-labelledby="io-dialog-title">
            <h3 id="io-dialog-title">Turn output {asking} on?</h3>
            <p>An output can drive real equipment (a light, a gate, a relay). Make sure it is safe to switch.</p>
            <div className="tool-dialog-buttons">
              <button onClick={() => setAsking(null)} disabled={busy}>Cancel</button>
              <button className="tool-submit" onClick={() => void switchOutput(asking, true)} disabled={busy}>
                {busy ? "Working…" : "Turn on"}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
