# .NET 12 readiness

Target today: **net11.0**, SDK 11.0.101, Avalonia 12.x for the UI.
.NET 12 is the next LTS (expected Nov 2027, Preview 1 ~Feb 2027). The published list is explicitly
a work in progress — re-read `docs/core/compatibility/12.md` and this file monthly.

The rule for this codebase: **do not use anything on the avoid list below**, so the upgrade is a
`TargetFramework` bump; no code changes.

## Published breaking changes (as of 2026-12-27)

Sources: `dotnet/docs/docs/core/compatibility/12.md` (2 items) plus open `dotnet/docs` breaking-change
issues carrying "NET 12 Preview 1".

| # | Change | Area | Hits us? | Our rule |
|---|---|---|---|---|
| 1 | **Native AOT publish skips the full `Build` target** (12.md; #55769) | SDK/MSBuild | Yes — if we used build hooks | Never attach to `BeforeBuild`, `AfterBuild`, `PreBuildEvent`, `PostBuildEvent`, `BeforeTargets="Build"`, `AfterTargets="Build"`, `BuildDependsOn`. Use `BeforeTargets="CoreCompile"`, `AfterTargets="Compile"` (consume `@(IntermediateAssembly)`), `AfterTargets="Publish"`. Ship only what is in the publish dir. **UI projects also pin `<UseOptimizedPublish>false</UseOptimizedPublish>`** — that switch was default-on in 11 RC2, opt-in in 11 GA, default-on again in 12, and when on it drops Avalonia's `!AvaloniaResources` (Avalonia #22465, sdk #56645). |
| 2 | **`NativeLibrary.Load` / `TryLoad` throw `ArgumentException` for an empty name** (12.md; #57206) | Interop | Only if called with `""` | Never call them. P/Invoke via `LibraryImport`/`DllImport` only. |
| 3 | **Linux TLS cert name checks for IP addresses follow Windows rules** (12.md) | Networking | Agent mTLS *if* we validated names | We do **not** validate host/IP names. Pairing pins the **SHA-256 fingerprint of the peer certificate**, so a name-rule change cannot break or weaken us. |
| 4 | **`SslStream` does not revalidate the peer cert on a resumed TLS session** (#56298, 12 P1) | Networking | **Agent mTLS** | Do not rely on the validation callback running on every connection. Either disable TLS session resumption for the agent listener, or require a per-connection proof (nonce/HMAC with the pairing key) — check which `SslServerAuthenticationOptions` lever exists when we implement it (phase 10). Pinning is set at the original full handshake and must persist. |
| 5 | **`rollForwardOnNoCandidateFx` / `applyPatches` removed** (#56350) | runtimeconfig | No (if we never set them) | Never write those two keys in `runtimeconfig.{json,dev.json}`. |
| 6 | **`AssemblyBuilder` custom modifier ordering** (#56739) | Reflection.Emit | No | No `Reflection.Emit` anywhere (already banned by the AOT rules). |
| 7 | **ARM32 Linux + x86 Windows SDK no longer produced** (#56945) | SDK | No | Build targets are `win-x64`, `linux-x64`, `linux-arm64` only — no 32-bit. (Runtime support for those platforms is unchanged; we simply don't need them.) |
| 8 | **VARIANT marshalling throws `PlatformNotSupportedException` without built-in COM** (#57088) | COM interop | No | No COM interop, no `Marshal` VARIANT APIs, no `object`-typed P/Invoke signatures — blittable P/Invoke only. |
| 9 | Relative paths to macOS system frameworks (#57193) | macOS | No | macOS is not a target. |
| 10 | `TarFile` extraction accepts missing destination directories (#56300) | IO | No | Not used by the app (packaging scripts are outside the binaries). |
| 11 | CLI path options preserve literal MSBuild-special characters (#56926) | SDK | No | Repo path contains no `;` or `%`; keep it that way. |
| 12 | `ActivitySource` creation tags/links not retained for `PropagationData` (#56340) | Diagnostics | No | No `ActivitySource` usage. |
| 13 | `Convert` Base64 decoders reject non-canonical padding (.NET 11, #56939) | CoreLib | No | Fingerprints/keys are stored as **hex** SHA-256, validated on load — never round-tripped through Base64. |
| 14 | .NET 11 SDK warns NETSDK1249 against .NET 11 in VS 2026 ≤ 18.11 (#57244) | SDK | Only tooling | Build with the CLI / SDK 11.0.101 in CI; ignore IDE warning if an old VS is used. |

## Already-shipped .NET 11 rules we already obey (from the 11 list)

- `IHost.RunAsync`/`StopAsync` throw when a `BackgroundService` fails → catch inside `ExecuteAsync`.
- Native AOT rejects non-blittable `UnmanagedCallersOnly` signatures → blittable params only.
- `lib` prefix for NativeAOT **library** outputs on Unix (executables unaffected).
- JIT minimum hardware for Linux arm64 unchanged (armv8.0-A) — Pi 3B+ stays valid.
- Named mutexes default to user scope on Unix (we don't use named mutexes).

## The bump checklist (when net12.0 lands)

1. `global.json` → SDK 12.x; all `TargetFramework`s → `net12.0` / `net12.0-browser`.
2. `dotnet build -warnaserror` on both OSes.
3. `dotnet publish -c Release -r linux-arm64 -p:PublishAot=true` — confirm the build hooks still fire
   (they must be attached to `CoreCompile`/`Compile`/`Publish`, not `Build`).
4. Re-run the agent two-box pairing test (TLS) and check the resumption behaviour (#4).
5. Re-read `docs/core/compatibility/12.md` — it is a WIP list, expect additions.
6. Nothing on the avoid list above appears in the tree (grep `BeforeBuild|AfterBuild|NativeLibrary\.|Reflection\.Emit|rollForwardOnNoCandidateFx|ApplicationId` etc. in CI).
