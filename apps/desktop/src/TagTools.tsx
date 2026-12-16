import { useState } from "react";
import type { AccessOperation, AccessOperationResult, LockFieldName, LockPrivilegeName, RfidApi, TagBank } from "./api";

type Tool = "read" | "write" | "lock" | "kill";

interface TagToolsProps {
  api: RfidApi | null;
  readerId: string;
  epc: string;
  antennaId: number;
  roSpecId: number;
  inventoryRunning: boolean;
}

const BANKS: { value: TagBank; label: string }[] = [
  { value: "reserved", label: "Reserved (passwords)" },
  { value: "epc", label: "EPC" },
  { value: "tid", label: "TID" },
  { value: "user", label: "User" },
];

const LOCK_FIELDS: { value: LockFieldName; label: string }[] = [
  { value: "killPassword", label: "Kill password" },
  { value: "accessPassword", label: "Access password" },
  { value: "epc", label: "EPC memory" },
  { value: "tid", label: "TID memory" },
  { value: "user", label: "User memory" },
];

const LOCK_PRIVILEGES: { value: LockPrivilegeName; label: string }[] = [
  { value: "unlock", label: "Unlock" },
  { value: "readWrite", label: "Read/write lock" },
  { value: "permaLock", label: "Permanently lock" },
  { value: "permaUnlock", label: "Permanently unlock" },
];

/** One sentence per result, so a failed operation says what to do about it. */
const RESULT_HINTS: Record<string, string> = {
  "no response from the tag": "The tag did not answer: move it closer, or check the antenna.",
  "memory locked": "That memory is locked: use the access password, or unlock it first.",
  "incorrect password": "The tag refused the password.",
  "memory overrun": "The tag has no memory at that address or length.",
  "insufficient power": "The tag did not get enough power: move it closer or raise the transmit power.",
  "zero kill password": "A tag whose kill password is zero cannot be killed.",
};

const HEX_PASSWORD = /^[0-9a-fA-F]{8}$/;

function wordsFromHex(hex: string): string[] {
  return hex.match(/.{1,4}/g) ?? [];
}

function asciiFromHex(hex: string): string {
  const bytes = hex.match(/.{2}/g) ?? [];
  return bytes.map((byte) => {
    const code = parseInt(byte, 16);
    return code >= 0x20 && code < 0x7f ? String.fromCharCode(code) : "·";
  }).join("");
}

function asciiToHex(text: string): string {
  return Array.from(new TextEncoder().encode(text)).map((byte) => byte.toString(16).padStart(2, "0")).join("").toUpperCase();
}

