# BonxieMux Agent & Contributor Rules

All contributors and AI agents (Antigravity / Gemini, Claude Code, Codex, Cursor) working in this repository must follow these rules.

## 1. Three Primary Engineering Rules

1. **Replicability**
   - Keep builds reproducible on any standard Linux distro: zero hardcoded user/machine paths, `--locked` Cargo builds (`Skua.WaylandHost`), and `Directory.Build.props` as the single source of version truth.
   - Maintain strict architectural boundaries (enforced at compile time in `Directory.Build.props`):
     - `Skua.Backend` is **100% UI-free** (no Avalonia packages or `*.Avalonia` project references).
     - `Skua.Shared.Avalonia` must never reference `Skua.App.Avalonia` or `Skua.Manager.Avalonia`.
     - `Skua.App.Avalonia` and `Skua.Manager.Avalonia` must never reference each other.
   - Keep all plugins (`Skua.Plugin.*`) **standalone** (self-contained inside their own project), while cleanly separating internal backend services (`Services/`) from Avalonia `Window` code-behind.
     - "Standalone" means **no project references to client internals** (`Skua.App.Avalonia`, `Skua.Manager.Avalonia`, concrete `Skua.Core` types). It does **not** mean reimplementing client behavior.
     - Plugins **must reuse** the client's public contracts (`IScriptInterface` / `IScriptOption` / `IScriptLite` / other `Skua.Core.Interfaces` APIs) instead of duplicating client features. Example: toggle `Bot.Options.AntiLag` rather than writing `LagKiller`, `Bot.Lite.*`, or `litePreference.data.*` directly, so the plugin always gets the current AntiLag bundle and its restore logic.
     - If a plugin needs client behavior that isn't exposed yet, add it to the public interface in `Skua.Core.Interfaces` (implemented in the client) rather than copying the logic into the plugin.
     - **Per-plugin folder containment (`plugins/<name>/`):** Every plugin DLL and all of its config, options (`.cfg`), cache, and data files must live inside its own lowercase subfolder under `plugins/` (e.g. `plugins/cosmetics/Skua.Plugin.Cosmetics.dll`, `plugins/cosmetics/*.json`, `plugins/cosmetics/*.cfg`). Store plugin data under `ClientFileSources.SkuaPluginsDIR/<name>/` (or via `PluginManager.GetPluginDataDirectory`) rather than writing loose files into `plugins/`, `plugins/options/`, `Options/`, or `cache/`. Loose user `.dll`s dropped in `plugins/` are auto-routed into `plugins/<name>/` by `PluginManager.Initialize()`.
   - **Script API compatibility:** Preserve all existing public `IScript*` contracts in `Skua.Core.Interfaces` (member names, types, signatures, and behavior). Do not remove, rename, or change existing members to simplify an implementation; adapt/refactor internals instead. Any intentional breaking contract change requires explicit user approval and a migration plan.
2. **VS Code UI/UX Guidelines & `microsoft/vscode` `main` Values**
   - Follow [ui-ux.md](ui-ux.md) for all UI work: exact Dark Modern / Light Modern hexes, Compact vs. Comfortable density metrics, official Microsoft VS Code **Codicons** (`<icons:Codicon Kind="..." />`, backed by `Skua.Shared.Avalonia/Assets/codicon.ttf` — never `Material.Icons`), monochrome status bar items (color strictly reserved for genuine warning/error alerts like Watchdog `"Help!"`), and zero hardcoded UI tokens.
   - All new or modified UI tokens must stay in 1:1 parity across `Tokens.axaml`, `Colors.axaml`, and `UiTokens.cs`.
3. **No Fallbacks**
   - BonxieMux is in active pre-release development — never add or keep compatibility shims, legacy lookup paths, dual-format loaders, or fallback branches for prototype/superseded code.
   - Existing public `IScript*` contracts are not superseded paths: preserve them as required by Script API compatibility, and adapt their implementations internally rather than deleting them.
   - When replacing an implementation, layout, transport, or build flag, delete the old path completely and fail fast with a clear error if a required dependency or asset is missing.
   - Only keep explicit runtime branching when required by actively supported targets (e.g., `x86-64-v2` vs. `x86-64-v3` CPU builds).

## 2. Batched Change & Verification Workflow

For any multi-project UI or architecture change, work **bottom-up by dependency order** in focused batches—verifying each batch with `lint-ui.py` and a targeted project build before moving to the next:

1. **Batch 1 — `Skua.Shared.Avalonia`** *(Foundation first: tokens, styles, `Codicon`, shared shell/primitives — prevents temporary shims in downstream projects)*
2. **Batch 2 — `Skua.App.Avalonia`** *(Main client shell, Activity Bar, Status Bar, views)*
3. **Batch 3 — `Skua.Manager.Avalonia`** *(Account manager, Army Queue, Scheduler, Launcher)*
4. **Batch 4 — Standalone Plugins (`Skua.Plugin.*`)** *(Each plugin individually or as a final pass: `ButlerV5`, `Cosmetics`, `DailyTracker`, `Omniscope`), followed by a full `Skua.sln` build*

*(For backend/core refactors, follow the same bottom-up order: `Skua.Core.*` → `Skua.Backend` → `Skua.App.Avalonia` / `Skua.Manager.Avalonia` / `Skua.Plugin.*`.)*

## 3. Runtime, Security & Performance Invariants

