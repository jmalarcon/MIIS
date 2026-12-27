# MIIS CLI Static Mode Reference

Authoritative reference for `src/MIIS.Cli/`, `StaticMIISRuntimeContext`, and `src/MIIS.Tests/`.

## 1. CLI Invocation

Executable: `src/MIIS.Cli/bin/Debug/net45/miis-cli.exe` (or `Release`).

```powershell
miis-cli build --source <siteDir> --output <outDir> [options]
```

Options:
- `-s, --source <dir>` — MIIS site root directory (required).
- `-o, --output <dir>` — Static output directory (required).
- `--base-url <url>` — Base URL for `{{baseurl}}`, `{{domain}}`, and `absolute_url` (default `http://localhost`).
- `--base-path <path>` — Virtual root path for `~/` rewriting (default `/`).
- `-e, --extensions <dir>` — Extra extension DLL directory (repeatable; `<siteDir>/bin` is always included if present).
- `--cache-file <path>` — Incremental manifest path (default `<outDir>/.miis-cache.json`).
- `--clean` — Ignore manifest and perform a full rebuild.
- `--no-assets` — Skip copying static assets.
- `-v, --verbose` — Log rendered, skipped, unpublished, and deleted files.

## 2. Discovery, Output Mapping, and Exclusions

`SiteDiscoverer` (`src/MIIS.Cli/SiteDiscoverer.cs`) enforces MIIS conventions:

- **Source pages**: `.md` and `.mdh` files outside `TemplatesBasePath` (`~/Templates/` by default), skipping files or directories prefixed with `_` (e.g. `_data/`, `_pagination.md`, `_atom.mdh`) and ignored directories (`bin`, `obj`, `Properties`, `.git`, `.vs`, `node_modules`).
- **Unpublished & component pages**: pages with `IsPublished == false` (e.g. `Published: false` on `*fragment` files or future `Date`) or `IsComponent == true` do not emit standalone output files; any previously generated output for them is deleted.
- **Output extension mapping**: determined from Front-Matter `MIME` — `*xml*` → `.xml`, `*json*` → `.json`, `text/plain` → `.txt`, default → `.html`.
- **Static assets**: copies non-source files (excluding `.md`, `.mdh`, `.cs`, `.csproj`, `.user`, `.pdb`, `.config`, `.sln`, `.suo`, and `.html`/`.htm` layouts inside `TemplatesBasePath`). Underscore directories are skipped outside `TemplatesBasePath` (e.g. `_data/`) but preserved inside it (e.g. `Templates/_common_fonts/`). Unchanged assets are skipped.

## 3. Incremental Build Manifest (`.miis-cache.json`)

`BuildManifest` (`src/MIIS.Cli/BuildManifest.cs`) and `StaticSiteBuilder` avoid re-rendering unchanged pages:

- **`globalFingerprint`**: hashes build options (`baseUrl`, `basePath`, `naming`, `dateformat`) plus SHA-256 of all loaded extension DLLs. Any change (or `--clean`) triggers a full rebuild.
- **Per-page tracked state**:
  - `sourceHash`, `outputRelativePath`, `outputHash`, `isPublished`, `isComponent`, `scheduledPublishUtc`, `disableCache` (set only when an extension calls `DisableCache()`, distinct from `MIIS:Caching=false`).
  - `fileDependencies`: SHA-256 map of templates, inherited layouts, `$includes`, `*fragments`, FPFs, components, `insertfile` targets and 3rd-party context files, `DataFromFile` targets, and ancestor `Web.config` files.
  - `probedFileDependencies`: missing paths checked during render (optional `*fragments`, missing ancestor `Web.config`s) so creating one invalidates affected pages.
  - `folderDependencies`: `{ folderPath, topOnly, includeDefaultFiles, fingerprint, nextFuturePublishUtc }` from `FilesFromFolder`/`PaginatorForFolder`/`TagsFromFolder`/`CategsFromFolder`. `fingerprint` hashes sorted `(relPath, sha256)` of matching files in scope.
- **Invalidation**: a page rebuilds only when new/missing output, `sourceHash` changed, any file dependency changed/deleted, any probed path appeared, any folder dependency fingerprint changed, a scheduled publish date elapsed, or `disableCache` is true.
- **Stale cleanup**: outputs whose source page was deleted, unpublished, or marked `IsComponent` are removed from `--output`.

## 4. Static-Mode Runtime Differences vs IIS

`StaticMIISRuntimeContext` (`src/MIISHandler/Runtime/StaticMIISRuntimeContext.cs`) uses `WebConfigHierarchy` to resolve per-folder `<appSettings>` and provides an in-memory per-build cache. Differences from live IIS:
- `IsAuthenticated` is `false`; `AuthType`, `UserName`, and `ClientIp` are empty strings.
- `CurrentRequestLocalPath` defaults to the site-root-relative path (stripping `index.*` / `default.*` filenames to match IIS default documents).
- `GetRequestParam` reads only the active page's `QueryString` (empty by default in CLI builds); IIS URL Rewrite rules (e.g. `posts/page/N`) are not executed by the CLI.

## 5. Verification (`src/MIIS.Tests`)

Run after building `src/MIIS.sln`:

```powershell
dotnet test src\MIIS.Tests\MIIS.Tests.csproj --no-build
```

`MIIS.Tests` verifies:
- **IIS-vs-CLI parity** (`ParityTests.cs`): renders `src/Tests` pages through authentic ASP.NET `HttpMIISRuntimeContext` (`SimpleWorkerRequest`) and `StaticMIISRuntimeContext`, asserting byte-for-byte HTML parity.
- **Incremental invalidation** (`IncrementalBuildTests.cs`): full build, no-op rebuild, leaf edit, template/`$include` edit, FPF/component edit, folder listing add/edit/delete, subfolder `Web.config` edit, fragment creation, and deleted-source cleanup.
- **Config & path resolution** (`WebConfigHierarchyTests.cs`).
