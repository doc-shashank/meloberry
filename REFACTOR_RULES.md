# Meloberry Refactoring Contract (Mandatory)

1. ONE SLICE ONLY: Only touch files inside the assigned domain/phase. Do not opportunistically refactor unrelated domains.
2. SEPARATE MOVES FROM REWRITES: If a step is a file/namespace move, make zero behavioral changes.
3. FROZEN WIRE CONTRACTS: Do NOT change CLI flags, exit codes, JSON response shapes, WebView2 RPC method/parameter names, SQLite table/column names, `.meloberry/draft.json`, `.meloberry/events.jsonl`, or `.mbypkg` v1/v2 formats unless explicitly instructed.
4. FROZEN TESTS & WARNINGS: Never weaken or delete existing test assertions, never relax `Meloberry.ArchitectureTests` (only shrink allowlists), and never add `#pragma warning disable` or `<NoWarn>`.
5. PRESERVE SECURITY INVARIANTS: Keep `PathConfinement`, UTF-8 BOM stripping, magic-byte image verification, SVG sanitization, ZIP byte limits, CSRF checks, and `AtomicFileWriter` intact.
6. VERIFY BEFORE FINISHING: Run `dotnet test Meloberry.sln` and ensure 0 warnings and 100% passing tests before reporting completion.

## Phases 7–11 Guardrails Addendum

7. ZERO-EXCEPTION ARCHITECTURE CEILING: `CleanCliDependencyRuleTests.VerticalDomainIsolation_CoreLayersRespectAllowedDomainDependencies` has zero temporary allowlist entries. Any new type added in Phases 8–11 must fit the existing allowed dependency matrix (`Orchestration` is the only Application folder permitted to coordinate 2+ sibling domains).
8. ZERO NODE DEPENDENCY FOR DEBUG BUILDS: Phase 9 frontend tooling (`Biome` / `esbuild`) must remain strictly opt-in or Release-only so `dotnet build` / `dotnet test` on a fresh machine never fails when Node is absent.
9. PRESERVE EMBEDDED `<LogicalName>` STABILITY: Whenever `Meloberry.Infrastructure.csproj` switches an `<EmbeddedResource>` input path (e.g., to minified Release output in Phase 9), keep the exact `LogicalName` unchanged.
10. ONE MICRO-SLICE, ONE COMMIT: Each session touches only its assigned slice, updates `docs/ARCHITECTURE.md` if public architecture changed, and ends with `dotnet test Meloberry.sln` green (0 warnings).
