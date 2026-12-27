using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using MIISHandler;
using MIISHandler.Filters;
using MIISHandler.FMSources;
using MIISHandler.Runtime;

namespace MIIS.Cli
{
    /// <summary>
    /// Orchestrates static site generation using the shared MIISHandler rendering pipeline.
    /// </summary>
    public sealed class StaticSiteBuilder
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public BuildResult Build(BuildOptions options, TextWriter log = null)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.SourceDir))
                throw new ArgumentException("SourceDir is required.", nameof(options));
            if (string.IsNullOrWhiteSpace(options.OutputDir))
                throw new ArgumentException("OutputDir is required.", nameof(options));

            string sourceRoot = Path.GetFullPath(options.SourceDir);
            string outputRoot = Path.GetFullPath(options.OutputDir);

            if (!Directory.Exists(sourceRoot))
                throw new DirectoryNotFoundException($"Source directory not found: {sourceRoot}");

            Directory.CreateDirectory(outputRoot);

            var sw = Stopwatch.StartNew();
            var result = new BuildResult();

            var extDirs = new List<string>(options.ExtensionDirectories);
            string cliBaseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(cliBaseDir) && Directory.Exists(cliBaseDir))
                extDirs.Add(cliBaseDir);

            var runtime = new StaticMIISRuntimeContext(
                sourceRoot,
                options.BaseUrl,
                options.BasePath,
                extDirs);

            using (MIISRuntimeContext.Use(runtime))
            {
                // Register bundled extensions directly so they are always available even without a site bin/ folder
                RegisterBundledExtensions();
                Renderer.EnsureInitialized();
                Renderer.ConfigureDotLiquid();

                string templatesBaseVPath = runtime.GetConfigValue(
                    FieldValuesHelper.WEB_CONFIG_PARAM_PREFIX + "TemplatesBasePath",
                    null,
                    runtime.GetConfigValue("TemplatesBasePath", null, "~/Templates/"));
                string templatesPhysicalRoot = runtime.MapPath(templatesBaseVPath);

                List<string> sourcePages = SiteDiscoverer.DiscoverSourcePages(sourceRoot, templatesPhysicalRoot);

                foreach (string pagePath in sourcePages)
                {
                    string relSource = SiteDiscoverer.GetSiteRelativePath(sourceRoot, pagePath).Replace('\\', '/');
                    try
                    {
                        runtime.SetCurrentPage(pagePath);
                        var md = new MarkdownFile(pagePath);

                        if (!md.IsPublished || md.IsComponent)
                        {
                            result.UnpublishedPages.Add(relSource);
                            if (options.Verbose)
                                log?.WriteLine($"[skip-unpublished] {relSource}");
                            continue;
                        }

                        string html = md.FinalHtml;
                        string outRel = SiteDiscoverer.GetOutputRelativePath(sourceRoot, pagePath);
                        string outFull = Path.Combine(outputRoot, outRel);
                        string outDir = Path.GetDirectoryName(outFull);
                        if (!string.IsNullOrEmpty(outDir))
                            Directory.CreateDirectory(outDir);

                        File.WriteAllText(outFull, html, Utf8NoBom);
                        result.RenderedPages.Add(relSource);
                        if (options.Verbose)
                            log?.WriteLine($"[render] {relSource} -> {outRel.Replace('\\', '/')}");
                    }
                    catch (Exception ex)
                    {
                        string err = $"Error rendering '{relSource}': {ex.Message}";
                        result.Errors.Add(err);
                        log?.WriteLine($"[error] {err}");
                    }
                }

                if (options.CopyAssets)
                {
                    CopyStaticAssets(sourceRoot, outputRoot, templatesPhysicalRoot, options, result, log);
                }
            }

            sw.Stop();
            result.Elapsed = sw.Elapsed;
            return result;
        }

        private static void RegisterBundledExtensions()
        {
            Renderer.RegisterExtensionsFromAssembly(typeof(FilesFromFolderParamSrc).Assembly);
            Renderer.RegisterExtensionsFromAssembly(typeof(UrlFilterFactory).Assembly);
            // YouTube tag assembly
            var ytAsm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "MIISYouTubeTag", StringComparison.OrdinalIgnoreCase));
            if (ytAsm != null)
                Renderer.RegisterExtensionsFromAssembly(ytAsm);
        }

        private static void CopyStaticAssets(
            string sourceRoot,
            string outputRoot,
            string templatesPhysicalRoot,
            BuildOptions options,
            BuildResult result,
            TextWriter log)
        {
            List<string> assets = SiteDiscoverer.DiscoverStaticAssets(sourceRoot, templatesPhysicalRoot);
            foreach (string assetPath in assets)
            {
                string rel = SiteDiscoverer.GetSiteRelativePath(sourceRoot, assetPath);
                string destPath = Path.Combine(outputRoot, rel);

                if (!options.Clean && File.Exists(destPath))
                {
                    var srcInfo = new FileInfo(assetPath);
                    var dstInfo = new FileInfo(destPath);
                    if (srcInfo.Length == dstInfo.Length && srcInfo.LastWriteTimeUtc == dstInfo.LastWriteTimeUtc)
                    {
                        result.AssetsSkipped++;
                        continue;
                    }
                }

                string destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);

                File.Copy(assetPath, destPath, true);
                File.SetLastWriteTimeUtc(destPath, File.GetLastWriteTimeUtc(assetPath));
                result.AssetsCopied++;
                if (options.Verbose)
                    log?.WriteLine($"[asset] {rel.Replace('\\', '/')}");
            }
        }
    }
}
