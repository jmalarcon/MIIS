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
- `--clean-urls` — Omit `.html` in generated URLs (`{{url}}`, `MIISFile.URL`, `tag_url`, `categ_url`, `paginator.*_url`) while still emitting `.html` files on disk (for static hosts that serve extensionless HTML).
- `-v, --verbose` — Log rendered, skipped, unpublished, and deleted files.

## 2. Discovery, Output Mapping, and Exclusions

`SiteDiscoverer` (`src/MIIS.Cli/SiteDiscoverer.cs`) enforces MIIS conventions:

- **Source pages**: `.md` and `.mdh` files outside `TemplatesBasePath` (`~/Templates/` by default), skipping `_`-prefixed directories (e.g. `_data/`), `.`-prefixed files and directories (except `.well-known`), and ignored directories (`bin`, `obj`, `Properties`, `node_modules`). Files prefixed with `_` emit standalone output (matching IIS) unless marked `Published: false` or `IsComponent: true`, while remaining excluded from folder listings (`FilesFromFolder`, `PaginatorForFolder`, `TagsFromFolder`, `CategsFromFolder`, `RelatedPosts`), just like files setting `Listed: false` in Front-Matter (never inherited from `Web.config`).
- **Unpublished & component pages**: pages with `IsPublished == false` (e.g. `Published: false` on `*fragment` files or future `Date`) or `IsComponent == true` do not emit standalone output files; any previously generated output for them is deleted.
- **Output extension mapping**: determined from Front-Matter `MIME` via `VirtualPathHelper.MapMimeToExtension` (stripping `; ...` parameters first) — `application/xslt+xml`/`text/xsl`/`application/xsl` → `.xsl`, `image/svg+xml` → `.svg`, `application/xhtml+xml`/`text/html` → `.html`, `text/css` → `.css`, `application/javascript`/`text/javascript`/`application/x-javascript` → `.js`, `text/csv` → `.csv`, `text/yaml`/`application/yaml`/`application/x-yaml` → `.yml`, `text/plain` → `.txt`, `*xml*` → `.xml`, `*json*` → `.json`, default → `.html`. `VirtualPathHelper.ReplaceMiisExtension` de-duplicates when the stem already ends with the mapped extension or a MIME-compatible alias (e.g. `sitemap.xml.mdh` → `sitemap.xml`, `sitemap.xsl.mdh` → `sitemap.xsl`, `sitemap.xslt.mdh` → `sitemap.xslt`, `.htm`/`.rss`/`.atom`/`.yaml`/`.mjs`), while keeping dotted non-extension names (`v2.0.md` → `v2.0.html`, `asp.net.md` → `asp.net.html`).
- **Static assets**: copies non-source files excluding `.`-prefixed files and directories (except `.well-known`), ignored directories (`bin`, `obj`, `Properties`, `node_modules`), common project/OS files (`jsconfig.json`, `tsconfig.json`, `package.json`, `package-lock.json`, `pnpm-lock.yaml`, `yarn.lock`, `Thumbs.db`, `desktop.ini`, `Directory.Build.props`, `Directory.Build.targets`), build/source extensions (`.md`, `.mdh`, `.cs`, `.csproj`, `.user`, `.pdb`, `.config`, `.sln`, `.suo`), and `.html`/`.htm` layouts inside `TemplatesBasePath`. Underscore directories are skipped outside `TemplatesBasePath` (e.g. `_data/`) but preserved inside it (e.g. `Templates/_common_fonts/`). Unchanged assets are skipped.

## 3. Automatic Flat-File Pagination, Tags, and Categories

`StaticSiteBuilder` automatically detects pagination and taxonomy usage during page rendering (`PageVariantMetadata`) and emits flat static `.html` files under the page's directory (no manual opt-in required):

| Feature | Trigger | Default route | Route override (`MIIS:*` / FM) | Opt-out (FM) |
| --- | --- | --- | --- | --- |
| Pagination | `!!PaginatorForFolder` | `<dir>/page/{page}.html` (`1..TotalPages`) | `StaticPageRoute` | `StaticPagination: false` |
| Tags | `!!FilesFromFolder` + `!!TagsFromFolder` (or `StaticTags: true`) | `<dir>/tag/{slug}.html` (page 1); `<dir>/tag/{slug}/page/{page}.html` (pages `2..TotalPages` when paginated) | `StaticTagRoute`, `StaticTagPageRoute` | `StaticTags: false` (`StaticPagination: false` disables sub-pages `2..N`) |
| Categories | `!!FilesFromFolder` + `!!CategsFromFolder` (or `StaticCategs: true`) | `<dir>/categ/{slug}.html` (page 1); `<dir>/categ/{slug}/page/{page}.html` (pages `2..TotalPages` when paginated) | `StaticCategRoute`, `StaticCategPageRoute` | `StaticCategs: false` (`StaticPagination: false` disables sub-pages `2..N`) |