- **Flash bridge:** Pure `AF_UNIX` + Linux `SO_PEERCRED` verification (`Skua.Backend/Flash/FlashUtil.cs`) — do not reintroduce TCP/procfs fallbacks.
- **Credentials & IPC:** Never pass plaintext passwords via CLI flags (`-p` / `--password` in `ArgumentList`, visible in `/proc/<pid>/cmdline`) — pass via `BONXIEMUX_USERNAME`/`BONXIEMUX_PASSWORD` environment variables (scrubbed on read) or secured `0600` pipes/files (`ClientFileSources.RestrictFilePermissions`), and never bind wildcard `0.0.0.0`/`IPAddress.Any` listeners or bypass TLS certificate validation.
- **Hidden & Headless tabs:** Must never significantly slow down or stall scripts or game actions. Mugetsu suspends GPU rendering via `SkuaVisible(false)` (`self.occluded = true`), `Skua.WaylandHost` releases `wl_buffer`s immediately on hidden tabs, and `ScriptOption.cs` keeps native 24 FPS AVM2 ticks (`Math.Min(normalFps, 24)`).
- **Multi-tab startup concurrency:** Multiple child tabs launch concurrently, so startup file/plugin sync (e.g., `Skua.Core/Plugins/PluginManager.cs` syncing built-in plugins by SHA-256 + `.builtin-plugins` manifest under a lock) must remain cross-process safe.
- **`skua-mugetsu` patches:** Permanent changes belong in `skua-mugetsu/source/patches/skua.patch` (or `ruffle.patch` in `mugetsu` / `skua-mugetsu` for upstream Ruffle-layer fixes), never only in temporary `source/build/` folders. Verify patch changes with `./build-linux.sh --prepare-only` and `cargo check`.

## 4. Required Verification Before Finishing Changes

```bash
python3 scripts/lint-ui.py
python3 scripts/lint-security.py
cargo clippy --locked --manifest-path Skua.WaylandHost/Cargo.toml --all-targets -- -D warnings
cargo test --locked --manifest-path Skua.WaylandHost/Cargo.toml
dotnet build Skua.sln -c Release --no-restore -m:1
dotnet test Skua.Tests/Skua.Tests.csproj -c Release --no-build
```

All checks must pass with **0 violations, 0 warnings, and 0 errors** (`TreatWarningsAsErrors` and Roslyn analyzers in `.editorconfig` / `Directory.Build.props`, plus strict Clippy lints in `Skua.WaylandHost/Cargo.toml`, are enforced on every build).

> **AS3 / `skua.swf`:** `dotnet build Skua.sln` does **not** recompile `.as` files into `Skua.AS3/skua/bin/skua.swf`. When modifying `Skua.AS3/skua/src/**`, also run `FLEX_HOME=/opt/apache-flex-sdk bash Skua.AS3/compile-as3.sh` (or `Skua.AS3/compile-as3.sh`) so `skua.swf` is rebuilt.

## 5. Linter Authority & Severity Floor

- **Linter Authority (Zero Nitpicks):** `scripts/lint-ui.py`, `cargo clippy`, and Roslyn (`TreatWarningsAsErrors` / `.editorconfig`) are the sole authority for style, formatting, naming, and micro-hygiene. Never report or apply stylistic preferences or "nice-to-haves" that the linters already pass.
- **Severity Floor:** Only report or apply improvements that meet at least one concrete bar:
  1. **Bugs, races, or resource leaks** (crashes, data loss, disposal leaks, deadlocks, dropped state).
  2. **Security, replicability, or `.agent/rules/` violations** (hardcoded paths, fallbacks/shims, project boundary leaks).
  3. **Measurable performance bottlenecks** (hot-path allocations, hidden-tab CPU/GPU wakeups, redundant I/O).
  4. **High-leverage structural deepening (`Strong` only)** — collapses significant duplication, breaks up a god-class, or fixes a real untestable seam (never `Speculative` ideas or minor micro-refactors).
- **Zero-Finding Stop Rule:** If nothing clears the floor, state **"No high-severity findings"** and stop — never invent minor suggestions to fill a list.
- **Proven Performance Over Speculative Tuning:** Always fix clear algorithmic, allocation, UI-blocking, or I/O waste, and pair behavior fixes with a regression test where practical. Do not tune magic numbers (timeouts, buffer/cache sizes, GC knobs) or apply unproven theoretical micro-optimizations without a measurement, reproducer, or established real-world documentation/evidence, and clearly distinguish what was verified by tests vs. code inspection alone.

## 6. Readability & Invariants (Cognitive Load)

- **Early returns over deep nesting:** Prefer guard clauses over nested `if/else` pyramids; only extract helpers when they collapse real duplication or encapsulate an invariant (never 1-caller shallow wrappers).
- **Comment the *why*, never the *what*:** Document non-obvious invariants, thread-affinity contracts, and native FFI/teardown ordering (e.g., stopping a native handle before freeing its `GCHandle`), never restating self-evident code.
- **Scoped to touched code:** Apply readability cleanup only to code you are already modifying unless a god-class clears Section 5's `Strong` bar.

## 7. Commit Message Convention

- Match the repository's dominant Conventional-Commit-style subject format: `<type>(<scope>[, <scope>...]): <short description>`.
- Use a lowercase type and concise lowercase scope names that identify the affected area. For changes spanning multiple areas, list scopes separated by commas.
- Keep the subject brief and specific. Follow the established `fix`, `feat`, `perf`, `refactor`, `docs`, and similar type prefixes rather than using an unscoped, title-case subject.
- A detailed description is optional. When useful, add it as a commit body after a blank line; GitHub displays the subject as the commit title and the body as its description. Explain additional context without repeating the subject.

Examples:

```text
fix(ui, scheduler): enqueue scripts for the owning client

Keep Search Scripts queue actions within the client that owns the window.
The Scheduler now receives the same message bus used by the queue action.
```
