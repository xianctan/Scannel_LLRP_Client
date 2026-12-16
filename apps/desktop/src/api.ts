import { invoke } from "@tauri-apps/api/core";

export interface BackendStatus {
  url: string | null;
  state: "starting" | "running" | "failed" | "stopped";
  error: string | null;
}

export async function locateBackend(): Promise<BackendStatus> {
  if ("__TAURI_INTERNALS__" in window) {
    return invoke<BackendStatus>("backend_status");
  }

  // Browser-only development keeps supporting a separately launched service.
  return { url: "http://127.0.0.1:5099", state: "running", error: null };
}

export interface ReaderCapabilities {
  manufacturerEnterpriseNumber: number;
  modelNumber: number;
  firmwareVersion: string;
  maximumAntennas: number;
  canSetAntennaProperties: boolean;
  hasUtcClock: boolean;
  gpiCount: number | null;
  gpoCount: number | null;
  regulatory: ReaderRegulatoryCapabilities | null;
  canDoTagInventoryStateAwareSingulation: boolean;
}

export interface ReaderRegulatoryCapabilities {
  countryCode: number;
  communicationsStandard: number;
  frequencyHopping: boolean;
  transmitPowerLevels: ReaderTransmitPowerLevel[];
  frequencyHopTables: ReaderFrequencyHopTable[];
  fixedFrequenciesKhz: number[];
  rfModes: ReaderRfMode[];
}

export interface ReaderTransmitPowerLevel {
  index: number;
  centiDbm: number;
  dbm: number;
}

export interface ReaderFrequencyHopTable {
  id: number;
  frequenciesKhz: number[];
}

export interface ReaderRfMode {
  modeIdentifier: number;
  divideRatioValue: number;
  epcHagConformance: boolean;
  modulationValue: number;
  forwardLinkModulationValue: number;
  spectralMaskValue: number;
  backscatterDataRateBps: number;
  pieValue: number;
  minimumTariNanoseconds: number;
  maximumTariNanoseconds: number;
  tariStepNanoseconds: number;
  divideRatio: string;
  modulation: string;
  forwardLinkModulation: string;
  spectralMask: string;
}

export interface ReaderSnapshot {
  id: string;
  host: string | null;
  port: number | null;
  state: string;
  protocolVersion: string;
  capabilities: ReaderCapabilities | null;
  activeRoSpecIds: number[];
  configuredRoSpecs: ReaderRoSpec[];
  antennaProperties: ReaderAntennaProperties[];
}

export interface ReaderRoSpec {
  id: number;
  priority: number;
  state: "Disabled" | "Inactive" | "Active";
}

export interface ReaderAntennaProperties {
  antennaId: number;
  connected: boolean;
  gainCentiDbi: number;
  gainDbi: number;
}

export interface TagObservation {
  epc: string;
  antennaId: number | null;
  peakRssiDbm: number | null;
  observedAt: string;
  seenCount: number;
  tid: string | null;
  roSpecId: number | null;
  channelIndex: number | null;
}

export interface ConnectRequest {
  readerId: string;
  host: string;
  port: number;
}

export interface AntennaPowerSetting {
  antennaId: number;
  transmitPowerIndex: number;
}

export interface Gen2SingulationSettings {
  session: number;
  tagPopulation: number;
  tagTransitTimeMilliseconds: number;
  target: number | null;
}

export interface Gen2EpcFilter {
  prefixHex: string;
  includeMatches: boolean;
}

export interface TidReadResult {
  accessSpecId: number;
  opSpecId: number;
  epc: string;
  status: number;
  tid: string | null;
}

export interface GpiInput { port: number; enabled: boolean; state: "low" | "high" | "unknown" }
export interface GpoOutput { port: number; on: boolean }
export interface GpioState { inputs: GpiInput[]; outputs: GpoOutput[] }

/** An event the reader reported: an input change, or the start or end of a ROSpec or AISpec. */
export interface ReaderEvent {
  kind: "gpi" | "rospec" | "aispec";
  timestampMicroseconds: number | null;
  port: number | null;
  high: boolean | null;
  name: string | null;
  roSpecId: number | null;
  specIndex: number | null;
}

/** An input and the level that triggers: an edge to high (or low). */
export interface GpiTrigger { port: number; high: boolean; timeoutMilliseconds?: number }

export type TagBank = "reserved" | "epc" | "tid" | "user";
export type LockFieldName = "killPassword" | "accessPassword" | "epc" | "tid" | "user";
export type LockPrivilegeName = "readWrite" | "permaLock" | "permaUnlock" | "unlock";

/**
 * One operation of a tag access. The passwords are 8 hex digits for this one call: they are never stored
 * (not in the reader profiles, not in local storage) and the form clears them after every call.
 */
