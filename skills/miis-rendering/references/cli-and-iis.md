# MIIS CLI Static Mode & IIS Publishing Reference

## 1. `miis-cli` Command & Options

```powershell
miis-cli build --source <siteDir> --output <outDir> [options]
```

- `-s, --source <dir>` — MIIS site root (required).
- `-o, --output <dir>` — Static output directory (required).
- `--base-url <url>` — Value for `{{baseurl}}`, `{{domain}}`, and `absolute_url` (default `http://localhost`).
- `--base-path <path>` — Virtual root for `~/` rewriting (default `/`).
- `-e, --extensions <dir>` — Extra extension DLL folder (repeatable; `<siteDir>\bin` is auto-included if present).
- `--cache-file <path>` — Incremental manifest path (default `<outDir>\.miis-cache.json`).
- `--clean` — Ignore manifest and force full rebuild (recommended for verification runs).
- `--no-assets` — Skip copying static assets.
- `--clean-urls` — Omit `.html` in generated URLs (`{{url}}`, `MIISFile.URL`, `tag_url`, `categ_url`, `paginator.*_url`) while still emitting `.html` files on disk (for static hosts serving extensionless HTML).
- `-v, --verbose` — Log rendered, skipped, unpublished, and deleted files.

Run `miis-cli build --help` if checking for newer flags.

## 2. Static Discovery, Output Mapping, and Assets

- **Rendered pages**: `.md` and `.mdh` outside `TemplatesBasePath` (`~/Templates/`), skipping:
  - Directories starting with `_` (e.g. `_data/`). Files starting with `_` emit standalone output (matching IIS) unless marked `Published: false` or `IsComponent: true`, while remaining excluded from folder listings (`FilesFromFolder`, `PaginatorForFolder`, `TagsFromFolder`, `CategsFromFolder`, `RelatedPosts`).
  - Ignored directories: `bin`, `obj`, `Properties`, `node_modules`, and `.`-prefixed directories (except `.well-known`), plus `.`-prefixed files.
  - Pages with `Published: false`, future `Date`, or `IsComponent: true` (any stale output for them is deleted).
- **Output extension** (from Front-Matter `MIME`, stripping `; ...` parameters first):
  - `application/xslt+xml`, `text/xsl`, `application/xsl` → `.xsl`
  - `image/svg+xml` → `.svg`
  - `application/xhtml+xml`, `text/html` → `.html`
  - `text/css` → `.css`
  - `application/javascript`, `text/javascript`, `application/x-javascript` → `.js`
  - `text/csv` → `.csv`
  - `text/yaml`, `application/yaml`, `application/x-yaml` → `.yml`
  - `text/plain` → `.txt`
  - Contains `xml` → `.xml`; contains `json` → `.json`; default → `.html`
  - **De-duplication**: if the stem (after stripping `.md`/`.mdh`) already ends with the mapped extension or a MIME-compatible alias (`.xslt`, `.htm`, `.rss`, `.atom`, `.yaml`, `.mjs`), the extension is not appended again (e.g. `sitemap.xml.mdh` → `sitemap.xml`, `sitemap.xsl.mdh` → `sitemap.xsl`), while dotted non-extension names (`v2.0.md` → `v2.0.html`) still receive the mapped extension.
- **Copied static assets**: non-source files excluding `.`-prefixed files and directories (except `.well-known`), ignored directories (`bin`, `obj`, `Properties`, `node_modules`), common project/OS files (`jsconfig.json`, `tsconfig.json`, `package.json`, `package-lock.json`, `pnpm-lock.yaml`, `yarn.lock`, `Thumbs.db`, `desktop.ini`, `Directory.Build.props`, `Directory.Build.targets`), build/source extensions (`.md`, `.mdh`, `.cs`, `.csproj`, `.user`, `.pdb`, `.config`, `.sln`, `.suo`), and `.html`/`.htm` inside `TemplatesBasePath`. Underscore directories are skipped outside `TemplatesBasePath` (e.g. `_data/`) and preserved inside it (e.g. `Templates/_common_fonts/`).

## 3. Incremental Builds (`.miis-cache.json`, schema v3)

Incremental caching is enabled automatically on every `miis-cli build` (use `--clean` to force a full rebuild; `--cache-file` overrides `<outDir>\.miis-cache.json`):

