using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MIISFilesEnumeratorFMS;
using MIISHandler;
using MIISHandler.Filters;
using MIISHandler.FMSources;
using MIISHandler.Runtime;

namespace MIIS.Cli
{
    /// <summary>
    /// Orchestrates full and incremental static site generation using the shared <c>MIISHandler</c> rendering pipeline,
    /// automatic flat-file pagination/tag/category generation, and a persistent dependency manifest (<c>.miis-cache.json</c>).
    /// </summary>
    public sealed class StaticSiteBuilder
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const string DefaultTagRoute = Paginator.DefaultTagRoute;
        private const string DefaultCategRoute = Paginator.DefaultCategRoute;
        private const string DefaultTagPageRoute = Paginator.DefaultTagPageUrlFormat;
        private const string DefaultCategPageRoute = Paginator.DefaultCategPageUrlFormat;

        /// <summary>
        /// Executes a static site build (incremental by default, or full when <see cref="BuildOptions.Clean"/> is set
        /// or global inputs changed), emits primary pages plus detected pagination/tag/category flat-file variants,
        /// cleans up stale outputs, copies static assets, and persists the updated build manifest on success.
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
                extDirs,
                options.CleanUrls);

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
                var prevVariants = new Dictionary<string, VariantManifestEntry>(StringComparer.OrdinalIgnoreCase);
                if (prevManifest != null)
                {
                    foreach (PageManifestEntry entry in prevManifest.Pages)
                    {
                        if (!string.IsNullOrEmpty(entry.SourceRelativePath))
                            prevEntries[entry.SourceRelativePath] = entry;
                    }
                    foreach (VariantManifestEntry v in prevManifest.Variants)
                    {
                        if (!string.IsNullOrEmpty(v.OutputRelativePath))
                            prevVariants[v.OutputRelativePath] = v;
                    }
                }

                // Order index/default pages first within each directory so they win variant route precedence on collisions.
                List<string> sourcePages = OrderPagesForPrecedence(
                    SiteDiscoverer.DiscoverSourcePages(sourceRoot, templatesPhysicalRoot));

                var currentSourceSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var claimedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var activeVariantOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var plannedVariants = new List<PlannedVariant>();

                var newManifest = new BuildManifest
                {
                    GlobalFingerprint = globalFingerprint
                };

                // Pass 1: Render or skip primary pages and collect their detected pagination/tag/category variant plans.
                foreach (string pagePath in sourcePages)
                {
                    string relSource = SiteDiscoverer.GetSiteRelativePath(sourceRoot, pagePath).Replace('\\', '/');
                    currentSourceSet.Add(relSource);

                    prevEntries.TryGetValue(relSource, out PageManifestEntry prevEntry);

                    if (!forceFullRebuild && prevEntry != null && IsPageUpToDate(prevEntry, pagePath, outputRoot, hasher, buildNowLocal, buildNowUtc, out _))
                    {
                        newManifest.Pages.Add(prevEntry);
                        if (prevEntry.IsPublished && !prevEntry.IsComponent)
                        {
                            result.SkippedPages.Add(relSource);
                            if (!string.IsNullOrEmpty(prevEntry.OutputRelativePath))
                                claimedOutputs.Add(prevEntry.OutputRelativePath);

                            CollectPlannedVariants(relSource, pagePath, prevEntry.VariantConfig, claimedOutputs, plannedVariants, options.Verbose, log);
                        }
                        else
                        {
                            result.UnpublishedPages.Add(relSource);
                        }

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
                                md, null, sourceRoot, pagePath, hasher, buildNowLocal));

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
                        claimedOutputs.Add(outRel);

                        // Delete the previous output file if the page's MIME type (and thus extension) changed.
                        if (prevEntry != null
                            && !string.IsNullOrEmpty(prevEntry.OutputRelativePath)
                            && !string.Equals(prevEntry.OutputRelativePath, outRel, StringComparison.OrdinalIgnoreCase))
                        {
                            DeleteOutputFile(outputRoot, prevEntry.OutputRelativePath, result, options.Verbose, log);
                        }

                        PageVariantConfigEntry variantConfig = ExtractVariantConfig(md);
                        CollectPlannedVariants(relSource, pagePath, variantConfig, claimedOutputs, plannedVariants, options.Verbose, log);

                        result.RenderedPages.Add(relSource);
                        newManifest.Pages.Add(BuildPageManifestEntry(
                            relSource, sourceHash, outRel, outputHash, published, isComponent,
                            md, variantConfig, sourceRoot, pagePath, hasher, buildNowLocal));

                        if (options.Verbose)
                            log?.WriteLine($"[render] {relSource} -> {outRel}");
                    }
                    catch (Exception ex)
                    {
                        string err = $"Error rendering '{relSource}': {ex.Message}";
                        result.Errors.Add(err);
                        log?.WriteLine($"[error] {err}");
                    }
                    finally
                    {
                        runtime.SetCurrentPage(null);
                    }
                }

                // Pass 2: Render or skip planned pagination, tag, and category variants with granular filtered-folder invalidation.
                // Paginated tag/category variants (page 1) dynamically enqueue their sub-pages 2..TotalPages into plannedVariants.
                for (int i = 0; i < plannedVariants.Count; i++)
                {
                    PlannedVariant variant = plannedVariants[i];
                    activeVariantOutputs.Add(variant.OutputRelativePath);
                    prevVariants.TryGetValue(variant.OutputRelativePath, out VariantManifestEntry prevVar);

                    if (!forceFullRebuild && prevVar != null && IsVariantUpToDate(prevVar, variant, outputRoot, hasher, buildNowLocal, buildNowUtc, out _))
                    {
                        newManifest.Variants.Add(prevVar);
                        result.SkippedPages.Add(variant.OutputRelativePath);
                        if (options.Verbose)
                            log?.WriteLine($"[skip-variant] {variant.OutputRelativePath}");

                        if (variant.AllowPagination && !variant.PageNumber.HasValue && prevVar.TotalPages > 1)
                        {
                            EnqueueTaxonomySubPages(variant, prevVar.TotalPages, claimedOutputs, plannedVariants, options.Verbose, log);
                        }
                        continue;
                    }
                    else if (options.Verbose && prevVar != null && !forceFullRebuild)
                    {
                        IsVariantUpToDate(prevVar, variant, outputRoot, hasher, buildNowLocal, buildNowUtc, out string reason);
                        log?.WriteLine($"[invalidate-variant] {variant.OutputRelativePath} ({reason})");
                    }

                    try
                    {
                        string variantRawUrl = VirtualPathHelper.Combine(runtime.BasePath, variant.OutputRelativePath);
                        if (options.CleanUrls)
                            variantRawUrl = VirtualPathHelper.StripHtmlExtension(variantRawUrl);
                        var qs = new NameValueCollection { [variant.Kind] = variant.QueryValue };
                        if (variant.PageNumber.HasValue)
                            qs["page"] = variant.PageNumber.Value.ToString(CultureInfo.InvariantCulture);
                        runtime.SetCurrentPage(variant.SourceFullPath, variantRawUrl, qs);

                        var md = new MarkdownFile(variant.SourceFullPath);
                        string html = md.FinalHtml;

                        string outFull = Path.Combine(outputRoot, variant.OutputRelativePath.Replace('/', Path.DirectorySeparatorChar));
                        string outDir = Path.GetDirectoryName(outFull);
                        if (!string.IsNullOrEmpty(outDir))
                            Directory.CreateDirectory(outDir);

                        File.WriteAllText(outFull, html, Utf8NoBom);
                        string outputHash = FileHasher.HashString(html);
                        string sourceHash = hasher.HashFile(variant.SourceFullPath);

                        int detectedTotalPages = (variant.AllowPagination && !variant.PageNumber.HasValue && md.DetectedPaginator != null && md.DetectedPaginator.TotalPages > 1)
                            ? md.DetectedPaginator.TotalPages
                            : 0;

                        result.RenderedPages.Add(variant.OutputRelativePath);
                        newManifest.Variants.Add(BuildVariantManifestEntry(
                            variant, sourceHash, outputHash, detectedTotalPages, md, sourceRoot, hasher, buildNowLocal));

                        if (detectedTotalPages > 1)
                        {
                            EnqueueTaxonomySubPages(variant, detectedTotalPages, claimedOutputs, plannedVariants, options.Verbose, log);
                        }

                        if (options.Verbose)
                        {
                            string qsDisplay = variant.PageNumber.HasValue
                                ? $"{variant.Kind}={variant.QueryValue}&page={variant.PageNumber.Value}"
                                : $"{variant.Kind}={variant.QueryValue}";
                            log?.WriteLine($"[render-variant] {variant.SourceRelativePath}?{qsDisplay} -> {variant.OutputRelativePath}");
                        }
                    }
                    catch (Exception ex)
                    {
                        string err = $"Error rendering variant '{variant.OutputRelativePath}' (from '{variant.SourceRelativePath}'): {ex.Message}";
                        result.Errors.Add(err);
                        log?.WriteLine($"[error] {err}");
                    }
                    finally
                    {
                        runtime.SetCurrentPage(null);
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

                // Clean up stale variant outputs (e.g. TotalPages shrunk, tag/category disappeared, or parent page removed).
                foreach (var kvp in prevVariants)
                {
                    if (!activeVariantOutputs.Contains(kvp.Key))
                    {
                        DeleteOutputFile(outputRoot, kvp.Key, result, options.Verbose, log);
                    }
                }

                if (options.CopyAssets)
                {
                    CopyStaticAssets(sourceRoot, outputRoot, templatesPhysicalRoot, options, result, log);
                }

                // Only persist the manifest when all pages and variants succeeded so failures retry on the next run.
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
        /// Orders source pages so <c>index.*</c> and <c>default.*</c> files run first within each directory,
        /// giving them deterministic precedence if multiple pages in the same folder share a variant route.
        /// </summary>
        private static List<string> OrderPagesForPrecedence(List<string> pages)
        {
            return pages
                .OrderBy(p => Path.GetDirectoryName(p) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p =>
                {
                    string name = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                    if (name == "index") return 0;
                    if (name == "default") return 1;
                    return 2;
                })
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Inspects runtime detection metadata recorded on <paramref name="md"/> and Front-Matter/<c>Web.config</c>
        /// opt-in/opt-out switches to build its <see cref="PageVariantConfigEntry"/>.
        /// </summary>
        private static PageVariantConfigEntry ExtractVariantConfig(MarkdownFile md)
        {
            var cfg = new PageVariantConfigEntry();
            bool any = false;

            // Automatic pagination whenever PaginatorForFolder executed (unless StaticPagination: false).
            string staticPaginationFlag = FieldValuesHelper.GetFieldValue("StaticPagination", md, "true");
            bool paginationAllowed = !IsFalsy(staticPaginationFlag);
            cfg.AllowTaxonomyPagination = paginationAllowed;
            if (md.DetectedPaginator != null && md.DetectedPaginator.TotalPages > 0 && paginationAllowed)
            {
                cfg.HasPagination = true;
                cfg.PaginatorFolder = md.DetectedPaginator.FolderPath;
                cfg.PaginatorTopOnly = md.DetectedPaginator.TopOnly;
                cfg.PaginatorIncludeDefault = md.DetectedPaginator.IncludeDefaultFiles;
                cfg.PaginatorTotalPages = md.DetectedPaginator.TotalPages;
                cfg.PageRoute = FieldValuesHelper.GetFieldValue("StaticPageRoute", md, Paginator.DefaultPageUrlFormat);
                any = true;
            }

            // Automatic tags whenever FilesFromFolder + TagsFromFolder both executed (or explicit StaticTags: true), unless StaticTags: false.
            string staticTagsFlag = FieldValuesHelper.GetFieldValue("StaticTags", md, string.Empty);
            bool tagsAllowed = !IsFalsy(staticTagsFlag);
            bool tagsDetected = md.DetectedTags != null && (md.UsesFilesFromFolder || IsTruthy(staticTagsFlag));
            if (tagsAllowed && tagsDetected)
            {
                cfg.HasTags = true;
                cfg.TagsFolder = md.DetectedTags.FolderPath;
                cfg.TagsTopOnly = md.DetectedTags.TopOnly;
                cfg.TagsIncludeDefault = md.DetectedTags.IncludeDefaultFiles;
                cfg.TagRoute = FieldValuesHelper.GetFieldValue("StaticTagRoute", md, DefaultTagRoute);
                cfg.TagPageRoute = FieldValuesHelper.GetFieldValue("StaticTagPageRoute", md, DefaultTagPageRoute);
                var tagLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rawValue in md.DetectedTags.Values)
                {
                    if (string.IsNullOrWhiteSpace(rawValue)) continue;
                    string trimmed = rawValue.Trim();
                    string slug = SlugHelper.Slugify(trimmed);
                    if (string.IsNullOrEmpty(slug)) continue;
                    if (!tagLabels.ContainsKey(slug))
                        tagLabels[slug] = trimmed;
                }
                cfg.TagSlugs = tagLabels.Keys
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                cfg.TagLabels = new Dictionary<string, string>();
                foreach (string slug in cfg.TagSlugs)
                    cfg.TagLabels[slug] = tagLabels[slug];
                any = true;
            }

            // Automatic categories whenever FilesFromFolder + CategsFromFolder both executed (or explicit StaticCategs: true), unless StaticCategs: false.
            string staticCategsFlag = FieldValuesHelper.GetFieldValue("StaticCategs", md, string.Empty);
            bool categsAllowed = !IsFalsy(staticCategsFlag);
            bool categsDetected = md.DetectedCategories != null && (md.UsesFilesFromFolder || IsTruthy(staticCategsFlag));
            if (categsAllowed && categsDetected)
            {
                cfg.HasCategories = true;
                cfg.CategoriesFolder = md.DetectedCategories.FolderPath;
                cfg.CategoriesTopOnly = md.DetectedCategories.TopOnly;
                cfg.CategoriesIncludeDefault = md.DetectedCategories.IncludeDefaultFiles;
                cfg.CategRoute = FieldValuesHelper.GetFieldValue("StaticCategRoute", md, DefaultCategRoute);
                cfg.CategPageRoute = FieldValuesHelper.GetFieldValue("StaticCategPageRoute", md, DefaultCategPageRoute);
                var categLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rawValue in md.DetectedCategories.Values)
                {
                    if (string.IsNullOrWhiteSpace(rawValue)) continue;
                    string trimmed = rawValue.Trim();
                    string slug = SlugHelper.Slugify(trimmed);
                    if (string.IsNullOrEmpty(slug)) continue;
                    if (!categLabels.ContainsKey(slug))
                        categLabels[slug] = trimmed;
                }
                cfg.CategorySlugs = categLabels.Keys
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                cfg.CategoryLabels = new Dictionary<string, string>();
                foreach (string slug in cfg.CategorySlugs)
                    cfg.CategoryLabels[slug] = categLabels[slug];
                any = true;
            }

            return any ? cfg : null;
        }

        /// <summary>
        /// Expands a page's <see cref="PageVariantConfigEntry"/> into concrete <see cref="PlannedVariant"/> outputs,
        /// resolving routes relative to the page's directory and skipping any output path already claimed by a higher-precedence page.
        /// </summary>
        private static void CollectPlannedVariants(
            string relSource,
            string pageFullPath,
            PageVariantConfigEntry cfg,
            HashSet<string> claimedOutputs,
            List<PlannedVariant> plannedVariants,
            bool verbose,
            TextWriter log)
        {
            if (cfg == null)
                return;

            string relDir = GetRelativeDirPrefix(relSource);

            if (cfg.HasPagination && cfg.PaginatorTotalPages > 0)
            {
                string route = string.IsNullOrWhiteSpace(cfg.PageRoute) ? Paginator.DefaultPageUrlFormat : cfg.PageRoute.Trim().TrimStart('/');
                for (int pageNum = 1; pageNum <= cfg.PaginatorTotalPages; pageNum++)
                {
                    string pageStr = pageNum.ToString(CultureInfo.InvariantCulture);
                    string outRel = CombineRelativeOutput(relDir, route.Replace("{page}", pageStr));
                    TryAddPlannedVariant(
                        new PlannedVariant(relSource, pageFullPath, "page", pageStr, pageStr, outRel, cfg.PaginatorFolder),
                        claimedOutputs, plannedVariants, verbose, log);
                }
            }

            if (cfg.HasTags && cfg.TagSlugs != null)
            {
                string route = string.IsNullOrWhiteSpace(cfg.TagRoute) ? DefaultTagRoute : cfg.TagRoute.Trim().TrimStart('/');
                string subRoute = string.IsNullOrWhiteSpace(cfg.TagPageRoute) ? DefaultTagPageRoute : cfg.TagPageRoute.Trim().TrimStart('/');
                foreach (string slug in cfg.TagSlugs)
                {
                    if (string.IsNullOrEmpty(slug)) continue;
                    string label = ResolveTaxonomyLabel(cfg.TagLabels, slug);
                    string outRel = CombineRelativeOutput(relDir, route.Replace("{slug}", slug));
                    TryAddPlannedVariant(
                        new PlannedVariant(relSource, pageFullPath, "tag", slug, label, outRel, cfg.TagsFolder,
                            pageNumber: null, allowPagination: cfg.AllowTaxonomyPagination, subPageRoute: subRoute),
                        claimedOutputs, plannedVariants, verbose, log);
                }
            }

            if (cfg.HasCategories && cfg.CategorySlugs != null)
            {
                string route = string.IsNullOrWhiteSpace(cfg.CategRoute) ? DefaultCategRoute : cfg.CategRoute.Trim().TrimStart('/');
                string subRoute = string.IsNullOrWhiteSpace(cfg.CategPageRoute) ? DefaultCategPageRoute : cfg.CategPageRoute.Trim().TrimStart('/');
                foreach (string slug in cfg.CategorySlugs)
                {
                    if (string.IsNullOrEmpty(slug)) continue;
                    string label = ResolveTaxonomyLabel(cfg.CategoryLabels, slug);
                    string outRel = CombineRelativeOutput(relDir, route.Replace("{slug}", slug));
                    TryAddPlannedVariant(
                        new PlannedVariant(relSource, pageFullPath, "categ", slug, label, outRel, cfg.CategoriesFolder,
                            pageNumber: null, allowPagination: cfg.AllowTaxonomyPagination, subPageRoute: subRoute),
                        claimedOutputs, plannedVariants, verbose, log);
                }
            }
        }

        /// <summary>
        /// Enqueues paginated sub-pages (<c>2..totalPages</c>) for a tag or category page-1 variant
        /// into <paramref name="plannedVariants"/> so they are rendered, skipped, or collision-checked in Pass 2.
        /// </summary>
        private static void EnqueueTaxonomySubPages(
            PlannedVariant parentVariant,
            int totalPages,
            HashSet<string> claimedOutputs,
            List<PlannedVariant> plannedVariants,
            bool verbose,
            TextWriter log)
        {
            if (totalPages <= 1)
                return;

            string relDir = GetRelativeDirPrefix(parentVariant.SourceRelativePath);
            string defaultRoute = string.Equals(parentVariant.Kind, "tag", StringComparison.OrdinalIgnoreCase)
                ? DefaultTagPageRoute
                : DefaultCategPageRoute;
            string route = string.IsNullOrWhiteSpace(parentVariant.SubPageRoute)
                ? defaultRoute
                : parentVariant.SubPageRoute.Trim().TrimStart('/');

            for (int pageNum = 2; pageNum <= totalPages; pageNum++)
            {
                string resolved = route
                    .Replace("{slug}", parentVariant.Slug)
                    .Replace("{page}", pageNum.ToString(CultureInfo.InvariantCulture));
                string outRel = CombineRelativeOutput(relDir, resolved);
                TryAddPlannedVariant(
                    new PlannedVariant(
                        parentVariant.SourceRelativePath,
                        parentVariant.SourceFullPath,
                        parentVariant.Kind,
                        parentVariant.Slug,
                        parentVariant.QueryValue,
                        outRel,
                        parentVariant.TargetFolder,
                        pageNumber: pageNum,
                        allowPagination: false,
                        subPageRoute: null),
                    claimedOutputs, plannedVariants, verbose, log);
            }
        }

        private static void TryAddPlannedVariant(
            PlannedVariant variant,
            HashSet<string> claimedOutputs,
            List<PlannedVariant> plannedVariants,
            bool verbose,
            TextWriter log)
        {
            if (!claimedOutputs.Add(variant.OutputRelativePath))
            {
                if (verbose)
                    log?.WriteLine($"[skip-collision] {variant.OutputRelativePath} (from {variant.SourceRelativePath})");
                return;
            }

            plannedVariants.Add(variant);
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

            return AreDependenciesUpToDate(
                entry.FileDependencies,
                entry.ProbedFileDependencies,
                entry.FolderDependencies,
                hasher,
                buildNowLocal,
                buildNowUtc,
                out reason);
        }

        /// <summary>
        /// Evaluates all invalidation criteria for a cached pagination/tag/category variant entry,
        /// using taxonomy-filtered folder fingerprints so unrelated tag/category pages are skipped.
        /// </summary>
        private static bool IsVariantUpToDate(
            VariantManifestEntry entry,
            PlannedVariant planned,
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

            if (!string.Equals(entry.SourceRelativePath, planned.SourceRelativePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(entry.Kind, planned.Kind, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(entry.QueryValue, planned.QueryValue, StringComparison.Ordinal)
                || entry.PageNumber != planned.PageNumber)
            {
                reason = "variant-spec-changed";
                return false;
            }

            string currentSourceHash = hasher.HashFile(planned.SourceFullPath);
            if (!string.Equals(currentSourceHash, entry.SourceHash, StringComparison.Ordinal))
            {
                reason = "source-modified";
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

            return AreDependenciesUpToDate(
                entry.FileDependencies,
                entry.ProbedFileDependencies,
                entry.FolderDependencies,
                hasher,
                buildNowLocal,
                buildNowUtc,
                out reason);
        }

        /// <summary>Shared dependency validator for both primary pages and generated variants.</summary>
        private static bool AreDependenciesUpToDate(
            List<FileHashEntry> fileDeps,
            List<string> probedDeps,
            List<FolderDependencyEntry> folderDeps,
            FileHasher hasher,
            DateTime buildNowLocal,
            DateTime buildNowUtc,
            out string reason)
        {
            if (fileDeps != null)
            {
                foreach (FileHashEntry dep in fileDeps)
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
            if (probedDeps != null)
            {
                foreach (string probed in probedDeps)
                {
                    if (!string.IsNullOrEmpty(probed) && File.Exists(probed))
                    {
                        reason = "probed-created:" + Path.GetFileName(probed);
                        return false;
                    }
                }
            }

            if (folderDeps != null)
            {
                foreach (FolderDependencyEntry fdep in folderDeps)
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

                    var depKey = new FolderDependency(fdep.FolderPath, fdep.TopOnly, fdep.IncludeDefaultFiles, fdep.Tags, fdep.Categories);
                    FolderFingerprintResult currentFp = hasher.ComputeFolderFingerprint(depKey, buildNowLocal, fdep.FilterKind, fdep.FilterSlug);
                    if (!string.Equals(currentFp.Fingerprint, fdep.Fingerprint, StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(fdep.FilterKind))
                            reason = $"folder-changed:{Path.GetFileName(fdep.FolderPath)}[{fdep.FilterKind}={fdep.FilterSlug}]";
                        else if (depKey.HasTaxonomyFilter)
                            reason = $"folder-changed:{Path.GetFileName(fdep.FolderPath)}[related]";
                        else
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
            PageVariantConfigEntry variantConfig,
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
                DisableCache = md.IsCacheDisabled,
                VariantConfig = variantConfig
            };

            if (!isPublished && md.Date > buildNowLocal)
                entry.ScheduledPublishUtc = md.Date.ToUniversalTime().ToString("O");

            PopulateDependencies(
                md, sourceRoot, pagePath, hasher, buildNowLocal,
                entry.FileDependencies, entry.ProbedFileDependencies, entry.FolderDependencies,
                taxonomyFilterFolder: null, filterKind: null, filterSlug: null);

            return entry;
        }

        /// <summary>
        /// Builds the <see cref="VariantManifestEntry"/> snapshot for a rendered variant, attaching
        /// filtered folder fingerprints for tag/category variants so unrelated taxonomy pages stay cached.
        /// </summary>
        private static VariantManifestEntry BuildVariantManifestEntry(
            PlannedVariant variant,
            string sourceHash,
            string outputHash,
            int totalPages,
            MarkdownFile md,
            string sourceRoot,
            FileHasher hasher,
            DateTime buildNowLocal)
        {
            var entry = new VariantManifestEntry
            {
                OutputRelativePath = variant.OutputRelativePath,
                SourceRelativePath = variant.SourceRelativePath,
                SourceHash = sourceHash,
                Kind = variant.Kind,
                QueryValue = variant.QueryValue,
                PageNumber = variant.PageNumber,
                TotalPages = totalPages,
                OutputHash = outputHash,
                DisableCache = md.IsCacheDisabled
            };

            bool isTaxonomy = string.Equals(variant.Kind, "tag", StringComparison.OrdinalIgnoreCase)
                || string.Equals(variant.Kind, "categ", StringComparison.OrdinalIgnoreCase);

            PopulateDependencies(
                md, sourceRoot, variant.SourceFullPath, hasher, buildNowLocal,
                entry.FileDependencies, entry.ProbedFileDependencies, entry.FolderDependencies,
                taxonomyFilterFolder: isTaxonomy ? variant.TargetFolder : null,
                filterKind: isTaxonomy ? variant.Kind : null,
                filterSlug: isTaxonomy ? variant.Slug : null);

            return entry;
        }

        private static void PopulateDependencies(
            MarkdownFile md,
            string sourceRoot,
            string pagePath,
            FileHasher hasher,
            DateTime buildNowLocal,
            List<FileHashEntry> outFileDeps,
            List<string> outProbedDeps,
            List<FolderDependencyEntry> outFolderDeps,
            string taxonomyFilterFolder,
            string filterKind,
            string filterSlug)
        {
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
                outFileDeps.Add(new FileHashEntry
                {
                    Path = depPath,
                    Sha256 = hasher.HashFile(depPath)
                });
            }

            foreach (string probed in probedPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                outProbedDeps.Add(probed);
            }

            foreach (FolderDependency fdep in md.FolderDependencies)
            {
                // Apply single-slug variant filtering only to unfiltered folder dependencies matching this variant;
                // taxonomy-scoped dependencies (e.g. RelatedPosts) preserve their own tag/category filters,
                // and auxiliary folders (e.g. _data/authors) remain unfiltered so author edits still invalidate.
                bool applyFilter = !fdep.HasTaxonomyFilter
                    && !string.IsNullOrEmpty(taxonomyFilterFolder)
                    && string.Equals(fdep.FolderPath, taxonomyFilterFolder, StringComparison.OrdinalIgnoreCase);

                string fk = applyFilter ? filterKind : null;
                string fs = applyFilter ? filterSlug : null;

                FolderFingerprintResult fp = hasher.ComputeFolderFingerprint(fdep, buildNowLocal, fk, fs);
                outFolderDeps.Add(new FolderDependencyEntry
                {
                    FolderPath = fdep.FolderPath,
                    TopOnly = fdep.TopOnly,
                    IncludeDefaultFiles = fdep.IncludeDefaultFiles,
                    FilterKind = fk,
                    FilterSlug = fs,
                    Tags = fdep.Tags.Count > 0 ? fdep.Tags.ToList() : null,
                    Categories = fdep.Categories.Count > 0 ? fdep.Categories.ToList() : null,
                    Fingerprint = fp.Fingerprint,
                    NextFuturePublishUtc = fp.NextFuturePublishUtc?.ToString("O")
                });
            }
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
            sb.Append("cleanUrls=").Append(runtime.OmitHtmlExtensionInUrls ? "1" : "0").Append('\n');
            sb.Append("naming=").Append(FieldValuesHelper.GetFieldValue("naming", null, "ruby")).Append('\n');
            sb.Append("dateformat=").Append(FieldValuesHelper.GetFieldValue("dateformat", null, "csharp")).Append('\n');
            sb.Append("outputMapping=4\n");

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

        private static string ResolveTaxonomyLabel(Dictionary<string, string> labels, string slug)
        {
            if (labels != null && labels.TryGetValue(slug, out string label) && !string.IsNullOrWhiteSpace(label))
                return label;
            return slug;
        }

        private static string GetRelativeDirPrefix(string relSource)
        {
            int idx = relSource.LastIndexOf('/');
            return idx >= 0 ? relSource.Substring(0, idx + 1) : string.Empty;
        }

        private static string CombineRelativeOutput(string relDirPrefix, string routeRel)
        {
            string cleanRoute = routeRel.Replace('\\', '/').TrimStart('/');
            return string.IsNullOrEmpty(relDirPrefix) ? cleanRoute : relDirPrefix + cleanRoute;
        }

        private static bool IsTruthy(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes";
        }

        private static bool IsFalsy(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim().ToLowerInvariant();
            return v == "0" || v == "false" || v == "no";
        }

        /// <summary>Represents a single planned pagination, tag, or category output to be rendered or skipped.</summary>
        private sealed class PlannedVariant
        {
            public PlannedVariant(
                string sourceRelativePath,
                string sourceFullPath,
                string kind,
                string slug,
                string queryValue,
                string outputRelativePath,
                string targetFolder,
                int? pageNumber = null,
                bool allowPagination = false,
                string subPageRoute = null)
            {
                SourceRelativePath = sourceRelativePath;
                SourceFullPath = sourceFullPath;
                Kind = kind;
                Slug = slug;
                QueryValue = queryValue;
                OutputRelativePath = outputRelativePath;
                TargetFolder = targetFolder;
                PageNumber = pageNumber;
                AllowPagination = allowPagination;
                SubPageRoute = subPageRoute;
            }

            public string SourceRelativePath { get; }
            public string SourceFullPath { get; }
            public string Kind { get; }
            public string Slug { get; }
            public string QueryValue { get; }
            public string OutputRelativePath { get; }
            public string TargetFolder { get; }
            public int? PageNumber { get; }
            public bool AllowPagination { get; }
            public string SubPageRoute { get; }
        }
    }
}
