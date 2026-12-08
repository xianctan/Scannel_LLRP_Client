# LLRP Console desktop

Tauri 2 and React/TypeScript operator interface for the cross-platform LLRP client.

## Development

Install dependencies and start the desktop shell:

```sh
cd apps/desktop
npm install
npm run tauri dev
```

The development command publishes and starts a self-contained .NET service sidecar automatically.
Use `npm run build` for a frontend-only production build and `npm run tauri build` for the native bundle.

On macOS, the application bundle is written to:

```text
src-tauri/target/release/bundle/macos/LLRP Console.app
```