- **Global fingerprint**: hashes CLI options (`baseUrl`, `basePath`, `cleanUrls`, `naming`, `dateformat`), the `outputMapping` version, and SHA-256 of loaded extension DLLs. Any change or schema bump (e.g. v2 → v3) triggers a full rebuild.
- **Memoized folder scans**: each unfiltered base `(folderPath, topOnly, includeDefaultFiles)` folder is hashed once per build and reused across all unfiltered and taxonomy-filtered dependencies.
- **Tracked per-page & per-variant dependencies**: source hash, templates/layouts/`$includes`, `*fragments`, FPFs, components, `insertfile` targets & 3rd-party contexts, `DataFromFile` targets, ancestor `Web.config`s, probed missing paths (optional `*fragments` and missing subfolder `Web.config`s), folder listings (including optional taxonomy filters), scheduled future publish dates, and `DisableCache()`.
- **Granular taxonomy invalidation**:
  - Tag and category variants store a single-slug filtered folder fingerprint over only the posts matching that tag/category, so editing one post rebuilds only its matching `tag/*.html` / `categ/*.html` files and skips unrelated variants.
  - `!!RelatedPosts` registers a taxonomy-scoped `FolderDependency` (`tags` and `categories` arrays in manifest v3); `miis-cli` hashes only listed posts matching any of those tags/categories and scopes `nextFuturePublishUtc` strictly to matching future-dated posts, so editing, adding, deleting, or scheduling an unrelated post skips unchanged pages (pages without tags/categories record no folder dependency).
- **Stale cleanup**: deleted, unpublished, or `IsComponent: true` pages—plus shrunk pagination pages and vanished tags/categories—have their stale outputs removed and empty variant directories pruned automatically.

## 4. Automatic Flat-File Pagination, Tags, and Categories

`miis-cli` automatically emits flat `.html` variants when pages evaluate pagination or taxonomy sources (no manual opt-in needed):

| Feature | Trigger | Default route | Route override (`MIIS:*` / FM) | Opt-out (FM) |
|---|---|---|---|---|
| Pagination | `!!PaginatorForFolder` | `<dir>/page/{page}.html` (`1..TotalPages`) | `StaticPageRoute` | `StaticPagination: false` |
| Tags | `!!FilesFromFolder` + `!!TagsFromFolder` (or `StaticTags: true`) | `<dir>/tag/{slug}.html` (page 1); `<dir>/tag/{slug}/page/{page}.html` (pages `2..TotalPages` when paginated) | `StaticTagRoute`, `StaticTagPageRoute` | `StaticTags: false` (`StaticPagination: false` disables sub-pages `2..N`) |
| Categories | `!!FilesFromFolder` + `!!CategsFromFolder` (or `StaticCategs: true`) | `<dir>/categ/{slug}.html` (page 1); `<dir>/categ/{slug}/page/{page}.html` (pages `2..TotalPages` when paginated) | `StaticCategRoute`, `StaticCategPageRoute` | `StaticCategs: false` (`StaticPagination: false` disables sub-pages `2..N`) |

- **Slugification**: `SlugHelper.Slugify` strips diacritics, lowercases ASCII alphanumerics, collapses non-alphanumeric runs to `-`, and falls back to `item-<hash>` for non-ASCII-only labels. `FilesFromFolderParamSrc` matches `?tag=` / `?categ=` case-insensitively by exact value **or** by `SlugHelper.Slugify`.
- **Route collisions**: if multiple pages in the same folder target the same variant path, `index.*` / `default.*` takes precedence and duplicates are skipped.
- **Relative URLs in variants**: `relative_url` and `absolute_url` anchor to the owning page's directory (`CurrentPageDirectoryUrl`), so relative asset paths (e.g. `images/pic.webp`) resolve under `<dir>/images/pic.webp` on `page/`, `tag/`, and `categ/` variants just like IIS URL Rewrite.

## 5. IIS Publishing & URL Rewrite Parity (`Web.config`)

Minimal root `Web.config` required for IIS / Azure App Service (plus `MIISHandler.dll` and extension DLLs in `bin/`):

