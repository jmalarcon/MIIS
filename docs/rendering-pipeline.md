# MIIS Rendering Pipeline & Extension Reference

Authoritative reference for `src/MIISHandler/` and bundled extensions (`src/Extensions/`, `src/SampleExtensions/`).

## 1. End-to-End Request Flow

Entry point: `MIISHandler.ProcessRequest(HttpContext)` maps the requested `.md` / `.mdh` path, constructs `MarkdownFile`, checks `IsPublished` (returning 404 if false), applies Front-Matter `HttpStatusCode` (default `200`) and `MIME` (default `text/html`), and writes `MarkdownFile.FinalHtml`.

`Renderer.RenderMarkdownFile(MarkdownFile)` runs in strict order:

1. **Front-Matter extraction** (`MarkdownFile.ProcessFrontMatter` via `SimpleYAMLParser`):
   - Strips leading `---` YAML block. `.yml` files without `---` are auto-wrapped.
   - Front-Matter is cached independently in `HttpRuntime.Cache[filePath + "_FM"]` with a `CacheDependency` on the file itself.
2. **Template resolution** (`Renderer.ReadTemplate`):
   - `TemplateName` empty or `none` (or empty `Layout`) → built-in minimal HTML5 `DEFAULT_TEMPLATE`.
   - `TemplateName: raw` → `{{content}}` with no wrapper.
   - Otherwise → `<TemplatesBasePath>/<TemplateName>/<Layout>` (`TemplatesBasePath` defaults to `~/Templates/` and is read from `Web.config` only, never Front-Matter).
   - **Template inheritance**: if the template has YAML Front-Matter with `layout:`, the parent layout is loaded recursively and its `{{content}}` placeholder is replaced with the child template.
   - **`$includes`**: `{{$relativePath}}` placeholders are replaced recursively with raw file contents relative to the template's directory, guarded against circular references.
   - Final template must contain `{{content}}`. `{{basefolder}}` (`~/`) and `{{templatebasefolder}}` are substituted, virtual paths (`~/`) are transformed, and the result is **always** cached in `HttpRuntime.Cache[templatePath]` (ignoring `MIIS:Caching`), with its dependency list stored in `HttpContext.Application[templatePath]`.
3. **Fragment injection** (`Renderer.InjectFragments`):
   - `{{*suffix}}` placeholders in the template look for `<fileNameNoExt><suffix><sameExt>` (falling back to the other `.md`/`.mdh` extension) in the current page's directory.
   - Found fragments are added as file dependencies, rendered via Liquid in the **parent page's context**, and converted via Markdig if the parent is `.md`. Missing fragments silently resolve to empty string.
