# MIIS Templating, Fields, and Liquid Reference

## 1. Rendering Order

`Renderer.RenderMarkdownFile` executes in strict order:
1. Extract YAML Front-Matter.
2. Resolve template → apply `layout:` inheritance → inline `{{$includes}}` → rewrite `{{basefolder}}` (`~/`) and `{{templatebasefolder}}`.
3. Inject `{{*fragments}}` into the template (rendered in the parent page's Liquid context, then Markdig if parent is `.md`).
4. Run DotLiquid on the template; `{{content}}` runs DotLiquid on raw page content first, then Markdig on `.md` (`.mdh` skips Markdig).
5. Rewrite `~/` (and `%7E/`) to the site root and strip internal `<?MDRAW ... ENDMDRAW?>` HTML-protection sentinels.

## 2. Templates, Inheritance, Includes, and Fragments

- **Selection**:
  - `TemplateName` empty or `none` (or empty `Layout`) → minimal built-in HTML5 wrapper.
  - `TemplateName: raw` → `{{content}}` only (use for XML/Atom feeds, JSON, `robots.txt`, or self-contained `.mdh` pages).
  - Otherwise → `<TemplatesBasePath>/<TemplateName>/<Layout>` (`TemplatesBasePath` defaults to `~/Templates/`).
- **Mandatory placeholder**: every non-include layout must contain `{{content}}` (case-insensitive).
- **Template inheritance**: add Front-Matter `layout: parent.html` at the top of a child layout (path relative to the child's directory). The child's body replaces `{{content}}` in the parent.
- **`$includes`**: `{{$includes/header.html}}` inside a layout inlines raw file contents relative to that layout's directory before Liquid runs. Guarded against circular references; missing files emit `<!-- Include file '...' not found -->`.
- **`*fragments`**: `{{*-toc}}` inside a layout looks in the *current page's directory* for `<fileNameNoExt>-toc.<sameExt>` (falling back to the other `.md`/`.mdh` extension). Missing fragments resolve to empty string. Mark fragment files `Published: false` so they return 404 in IIS and do not emit standalone pages in `miis-cli`.

## 3. Well-Known & Special Front-Matter Fields

Case-insensitive in Front-Matter and Liquid (`{{title}}` == `{{Title}}`).

- **Content & file**: `content`, `title` (default: filename without ext), `excerpt` / `description` / `summary` (checked in that precedence order), `filename`, `filenamenoext`, `fileext`, `dir`, `date` (default: `DateCreated`), `datecreated`, `datemodified`, `templatename`, `layout`, `now`, `today`, `time`. In static mode (`IsStaticMode == true`), `url`, `filename`, and `fileext` emit the page's MIME-mapped output extension (`.html`, `.xml`, `.xsl`, `.svg`, `.json`, `.txt`, `.css`, `.js`, `.csv`, `.yml`) via `VirtualPathHelper.ReplaceMiisExtension` without duplicating existing compatible extensions (e.g. `sitemap.xml.mdh` → `sitemap.xml`, `sitemap.xsl.mdh` → `sitemap.xsl`).
- **Request-bound**: `domain`, `baseurl`, `url`, `urlnoext`, `isauthenticated`, `authtype`, `username`, `clientip`.
- **Control fields**:
  - `Published`: falsy (`0`, `false`, `no`) or future `Date` → 404 in IIS, omitted in `miis-cli`.
  - `Listed`: Front-Matter only (default `true`; never inherited from `Web.config`); `false` excludes the page from `FilesFromFolder`, `PaginatorForFolder`, `TagsFromFolder`, `CategsFromFolder`, and `RelatedPosts` while still serving it in IIS and emitting its standalone output in `miis-cli`.
  - `IsComponent`: Front-Matter only (`true`/`1`/`yes`); tells FPFs to render the file with its `Layout` (`FinalHtml`). Omitted as a standalone page in `miis-cli`.
  - `MIME`: Front-Matter only (default `text/html`); controls IIS `Content-Type` and `miis-cli` output extension.
  - `HttpStatusCode`: Front-Matter only (default `200`, IIS only).
  - `StaticPagination`, `StaticTags`, `StaticCategs`: opt-out (`false`) or force-enable (`StaticTags`/`StaticCategs: true`) flat-file static variants.
  - `StaticPageRoute`, `StaticTagRoute`, `StaticCategRoute`, `StaticTagPageRoute`, `StaticCategPageRoute`: override default `page/{page}.html`, `tag/{slug}.html`, `categ/{slug}.html`, `tag/{slug}/page/{page}.html`, `categ/{slug}/page/{page}.html` (Front-Matter or `Web.config` `MIIS:*`).
  - `Caching` (`0`/`false` default), `CachingTimeOut` (seconds), `UseEmoji` (`1` default), `EnableMDExtensions` (Markdig `+`-delimited extras, e.g. `hardlinebreak+bootstrap+smartypants`; `UseAdvancedExtensions()` is already on).

## 4. Reusing Content Across Files

Pick the mechanism that fits the context:

| Mechanism | Syntax | Context used | Notes |
|---|---|---|---|
| **FPF** (File Processing Field) | Field value ending in `.md`/`.mdh` → `{{myField}}` | Target's own context | Max depth 1. Uses target's `Layout` if `IsComponent: true`, else raw HTML. Cached. |
| **`insertfile`** | `{% insertfile path [this\|own\|none\|<ctxFile>] %}` | Configurable (`this` default) | Allows `.md`, `.mdh`, `.html`, `.htm`, `.txt`. Path has no spaces and supports `{{fields}}` (do not put a `.md`/`.mdh` field inside the path—FPF expands it first). `<ctxFile>` allows `.md`, `.mdh`, `.yml`, `.txt`. |
| **`!!DataFromFile`** | `author: !!DataFromFile ~/_data/a.yml` | Exposes `MIISFile` drop | Access properties via `{{author.name}}` (snake_case under Ruby naming). |

## 5. Built-In FM Sources (`!!`), Filters, and Tags

Invoke FM sources in Front-Matter or `Web.config` as `key: !!SourceName arg1 arg2`:

- `!!FilesFromFolder <folder> [topOnly=true] [includeDefFiles=false]` — published `.md`/`.mdh` as `List<MIISFile>` sorted by `Date` desc; skips `Listed: false` files, `_`-prefixed files, and `index`/`default` unless `includeDefFiles` is truthy. Filters by `tag`/`categ` query-string values case-insensitively by exact value **or** `SlugHelper.Slugify(...)` (in both IIS and static tag/category variants).
- `!!PaginatorForFolder <folder> [topOnly] [includeDefFiles]` — returns `Paginator` (`files`/`posts`, `per_page`, `total_files`/`total_posts`, `total_pages`, `page`, `previous_page`, `next_page`, `previous_page_url`, `next_page_url`, `page_urls`, `page_url_format`). Page size comes from `paginate` field (default `10`). Throws 404 if `page` is out of range. When `?tag=` or `?categ=` is active, page 1 URLs resolve to `tag/{slug}.html` / `categ/{slug}.html` and pages `2..N` to `tag/{slug}/page/{page}.html` / `categ/{slug}/page/{page}.html` (honoring `StaticTagRoute`/`StaticTagPageRoute` and `StaticCategRoute`/`StaticCategPageRoute`).
- `!!TagsFromFolder <folder> [topOnly] [includeDefFiles]` — list of `{name, count}` (excludes `Listed: false` and `_`-prefixed files).
- `!!CategsFromFolder <folder> [topOnly] [includeDefFiles]` — list of `{name, count}` (excludes `Listed: false` and `_`-prefixed files).
- `!!RelatedPosts <folder> [maxCount=3] [topOnly=true] [includeDefFiles=false]` — returns up to `maxCount` published, listed `.md`/`.mdh` files as `List<MIISFile>` sorted by `Date` desc: tag matches first, then category matches to fill remaining slots (case-insensitive, deduplicated; excludes the current page by normalized `FilePath`). Returns an empty list without scanning or adding a `FolderDependency` when the current page has neither `tags` nor `categories` (or when `maxCount <= 0`). Registers a taxonomy-scoped `FolderDependency` for granular incremental builds in `miis-cli` and matching-only future-publish timeouts in IIS (prefer this over manually filtering `!!FilesFromFolder` in Liquid).
- `!!DataFromFile <filePath>` — loads a single `.md`/`.mdh`/`.yml` file as a `MIISFile` drop.

`MIISFile` properties (use snake_case under default Ruby naming, e.g. `file_name_no_ext`, `url_no_ext`, or PascalCase if `naming: csharp`): `title`, `excerpt`/`description`/`summary`, `html`, `date`, `url`/`id`, `url_no_ext`, `dir`, `file_name`, `file_name_no_ext`, `published`, `listed`, `categories`/`category`, `tags`, `template_name`, `layout`, plus any Front-Matter key via indexer. In static mode (`IsStaticMode == true`), `url` and `file_name` emit the MIME-mapped output extension (with de-duplication for already-extended stems like `sitemap.xml.mdh` → `sitemap.xml`) while `file_path` stays the physical disk path.

**Bundled Liquid filters** (plus standard DotLiquid filters; Ruby naming shown):
- `where: "prop", value` — case-insensitive match on strings, supports array properties and array values.
- `with_name: valueOrArray` — shortcut for `where` on `file_name_no_ext`.
- `concat: otherArray[, uniqBool]` — concatenates two enumerables.
- `reverse` — reverses an enumerable.
- `if_null: fallback` — returns fallback when input is `null`.
- `relative_url` / `absolute_url` — resolves relative or `~/` paths against the owning page's directory (`CurrentPageDirectoryUrl`, including on static pagination/tag/category variants) / `baseurl`.
- `tag_url` / `categ_url` — builds unified IIS + static flat-file taxonomy URLs (`{{ tag | tag_url }}` → `<currentDir>tag/<slug>.html`, `{{ categ | categ_url }}` → `<currentDir>categ/<slug>.html`; optional base folder arg, e.g. `{{ tag.name | tag_url: "/posts/" }}`; anchored to `CurrentPageDirectoryUrl`).

**Bundled tags**:
- `{% insertfile <path> [context] %}`
- `{% youtube <videoId> %}` — responsive `youtube-nocookie.com` iframe.

**Date formatting**: `.NET` format strings by default (`{{ date | date: "yyyy-MM-dd" }}`); `strftime` only if root `Web.config` sets `dateformat: ruby`.
