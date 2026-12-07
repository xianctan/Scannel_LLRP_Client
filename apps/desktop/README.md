# LLRP Console desktop

Tauri 2 and React/TypeScript operator interface for the cross-platform LLRP client.

## Development

Start the .NET service from the repository root:

```sh
dotnet run --project src/Rfid.Service --urls http://127.0.0.1:5099
```

Then start the desktop shell:

```sh
cd apps/desktop
npm install
npm run tauri dev
```

Use `npm run build` for a frontend production build and `npm run tauri build` for the native bundle.
The .NET service is not bundled as a sidecar yet.
