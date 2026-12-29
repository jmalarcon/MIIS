# MIIS: A Markdown File-based CMS for IIS and Azure

![MIIS Logo](MIIS_Logo.png)

A Markdown and HTML file-based CMS system for IIS by [@jm_alarcon](https://twitter.com/jm_alarcon).

> **IMPORTANT**: This repository uses two Git Submodules [IISHelpers](https://github.com/jmalarcon/IISHelpers) and [MIISdotliquid](https://github.com/jmalarcon/MIISdotliquid) that are needed as dependencies. They are Git submodules so, when cloning the repo for the first time, you should use: `git clone --recursive https://github.com/jmalarcon/MIIS.git` so that the source code for these dependencies is cloned into the correspondent subfolders at the root level. You can later use `git submodule update --recursive --remote` to keep them updated with the latest changes.

MIIS is a perfect blend between a traditional CMS (such as Wordpress) and a Static Site Generator (such as Jekyll). Get the best of both worlds:

- No backend database or special setup needed
- No need to recompile and deploy after any change
- Lightning-fast, without unneeded bloat
- Support for Liquid tags, templates with inheritance and many more features similar to Jekyll

**Set up your Markdown-based documentation system or web site in less than 30 seconds!**


## System Requirements

- **.NET Framework 4.5** or later (usually already installed on the server)
- **Internet Information Server** on Windows Server, or an **Azure Web App** with ASP.NET 4.5+ enabled.
- **[IIS URL Rewrite extension](https://www.iis.net/downloads/microsoft/url-rewrite)** (you can install it directly with the [Web Platform Installer](https://www.microsoft.com/web/downloads/platform.aspx) too)

## Features

- Create **full-fledged web sites** and documentation sites based on Markdown and HTML files
- Easy support for **custom templating and navigation** for the served files. You can **create a CMS** (Content Management System) directly from Markdown files in no time!
- Generate site pages on the fly from Markdown files or HTML (`.mdh` files), with navigation and all the common elements in the site
- **Super-flexible and easy template creation**, with "includes" support, Liquid tags, parameters, file enumeration, inheritance...
- Custom properties that can be used in any file
- **Powerful "Fragments" and "Component" features** that allows to assemble contents dynamically from several files.
- Use query string or form parameters, cookies and server variables as part of your content (and to make decisions with DotLiquid).
- Process files in folders from Markdown or HTML: to create a blog, create multilingual sites, manage authors...
- Markdown file caching and template caching for **maximum performance**
- **Customize per folder**: define different look&feel, layout, navigation, fields/properties for specific files or folders [using different `web.config` files](https://blog.elmah.io/web-config-location-element-demystified/).
- Several documentation site templates included out of the box
- **Great support for Markdown** and [Markdown extras](Markdown-Features) for the content
- **CLI Static Site Generator (`miis-cli`)**: pre-render any MIIS site to static HTML files with incremental dependency tracking so only affected pages rebuild

## CLI Static Site Mode

In addition to dynamic on-the-fly rendering on IIS, MIIS includes a CLI static site generator (`src/MIIS.Cli`) that shares the same rendering engine and extensions to produce identical static `.html` output:

```powershell
miis-cli build --source <siteDir> --output <outDir> [--base-url https://example.com] [--base-path /] [--extensions <dir>] [--clean] [--no-assets] [--verbose]
```

Subsequent runs use `<outDir>/.miis-cache.json` to rebuild only pages whose source, templates/`$includes`, `*fragments`, components/FPFs, folder listings, or `Web.config` settings changed, and automatically delete outputs for removed or unpublished pages.

### Automatic Pagination, Tags, and Categories

Pages using `!!PaginatorForFolder`, `!!TagsFromFolder`, or `!!CategsFromFolder` automatically generate clean flat-file pages with granular incremental caching (editing a post only rebuilds matching tag/category pages):

- **Pagination**: `<dir>/page/1.html` .. `<dir>/page/<N>.html` (customize via `StaticPageRoute`; opt out with `StaticPagination: false`)
- **Tags**: `<dir>/tag/<slug>.html` (customize via `StaticTagRoute`; opt out with `StaticTags: false`)
- **Categories**: `<dir>/categ/<slug>.html` (customize via `StaticCategRoute`; opt out with `StaticCategs: false`)
- **Related posts (`!!RelatedPosts`)**: `!!RelatedPosts <folder> [maxCount=3] [topFolderOnly=true] [includeDefFiles=false]` returns up to `maxCount` published posts (matching tags first, then categories to fill, sorted by date descending, excluding the current page by normalized `FilePath`, or empty when the page has no tags or categories) with taxonomy-scoped incremental caching so unrelated post edits skip unchanged pages.
- **Unlisted pages**: add `Listed: false` in Front-Matter for standalone pages (such as feeds or pagination pages) that should emit static output without appearing in folder listings, pagination, tags, or categories.
- **Direct page links**: include the final output extension in `.md`/`.mdh` links for static deployments (e.g. `about.html`, `posts/atom.xml`), or omit the extension for dynamic IIS deployments using extensionless URL Rewrite (e.g. `about`, `posts/feed`).

Use `{{ paginator.next_page_url }}`, `{{ paginator.previous_page_url }}`, `{{ tag | tag_url }}`, and `{{ categ | categ_url }}` in templates so the exact same URLs work on static hosts and on IIS (with the following `Web.config` URL Rewrite rules in the folder):

```xml
<rewrite>
  <rules>
    <rule name="Pagination" stopProcessing="true">
      <match url="^page/(\d+)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?page={R:1}" />
    </rule>
    <rule name="Tag filter" stopProcessing="true">
      <match url="^tag/([^/]+?)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?tag={R:1}" />
    </rule>
    <rule name="Category filter" stopProcessing="true">
      <match url="^categ/([^/]+?)(\.html)?$" />
      <action type="Rewrite" url="/posts/index.md?categ={R:1}" />
    </rule>
  </rules>
</rewrite>
```

## Documentation

In the following **video** you can see **how to install IIS** (Internet Information Server) and **the URL Rewrite extension**, and put your first MIIS site to work in a freshly installed Windows Server machine. It includes instructions on how to **install the samples in the source code** that explain all the features of MIIS. Make sure you check all the samples before creating a real site, so that you can take advantage of all the advanced features.

[![Explainer video - Click to play](miis-winserver-install-explainer-poster.png)](https://share.getcloudapp.com/Z4u7glOR)

>⚠ You can check a **basic documentation** (and old one, without all the advanced features, but interesting anyway, **[here](https://miis.azurewebsites.net/)**)

## Showcase

These are some sites that run with MIIS:

- [MIIS Documentation Site](https://miis.azurewebsites.net/). Azure App.
- [campusMVP](https://www.campusmvp.es/): On-line training company. More than 300K unique users monthly. Windows Server.
- [jmalarcon.es](https://jmalarcon.es/): My personal (non-technical) blog. Azure App.
- [SELF LMS](https://www.plataformaself.com/): Site and blog for a Learning Management System software. Windows Server.
- [Krasis.com](https://www.krasis.com/): Basic corporate website. Windows Server.
- [Alquiler Sanxenxo](https://www.alquilersanxenxo.com/): Seaside flat rental site. Azure App.
- [Krasis Intranet](https://krasisintranet.azurewebsites.net/): private, OAuth 2.0 protected Intranet site. Azure App.

**If you use MIIS** to create a website, the documentation for your project, a document-based site, etc... please **[tweet it to me](https://twitter.com/jm_alarcon)** with the URL 😊 Thanks!
