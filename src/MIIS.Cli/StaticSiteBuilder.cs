using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
    /// Orchestrates full and incremental static site generation using the shared <c>MIISHandler</c> rendering pipeline
    /// and a persistent dependency manifest (<c>.miis-cache.json</c>).
    /// </summary>
    public sealed class StaticSiteBuilder
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>
        /// Executes a static site build (incremental by default, or full when <see cref="BuildOptions.Clean"/> is set
        /// or global inputs changed), writes generated outputs, cleans up stale outputs, copies static assets,
        /// and persists the updated build manifest on success.
        /// </summary>
        /// <param name="options">Build configuration (source, output, base URL/path, cache, verbosity).</param>
        /// <param name="log">Optional writer for verbose progress and error messages.</param>
        /// <returns>A <see cref="BuildResult"/> summarizing rendered, skipped, unpublished, deleted, and asset counts.</returns>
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
            DateTime buildNowLocal = DateTime.Now;
            DateTime buildNowUtc = buildNowLocal.ToUniversalTime();
            var result = new BuildResult();
            var hasher = new FileHasher();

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
                RegisterBundledExtensions();
                Renderer.EnsureInitialized();
                Renderer.ConfigureDotLiquid();

                string templatesBaseVPath = runtime.GetConfigValue(
                    FieldValuesHelper.WEB_CONFIG_PARAM_PREFIX + "TemplatesBasePath",
                    null,
                    runtime.GetConfigValue("TemplatesBasePath", null, "~/Templates/"));
                string templatesPhysicalRoot = runtime.MapPath(templatesBaseVPath);

                string globalFingerprint = ComputeGlobalFingerprint(runtime, hasher);
                string cachePath = options.ResolvedCacheFilePath;

                BuildManifest prevManifest = options.Clean ? null : BuildManifest.Load(cachePath);
                bool forceFullRebuild = prevManifest == null
                    || !string.Equals(prevManifest.GlobalFingerprint, globalFingerprint, StringComparison.Ordinal);

                var prevEntries = new Dictionary<string, PageManifestEntry>(StringComparer.OrdinalIgnoreCase);
                if (prevManifest != null)
                {
                    foreach (PageManifestEntry entry in prevManifest.Pages)
                    {
                        if (!string.IsNullOrEmpty(entry.SourceRelativePath))
                            prevEntries[entry.SourceRelativePath] = entry;
                    }
                }

                List<string> sourcePages = SiteDiscoverer.DiscoverSourcePages(sourceRoot, templatesPhysicalRoot);
                var currentSourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var newManifest = new BuildManifest
                {
                    GlobalFingerprint = globalFingerprint
                };

                foreach (string pagePath in sourcePages)
                {
                    string relSource = SiteDiscoverer.GetSiteRelativePath(sourceRoot, pagePath).Replace('\\', '/');
                    currentSourceSet.Add(relSource);

                    prevEntries.TryGetValue(relSource, out PageManifestEntry prevEntry);

                    if (!forceFullRebuild && prevEntry != null && IsPageUpToDate(prevEntry, pagePath, outputRoot, hasher, buildNowLocal, buildNowUtc, out string reason))
                    {
                        newManifest.Pages.Add(prevEntry);
                        if (prevEntry.IsPublished && !prevEntry.IsComponent)
                            result.SkippedPages.Add(relSource);
                        else
                            result.UnpublishedPages.Add(relSource);

                        if (options.Verbose)
                            log?.WriteLine($"[skip] {relSource}");
                        continue;
                    }
                    else if (options.Verbose && prevEntry != null && !forceFullRebuild)
                    {
                        IsPageUpToDate(prevEntry, pagePath, outputRoot, hasher, buildNowLocal, buildNowUtc, out string rebuildReason);
                        log?.WriteLine($"[invalidate] {relSource} ({rebuildReason})");
                    }

                    try
                    {
                        runtime.SetCurrentPage(pagePath);
                        var md = new MarkdownFile(pagePath);

                        bool published = md.IsPublished;
                        bool isComponent = md.IsComponent;
                        string sourceHash = hasher.HashFile(pagePath);

                        if (!published || isComponent)
                        {
                            // Remove any previously emitted output if this page became unpublished or a component.
                            if (prevEntry != null && !string.IsNullOrEmpty(prevEntry.OutputRelativePath))
                                DeleteOutputFile(outputRoot, prevEntry.OutputRelativePath, result, options.Verbose, log);

                            result.UnpublishedPages.Add(relSource);
                            newManifest.Pages.Add(BuildPageManifestEntry(
                                relSource, sourceHash, null, null, published, isComponent,
                                md, sourceRoot, pagePath, hasher, buildNowLocal));

                            if (options.Verbose)
                                log?.WriteLine($"[skip-unpublished] {relSource}");
                            continue;
                        }

                        string html = md.FinalHtml;
                        string outRel = SiteDiscoverer.GetOutputRelativePath(sourceRoot, pagePath, md.MimeType).Replace('\\', '/');
                        string outFull = Path.Combine(outputRoot, outRel.Replace('/', Path.DirectorySeparatorChar));
                        string outDir = Path.GetDirectoryName(outFull);
                        if (!string.IsNullOrEmpty(outDir))
                            Directory.CreateDirectory(outDir);

                        File.WriteAllText(outFull, html, Utf8NoBom);
                        string outputHash = FileHasher.HashString(html);

                        // Delete the previous output file if the page's MIME type (and thus extension) changed.
                        if (prevEntry != null
                            && !string.IsNullOrEmpty(prevEntry.OutputRelativePath)
                            && !string.Equals(prevEntry.OutputRelativePath, outRel, StringComparison.OrdinalIgnoreCase))
                        {
                            DeleteOutputFile(outputRoot, prevEntry.OutputRelativePath, result, options.Verbose, log);
                        }

                        result.RenderedPages.Add(relSource);
                        newManifest.Pages.Add(BuildPageManifestEntry(
                            relSource, sourceHash, outRel, outputHash, published, isComponent,
                            md, sourceRoot, pagePath, hasher, buildNowLocal));

                        if (options.Verbose)
                            log?.WriteLine($"[render] {relSource} -> {outRel}");
                    }
                    catch (Exception ex)
                    {
                        string err = $"Error rendering '{relSource}': {ex.Message}";
                        result.Errors.Add(err);
                        log?.WriteLine($"[error] {err}");
                    }
                }

                // Clean up outputs whose source pages were deleted since the previous build.
                foreach (var kvp in prevEntries)
                {
                    if (!currentSourceSet.Contains(kvp.Key) && !string.IsNullOrEmpty(kvp.Value.OutputRelativePath))
                    {
                        DeleteOutputFile(outputRoot, kvp.Value.OutputRelativePath, result, options.Verbose, log);
                    }
                }

                if (options.CopyAssets)
                {
                    CopyStaticAssets(sourceRoot, outputRoot, templatesPhysicalRoot, options, result, log);
                }

                // Only persist the manifest when all pages succeeded so failed pages are retried on the next run.
                if (result.Success)
                {
                    newManifest.Save(cachePath);
                }
            }

            sw.Stop();
            result.Elapsed = sw.Elapsed;
            return result;
        }

        /// <summary>
        /// Evaluates all invalidation criteria for a cached page entry: explicit <c>DisableCache()</c>,
        /// source hash, scheduled publish date, output integrity, file dependencies, probed missing paths,
        /// and watched folder fingerprints.
        /// </summary>
        private static bool IsPageUpToDate(
            PageManifestEntry entry,
            string pagePath,
            string outputRoot,
            FileHasher hasher,
            DateTime buildNowLocal,
            DateTime buildNowUtc,
            out string reason)
        {
            if (entry.DisableCache)
            {
                reason = "cache-disabled";
                return false;
            }

            string currentSourceHash = hasher.HashFile(pagePath);
            if (!string.Equals(currentSourceHash, entry.SourceHash, StringComparison.Ordinal))
            {
                reason = "source-modified";
                return false;
            }

            if (!string.IsNullOrEmpty(entry.ScheduledPublishUtc)
                && DateTime.TryParse(entry.ScheduledPublishUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime scheduledUtc)
                && scheduledUtc <= buildNowUtc)
            {
                reason = "scheduled-publish-reached";
                return false;
            }

            if (entry.IsPublished && !entry.IsComponent)
            {
                if (string.IsNullOrEmpty(entry.OutputRelativePath))
                {
                    reason = "missing-output-path";
                    return false;
                }

                string outFull = Path.Combine(outputRoot, entry.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(outFull))
                {
                    reason = "output-missing";
                    return false;
                }

                if (!string.IsNullOrEmpty(entry.OutputHash))
                {
                    string currentOutHash = hasher.HashFile(outFull);
                    if (!string.Equals(currentOutHash, entry.OutputHash, StringComparison.Ordinal))
                    {
                        reason = "output-modified";
                        return false;
                    }
                }
            }

            if (entry.FileDependencies != null)
            {
                foreach (FileHashEntry dep in entry.FileDependencies)
                {
                    if (string.IsNullOrEmpty(dep.Path))
                        continue;

                    if (!File.Exists(dep.Path))
                    {
                        reason = "dep-deleted:" + Path.GetFileName(dep.Path);
                        return false;
                    }

                    string currentHash = hasher.HashFile(dep.Path);
                    if (!string.Equals(currentHash, dep.Sha256, StringComparison.Ordinal))
                    {
                        reason = "dep-modified:" + Path.GetFileName(dep.Path);
                        return false;
                    }
                }
            }

            // Re-render if any previously absent optional file (*fragment or subfolder Web.config) now exists.
            if (entry.ProbedFileDependencies != null)
            {
                foreach (string probed in entry.ProbedFileDependencies)
                {
                    if (!string.IsNullOrEmpty(probed) && File.Exists(probed))
                    {
                        reason = "probed-created:" + Path.GetFileName(probed);
                        return false;
                    }
                }
            }

            if (entry.FolderDependencies != null)
            {
                foreach (FolderDependencyEntry fdep in entry.FolderDependencies)
                {
                    if (string.IsNullOrEmpty(fdep.FolderPath) || !Directory.Exists(fdep.FolderPath))
                    {
                        reason = "folder-deleted:" + fdep.FolderPath;
                        return false;
                    }

                    if (!string.IsNullOrEmpty(fdep.NextFuturePublishUtc)
                        && DateTime.TryParse(fdep.NextFuturePublishUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime nextPubUtc)
                        && nextPubUtc <= buildNowUtc)
                    {
                        reason = "folder-scheduled-publish:" + Path.GetFileName(fdep.FolderPath);
                        return false;
                    }

                    var depKey = new FolderDependency(fdep.FolderPath, fdep.TopOnly, fdep.IncludeDefaultFiles);
                    FolderFingerprintResult currentFp = hasher.ComputeFolderFingerprint(depKey, buildNowLocal);
                    if (!string.Equals(currentFp.Fingerprint, fdep.Fingerprint, StringComparison.Ordinal))
                    {
                        reason = "folder-changed:" + Path.GetFileName(fdep.FolderPath);
                        return false;
                    }
                }
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// Builds the <see cref="PageManifestEntry"/> snapshot from all file, probed-file, folder,
        /// and ancestor <c>Web.config</c> dependencies recorded while rendering <paramref name="md"/>.
        /// </summary>
        private static PageManifestEntry BuildPageManifestEntry(
            string relSource,
            string sourceHash,
            string outRel,
            string outputHash,
            bool isPublished,
            bool isComponent,
            MarkdownFile md,
            string sourceRoot,
            string pagePath,
            FileHasher hasher,
            DateTime buildNowLocal)
        {
            var entry = new PageManifestEntry
            {
                SourceRelativePath = relSource,
                SourceHash = sourceHash,
                OutputRelativePath = outRel,
                OutputHash = outputHash,
                IsPublished = isPublished,
                IsComponent = isComponent,
                DisableCache = md.IsCacheDisabled
            };

            if (!isPublished && md.Date > buildNowLocal)
                entry.ScheduledPublishUtc = md.Date.ToUniversalTime().ToString("O");

            var fileDepPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var probedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string dep in md.FileDependencies)
            {
                if (string.IsNullOrWhiteSpace(dep)) continue;
                string full = Path.GetFullPath(dep);
                // The page's own source hash is tracked separately in SourceHash.
                if (string.Equals(full, Path.GetFullPath(pagePath), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (File.Exists(full))
                    fileDepPaths.Add(full);
            }

            foreach (string probed in md.ProbedFileDependencies)
            {
                if (!string.IsNullOrWhiteSpace(probed))
                    probedPaths.Add(Path.GetFullPath(probed));
            }

            // Record every ancestor Web.config: existing ones as file deps, missing ones as probed deps
            // so creating a new subfolder Web.config later invalidates pages in that subtree.
            CollectAncestorWebConfigs(sourceRoot, pagePath, fileDepPaths, probedPaths);

            foreach (string depPath in fileDepPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                entry.FileDependencies.Add(new FileHashEntry
                {
                    Path = depPath,
                    Sha256 = hasher.HashFile(depPath)
                });
            }

            foreach (string probed in probedPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                entry.ProbedFileDependencies.Add(probed);
            }

            foreach (FolderDependency fdep in md.FolderDependencies)
            {
                FolderFingerprintResult fp = hasher.ComputeFolderFingerprint(fdep, buildNowLocal);
                entry.FolderDependencies.Add(new FolderDependencyEntry
                {
                    FolderPath = fdep.FolderPath,
                    TopOnly = fdep.TopOnly,
                    IncludeDefaultFiles = fdep.IncludeDefaultFiles,
                    Fingerprint = fp.Fingerprint,
                    NextFuturePublishUtc = fp.NextFuturePublishUtc?.ToString("O")
                });
            }

            return entry;
        }

        /// <summary>Walks from <paramref name="pagePath"/>'s directory up to <paramref name="sourceRoot"/> classifying each ancestor <c>Web.config</c> as existing or probed.</summary>
        private static void CollectAncestorWebConfigs(
            string sourceRoot,
            string pagePath,
            HashSet<string> existingConfigs,
            HashSet<string> missingConfigs)
        {
            string root = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string cursor = Path.GetDirectoryName(Path.GetFullPath(pagePath))?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            while (!string.IsNullOrEmpty(cursor))
            {
                string cfg = Path.Combine(cursor, "Web.config");
                if (File.Exists(cfg))
                    existingConfigs.Add(Path.GetFullPath(cfg));
                else
                    missingConfigs.Add(Path.GetFullPath(cfg));

                if (string.Equals(cursor, root, StringComparison.OrdinalIgnoreCase))
                    break;

                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent?.FullName?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        /// <summary>
        /// Hashes global build parameters (<c>baseUrl</c>, <c>basePath</c>, DotLiquid conventions, and all extension DLLs)
        /// so any global configuration or extension binary change triggers a full rebuild.
        /// </summary>
        private static string ComputeGlobalFingerprint(
            StaticMIISRuntimeContext runtime,
            FileHasher hasher)
        {
            var sb = new StringBuilder();
            sb.Append("baseUrl=").Append(runtime.BaseUrl).Append('\n');
            sb.Append("basePath=").Append(runtime.BasePath).Append('\n');
            sb.Append("naming=").Append(FieldValuesHelper.GetFieldValue("naming", null, "ruby")).Append('\n');
            sb.Append("dateformat=").Append(FieldValuesHelper.GetFieldValue("dateformat", null, "csharp")).Append('\n');

            var dlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in runtime.GetExtensionDirectories())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string dll in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
                    dlls.Add(Path.GetFullPath(dll));
            }

            foreach (string dll in dlls.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    sb.Append("ext=").Append(Path.GetFileName(dll).ToLowerInvariant()).Append(':')
                      .Append(hasher.HashFile(dll)).Append('\n');
                }
                catch
                {
                    // Skip locked or unreadable DLLs.
                }
            }

            return FileHasher.HashString(sb.ToString());
        }

        /// <summary>Deletes a stale generated output file and prunes any empty parent directories up to <paramref name="outputRoot"/>.</summary>
        private static void DeleteOutputFile(
            string outputRoot,
            string outputRelativePath,
            BuildResult result,
            bool verbose,
            TextWriter log)
        {
            string fullOut = Path.Combine(outputRoot, outputRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(fullOut))
            {
                File.Delete(fullOut);
                result.DeletedOutputs.Add(outputRelativePath);
                if (verbose)
                    log?.WriteLine($"[delete] {outputRelativePath}");

                string rootFull = Path.GetFullPath(outputRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string dir = Path.GetDirectoryName(fullOut)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                while (!string.IsNullOrEmpty(dir)
                    && !string.Equals(dir, rootFull, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(dir)
                    && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                    dir = Directory.GetParent(dir)?.FullName?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
            }
        }

        /// <summary>Explicitly registers bundled MIIS extensions so they work even when a site has no <c>bin/</c> folder.</summary>
        private static void RegisterBundledExtensions()
        {
            Renderer.RegisterExtensionsFromAssembly(typeof(FilesFromFolderParamSrc).Assembly);
            Renderer.RegisterExtensionsFromAssembly(typeof(UrlFilterFactory).Assembly);
            var ytAsm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "MIISYouTubeTag", StringComparison.OrdinalIgnoreCase));
            if (ytAsm != null)
                Renderer.RegisterExtensionsFromAssembly(ytAsm);
        }

        /// <summary>Copies static assets incrementally, skipping files whose destination already matches size and UTC timestamp.</summary>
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