export interface AccessOperation {
  kind: "read" | "write" | "lock" | "kill";
  opSpecId: number;
  bank?: TagBank;
  wordPointer?: number;
  wordCount?: number;
  dataHex?: string;
  locks?: { field: LockFieldName; privilege: LockPrivilegeName }[];
  accessPassword?: string;
  killPassword?: string;
}

export interface AccessRequest {
  epc: string;
  antennaId: number;
  roSpecId: number;
  operations: AccessOperation[];
  confirm?: boolean;
  confirmKill?: boolean;
  confirmEpc?: string;
}

export interface AccessOperationResult {
  opSpecId: number;
  kind: "read" | "write" | "lock" | "kill";
  code: number;
  codeName: string;
  words: number;
  dataHex: string | null;
}

export interface AccessResult {
  accessSpecId: number;
  epc: string;
  results: AccessOperationResult[];
}

async function responseError(response: Response): Promise<Error> {
  try {
    const body = await response.json() as { detail?: string; error?: string; message?: string; title?: string };
    return new Error(body.detail ?? body.message ?? body.error ?? body.title ?? `Request failed (${response.status})`);
  } catch {
    return new Error(`Request failed (${response.status} ${response.statusText})`);
  }
}

export class RfidApi {
  constructor(private readonly baseUrl: string) {}

  async readers(): Promise<ReaderSnapshot[]> {
    const response = await fetch(`${this.baseUrl}/api/readers`);
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async connect(request: ConnectRequest): Promise<ReaderSnapshot> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(request.readerId)}/connect`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ host: request.host, port: request.port }),
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async disconnect(readerId: string): Promise<void> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}`, { method: "DELETE" });
    if (!response.ok && response.status !== 404) throw await responseError(response);
  }

  async refreshAntennas(readerId: string): Promise<ReaderSnapshot> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/antennas/refresh`, {
      method: "POST",
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async startInventory(
    readerId: string,
    roSpecId: number,
    antennaIds: number[],
    antennaPowerSettings: AntennaPowerSetting[],
    rfModeIdentifier: number | null,
    singulation: Gen2SingulationSettings | null,
    epcFilter: Gen2EpcFilter | null,
    durationMilliseconds: number | null,
    gpiStart: GpiTrigger | null = null,
    gpiStop: GpiTrigger | null = null,
  ): Promise<ReaderSnapshot> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/inventory/start`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ roSpecId, antennaIds, reportEveryTags: 1, antennaPowerSettings, rfModeIdentifier, singulation, epcFilter, durationMilliseconds, gpiStart, gpiStop }),
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async stopInventory(readerId: string, roSpecId: number): Promise<ReaderSnapshot> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/inventory/${roSpecId}`, { method: "DELETE" });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async readTid(
    readerId: string,
    epc: string,
    antennaId: number,
    roSpecId: number,
  ): Promise<TidReadResult> {
    const accessSpecId = (Date.now() >>> 0) || 1;
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/tid/read`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ accessSpecId, epc, antennaId, roSpecId, opSpecId: 1, wordPointer: 0, wordCount: 2 }),
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async gpio(readerId: string): Promise<GpioState> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/gpio`);
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  /** The caller has already asked the person: the service refuses without confirm. */
  async setOutput(readerId: string, port: number, on: boolean): Promise<GpioState> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/gpo/${port}`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ on, confirm: true }),
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async enableEvents(readerId: string): Promise<void> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/events`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ gpi: true, rospec: true, aispec: true }),
    });
    if (!response.ok) throw await responseError(response);
  }

  async streamEvents(readerId: string, signal: AbortSignal, onEvents: (events: ReaderEvent[]) => void): Promise<void> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/notifications`, { signal });
    if (!response.ok) throw await responseError(response);
    if (!response.body) throw new Error("The event stream returned no response body.");
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let buffer = "";
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += value;
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";
      for (const line of lines) {
        if (!line.trim()) continue;
        const message = JSON.parse(line) as { events?: ReaderEvent[] | null };
        if (message.events && message.events.length > 0) onEvents(message.events);
      }
    }
  }

  async accessTag(readerId: string, request: AccessRequest): Promise<AccessResult> {
    const accessSpecId = (Date.now() >>> 0) || 1;
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/access`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ accessSpecId, ...request }),
    });
    if (!response.ok) throw await responseError(response);
    return response.json();
  }

  async streamTags(readerId: string, signal: AbortSignal, onTag: (tag: TagObservation) => void): Promise<void> {
    const response = await fetch(`${this.baseUrl}/api/readers/${encodeURIComponent(readerId)}/tags`, { signal });
    if (!response.ok) throw await responseError(response);
    if (!response.body) throw new Error("The tag stream returned no response body.");

    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let buffer = "";
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      buffer += value;
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";
      for (const line of lines) {
        if (!line.trim()) continue;
        const tag = JSON.parse(line) as TagObservation;
        if (typeof tag.epc !== "string") {
          throw new Error("The tag stream returned an observation without an EPC.");
        }
        onTag(tag);
      }
    }
  }
}