```xml
<?xml version="1.0"?>
<configuration>
  <appSettings>
    <add key="MIIS:TemplateName" value="mytemplate"/>
    <add key="MIIS:Layout" value="main.html"/>
    <add key="MIIS:Caching" value="true"/>
  </appSettings>
  <system.web>
    <compilation debug="false" targetFramework="4.5"/>
  </system.web>
  <system.webServer>
    <handlers>
      <add name=".md extension" path="*.md" verb="GET" type="MIISHandler.MIISHandler, MIISHandler" resourceType="File" requireAccess="Read"/>
      <add name=".mdh HTML extension" path="*.mdh" verb="GET" type="MIISHandler.MIISHandler, MIISHandler" resourceType="File" requireAccess="Read"/>
    </handlers>
    <defaultDocument enabled="true">
      <files>
        <add value="index.md"/>
        <add value="index.mdh"/>
      </files>
    </defaultDocument>
  </system.webServer>
</configuration>
```

Subfolder `Web.config` files need only `<appSettings>` and, for unified IIS + static flat-file URLs (matching `paginator.*_url`, `tag_url`, `categ_url` — see `src/Tests/posts/Web.config`), this `<rewrite>` block:

```xml
<rewrite>
  <rules>
    <rule name="Pagination" stopProcessing="true">
      <match url="^page/(\d+)(\.html)?$" />
      <action type="Rewrite" url="/posts/pagination.md?page={R:1}" />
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
    <rule name="ATOM Feed" stopProcessing="true">
      <match url="^(feed|atom\.xml)$" />
      <action type="Rewrite" url="/posts/atom.mdh" />
    </rule>
  </rules>
</rewrite>
```

## 6. IIS vs Static CLI Differences & Verification

Both modes share the rendering engine through `IMIISRuntimeContext` (`MIISRuntimeContext.Current`):

| Feature | IIS (`HttpMIISRuntimeContext`) | `miis-cli` (`StaticMIISRuntimeContext`) |
|---|---|---|
| `url`, `filename`, `fileext`, `MIISFile.URL`, `MIISFile.FileName` | Keeps `.md` / `.mdh` (default docs stripped to `/dir/`); `tag_url`, `categ_url`, and `paginator.*_url` omit `.html` | Maps `.md` / `.mdh` via `VirtualPathHelper.ReplaceMiisExtension` to MIME-derived extension (`.html`, `.xml`, `.xsl`, `.svg`, `.json`, `.txt`, `.css`, `.js`, `.csv`, `.yml`) with de-duplication (e.g. `sitemap.xml.mdh` → `sitemap.xml`); with `--clean-urls`, generated URLs (`{{url}}`, `MIISFile.URL`, `tag_url`, `categ_url`, `paginator.*_url`) omit `.html` while files on disk still emit as `.html`; `MIISFile.FilePath` stays real disk path |
| Direct page links in `.md` / `.mdh` content | Omit extension when using extensionless URL Rewrite (`about`, `posts/feed`) | Include final output extension (`.html`, `.xml`, `.txt`, `.json`, e.g. `about.html`, `posts/atom.xml`) |
| Query string / Form / Cookies / Server vars | Resolved via `Request.Params` (disables cache) | Empty, except `page` / `tag` / `categ` injected automatically for flat-file variants |
| `IsAuthenticated`, `AuthType`, `UserName`, `ClientIP` | From IIS request | `false` / empty strings |
| IIS URL Rewrite (`<rewrite>`) | Active | Not executed; flat-file `page/`, `tag/`, `categ/` routes match the 3-rule IIS `<rewrite>` block |
| `HttpStatusCode` | Sets HTTP response status | Ignored (file still emits if published) |
| Custom extensions | Auto-loaded from `bin/` | Auto-loaded from `<siteDir>/bin` + `-e` dirs |

For feeds or special standalone pages (e.g. `atom.mdh` with `TemplateName: raw`, `MIME: application/atom+xml`, and `Listed: false` → `atom.xml`, as in `src/Tests/posts/`), set `Listed: false` in Front-Matter so they emit standalone output in both IIS and `miis-cli` without appearing in folder listings.

**Automated parity & incremental tests**: after building `src/MIIS.sln` with MSBuild, run `dotnet test src/MIIS.Tests/MIIS.Tests.csproj --no-build`.
