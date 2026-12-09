# Meloberry Refactoring Contract (Mandatory)

1. ONE SLICE ONLY: Only touch files inside the assigned domain/phase. Do not opportunistically refactor unrelated domains.
2. SEPARATE MOVES FROM REWRITES: If a step is a file/namespace move, make zero behavioral changes.
3. FROZEN WIRE CONTRACTS: Do NOT change CLI flags, exit codes, JSON response shapes, WebView2 RPC method/parameter names, SQLite table/column names, `.meloberry/draft.json`, `.meloberry/events.jsonl`, or `.mbypkg` v1/v2 formats unless explicitly instructed.
4. FROZEN TESTS & WARNINGS: Never weaken or delete existing test assertions, never relax `Meloberry.ArchitectureTests` (only shrink allowlists), and never add `#pragma warning disable` or `<NoWarn>`.
5. PRESERVE SECURITY INVARIANTS: Keep `PathConfinement`, UTF-8 BOM stripping, magic-byte image verification, SVG sanitization, ZIP byte limits, CSRF checks, and `AtomicFileWriter` intact.
6. VERIFY BEFORE FINISHING: Run `dotnet test Meloberry.sln` and ensure 0 warnings and 100% passing tests before reporting completion.
