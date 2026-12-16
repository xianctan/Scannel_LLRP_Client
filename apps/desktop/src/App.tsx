import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { locateBackend, RfidApi, type ReaderSnapshot, type TagObservation } from "./api";
import { IoPanel } from "./IoPanel";
import { TagTools } from "./TagTools";
import { lastProfile, loadProfiles, saveProfile, type ReaderProfile } from "./profiles";
import "./App.css";

const DEFAULT_ROSPEC_ID = 1001;
const TID_STATUS_LABELS = [
  "Success",
  "Tag error",
  "No response from tag",
  "Reader error",
  "Memory overrun",
  "Memory locked",
  "Incorrect password",
];

interface TagRow extends TagObservation { totalReads: number }

function App() {
  const [backendUrl, setBackendUrl] = useState<string | null>(null);
  const api = useMemo(() => backendUrl ? new RfidApi(backendUrl) : null, [backendUrl]);
  const [readerId, setReaderId] = useState("impinj-143129");
  const [host, setHost] = useState("impinj-14-31-29.local");
  const [port, setPort] = useState(5084);
  const [profileAntennaCount, setProfileAntennaCount] = useState(4);
  const [profiles, setProfiles] = useState<ReaderProfile[]>([]);
  const [reader, setReader] = useState<ReaderSnapshot | null>(null);
  const [selectedAntennas, setSelectedAntennas] = useState<number[]>([1, 2, 3, 4]);
  const [tags, setTags] = useState<Map<string, TagRow>>(new Map());
  const [search, setSearch] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [serviceOnline, setServiceOnline] = useState(false);
  const [readRate, setReadRate] = useState(0);
  const [antennaPowerIndices, setAntennaPowerIndices] = useState<Record<number, number | null>>({});
  const [rfModeIdentifier, setRfModeIdentifier] = useState<number | null>(null);
  const [gen2Session, setGen2Session] = useState<number | null>(null);
  const [tagPopulation, setTagPopulation] = useState(32);
  const [gen2Target, setGen2Target] = useState<number | null>(null);
  const [epcPrefix, setEpcPrefix] = useState("");
  const [includeMatchingEpcs, setIncludeMatchingEpcs] = useState(true);
  const [inventoryDurationSeconds, setInventoryDurationSeconds] = useState<number | null>(null);
  const [startInput, setStartInput] = useState<number | null>(null);
  const [startLevel, setStartLevel] = useState<"high" | "low">("high");
  const [stopInput, setStopInput] = useState<number | null>(null);
  const [stopLevel, setStopLevel] = useState<"high" | "low">("low");
  const [stopTimeoutSeconds, setStopTimeoutSeconds] = useState(0);
  const [selectedEpc, setSelectedEpc] = useState<string | null>(null);
  const [tidBusy, setTidBusy] = useState(false);
  const [tidError, setTidError] = useState<string | null>(null);
  const readsSinceSample = useRef(0);
  const streamController = useRef<AbortController | null>(null);

  const connected = reader?.state === "Connected";
  const activeRoSpecId = reader?.activeRoSpecIds[0];
  const inventoryRunning = activeRoSpecId !== undefined;
  const antennaCount = reader?.capabilities?.maximumAntennas ?? profileAntennaCount;
  const gpiCount = reader?.capabilities?.gpiCount ?? 0;
  const gpoCount = reader?.capabilities?.gpoCount ?? 0;
  const regulatory = reader?.capabilities?.regulatory;
  const powerLevels = regulatory?.transmitPowerLevels ?? [];
  const rfModes = regulatory?.rfModes ?? [];
  const frequenciesKhz = regulatory?.frequencyHopping
    ? regulatory.frequencyHopTables.flatMap((table) => table.frequenciesKhz)
    : regulatory?.fixedFrequenciesKhz ?? [];
  const powerSummary = powerLevels.length === 0
    ? "Not reported"
    : `${Math.min(...powerLevels.map((level) => level.dbm)).toFixed(2)}–${Math.max(...powerLevels.map((level) => level.dbm)).toFixed(2)} dBm`;
  const frequencySummary = frequenciesKhz.length === 0
    ? "Not reported"
    : `${(Math.min(...frequenciesKhz) / 1000).toFixed(3)}–${(Math.max(...frequenciesKhz) / 1000).toFixed(3)} MHz`;
  const channelSummary = regulatory?.frequencyHopping
    ? `${regulatory.frequencyHopTables.length} hop table${regulatory.frequencyHopTables.length === 1 ? "" : "s"} · ${frequenciesKhz.length} channels`
    : `${frequenciesKhz.length} fixed channel${frequenciesKhz.length === 1 ? "" : "s"}`;
  const selectedPowerValues = selectedAntennas.map((antenna) => antennaPowerIndices[antenna] ?? null);
  const sharedPowerValue = selectedPowerValues.length === 0
    ? ""
    : selectedPowerValues.every((value) => value === selectedPowerValues[0])
      ? selectedPowerValues[0] ?? ""
      : "mixed";
  const antennaProperties = new Map(
    (reader?.antennaProperties ?? []).map((antenna) => [antenna.antennaId, antenna]),
  );
  const disconnectedSelected = selectedAntennas.filter((antenna) =>
    antennaProperties.get(antenna)?.connected === false,
  );

  useEffect(() => {
    const storedProfiles = loadProfiles();
    setProfiles(storedProfiles);
    const stored = lastProfile(storedProfiles);
    if (stored) applyProfile(stored);
  }, []);

  useEffect(() => {
    let cancelled = false;
    void locateBackend().then((status) => {
      if (cancelled) return;
      if (status.url) setBackendUrl(status.url);
      if (status.error) setError(status.error);
    }).catch(reportError);
    return () => { cancelled = true; };
  }, []);

  const refresh = useCallback(async () => {
    if (!api) return;
    try {
      const readers = await api.readers();
      setServiceOnline(true);
      setReader(readers.find((item) => item.id === readerId) ?? readers[0] ?? null);
    } catch {
      setServiceOnline(false);
    }
  }, [api, readerId]);

  useEffect(() => {
    void refresh();
    const timer = window.setInterval(() => void refresh(), inventoryRunning ? 1000 : 5000);
    return () => window.clearInterval(timer);
  }, [refresh, inventoryRunning]);

  useEffect(() => {
    const timer = window.setInterval(() => {
      setReadRate(readsSinceSample.current);
      readsSinceSample.current = 0;
    }, 1000);
    return () => window.clearInterval(timer);
  }, []);

  useEffect(() => () => streamController.current?.abort(), []);

  useEffect(() => {
    if (connected && activeRoSpecId === undefined && streamController.current) {
      streamController.current.abort();
      streamController.current = null;
      setReadRate(0);
    }
  }, [connected, activeRoSpecId]);

  function reportError(value: unknown) {
    setError(value instanceof Error ? value.message : String(value));
  }

  function applyProfile(profile: ReaderProfile) {
    setReaderId(profile.readerId);
    setHost(profile.host);
    setPort(profile.port);
    setProfileAntennaCount(profile.antennaCount);
    setSelectedAntennas(profile.selectedAntennas);
    setAntennaPowerIndices(profile.antennaPowerIndices ?? {});
    setRfModeIdentifier(profile.rfModeIdentifier ?? null);
    setGen2Session(profile.gen2Session ?? null);
    setTagPopulation(profile.tagPopulation ?? 32);
    setGen2Target(profile.gen2Target ?? null);
    setEpcPrefix(profile.epcPrefix ?? "");
    setIncludeMatchingEpcs(profile.includeMatchingEpcs ?? true);
    setInventoryDurationSeconds(profile.inventoryDurationSeconds ?? null);
  }

  function persistProfile(
    count = antennaCount,
    antennas = selectedAntennas,
    powerIndices = antennaPowerIndices,
    modeIdentifier = rfModeIdentifier,
    session = gen2Session,
    population = tagPopulation,
    target = gen2Target,
    prefix = epcPrefix,
    includeMatches = includeMatchingEpcs,
    durationSeconds = inventoryDurationSeconds,
  ) {
    setProfiles(saveProfile({
      readerId,
      host,
      port,
      antennaCount: count,
      selectedAntennas: antennas,
      antennaPowerIndices: powerIndices,
      rfModeIdentifier: modeIdentifier,
      gen2Session: session,
      tagPopulation: population,
      gen2Target: target,
      epcPrefix: prefix,
      includeMatchingEpcs: includeMatches,
      inventoryDurationSeconds: durationSeconds,
    }));
  }

  function beginTagStream(id: string) {
    if (!api) {
      reportError("The local RFID service is still starting.");
      return;
    }
    streamController.current?.abort();
    const controller = new AbortController();
    streamController.current = controller;
    void api.streamTags(id, controller.signal, (tag) => {
      readsSinceSample.current += tag.seenCount;
      setTags((current) => {
        const next = new Map(current);
        const existing = next.get(tag.epc);
        next.set(tag.epc, {
          ...tag,
          tid: tag.tid ?? existing?.tid ?? null,
          totalReads: (existing?.totalReads ?? 0) + tag.seenCount,
        });
        return next;
      });
    }).catch((value: unknown) => {
      if (!controller.signal.aborted) reportError(value);
    });
  }

  async function perform(action: () => Promise<void>) {
    setBusy(true);
    setError(null);
    try { await action(); } catch (value) { reportError(value); } finally { setBusy(false); }
  }

  function connect() {
    void perform(async () => {
      if (!api) throw new Error("The local RFID service is still starting.");
      const snapshot = await api.connect({ readerId, host, port });
      setReader(snapshot);
      setServiceOnline(true);
      const count = snapshot.capabilities?.maximumAntennas ?? 1;
      setProfileAntennaCount(count);
      const validSelection = selectedAntennas.filter((antenna) => antenna <= count);
      const antennas = validSelection.length > 0
        ? validSelection
        : Array.from({ length: count }, (_, index) => index + 1);
      const advertisedIndices = new Set(
        snapshot.capabilities?.regulatory?.transmitPowerLevels.map((level) => level.index) ?? [],
      );
      const validPowerIndices = Object.fromEntries(
        Object.entries(antennaPowerIndices).filter(([antenna, index]) =>
          Number(antenna) <= count && (index === null || advertisedIndices.has(index))),
      );
      const advertisedModes = new Set(
        snapshot.capabilities?.regulatory?.rfModes.map((mode) => mode.modeIdentifier) ?? [],
      );
      const validModeIdentifier = rfModeIdentifier !== null && advertisedModes.has(rfModeIdentifier)
        ? rfModeIdentifier
        : null;
      const validTarget = snapshot.capabilities?.canDoTagInventoryStateAwareSingulation
        ? gen2Target
        : null;
      setSelectedAntennas(antennas);
      setAntennaPowerIndices(validPowerIndices);
      setRfModeIdentifier(validModeIdentifier);
      setGen2Target(validTarget);
      persistProfile(count, antennas, validPowerIndices, validModeIdentifier, gen2Session, tagPopulation, validTarget, epcPrefix, includeMatchingEpcs, inventoryDurationSeconds);
    });
  }

  function disconnect() {
    void perform(async () => {
      if (!api) throw new Error("The local RFID service is unavailable.");
      streamController.current?.abort();
      await api.disconnect(readerId);
      setReader(null);
      setTags(new Map());
      setSelectedEpc(null);
      setTidError(null);
      setReadRate(0);
    });
  }

  function startInventory() {
    void perform(async () => {
      if (!api) throw new Error("The local RFID service is unavailable.");
      if (selectedAntennas.length === 0) throw new Error("Select at least one antenna.");
      if (gen2Session !== null && (!Number.isInteger(tagPopulation) || tagPopulation < 1 || tagPopulation > 65535)) {
        throw new Error("Tag population must be a whole number from 1 to 65,535.");
      }
      const normalizedPrefix = epcPrefix.replace(/[\s:-]/g, "");
      if (normalizedPrefix && !/^[0-9a-f]+$/i.test(normalizedPrefix)) {
        throw new Error("The EPC prefix must contain only hexadecimal digits.");
      }
      if (stopTimeoutSeconds < 0 || !Number.isInteger(stopTimeoutSeconds)) {
        throw new Error("The stop timeout is a whole number of seconds (0 for none).");
      }
      if (normalizedPrefix && gen2Target !== null) {
        throw new Error("EPC filtering cannot yet be combined with target A/B selection.");
      }
      const snapshot = await api.startInventory(
        readerId,
        DEFAULT_ROSPEC_ID,
        selectedAntennas,
        selectedAntennas
          .filter((antenna) => antennaPowerIndices[antenna] !== null && antennaPowerIndices[antenna] !== undefined)
          .map((antenna) => ({
            antennaId: antenna,
            transmitPowerIndex: antennaPowerIndices[antenna]!,
          })),
        rfModeIdentifier,
        gen2Session === null ? null : {
          session: gen2Session,
          tagPopulation,
          tagTransitTimeMilliseconds: 0,
          target: gen2Target,
        },
        normalizedPrefix ? { prefixHex: normalizedPrefix, includeMatches: includeMatchingEpcs } : null,
        stopInput === null && inventoryDurationSeconds !== null ? inventoryDurationSeconds * 1000 : null,
        startInput === null ? null : { port: startInput, high: startLevel === "high" },
        stopInput === null ? null : {
          port: stopInput,
          high: stopLevel === "high",
          timeoutMilliseconds: stopTimeoutSeconds * 1000,
        },
      );
      setReader(snapshot);
      persistProfile();
      beginTagStream(readerId);
    });
  }

  function stopInventory() {
    void perform(async () => {
      if (!api) throw new Error("The local RFID service is unavailable.");
      streamController.current?.abort();
      const snapshot = await api.stopInventory(readerId, activeRoSpecId ?? DEFAULT_ROSPEC_ID);
      setReader(snapshot);
      setReadRate(0);
    });
  }

  function refreshAntennas() {
    void perform(async () => {
      if (!api || !connected) throw new Error("Connect a reader before refreshing antenna status.");
      setReader(await api.refreshAntennas(readerId));
    });
  }

  async function readSelectedTid() {
    if (!api || !inventoryRunning || !selectedEpc) return;
    const tag = tags.get(selectedEpc);
    if (!tag) return;

    setTidBusy(true);
    setTidError(null);
    try {
      const result = await api.readTid(
        readerId,
        tag.epc,
        tag.antennaId ?? 0,
        activeRoSpecId ?? DEFAULT_ROSPEC_ID,
      );
      if (result.status !== 0 || !result.tid) {
        throw new Error(TID_STATUS_LABELS[result.status] ?? `Unknown TID read result ${result.status}`);
      }
      setTags((current) => {
        const existing = current.get(result.epc);
        if (!existing) return current;
        const next = new Map(current);
        next.set(result.epc, { ...existing, tid: result.tid });
        return next;
      });
    } catch (value) {
      setTidError(value instanceof Error ? value.message : String(value));
    } finally {
      setTidBusy(false);
    }
  }

  function toggleAntenna(id: number) {
    setSelectedAntennas((current) => current.includes(id)
      ? current.filter((value) => value !== id)
      : [...current, id].sort());
  }

  function setAntennaLayout(count: number) {
    setProfileAntennaCount(count);
    setSelectedAntennas(Array.from({ length: count }, (_, index) => index + 1));
  }

  function setPowerForSelected(index: number | null) {
    setAntennaPowerIndices((current) => ({
      ...current,
      ...Object.fromEntries(selectedAntennas.map((antenna) => [antenna, index])),
    }));
  }

  function setAntennaPower(antenna: number, index: number | null) {
    setAntennaPowerIndices((current) => ({ ...current, [antenna]: index }));
  }

  const visibleTags = [...tags.values()]
    .filter((tag) => tag.epc.toLowerCase().includes(search.trim().toLowerCase()));
  const selectedTag = selectedEpc ? tags.get(selectedEpc) ?? null : null;
  const totalReads = [...tags.values()].reduce((sum, tag) => sum + tag.totalReads, 0);

  return (
    <div className="app-shell">
      <aside className="sidebar">
        <div className="brand-mark">RF</div>
        <nav aria-label="Main navigation">
          <button className="nav-item active" aria-label="Inventory">⌁</button>
          <button className="nav-item" aria-label="Readers">◫</button>
          <button className="nav-item" aria-label="Settings">⚙</button>
        </nav>
        <div className={`service-light ${serviceOnline ? "online" : ""}`} title="Local service status" />
      </aside>

      <main>
        <header className="topbar">
          <div><p className="eyebrow">RFID OPERATIONS</p><h1>LLRP Console</h1></div>
          <div className={`connection-pill ${connected ? "connected" : ""}`}>
            <span className="status-dot" />{connected ? "Reader connected" : "Reader offline"}
          </div>
        </header>

        {error && <div className="error-banner"><span>!</span>{error}<button onClick={() => setError(null)}>×</button></div>}

        <section className="reader-panel">
          <div className="reader-heading">
            <div className="reader-icon">▥</div>
            <div><p className="section-label">READER ENDPOINT</p><h2>{connected ? reader.id : "Connect an LLRP reader"}</h2>{connected && <p className="muted">{reader.host}:{reader.port}</p>}</div>
          </div>

          {!connected ? (
            <div className="connect-form">
              <label>Reader ID<input list="reader-profiles" value={readerId} onChange={(event) => {
                setReaderId(event.target.value);
                const stored = profiles.find((profile) => profile.readerId === event.target.value);
                if (stored) applyProfile(stored);
              }} /><datalist id="reader-profiles">{profiles.map((profile) => <option key={profile.readerId} value={profile.readerId}>{profile.host}</option>)}</datalist></label>
              <label>Hostname or IP<input value={host} onChange={(event) => setHost(event.target.value)} /></label>
              <label>Port<input type="number" value={port} onChange={(event) => setPort(Number(event.target.value))} /></label>
              <label>Ports<select value={profileAntennaCount} onChange={(event) => setAntennaLayout(Number(event.target.value))}><option value={4}>4</option><option value={8}>8</option></select></label>
              <button className="primary" onClick={connect} disabled={busy || !serviceOnline || !readerId || !host}>{busy ? "Connecting…" : serviceOnline ? "Connect reader" : "Starting service…"}</button>
            </div>
          ) : (
            <div className="reader-details">
              <div><span>MODEL</span><strong>{reader.capabilities?.modelNumber ?? "—"}</strong></div>
              <div><span>FIRMWARE</span><strong>{reader.capabilities?.firmwareVersion.split("+")[0] ?? "—"}</strong></div>
              <div><span>PROTOCOL</span><strong>{reader.protocolVersion.replace("Version", "LLRP ").replace(/_/g, ".")}</strong></div>
              <div><span>ANTENNAS</span><strong>{antennaCount}</strong></div>
              <button className="ghost danger" onClick={disconnect} disabled={busy || inventoryRunning}>Disconnect</button>
            </div>
          )}
        </section>

        <section className="workspace-grid">
          <div className="control-card">
            <div className="card-title"><div><p className="section-label">INVENTORY</p><h2>Read control</h2></div><span className={`live-badge ${inventoryRunning ? "active" : ""}`}>{inventoryRunning ? "LIVE" : "IDLE"}</span></div>
            {connected && reader.configuredRoSpecs.length > 0 && (
              <div className="rospec-notice">
                <span>READER ROSPECS</span>
                <strong>{reader.configuredRoSpecs.map((roSpec) => `#${roSpec.id} ${roSpec.state}`).join(" · ")}</strong>
                <small>Read-only inspection · existing ROSpecs are never removed automatically</small>
              </div>
            )}
            <div className="rf-capabilities">
              <div>
                <span>REGULATORY</span>
                <strong>{regulatory ? `ISO ${regulatory.countryCode} · standard ${regulatory.communicationsStandard}` : "Not reported"}</strong>
              </div>
              <div>
                <span>TX POWER</span>
                {powerLevels.length > 0 ? (
                  <select
                    className="power-select"
                    value={sharedPowerValue}
                    onChange={(event) => setPowerForSelected(event.target.value === "" ? null : Number(event.target.value))}
                    disabled={inventoryRunning}
                    title={powerSummary}
                  >
                    {sharedPowerValue === "mixed" && <option value="mixed" disabled>Mixed per antenna</option>}
                    <option value="">Reader default</option>
                    {[...powerLevels].sort((a, b) => a.dbm - b.dbm).map((level) => (
                      <option key={level.index} value={level.index}>{level.dbm.toFixed(2)} dBm · index {level.index}</option>
                    ))}
                  </select>
                ) : <strong>{powerSummary}</strong>}
              </div>
              <div>
                <span>{regulatory?.frequencyHopping ? "FREQUENCY HOPPING" : "FIXED FREQUENCY"}</span>
                <strong title={channelSummary}>{frequencySummary}</strong>
                {regulatory && <small>{channelSummary}</small>}
              </div>
              <div>
                <span>GEN2 RF MODE</span>
                {rfModes.length > 0 ? (
                  <select
                    className="power-select"
                    value={rfModeIdentifier ?? ""}
                    onChange={(event) => setRfModeIdentifier(event.target.value === "" ? null : Number(event.target.value))}
                    disabled={inventoryRunning}
                  >
                    <option value="">Reader default</option>
                    {rfModes.map((mode) => (
                      <option key={mode.modeIdentifier} value={mode.modeIdentifier}>
                        Mode {mode.modeIdentifier} · {mode.modulation} · {(mode.backscatterDataRateBps / 1000).toFixed(0)} kbps
                      </option>
                    ))}
                  </select>
                ) : <strong>Not reported</strong>}
                {rfModeIdentifier !== null && <small>Tari uses the advertised minimum for this mode</small>}
              </div>
              <div>
                <span>GEN2 SESSION</span>
                <select
                  className="power-select"
                  value={gen2Session ?? ""}
                  onChange={(event) => setGen2Session(event.target.value === "" ? null : Number(event.target.value))}
                  disabled={inventoryRunning}
                >
                  <option value="">Reader default</option>
                  <option value={0}>S0</option>
                  <option value={1}>S1</option>
                  <option value={2}>S2</option>
                  <option value={3}>S3</option>
                </select>
                <small>Controls how tags retain their inventoried state</small>
              </div>
              <div>
                <span>TAG POPULATION</span>
                <input
                  className="power-select"
                  type="number"
                  min={1}
                  max={65535}
                  step={1}
                  value={tagPopulation}
                  onChange={(event) => setTagPopulation(Number(event.target.value))}
                  disabled={inventoryRunning || gen2Session === null}
                />
                <small>{gen2Session === null ? "Enable a session to override the reader" : "Estimated tags in the antenna field"}</small>
              </div>
              <div>
                <span>GEN2 TARGET</span>
                <select
                  className="power-select"
                  value={gen2Target ?? ""}
                  onChange={(event) => setGen2Target(event.target.value === "" ? null : Number(event.target.value))}
                  disabled={inventoryRunning || gen2Session === null || !reader?.capabilities?.canDoTagInventoryStateAwareSingulation}
                >
                  <option value="">Reader managed</option>
                  <option value={0}>State A</option>
                  <option value={1}>State B</option>
                </select>
                <small>{reader?.capabilities?.canDoTagInventoryStateAwareSingulation ? "Inventory only tags in the selected state" : "Not supported by this reader"}</small>
              </div>
              <div>
                <span>EPC PREFIX FILTER</span>
                <input
                  className="power-select"
                  value={epcPrefix}
                  onChange={(event) => setEpcPrefix(event.target.value.toUpperCase())}
                  placeholder="Example: 3008"
                  disabled={inventoryRunning || gen2Target !== null}
                />
                <small>Hexadecimal prefix from the first EPC bit</small>
              </div>
              <div>
                <span>FILTER ACTION</span>
                <select
                  className="power-select"
                  value={includeMatchingEpcs ? "include" : "exclude"}
                  onChange={(event) => setIncludeMatchingEpcs(event.target.value === "include")}
                  disabled={inventoryRunning || !epcPrefix.trim() || gen2Target !== null}
                >
                  <option value="include">Include matches only</option>
                  <option value="exclude">Exclude matches</option>
                </select>
                <small>Applied by the reader before tag reports are sent</small>
              </div>
              <div>
                <span>INVENTORY DURATION</span>
                <select
                  className="power-select"
                  value={inventoryDurationSeconds ?? ""}
                  onChange={(event) => setInventoryDurationSeconds(event.target.value === "" ? null : Number(event.target.value))}
                  disabled={inventoryRunning}
                >
                  <option value="">Continuous</option>
                  <option value={5}>5 seconds</option>
                  <option value={10}>10 seconds</option>
                  <option value={30}>30 seconds</option>
                  <option value={60}>60 seconds</option>
                </select>
                <small>Reader stops automatically; the ROSpec is then removed</small>
              </div>
              <div>
                <span>START ON INPUT</span>
                <div className="trigger-row">
                  <select
                    className="power-select"
                    aria-label="Start trigger input"
                    value={startInput ?? ""}
                    onChange={(event) => setStartInput(event.target.value === "" ? null : Number(event.target.value))}
                    disabled={inventoryRunning || gpiCount === 0}
                  >
                    <option value="">Start immediately</option>
                    {Array.from({ length: gpiCount }, (_, index) => index + 1).map((port) => <option key={port} value={port}>Input {port}</option>)}
                  </select>
                  <select
                    className="power-select"
                    aria-label="Start trigger level"
                    value={startLevel}
                    onChange={(event) => setStartLevel(event.target.value as "high" | "low")}
                    disabled={inventoryRunning || startInput === null}
                  >
                    <option value="high">goes high</option>
                    <option value="low">goes low</option>
                  </select>
                </div>
                <small>{gpiCount === 0 ? "This reader has no inputs." : startInput === null ? "Reading begins when you press Start." : `The reader waits for input ${startInput} to go ${startLevel}; it must change, not just be ${startLevel}.`}</small>
              </div>
              <div>
                <span>STOP ON INPUT</span>
                <div className="trigger-row">
                  <select
                    className="power-select"
                    aria-label="Stop trigger input"
                    value={stopInput ?? ""}
                    onChange={(event) => setStopInput(event.target.value === "" ? null : Number(event.target.value))}
                    disabled={inventoryRunning || gpiCount === 0}
                  >
                    <option value="">Duration only</option>
                    {Array.from({ length: gpiCount }, (_, index) => index + 1).map((port) => <option key={port} value={port}>Input {port}</option>)}
                  </select>
                  <select
                    className="power-select"
                    aria-label="Stop trigger level"
                    value={stopLevel}
                    onChange={(event) => setStopLevel(event.target.value as "high" | "low")}
                    disabled={inventoryRunning || stopInput === null}
                  >
                    <option value="low">goes low</option>
                    <option value="high">goes high</option>
                  </select>
                </div>
                {stopInput !== null && (
                  <label className="trigger-timeout">Also stop after (seconds, 0 = never)
                    <input type="number" min={0} step={1} value={stopTimeoutSeconds} onChange={(event) => setStopTimeoutSeconds(Number(event.target.value))} disabled={inventoryRunning} />
                  </label>
                )}
                <small>{gpiCount === 0 ? "This reader has no inputs." : stopInput === null ? "" : "Start on one level and stop on the other for press-and-hold reading."}</small>
              </div>
            </div>
            {rfModes.length > 0 && (
              <details className="rf-mode-panel">
                <summary><span>GEN2 RF MODES</span><strong>{rfModes.length}</strong></summary>
                <div className="rf-mode-list">
                  {rfModes.map((mode) => (
                    <div key={mode.modeIdentifier} className="rf-mode-row">
                      <div><strong>Mode {mode.modeIdentifier}</strong><small>{mode.modulation} · {mode.forwardLinkModulation}</small></div>
                      <div><strong>{(mode.backscatterDataRateBps / 1000).toFixed(0)} kbps</strong><small>DR {mode.divideRatio} · PIE {mode.pieValue}</small></div>
                      <div><strong>{(mode.minimumTariNanoseconds / 1000).toFixed(2)}–{(mode.maximumTariNanoseconds / 1000).toFixed(2)} µs</strong><small>{mode.spectralMask}{mode.epcHagConformance ? " · HAG" : ""}</small></div>
                    </div>
                  ))}
                </div>
              </details>
            )}
            <div className="antenna-section">
              <div className="antenna-heading">
                <p className="field-label">ACTIVE ANTENNAS</p>
                <button className="antenna-refresh" onClick={refreshAntennas} disabled={!connected || busy || inventoryRunning}>Refresh status</button>
              </div>
              {disconnectedSelected.length > 0 && (
                <div className="antenna-warning">
                  A{disconnectedSelected.join(", A")} reported disconnected. Inventory is still allowed for hardware testing.
                </div>
              )}
              <div className="antenna-grid">
                {Array.from({ length: antennaCount }, (_, index) => index + 1).map((id) => {
                  const properties = antennaProperties.get(id);
                  const status = properties ? (properties.connected ? "connected" : "disconnected") : "unknown";
                  return (
                    <button
                      key={id}
                      className={`${selectedAntennas.includes(id) ? "selected" : ""} ${status}`}
                      onClick={() => toggleAntenna(id)}
                      disabled={inventoryRunning}
                      title={properties ? `${properties.connected ? "Connected" : "Disconnected"} · ${properties.gainDbi.toFixed(2)} dBi` : "Status not reported"}
                    >
                      <span className="antenna-state-dot" />
                      <span className="antenna-wave">⌁</span>
                      <span>A{id}</span>
                      <small>{properties ? `${properties.gainDbi.toFixed(2)} dBi` : "Unknown"}</small>
                    </button>
                  );
                })}
              </div>
              {powerLevels.length > 0 && selectedAntennas.length > 0 && (
                <div className="antenna-power-list">
                  {selectedAntennas.map((antenna) => (
                    <label key={antenna}>
                      <span>A{antenna}</span>
                      <select
                        value={antennaPowerIndices[antenna] ?? ""}
                        onChange={(event) => setAntennaPower(antenna, event.target.value === "" ? null : Number(event.target.value))}
                        disabled={inventoryRunning}
                      >
                        <option value="">Default</option>
                        {[...powerLevels].sort((a, b) => a.dbm - b.dbm).map((level) => (
                          <option key={level.index} value={level.index}>{level.dbm.toFixed(2)} dBm</option>
                        ))}
                      </select>
                    </label>
                  ))}
                </div>
              )}
            </div>
            {gpiCount + gpoCount > 0 && (
              <IoPanel api={api} readerId={readerId} connected={connected} inputCount={gpiCount} outputCount={gpoCount} />
            )}
            {inventoryRunning && startInput !== null && tags.size === 0 && (
              <p className="antenna-warning">Waiting for input {startInput} to go {startLevel}. Tags appear after the change.</p>
            )}
            <button className={inventoryRunning ? "stop-button" : "start-button"} onClick={inventoryRunning ? stopInventory : startInventory} disabled={!connected || busy}>
              <span>{inventoryRunning ? "■" : "▶"}</span>{inventoryRunning ? "Stop inventory" : "Start inventory"}
            </button>
            <div className="mini-stats">
              <div><span>READ RATE</span><strong>{readRate}<small>/s</small></strong></div>
              <div><span>UNIQUE TAGS</span><strong>{tags.size}</strong></div>
              <div><span>TOTAL READS</span><strong>{totalReads}</strong></div>
            </div>
          </div>

          <div className="tag-card">
            <div className="tag-toolbar">
              <div><p className="section-label">LIVE DATA</p><h2>Tag observations</h2></div>
              <div className="toolbar-actions">
                <div className="search-box"><span>⌕</span><input placeholder="Filter EPC…" value={search} onChange={(event) => setSearch(event.target.value)} /></div>
                <button className="clear-button" onClick={() => {
                  setTags(new Map());
                  setSelectedEpc(null);
                  setTidError(null);
                }}>Clear</button>
              </div>
            </div>
            {selectedTag && (
              <div className="tag-detail-panel">
                <div className="tag-detail-heading">
                  <div><span>SELECTED TAG</span><strong>{selectedTag.epc}</strong></div>
                  <button onClick={() => { setSelectedEpc(null); setTidError(null); }} aria-label="Close tag details">×</button>
                </div>
                <div className="tag-detail-grid">
                  <div><span>ANTENNA</span><strong>A{selectedTag.antennaId ?? "—"}</strong></div>
                  <div><span>RSSI</span><strong>{selectedTag.peakRssiDbm?.toFixed(0) ?? "—"} dBm</strong></div>
                  <div><span>READS</span><strong>{selectedTag.totalReads.toLocaleString()}</strong></div>
                  <div className="tag-detail-tid"><span>TID</span><strong>{selectedTag.tid ?? "Not read"}</strong></div>
                </div>
                {tidError && <p className="tid-error">{tidError}</p>}
                <button
                  className="read-tid-button"
                  onClick={() => void readSelectedTid()}
                  disabled={!inventoryRunning || tidBusy}
                >
                  {tidBusy ? "Reading TID…" : selectedTag.tid ? "Read TID again" : "Read TID"}
                </button>
                {!inventoryRunning && <small className="tid-hint">Start inventory before reading tag memory.</small>}
                <TagTools
                  key={selectedTag.epc}
                  api={api}
                  readerId={readerId}
                  epc={selectedTag.epc}
                  antennaId={selectedTag.antennaId ?? 0}
                  roSpecId={activeRoSpecId ?? DEFAULT_ROSPEC_ID}
                  inventoryRunning={inventoryRunning}
                />
              </div>
            )}
            <div className="tag-table-wrap">
              <table>
                <thead><tr><th>EPC</th><th>ANT</th><th>RSSI</th><th>READS</th><th>LAST SEEN</th></tr></thead>
                <tbody>{visibleTags.map((tag) => (
                  <tr
                    key={tag.epc}
                    className={selectedEpc === tag.epc ? "selected-tag-row" : ""}
                    onClick={() => { setSelectedEpc(tag.epc); setTidError(null); }}
                    onKeyDown={(event) => {
                      if (event.key === "Enter" || event.key === " ") {
                        event.preventDefault();
                        setSelectedEpc(tag.epc);
                        setTidError(null);
                      }
                    }}
                    tabIndex={0}
                  >
                    <td><span className="epc-value">{tag.epc}</span></td>
                    <td><span className="antenna-chip">A{tag.antennaId ?? "—"}</span></td>
                    <td><span className="rssi-value">{tag.peakRssiDbm?.toFixed(0) ?? "—"} <small>dBm</small></span></td>
                    <td>{tag.totalReads.toLocaleString()}</td><td>{new Date(tag.observedAt).toLocaleTimeString()}</td>
                  </tr>
                ))}</tbody>
              </table>
              {visibleTags.length === 0 && (
                <div className="empty-state"><div className="empty-rings">⌁</div><h3>{inventoryRunning ? "Listening for tags" : "Inventory is stopped"}</h3><p>{inventoryRunning ? "Tag reads will appear here in real time." : "Start inventory to begin collecting tag observations."}</p></div>
              )}
            </div>
          </div>
        </section>
      </main>
    </div>
  );
}

export default App;