- **Slugification**: `SlugHelper.Slugify` strips diacritics, lowercases ASCII alphanumerics, replaces non-alphanumeric runs with `-`, and falls back to deterministic `item-<hash>` for non-ASCII-only labels. `FilesFromFolderParamSrc` matches `tag` / `categ` query-string values case-insensitively by exact value **or** by `SlugHelper.Slugify`.
- **Route collisions**: if multiple pages in the same folder target the same variant path, `index.*` / `default.*` takes precedence and duplicates are skipped.
- **Unified IIS + CLI Liquid helpers**:
  - Pagination (`Paginator`): `paginator.next_page_url`, `paginator.previous_page_url`, `paginator.page_urls`, `paginator.page_url_format`. When `?tag=` or `?categ=` is active, page 1 resolves to `tag/{slug}.html` / `categ/{slug}.html` (matching `tag_url`/`categ_url`) and pages `2..N` resolve to `tag/{slug}/page/{page}.html` / `categ/{slug}/page/{page}.html` (respecting `StaticTagRoute`/`StaticTagPageRoute` and `StaticCategRoute`/`StaticCategPageRoute`). In dynamic IIS mode (or CLI with `--clean-urls`), the trailing `.html` is omitted automatically (`page/{page}`, `tag/{slug}`, `categ/{slug}`, etc.).
  - Taxonomies (`UrlFilters`): `{{ tag | tag_url }}` and `{{ categ | categ_url }}` (accept strings or objects with `name`; optional base folder argument, e.g. `{{ tag | tag_url: "/posts/" }}`; default to `CurrentPageDirectoryUrl` so links inside `/posts/tag/foo.html` stay anchored at `/posts/`). In dynamic IIS mode (or CLI with `--clean-urls`), the trailing `.html` is omitted automatically.
- **IIS URL Rewrite parity**: add these rules in the folder's `Web.config` so IIS serves the exact same flat-file URLs as static hosting (place the paginated `tag/.../page/...` and `categ/.../page/...` rules before the single-slug rules):

```xml
<rewrite>
  <rules>
    <rule name="Pagination" stopProcessing="true">
      <match url="^page/(\d+)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?page={R:1}" />
    </rule>
    <rule name="Tag pagination" stopProcessing="true">
      <match url="^tag/([^/]+)/page/(\d+)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?tag={R:1}&amp;page={R:2}" />
    </rule>
    <rule name="Tag filter" stopProcessing="true">
      <match url="^tag/([^/]+?)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?tag={R:1}" />
    </rule>
    <rule name="Category pagination" stopProcessing="true">
      <match url="^categ/([^/]+)/page/(\d+)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?categ={R:1}&amp;page={R:2}" />
    </rule>
    <rule name="Category filter" stopProcessing="true">
      <match url="^categ/([^/]+?)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?categ={R:1}" />
    </rule>
  </rules>
</rewrite>
```

## 4. Incremental Build Manifest (`.miis-cache.json`, schema v3)

`BuildManifest` (`src/MIIS.Cli/BuildManifest.cs`) and `StaticSiteBuilder` avoid re-rendering unchanged pages and variants:

- **`globalFingerprint`**: hashes build options (`baseUrl`, `basePath`, `cleanUrls`, `naming`, `dateformat`), the `outputMapping` version, and SHA-256 of all loaded extension DLLs. Any change, schema version bump (e.g. v2 → v3), or `--clean` triggers a full rebuild (while preserving previous manifest entries on fingerprint changes so renamed/stale outputs are cleaned up).
- **Memoized folder snapshots**: `FolderScanSnapshot` hashes each unfiltered base `(folderPath, topOnly, includeDefaultFiles)` folder once per build rather than once per dependent page, even when hundreds of pages register distinct taxonomy-filtered dependencies on the same folder.
- **Per-page & per-variant tracked state**:
  - `sourceHash`, `outputRelativePath`, `outputHash`, `isPublished`, `isComponent`, `scheduledPublishUtc`, `disableCache` (set only when an extension calls `DisableCache()`, distinct from `MIIS:Caching=false`).
  - `fileDependencies`: SHA-256 map of templates, inherited layouts, `$includes`, `*fragments`, FPFs, components, `insertfile` targets and 3rd-party context files, `DataFromFile` targets, and ancestor `Web.config` files.
  - `probedFileDependencies`: missing paths checked during render (optional `*fragments`, missing ancestor `Web.config`s) so creating one invalidates affected pages.
  - `folderDependencies`: `{ folderPath, topOnly, includeDefaultFiles, tags, categories, fingerprint, nextFuturePublishUtc }` from `FilesFromFolder`/`PaginatorForFolder`/`TagsFromFolder`/`CategsFromFolder`/`RelatedPosts`.
    - For **tag and category variants**, `StaticSiteBuilder` computes a single-slug **filtered folder fingerprint** over only the files matching that tag/category so editing a post with tag `alpha` rebuilds `tag/alpha.html` and skips unrelated `tag/*.html` and `categ/*.html` files.
    - For **`!!RelatedPosts` pages**, the dependency persists normalized `tags` and `categories` filters; `FileHasher` hashes only listed files sharing at least one tag or category (case-insensitive) and computes `nextFuturePublishUtc` strictly from matching future-dated posts, so editing, adding, deleting, or scheduling an unrelated post does not rebuild unchanged pages. Pages without tags or categories register no `FolderDependency`.
