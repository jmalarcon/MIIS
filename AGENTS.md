# MIIS Agent Guide

MIIS is a .NET Framework (`v4.5` targets, IIS / ASP.NET + headless CLI static mode) file-based CMS that renders Markdown (`.md`) and HTML (`.mdh`) files using Markdig and a customized DotLiquid fork.

## Submodules and Boundaries

- Initialize both Git submodules (`IISHelpers`, `MIISdotliquid`) in any fresh clone or worktree before building: `git submodule update --init`.
- **Frozen submodules**: `MIISdotliquid` and `IISHelpers` are read-only upstream dependencies. Implement all MIIS behavior and workarounds inside `src/`; leave both submodule folders unmodified.
- `IISHelpers` is a Visual Studio Shared Project (`.shproj` / `.projitems`) compiled directly into `MIISHandler`, not a standalone assembly reference.

## Build and Verification

Classic ASP.NET Web Application projects (`packages.config`, `Microsoft.WebApplication.targets`) require Visual Studio MSBuild, not `dotnet build`. `src/Directory.Build.targets` automatically points `v4.5` projects to the restored `.NET 4.5` reference assemblies.

```powershell
# 1. Restore NuGet packages (PackageReference + packages.config)
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe | Select-Object -First 1
& $msbuild src\MIIS.sln /t:Restore /p:RestorePackagesConfig=true /v:minimal

# 2. Build full solution
& $msbuild src\MIIS.sln /p:Configuration=Debug /v:minimal

# 3. Run automated parity, incremental-build, and config tests
dotnet test src\MIIS.Tests\MIIS.Tests.csproj --no-build
```

- **`src/Tests/` is a live IIS fixture site**, not a unit-test suite. It exercises templates, inheritance, `$includes`, `*fragments`, components, FPFs, `insertfile`, `posts/` pagination/ATOM, `_data/`, and extensions via `src/Tests/Web.config`, and is the parity fixture consumed by `src/MIIS.Tests/`.

## Unwritten Invariants

- **Extension discovery**: `Renderer` scans configured extension `bin` directories (`*.dll` recursively) at startup and registers only classes in exact namespaces (`MIISHandler.Tags`, `MIISHandler.Filters`, `MIISHandler.FMSources`).
- **Host abstraction**: Route host/IIS operations (config, `MapPath`, caching, URLs) through `MIISRuntimeContext.Current` (`IMIISRuntimeContext`), never `HttpContext.Current` directly, so IIS and CLI stay in parity.
- **Config precedence**: Front-Matter overrides `Web.config` `<appSettings>` key `MIIS:<name>`, which overrides unprefixed `<name>`, which falls back to the code default. Subfolder `Web.config` files override parent folders (e.g. `src/Tests/posts/Web.config`).
- **DotLiquid statics**: `Template.NamingConvention` (Ruby/snake_case by default; set `naming: csharp` in root `Web.config` to switch) and `Liquid.UseRubyDateFormat` (`dateformat: ruby`) are configured once process-wide.
- **Unpublished & fragment files**: Setting `Published: false` (or a future `Date`) in Front-Matter returns 404 in IIS and skips standalone HTML emission in CLI while still allowing pages/templates to consume the file as a `*fragment` or data source.
- **Keep `skills/miis-rendering/` synchronized**: Whenever MIIS rendering behavior, Liquid fields/filters/tags, CLI flags, static generation rules, or IIS rewrite patterns change, update `skills/miis-rendering/SKILL.md` and `skills/miis-rendering/references/` in the same task.

## Context Pointers

- [`docs/rendering-pipeline.md`](docs/rendering-pipeline.md) — Read when modifying rendering stages, Markdig/Liquid interplay, templates (`layout:` inheritance, `$includes`, `*fragments`), FPFs, components, `insertfile`, caching/dependencies, `IMIISRuntimeContext`, or custom extensions.
- [`docs/cli-static-mode.md`](docs/cli-static-mode.md) — Read when modifying `src/MIIS.Cli/`, static site discovery/asset copy, incremental `.miis-cache.json` manifest/invalidation, `StaticMIISRuntimeContext`, or `src/MIIS.Tests/` parity/incremental tests.
