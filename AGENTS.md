# Tyopaivakirja (Työpäiväkirja)

Finnish AI-assisted "work diary" app. The repo ships the same product as two artifacts:

- `Tyopaivakirja/` — the primary product: a **.NET 10 MAUI** app. On Linux only the
  `net10.0-android` target is available (iOS/MacCatalyst need macOS, Windows target needs Windows).
  Records mic audio → OpenAI Whisper transcription → GPT-4o-mini summary → saves entries to a
  local JSON file. There is no backend and no database.
- `tyopaivakirja.html` — a zero-dependency, single-file HTML/CSS/JS prototype of the same UI. Uses
  the browser Web Speech API for dictation and `localStorage` for persistence. No API keys, no build.

## Cursor Cloud specific instructions

### Toolchain locations (already installed in the VM snapshot)
- .NET 10 SDK: `~/.dotnet` (`DOTNET_ROOT`), plus `dotnet` on PATH.
- Android SDK (for MAUI android builds): `~/android-sdk` (`ANDROID_HOME` / `ANDROID_SDK_ROOT`).
- These env vars are exported in `~/.bashrc`, so they apply to interactive shells. Non-interactive
  shells (e.g. the startup update script) may not source `~/.bashrc`; in that case call the SDK by
  full path, e.g. `~/.dotnet/dotnet ...`.
- Workloads: `maui-android` is installed via `dotnet workload`.

### Native MAUI app — build (dev)
- Restore: `dotnet restore Tyopaivakirja/Tyopaivakirja.csproj` (this is what the startup update script does).
- Build: `dotnet build Tyopaivakirja/Tyopaivakirja.csproj -f net10.0-android`.
  - `ANDROID_HOME` must point at `~/android-sdk`. If it is ever missing, either export it or pass
    `-p:AndroidSdkDirectory="$HOME/android-sdk"`.
  - To (re)install Android SDK components non-interactively:
    `dotnet build Tyopaivakirja/Tyopaivakirja.csproj -f net10.0-android -t:InstallAndroidDependencies -p:AndroidSdkDirectory="$HOME/android-sdk" -p:AcceptAndroidSDKLicenses=True`.
- **Running the native app** requires an Android emulator/device, which is not available in the
  headless cloud VM. A successful `dotnet build` is the practical dev-readiness check here.
- There is **no test project** and **no lint/formatter config** (only `Nullable`/`ImplicitUsings` in
  the csproj). `dotnet test` has nothing to run.
- The OpenAI API key is NOT an env var: it is entered at runtime in the app UI and stored in
  `SecureStorage` (key `tyopaivakirja_openai_key`). Whisper (`whisper-1`) + Chat (`gpt-4o-mini`) need
  outbound HTTPS to `api.openai.com`.

### Web prototype — run (fully testable here)
- Serve statically: `python3 -m http.server 8000` from the repo root, then open
  `http://localhost:8000/tyopaivakirja.html` in Chrome.
- Works fully offline with no keys. Dictation needs a Web Speech API browser (Chrome/Edge) + mic;
  otherwise type into the "Sanelu tai vapaa teksti" textarea, which auto-fills the generated entry.