4. **Liquid before Markdig**:
   - `Template.Parse(template).Render(md.FieldsResolver)` evaluates `{{content}}` → `MarkdownFile.RawFinalHtml`.
   - `RawFinalHtml` runs DotLiquid on `RawContent` **first**, then converts `.md` to HTML with Markdig (`.mdh` skips Markdig). Running Liquid before Markdig prevents HTML conversion from corrupting Liquid blocks/loops.
   - **Markdig configuration** (`Renderer.ConvertMarkdown2Html`): starts with `UseAdvancedExtensions()`, applies `EnableMDExtensions` if set, **removes `IndentedCodeBlockParser`** (code blocks must be fenced so mixed HTML/partials don't turn into `<pre><code>`), switches `AutoIdentifiers` to `AutoLink` (non-ASCII headers), and enables `UseEmojiAndSmiley()` when `UseEmoji` is truthy (default `1`).
5. **Post-processing**:
   - `WebHelper.TransformVirtualPaths` resolves `~/` paths in the rendered output.
   - Sentinel delimiters `<?MDRAW ` and ` ENDMDRAW?>` (plus HTML-encoded variants) are stripped. These wrap HTML injected into `.md` pages by FPFs and `insertfile` so Markdig leaves injected HTML untouched.

## 2. Fields, Partials, and Components

`MDFieldsResolver` (a `DotLiquid.Hash`) resolves placeholders lazily and memoizes them per page render:

- **Well-known fields**: `content`, `title`, `excerpt`/`description`/`summary`, `filename`, `filenamenoext`, `fileext`, `dir`, `date`, `datecreated`, `datemodified`, `templatename`, `layout`, `now`, `today`, `time`, plus request-bound fields (`isauthenticated`, `authtype`, `username`, `domain`, `baseurl`, `clientip`, `url`, `urlnoext`).
- **Custom Front-Matter Sources (`!!SourceName arg1 arg2`)**: invokes registered `IFMSource` in `MIISHandler.FMSources`, passing `MIISFile` proxy and split args.
- **File Processing Fields (FPFs)**: any string field value ending in `.md` or `.mdh` loads that target file (max depth 1 via `MustProcessSubFiles = false`), renders `ComponentHtml`, and adds the target as a file dependency.
  - **`IsComponent: true`**: `ComponentHtml` renders `FinalHtml` (with the component's own layout/template); otherwise `RawFinalHtml` (content only).
- **`{% insertfile path [context] %}`** (`src/MIISHandler/Tags/InsertFile.cs`):
  - Allowed inserted extensions: `.md`, `.mdh`, `.htm`, `.html`, `.txt`. Path itself is Liquid-rendered first.
  - Context modes: `this` (default, parent context), `own` (inserted file's own context), `none` (empty `Hash`), or a 3rd file path (`.md`, `.mdh`, `.yml`, `.txt`) whose `MDFieldsResolver` is used as context.
  - Guarded by `CircularReferencesDetector` stored in Liquid context (`_crd`).
- **Request parameter fallback**: if a field is not found in Front-Matter or `Web.config`, `MDFieldsResolver` checks `HttpContext.Current.Request.Params[name]` (query string, form, cookies, server vars) and disables caching for that page (`CachingEnabled = false`).
- **404 from extensions**: throwing `Renderer.NotFoundException` inside a tag or FM source is caught in `CheckParserForSpecialErrors` and rethrown as a 404.

## 3. Caching and Dependency Tracking

- **Page caching** is opt-in via `MIIS:Caching` (Front-Matter or `Web.config`, default `0`/`false`).
- Cache key is `FilePath + GetQueryStringCachingSuffix()`, where only query-string keys registered by `IQueryStringDependent` FM sources are included (sorted, lowercase).
- Dependencies tracked on `MarkdownFile`:
  - `Dependencies` (file/folder paths): the source file itself, template + inherited layouts + `$includes`, `*fragments`, FPFs, `insertfile` targets, plus any path added via `MIISFile.AddFileDependency(string)`.
  - `FolderDependencies` (`FolderDependency`): `(FolderPath, TopOnly, IncludeDefaultFiles)` with optional normalized `Tags` and `Categories` filters (`HasTaxonomyFilter`). Registered by folder-enumerating FM sources (`FilesFromFolder`, `PaginatorForFolder`, `TagsFromFolder`, `CategsFromFolder`, and taxonomy-scoped `RelatedPosts`) to drive static incremental invalidation and matching-only IIS future-publish timeouts.
  - `SpecialDependencies`: custom `CacheDependency` instances (e.g. `FolderTreeCacheDependency` in `MIISFilesEnumeratorFMS`) combined via `AggregateCacheDependency`.
- Extensions can call `currentFile.DisableCache()` or `currentFile.SetCachingTimeOut(seconds)` (minimum non-zero timeout wins between Front-Matter `CachingTimeOut` and extension calls).

## 4. Host Abstraction (`IMIISRuntimeContext`)

All host-dependent operations (config lookup, `MapPath`, virtual path rewriting, caching, request metadata, and extension directories) route through `MIISRuntimeContext.Current` (`src/MIISHandler/Runtime/IMIISRuntimeContext.cs`):

- **`HttpMIISRuntimeContext`**: default IIS implementation backed by `HttpContext.Current`, `HttpRuntime.Cache`, `AggregateCacheDependency`, `WebConfigurationManager`, and `VirtualPathUtility`.
- **`StaticMIISRuntimeContext`**: headless/CLI implementation backed by `WebConfigHierarchy`, physical path mapping, and an in-memory per-build cache.
- Keep `MIISHandler` and bundled extensions (`MIISFilesEnumeratorFMS`, `MIISLiquidFilters`) calling `MIISRuntimeContext.Current` and `MIISFile.AddFileDependency` / `AddFolderDependency` rather than `HttpContext.Current` directly so IIS and CLI output stay byte-for-byte identical.

## 5. Extension Contracts

All extensions compile into DLLs placed under `bin/` (or subdirectories) and are discovered via reflection in `Renderer.LoadAndRegisterCustomExtensionsInAssemblies()`:

- **Custom Tag / Block**: class in namespace `MIISHandler.Tags` subclassing `DotLiquid.Tag` or `DotLiquid.Block`. Access current `MIISFile` via `context[MDFieldsResolver.INTERNAL_REFERENCE_TO_CURRENT_FILE]`.
- **Custom Filter**: class in namespace `MIISHandler.Filters` implementing `IFilterFactory.GetFilterType()`, returning a static class whose public static methods become snake_case Liquid filters (under default Ruby naming).
- **Custom FM Source**: class in namespace `MIISHandler.FMSources` implementing `IFMSource` (`SourceName` must be non-empty without spaces; invoked via `!!<SourceName> [args...]`). Implement `IQueryStringDependent` if the source reads query-string parameters that should partition page cache keys.
  - Bundled `MIISFilesEnumeratorFMS` sources include `FilesFromFolder`, `PaginatorForFolder`, `TagsFromFolder`, `CategsFromFolder`, and `RelatedPosts`:
    - `!!RelatedPosts <folderName> [maxCount=3] [topFolderOnly=true] [includeDefFiles=false]`: selects up to `maxCount` published, listed posts sorted by `Date` desc — tag matches first, then category matches to fill remaining slots (case-insensitive, deduplicated) — excluding the current page by normalized `FilePath`. Returns an empty list without scanning or registering a `FolderDependency` when the current page has neither `tags` nor `categories` (or when `maxCount <= 0`). Registers a taxonomy-scoped `FolderDependency` and scopes IIS future-publish timeouts to matching posts only.
