import { chmodSync, copyFileSync, existsSync, mkdirSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { spawnSync } from "node:child_process";

const scriptDirectory = dirname(fileURLToPath(import.meta.url));
const desktopDirectory = resolve(scriptDirectory, "..");
const repositoryRoot = resolve(desktopDirectory, "../..");

const targets = {
  "darwin-arm64": { rid: "osx-arm64", triple: "aarch64-apple-darwin", extension: "" },
  "darwin-x64": { rid: "osx-x64", triple: "x86_64-apple-darwin", extension: "" },
  "win32-x64": { rid: "win-x64", triple: "x86_64-pc-windows-msvc", extension: ".exe" },
  "linux-x64": { rid: "linux-x64", triple: "x86_64-unknown-linux-gnu", extension: "" },
  "linux-arm64": { rid: "linux-arm64", triple: "aarch64-unknown-linux-gnu", extension: "" },
};

const target = targets[`${process.platform}-${process.arch}`];
if (!target) {
  throw new Error(`Unsupported sidecar target: ${process.platform}-${process.arch}`);
}

const project = join(repositoryRoot, "src", "Rfid.Service", "Rfid.Service.csproj");
const publishDirectory = join(desktopDirectory, "src-tauri", "target", "sidecar-publish", target.rid);
const binariesDirectory = join(desktopDirectory, "src-tauri", "binaries");
const publishedExecutable = join(publishDirectory, `Rfid.Service${target.extension}`);
const bundledExecutable = join(binariesDirectory, `rfid-service-${target.triple}${target.extension}`);

mkdirSync(publishDirectory, { recursive: true });
mkdirSync(binariesDirectory, { recursive: true });

const result = spawnSync("dotnet", [
  "publish",
  project,
  "--configuration", "Release",
  "--runtime", target.rid,
  "--self-contained", "true",
  "--output", publishDirectory,
  "-p:PublishSingleFile=true",
  "-p:IncludeNativeLibrariesForSelfExtract=true",
  "-p:DebugType=None",
  "-p:DebugSymbols=false",
], { stdio: "inherit" });

if (result.error) throw result.error;
if (result.status !== 0) process.exit(result.status ?? 1);
if (!existsSync(publishedExecutable)) {
  throw new Error(`Published service was not found at ${publishedExecutable}`);
}

copyFileSync(publishedExecutable, bundledExecutable);
if (process.platform !== "win32") chmodSync(bundledExecutable, 0o755);
console.log(`Prepared Tauri sidecar: ${bundledExecutable}`);