export function TagTools({ api, readerId, epc, antennaId, roSpecId, inventoryRunning }: TagToolsProps) {
  const [tool, setTool] = useState<Tool>("read");
  const [bank, setBank] = useState<TagBank>("user");
  const [wordPointer, setWordPointer] = useState(0);
  const [wordCount, setWordCount] = useState(4);
  const [dataMode, setDataMode] = useState<"hex" | "ascii">("hex");
  const [data, setData] = useState("");
  const [lockField, setLockField] = useState<LockFieldName>("user");
  const [lockPrivilege, setLockPrivilege] = useState<LockPrivilegeName>("unlock");
  const [accessPassword, setAccessPassword] = useState("");
  const [killPassword, setKillPassword] = useState("");
  const [typedEpc, setTypedEpc] = useState("");
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [results, setResults] = useState<AccessOperationResult[] | null>(null);

  const dataHex = (dataMode === "hex" ? data.replace(/[\s:-]/g, "") : asciiToHex(data)).toUpperCase();
  const dataError = tool !== "write" ? null
    : dataHex.length === 0 ? "Enter the data to write."
    : !/^[0-9A-F]+$/.test(dataHex) ? "Hex data may only contain 0-9 and A-F."
    : dataHex.length % 4 !== 0 ? "A tag stores whole 16-bit words: use a multiple of 4 hex digits (2 characters)."
    : dataHex.length > 128 ? "At most 32 words (64 bytes) per write."
    : null;
  const accessPasswordError = accessPassword !== "" && !HEX_PASSWORD.test(accessPassword)
    ? "The password is 8 hex digits." : null;
  const killPasswordError = tool === "kill" && !HEX_PASSWORD.test(killPassword) ? "The kill password is 8 hex digits." : null;
  const killEpcMatches = typedEpc.trim().toUpperCase() === epc.toUpperCase();
  const rangeError = tool === "read" && (wordCount < 1 || wordCount > 31) ? "Read 1 to 31 words." : null;
  // The kill password is asked for in the confirmation dialog, so it does not block opening it.
  const formError = rangeError ?? dataError ?? accessPasswordError;
  const canSubmit = api !== null && inventoryRunning && !busy && formError === null;

  function operation(): AccessOperation {
    const password = accessPassword === "" ? undefined : accessPassword;
    switch (tool) {
      case "read":
        return { kind: "read", opSpecId: 1, bank, wordPointer, wordCount, accessPassword: password };
      case "write":
        return { kind: "write", opSpecId: 1, bank, wordPointer, dataHex, accessPassword: password };
      case "lock":
        return { kind: "lock", opSpecId: 1, locks: [{ field: lockField, privilege: lockPrivilege }], accessPassword: password };
      case "kill":
        return { kind: "kill", opSpecId: 1, killPassword };
    }
  }

  async function run() {
    if (!api) return;
    setBusy(true);
    setError(null);
    setResults(null);
    const changes = tool !== "read";
    try {
      const result = await api.accessTag(readerId, {
        epc,
        antennaId,
        roSpecId,
        operations: [operation()],
        confirm: changes,
        confirmKill: tool === "kill",
        confirmEpc: tool === "kill" ? typedEpc.trim() : undefined,
      });
      setResults(result.results);
    } catch (value) {
      const message = value instanceof Error ? value.message : String(value);
      setError(/access\s*spec/i.test(message)
        ? `${message} Tag access may be switched off on this reader.`
        : message);
    } finally {
      // Passwords live only for one call, whatever its outcome.
      setAccessPassword("");
      setKillPassword("");
      setTypedEpc("");
      setConfirming(false);
      setBusy(false);
    }
  }

  function submit() {
    if (!canSubmit) return;
    if (tool === "read") {
      void run();
    } else {
      setConfirming(true);
    }
  }

  const needsAccessPassword = tool !== "kill";
  const confirmReady = tool !== "kill" || (killEpcMatches && killPassword !== "" && killPasswordError === null);

  return (
    <section className="tag-tools" aria-label="Tag tools">
      <div className="tag-tools-tabs" role="tablist">
        {(["read", "write", "lock", "kill"] as Tool[]).map((name) => (
          <button
            key={name}
            role="tab"
            aria-selected={tool === name}
            className={`${tool === name ? "active" : ""} ${name === "kill" ? "danger" : ""}`}
            onClick={() => { setTool(name); setResults(null); setError(null); setConfirming(false); }}
          >{name[0].toUpperCase() + name.slice(1)}</button>
        ))}
      </div>

      <form className="tag-tools-form" onSubmit={(event) => { event.preventDefault(); submit(); }} autoComplete="off">
        {(tool === "read" || tool === "write") && (
          <>
            <label>Memory bank
              <select value={bank} onChange={(event) => setBank(event.target.value as TagBank)}>
                {BANKS.map((entry) => <option key={entry.value} value={entry.value}>{entry.label}</option>)}
              </select>
            </label>
            <label>Start word
              <input type="number" min={0} max={65535} value={wordPointer} onChange={(event) => setWordPointer(Number(event.target.value))} />
            </label>
          </>
        )}
        {tool === "read" && (
          <label>Words (1–31)
            <input type="number" min={1} max={31} value={wordCount} onChange={(event) => setWordCount(Number(event.target.value))} />
            {rangeError && <small className="tool-error">{rangeError}</small>}
          </label>
        )}
        {tool === "write" && (
          <>
            <label>Data as
              <select value={dataMode} onChange={(event) => setDataMode(event.target.value as "hex" | "ascii")}>
                <option value="hex">Hex</option>
                <option value="ascii">Text (ASCII)</option>
              </select>
            </label>
            <label className="wide">Data
              <input value={data} onChange={(event) => setData(event.target.value)} spellCheck={false} placeholder={dataMode === "hex" ? "CAFE BEEF" : "Hi!!"} />
              {data !== "" && dataError && <small className="tool-error">{dataError}</small>}
              {data !== "" && !dataError && <small>{dataHex.length / 4} word(s): {wordsFromHex(dataHex).join(" ")}</small>}
            </label>
          </>
        )}
        {tool === "lock" && (
          <>
            <label>Field
              <select value={lockField} onChange={(event) => setLockField(event.target.value as LockFieldName)}>
                {LOCK_FIELDS.map((entry) => <option key={entry.value} value={entry.value}>{entry.label}</option>)}
              </select>
            </label>
            <label>Privilege
              <select value={lockPrivilege} onChange={(event) => setLockPrivilege(event.target.value as LockPrivilegeName)}>
                {LOCK_PRIVILEGES.map((entry) => <option key={entry.value} value={entry.value}>{entry.label}</option>)}
              </select>
            </label>
            <p className="tool-note wide">The effect of “Read/write lock” on a real tag has not been verified against hardware; check with a read afterwards.</p>
          </>
        )}
        {needsAccessPassword && (
          <label>Access password (optional)
            <input
              type="password"
              autoComplete="off"
              inputMode="text"
              maxLength={8}
              value={accessPassword}
              onChange={(event) => setAccessPassword(event.target.value)}
              placeholder="8 hex digits"
            />
            {accessPasswordError && <small className="tool-error">{accessPasswordError}</small>}
          </label>
        )}
        {tool === "kill" && <p className="tool-note wide danger-note">Killing a tag is permanent: it never answers again.</p>}
        <div className="tag-tools-actions wide">
          <button type="submit" className={`tool-submit ${tool === "kill" ? "danger" : ""}`} disabled={!canSubmit}>
            {busy ? "Working…" : tool === "read" ? "Read" : tool === "write" ? "Write…" : tool === "lock" ? "Lock…" : "Kill…"}
          </button>
          {!inventoryRunning && <small className="tid-hint">Start inventory before using the tag tools.</small>}
        </div>
      </form>

      {confirming && (
        <div className="tool-dialog-backdrop">
          <div className="tool-dialog" role="alertdialog" aria-modal="true" aria-labelledby="tool-dialog-title">
            <h3 id="tool-dialog-title">{tool === "kill" ? "Kill this tag?" : tool === "lock" ? "Lock this tag?" : "Write to this tag?"}</h3>
            <p className="tool-dialog-epc">{epc}</p>
            {tool === "write" && <p>Bank {bank}, from word {wordPointer}: <strong>{wordsFromHex(dataHex).join(" ")}</strong></p>}
            {tool === "lock" && <p>{LOCK_FIELDS.find((entry) => entry.value === lockField)?.label}: <strong>{LOCK_PRIVILEGES.find((entry) => entry.value === lockPrivilege)?.label}</strong></p>}
            {tool === "kill" && (
              <>
                <p>This is permanent. Type the tag's EPC again and enter its kill password.</p>
                <label>EPC
                  <input value={typedEpc} onChange={(event) => setTypedEpc(event.target.value)} spellCheck={false} autoComplete="off" />
                  {typedEpc !== "" && !killEpcMatches && <small className="tool-error">This is not the selected tag's EPC.</small>}
                </label>
                <label>Kill password
                  <input type="password" autoComplete="off" maxLength={8} value={killPassword} onChange={(event) => setKillPassword(event.target.value)} placeholder="8 hex digits" />
                  {killPasswordError && killPassword !== "" && <small className="tool-error">{killPasswordError}</small>}
                </label>
              </>
            )}
            <div className="tool-dialog-buttons">
              <button onClick={() => setConfirming(false)} disabled={busy}>Cancel</button>
              <button className={`tool-submit ${tool === "kill" ? "danger" : ""}`} onClick={() => void run()} disabled={busy || !confirmReady}>
                {busy ? "Working…" : tool === "kill" ? "Kill tag" : tool === "lock" ? "Lock" : "Write"}
              </button>
            </div>
          </div>
        </div>
      )}

      {error && <p className="tid-error" role="alert">{error}</p>}
      {results && (
        <div className="tool-results" role="status">
          {results.map((result) => (
            <div key={result.opSpecId} className={result.code === 0 ? "ok" : "failed"}>
              <strong>{result.kind.toUpperCase()}</strong>: {result.codeName}
              {result.code === 0 && result.kind === "write" && ` — ${result.words} word(s) written`}
              {result.code !== 0 && RESULT_HINTS[result.codeName] && <small>{RESULT_HINTS[result.codeName]}</small>}
              {result.code === 0 && result.dataHex !== null && (
                <table className="word-table">
                  <thead><tr><th>WORD</th><th>HEX</th><th>ASCII</th></tr></thead>
                  <tbody>{wordsFromHex(result.dataHex).map((word, index) => (
                    <tr key={index}><td>{wordPointer + index}</td><td>{word}</td><td>{asciiFromHex(word)}</td></tr>
                  ))}</tbody>
                </table>
              )}
            </div>
          ))}
        </div>
      )}
    </section>
  );
}