- **Invalidation**: a page or variant rebuilds only when new/missing output, `sourceHash` changed, any file dependency changed/deleted, any probed path appeared, its folder dependency fingerprint changed, a scheduled publish date elapsed, or `disableCache` is true.
- **Stale cleanup**: outputs whose source page was deleted, unpublished, or marked `IsComponent`—as well as obsolete pagination pages (when `TotalPages` shrinks) or vanished tag/category variants—are deleted from `--output` and now-empty variant directories are pruned.

## 5. Static-Mode Runtime Differences vs IIS

`StaticMIISRuntimeContext` (`src/MIISHandler/Runtime/StaticMIISRuntimeContext.cs`) uses `WebConfigHierarchy` to resolve per-folder `<appSettings>` and provides an in-memory per-build cache. Differences from live IIS:
- **Static extension mapping**: when `IsStaticMode == true`, `{{url}}`, `{{filename}}`, `{{fileext}}`, `MIISFile.URL`, and `MIISFile.FileName` map `.md`/`.mdh` via `VirtualPathHelper.ReplaceMiisExtension` (using `MapMimeToExtension` and de-duplicating existing compatible extensions, e.g. `sitemap.xml.mdh` → `sitemap.xml`, `sitemap.xsl.mdh` → `sitemap.xsl`); with `--clean-urls`, `{{url}}` and `MIISFile.URL` also omit trailing `.html` (keeping non-HTML extensions like `.xml`/`.json`/`.txt`) while files on disk still emit as `.html`. `MIISFile.FilePath` remains the physical disk path. IIS mode (`IsStaticMode == false`) keeps `.md`/`.mdh` for `{{url}}`/`MIISFile.URL` and omits `.html` in `tag_url`, `categ_url`, and `paginator.*_url`.
- **Direct page links in `.md`/`.mdh` content**: `miis-cli` does not rewrite hardcoded Markdown/HTML links. Confirm whether the site deploys statically or dynamically before editing direct links: use the final output extension for static CLI deployments (`about.html`, `posts/atom.xml`), and omit the extension for dynamic IIS deployments with extensionless URL Rewrite (`about`, `posts/feed`).
- `IsAuthenticated` is `false`; `AuthType`, `UserName`, and `ClientIp` are empty strings.
- `CurrentRequestLocalPath` defaults to the site-root-relative path (stripping `index.*` / `default.*` filenames to match IIS default documents); `CurrentPageDirectoryUrl` preserves the owning page's directory URL while rendering flat-file variants so `relative_url` and `absolute_url` stay anchored to the owning page's directory on pagination/tag/category pages (matching IIS URL Rewrite).
- `GetRequestParam` reads only the active page's `QueryString` (populated automatically with `page`, `tag`, or `categ` for flat-file variants; empty otherwise).

## 6. Verification (`src/MIIS.Tests`)

Run after building `src/MIIS.sln`:

```powershell
dotnet test src\MIIS.Tests\MIIS.Tests.csproj --no-build
```

`MIIS.Tests` verifies:
- **IIS-vs-CLI parity** (`ParityTests.cs`): renders `src/Tests` pages through authentic ASP.NET `HttpMIISRuntimeContext` (`SimpleWorkerRequest`) and `StaticMIISRuntimeContext`, asserting byte-for-byte HTML parity (and exact static extension mapping where intentional).
- **Static extension mapping** (`StaticExtensionMappingTests.cs`): `MapMimeToExtension`, `ReplaceMiisExtension`, and static-only `{{url}}`/`{{filename}}`/`{{fileext}}`/`MIISFile` extension mapping.
- **Pagination, taxonomies & scalability** (`StaticPaginationAndTaxonomyTests.cs`): `SlugHelper.Slugify`, automatic `page/N.html`, `tag/<slug>.html`, `categ/<slug>.html`, opt-outs, shrink/vanish cleanup, `tag_url`/`categ_url`/`paginator.*_url`, and granular incremental skip on 200+ posts.
- **Related posts** (`RelatedPostsTests.cs`): `!!RelatedPosts` tag-first + category-fill selection/deduplication, case-insensitive matching, normalized `FilePath` self-exclusion, empty-taxonomy short-circuit, and `maxCount` / `topFolderOnly` / `includeDefFiles` edge cases.
- **Incremental invalidation** (`IncrementalBuildTests.cs`): full build, no-op rebuild, leaf edit, template/`$include` edit, FPF/component edit, folder listing add/edit/delete, subfolder `Web.config` edit, fragment creation, MIME-change cleanup, deleted-source cleanup, taxonomy-scoped `!!RelatedPosts` invalidation, matching-only `nextFuturePublishUtc`, and manifest v2 → v3 upgrade.
- **Config & path resolution** (`WebConfigHierarchyTests.cs`).
