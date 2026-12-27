# MIIS Agent Guide

MIIS is a .NET Framework (`v4.5` targets, IIS / ASP.NET) file-based CMS that renders Markdown (`.md`) and HTML (`.mdh`) files on the fly using Markdig and a customized DotLiquid fork.

## Submodules and Boundaries

- Initialize both Git submodules (`IISHelpers`, `MIISdotliquid`) in any fresh clone or worktree before building: `git submodule update --init`.
- **Frozen submodules**: `MIISdotliquid` and `IISHelpers` are read-only upstream dependencies. Implement all MIIS behavior and workarounds inside `src/`; leave both submodule folders unmodified.
- `IISHelpers` is a Visual Studio Shared Project (`.shproj` / `.projitems`) compiled directly into `MIISHandler`, not a standalone assembly reference.

## Build and Verification

Classic ASP.NET Web Application projects (`packages.config`, `Microsoft.WebApplication.targets`) require Visual Studio MSBuild, not `dotnet build`.

```powershell
# 1. Restore NuGet packages (PackageReference + packages.config)
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe | Select-Object -First 1
& $msbuild src\MIIS.sln /t:Restore /p:RestorePackagesConfig=true /v:minimal

# 2. Build full solution using restored .NET 4.5 reference assemblies
$tfRoot = (Resolve-Path "src\packages\Microsoft.NETFramework.ReferenceAssemblies.net45.1.0.0\build").Path + "\"
& $msbuild src\MIIS.sln /p:Configuration=Debug "/p:TargetFrameworkRootPath=$tfRoot" /v:minimal
```

- **`src/Tests/` is a live IIS fixture site**, not a unit-test suite. It exercises templates, inheritance, `$includes`, `*fragments`, components, FPFs, `insertfile`, `posts/` pagination/ATOM, `_data/`, and bundled/sample extensions via `src/Tests/Web.config`.

## Unwritten Invariants

- **Extension discovery**: `Renderer` scans `bin/**/*.dll` at startup and registers only classes in exact namespaces:
  - `MIISHandler.Tags` — subclasses of `DotLiquid.Tag` or `DotLiquid.Block` (registered by lowercase class name).
  - `MIISHandler.Filters` — implementations of `IFilterFactory`.
  - `MIISHandler.FMSources` — implementations of `IFMSource` (implement `IQueryStringDependent` when output varies by query-string keys).
- **Config precedence**: Front-Matter overrides `Web.config` `<appSettings>` key `MIIS:<name>`, which overrides unprefixed `<name>`, which falls back to the code default. Subfolder `Web.config` files override parent folders (e.g. `src/Tests/posts/Web.config`).
- **DotLiquid statics**: `Template.NamingConvention` (Ruby/snake_case by default; set `naming: csharp` in root `Web.config` to switch) and `Liquid.UseRubyDateFormat` (`dateformat: ruby`) are configured once process-wide.
- **Unpublished & fragment files**: Setting `Published: false` (or a future `Date`) in Front-Matter causes IIS to return 404 on direct requests while still allowing templates/pages to consume the file as a `*fragment` or data source.

## Context Pointers

- [`docs/rendering-pipeline.md`](docs/rendering-pipeline.md) — Read when modifying rendering stages, Markdig/Liquid interplay, templates (`layout:` inheritance, `$includes`, `*fragments`), File Processing Fields, components, `insertfile`, caching/dependencies, `HttpContext` coupling, or custom extensions.
