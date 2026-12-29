---
name: miis-rendering
description: Analyze, surgically edit, create, or verify MIIS websites (.md/.mdh, templates, Liquid, Web.config) for IIS publishing or static generation with miis-cli.
---

Workflow and invariants for analyzing, modifying, creating, and verifying MIIS websites so they render identically on IIS and in static builds via `miis-cli`.

## Workflow

### 1. Map the site before editing

- Read root `Web.config` and any subfolder `Web.config` in the target path to determine `TemplatesBasePath` (default `~/Templates/`), `TemplateName`, `Layout`, `naming` (`ruby` default vs `csharp`), `dateformat` (`csharp` default vs `ruby`), `EnableMDExtensions`, global fields, and `!!` sources.
- Inspect the active template (`<TemplatesBasePath>/<TemplateName>/<Layout>`), its `layout:` parent chain, `{{$includes}}`, and `{{*fragments}}`.
- For existing sites, locate all affected pages, shared partials/components, and `_data/` files.
- Confirm the target deployment mode (**static CLI** vs **dynamic IIS**) before editing direct links in `.md`/`.mdh` content.
- **Done when**: you can trace every active `Web.config` key, template dependency, deployment mode, and target file for the requested change.

### 2. Edit surgically or scaffold

- **Existing site**: modify only the minimal set of `.md`/`.mdh` files, template partials, `_data/` files, or `Web.config` keys needed. Preserve existing naming convention (`ruby` snake_case vs `csharp` PascalCase), `~/` virtual paths, and Front-Matter style.
- **New site**: create root `Web.config` (with `MIISHandler` mappings and `defaultDocument` for IIS parity — see [`references/cli-and-iis.md`](references/cli-and-iis.md)), a template under `Templates/<name>/<layout>.html` containing `{{content}}`, and `.md`/`.mdh` pages.
- **Done when**: every changed or created file obeys the invariants below and the referenced specs.

### 3. Verify by rendering to a temporary directory

- Locate `miis-cli.exe` (in `PATH` or built under `src/MIIS.Cli/bin/<Config>/net45/miis-cli.exe`).
- Build into a disposable temp folder so the site directory stays clean (incremental builds use `.miis-cache.json` automatically; pass `--clean` for a fresh full verification build):

```powershell
$out = Join-Path $env:TEMP ("miis-verify-" + [guid]::NewGuid().ToString("N").Substring(0,8))
miis-cli build --source "<siteDir>" --output $out --clean -v
```

- Pass `-e "<extDir>"` if custom extension DLLs live outside `<siteDir>\bin`. Pass `--base-url` / `--base-path` when testing production URLs or subfolder hosting.
- Inspect the emitted files in `$out`:
  1. Every expected published page (and any automatic `page/<N>.html`, `tag/<slug>.html`, `categ/<slug>.html` variants) exists with the right extension (`.html`, `.xml`, `.json`, `.txt`); `_`-prefixed directories (e.g. `_data/`), `Published: false`, future-dated, and `IsComponent: true` files are absent.
  2. No unresolved markers or errors remain (`Liquid error`, `File not found`, `Error loading`, `<!-- Include file`, raw `~/` or `%7E/`).
  3. Edited content, layout structure, and links/assets match the request.
- Remove `$out` after verification.
- **Done when**: `miis-cli build` exits `0`, every check above passes on the rendered output, and `$out` is deleted.

## Core Invariants

Every MIIS edit depends on these engine rules:

- **Front-Matter (`SimpleYAMLParser`)**: single-line `key: value` pairs between `---` lines only (no `...`, no multi-line lists, no folded `>`/`|`, no nested objects). Write arrays inline as `[a, b, c]`. Put `#` comments on their own line (inline `#` becomes part of the value). Dates parse only as `yyyy-MM-dd`, `yyyy-MM-dd HH:mm`, or `yyyy-MM-dd HH:mm:ss`. Duplicate keys keep the first value. `.yml` data files need no `---`.
- **Config precedence**: Front-Matter overrides `Web.config` `<appSettings>` `MIIS:<name>`, which overrides `<name>`, which falls back to engine defaults. Subfolder `Web.config` overrides parent folders. `TemplatesBasePath`, `naming`, and `dateformat` are read from `Web.config` only.
- **Liquid before Markdig**: DotLiquid evaluates raw content *before* Markdig converts `.md` to HTML (`.mdh` skips Markdig). Code blocks in `.md` must be fenced (```` ``` ````) — indented code blocks are disabled so injected HTML stays intact.
- **Virtual paths**: write site-root paths with `~/` (e.g. `~/CSS/site.css`, `~/posts/`) so both IIS virtual directories and `miis-cli --base-path` rewrite them consistently.
- **Direct page links**: confirm deployment mode before writing direct `.md`/`.mdh` links — include the final output extension (`.html`, or `.xml`/`.txt`/`.json` for non-HTML `MIME`, e.g. `about.html`, `posts/atom.xml`) for static CLI deployments, and omit the extension (`about`, `posts/feed`) for dynamic IIS deployments with extensionless URL Rewrite.
- **Dual IIS + static compatibility**: use unified flat-file URL helpers (`paginator.previous_page_url`, `paginator.next_page_url`, `paginator.page_urls`, `tag_url`, `categ_url`) paired with the 3-rule IIS `<rewrite>` block in `Web.config` so pagination, tags, and categories use identical URLs on IIS and static hosts. Prefer `!!RelatedPosts` over manually filtering `!!FilesFromFolder` in Liquid so related-post blocks use taxonomy-scoped incremental caching. Avoid cookies, auth fields, or ad-hoc query strings for core navigation. Keep non-standalone data/partials in `_`-prefixed folders (e.g. `_data/`) or mark them `Published: false` / `IsComponent: true`; set `Listed: false` on standalone pages (such as feeds or pagination pages) that should not appear in folder listings.

## Reference Pointers

- [`references/templating-and-fields.md`](references/templating-and-fields.md) — Read when working with templates (`TemplateName`/`Layout`, `layout:` inheritance, `$includes`, `*fragments`), well-known fields, FPFs, `IsComponent`, `insertfile`, `!!` Front-Matter sources (including `!!RelatedPosts`), `paginator.*_url`, or Liquid filters/tags (`tag_url`, `categ_url`).
- [`references/cli-and-iis.md`](references/cli-and-iis.md) — Read when running `miis-cli` options, configuring incremental `.miis-cache.json` (v3) builds, automatic flat-file pagination/tags/categories, static extension mapping, IIS `Web.config` `<rewrite>` parity, or `MIIS.Tests` verification.
