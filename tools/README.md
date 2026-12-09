# Meloberry Developer Tools (`tools/`)

Utility projects and opt-in build/lint harnesses excluded from `Meloberry.sln` and end-user installers.

| Folder | Stack | Purpose | When It Runs |
| :--- | :--- | :--- | :--- |
| `tools/frontend/` | Node.js, Biome, esbuild | Static JS/CSS linting and Release-only minification for embedded `WebApp/RuntimeAssets/` and `Layouts/Assets/LayoutEditor/` assets | Strictly opt-in (`npm --prefix tools/frontend run lint`, or `-c Release -p:MinifyWebAssets=true`); Debug and default Release builds require **zero** Node/npm |
| `tools/Meloberry.CodeProbe/` | .NET 10, Roslyn | Standalone syntax/dependency prober backing `scripts/probe-codebase-var.ps1` and `scripts/probe-codebase-relationship.ps1` | On demand via `scripts/probe-codebase-*.ps1` (build output routes to `artifacts/` via root `Directory.Build.props`) |

## Quick Commands

```powershell
# Install pinned frontend devDependencies (first-time setup for lint or Release minification)
npm --prefix tools/frontend ci

# Lint embedded WebApp & LayoutEditor JS/CSS assets
npm --prefix tools/frontend run lint

# Dry-run esbuild minification and marker verification into artifacts/web-min-check
npm --prefix tools/frontend run build
```
