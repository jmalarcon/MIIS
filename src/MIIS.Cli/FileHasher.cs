using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MIISHandler;
using MIISHandler.Runtime;

namespace MIIS.Cli
{
    /// <summary>
    /// Memoized SHA-256 file hasher and folder-scope fingerprinter scoped to a single build invocation,
    /// ensuring each file or watched folder is scanned and hashed at most once even across hundreds of pages and variants.
    /// </summary>
    internal sealed class FileHasher
    {
        private static readonly string[] MiisExtensions = { MarkdownFile.MARKDOWN_DEF_EXT, MarkdownFile.HTML_EXT };
        private static readonly HashSet<string> DefaultFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index", "default" };

        private readonly Dictionary<string, string> _fileHashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FolderDependency, FolderScanSnapshot> _folderSnapshotCache = new Dictionary<FolderDependency, FolderScanSnapshot>();
        private readonly Dictionary<string, FolderFingerprintResult> _filteredFingerprintCache = new Dictionary<string, FolderFingerprintResult>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Computes (or retrieves from memo cache) the lowercase hex SHA-256 hash of a file on disk.</summary>
        public string HashFile(string fullPath)
        {
            string normalized = Path.GetFullPath(fullPath);
            if (_fileHashCache.TryGetValue(normalized, out string cached))
                return cached;

            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(normalized))
            {
                byte[] hash = sha.ComputeHash(stream);
                string hex = ToHex(hash);
                _fileHashCache[normalized] = hex;
                return hex;
            }
        }

        /// <summary>Computes the lowercase hex SHA-256 hash of a UTF-8 string.</summary>
        public static string HashString(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        /// <summary>
        /// Scans and caches all matching MIIS files in <paramref name="dep"/> once per build,
        /// recording content hashes, publish status, future publish dates, and tag/category values &amp; slugs
        /// so full, single-slug, and taxonomy-scoped fingerprints require zero repeated disk I/O.
        /// </summary>
        public FolderScanSnapshot GetFolderSnapshot(FolderDependency dep, DateTime nowLocal)
        {
            // Memoize by the unfiltered base folder scope so hundreds of posts with distinct taxonomy filters
            // share a single disk scan per folder.
            FolderDependency baseKey = dep.HasTaxonomyFilter
                ? new FolderDependency(dep.FolderPath, dep.TopOnly, dep.IncludeDefaultFiles)
                : dep;

            if (_folderSnapshotCache.TryGetValue(baseKey, out FolderScanSnapshot cached))
                return cached;

            if (!Directory.Exists(baseKey.FolderPath))
            {
                var missing = new FolderScanSnapshot(false, "MISSING", null, new List<ScannedFolderFile>());
                _folderSnapshotCache[baseKey] = missing;
                return missing;
            }

            SearchOption searchOpt = baseKey.TopOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
            var matchingFiles = Directory.EnumerateFiles(baseKey.FolderPath, "*.*", searchOpt)
                .Where(f =>
                {
                    string name = Path.GetFileName(f);
                    if (string.IsNullOrEmpty(name) || name.StartsWith("_", StringComparison.Ordinal))
                        return false;

                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (!MiisExtensions.Contains(ext))
                        return false;

                    if (!baseKey.IncludeDefaultFiles && DefaultFileNames.Contains(Path.GetFileNameWithoutExtension(name)))
                        return false;

                    return true;
                })
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sb = new StringBuilder();
            var items = new List<ScannedFolderFile>(matchingFiles.Count);
            DateTime? earliestFutureUtc = null;

            foreach (string file in matchingFiles)
            {
                string rel = file.Substring(baseKey.FolderPath.Length)
                    .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Replace('\\', '/');
                string hash = HashFile(file);
                sb.Append(rel.ToLowerInvariant()).Append('=').Append(hash).Append('\n');

                bool isPublished = true;
                DateTime? futureUtc = null;
                var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var tagSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var categSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    var md = new MarkdownFile(file);
                    bool isListed = md.IsListed;
                    isPublished = md.IsPublished && isListed;

                    // Only listed files participate in folder listings, future publish scheduling, and taxonomy pages.
                    if (isListed)
                    {
                        DateTime pubDate = md.Date;
                        if (pubDate > nowLocal)
                        {
                            futureUtc = pubDate.ToUniversalTime();
                            if (earliestFutureUtc == null || futureUtc.Value < earliestFutureUtc.Value)
                                earliestFutureUtc = futureUtc.Value;
                        }

                        var proxy = new MIISFile(md);
                        foreach (string t in proxy.Tags)
                        {
                            if (!string.IsNullOrEmpty(t))
                                tags.Add(t);
                            string slug = SlugHelper.Slugify(t);
                            if (!string.IsNullOrEmpty(slug))
                                tagSlugs.Add(slug);
                        }
                        foreach (string c in proxy.Categories)
                        {
                            if (!string.IsNullOrEmpty(c))
                                categories.Add(c);
                            string slug = SlugHelper.Slugify(c);
                            if (!string.IsNullOrEmpty(slug))
                                categSlugs.Add(slug);
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable front-matter during fingerprinting; rendering will surface any real error.
                }

                items.Add(new ScannedFolderFile(rel.ToLowerInvariant(), hash, isPublished, futureUtc, tags, categories, tagSlugs, categSlugs));
            }

            var snapshot = new FolderScanSnapshot(true, HashString(sb.ToString()), earliestFutureUtc, items);
            _folderSnapshotCache[baseKey] = snapshot;
            return snapshot;
        }

        /// <summary>
        /// Computes a deterministic fingerprint over all MIIS files matching <paramref name="dep"/>,
        /// optionally filtered by a single variant slug (<paramref name="filterKind"/>/<paramref name="filterSlug"/>)
        /// or by <see cref="FolderDependency.Tags"/> / <see cref="FolderDependency.Categories"/>.
        /// Filtered fingerprints allow editing a post with tag <c>alpha</c> to rebuild only affected taxonomy
        /// and <c>RelatedPosts</c> pages while skipping unrelated pages.
        /// </summary>
        public FolderFingerprintResult ComputeFolderFingerprint(
            FolderDependency dep,
            DateTime nowLocal,
            string filterKind = null,
            string filterSlug = null)
        {
            FolderScanSnapshot snapshot = GetFolderSnapshot(dep, nowLocal);
            if (!snapshot.Exists)
                return new FolderFingerprintResult("MISSING", null);

            if (!string.IsNullOrEmpty(filterKind) && !string.IsNullOrEmpty(filterSlug))
            {
                string cacheKey = $"{dep.FolderPath}|{dep.TopOnly}|{dep.IncludeDefaultFiles}|{filterKind}|{filterSlug}";
                if (_filteredFingerprintCache.TryGetValue(cacheKey, out FolderFingerprintResult cached))
                    return cached;

                bool isTag = string.Equals(filterKind, "tag", StringComparison.OrdinalIgnoreCase);
                var sb = new StringBuilder();
                DateTime? earliestFutureUtc = null;

                foreach (ScannedFolderFile item in snapshot.Items)
                {
                    bool matches = isTag
                        ? item.TagSlugs.Contains(filterSlug)
                        : item.CategorySlugs.Contains(filterSlug);

                    if (!matches)
                        continue;

                    sb.Append(item.RelativePathLower).Append('=').Append(item.Sha256).Append('\n');
                    if (item.FuturePublishUtc.HasValue
                        && (earliestFutureUtc == null || item.FuturePublishUtc.Value < earliestFutureUtc.Value))
                    {
                        earliestFutureUtc = item.FuturePublishUtc.Value;
                    }
                }

                var result = new FolderFingerprintResult(HashString(sb.ToString()), earliestFutureUtc);
                _filteredFingerprintCache[cacheKey] = result;
                return result;
            }

            if (dep.HasTaxonomyFilter)
            {
                string cacheKey = $"{dep.FolderPath}|{dep.TopOnly}|{dep.IncludeDefaultFiles}|t:{string.Join(",", dep.Tags)}|c:{string.Join(",", dep.Categories)}";
                if (_filteredFingerprintCache.TryGetValue(cacheKey, out FolderFingerprintResult cached))
                    return cached;

                var sb = new StringBuilder();
                DateTime? earliestFutureUtc = null;

                foreach (ScannedFolderFile item in snapshot.Items)
                {
                    bool matches = (dep.Tags.Count > 0 && dep.Tags.Any(t => item.Tags.Contains(t)))
                        || (dep.Categories.Count > 0 && dep.Categories.Any(c => item.Categories.Contains(c)));

                    if (!matches)
                        continue;

                    sb.Append(item.RelativePathLower).Append('=').Append(item.Sha256).Append('\n');
                    if (item.FuturePublishUtc.HasValue
                        && (earliestFutureUtc == null || item.FuturePublishUtc.Value < earliestFutureUtc.Value))
                    {
                        earliestFutureUtc = item.FuturePublishUtc.Value;
                    }
                }

                var result = new FolderFingerprintResult(HashString(sb.ToString()), earliestFutureUtc);
                _filteredFingerprintCache[cacheKey] = result;
                return result;
            }

            return new FolderFingerprintResult(snapshot.FullFingerprint, snapshot.NextFuturePublishUtc);
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }

    /// <summary>Cached scan snapshot of a watched folder scope, reused across full and taxonomy-filtered fingerprints.</summary>
    internal sealed class FolderScanSnapshot
    {
        public FolderScanSnapshot(bool exists, string fullFingerprint, DateTime? nextFuturePublishUtc, List<ScannedFolderFile> items)
        {
            Exists = exists;
            FullFingerprint = fullFingerprint;
            NextFuturePublishUtc = nextFuturePublishUtc;
            Items = items;
        }

        public bool Exists { get; }
        public string FullFingerprint { get; }
        public DateTime? NextFuturePublishUtc { get; }
        public List<ScannedFolderFile> Items { get; }
    }

    /// <summary>Per-file metadata extracted once during a folder scan.</summary>
    internal sealed class ScannedFolderFile
    {
        public ScannedFolderFile(
            string relativePathLower,
            string sha256,
            bool isPublished,
            DateTime? futurePublishUtc,
            HashSet<string> tags,
            HashSet<string> categories,
            HashSet<string> tagSlugs,
            HashSet<string> categorySlugs)
        {
            RelativePathLower = relativePathLower;
            Sha256 = sha256;
            IsPublished = isPublished;
            FuturePublishUtc = futurePublishUtc;
            Tags = tags;
            Categories = categories;
            TagSlugs = tagSlugs;
            CategorySlugs = categorySlugs;
        }

        public string RelativePathLower { get; }
        public string Sha256 { get; }
        public bool IsPublished { get; }
        public DateTime? FuturePublishUtc { get; }
        /// <summary>Normalized tag names (case-insensitive) declared by this file, when listed.</summary>
        public HashSet<string> Tags { get; }
        /// <summary>Normalized category names (case-insensitive) declared by this file, when listed.</summary>
        public HashSet<string> Categories { get; }
        public HashSet<string> TagSlugs { get; }
        public HashSet<string> CategorySlugs { get; }
    }

    /// <summary>Result of fingerprinting a watched folder scope (full or taxonomy-filtered) for incremental build invalidation.</summary>
    internal sealed class FolderFingerprintResult
    {
        public FolderFingerprintResult(string fingerprint, DateTime? nextFuturePublishUtc)
        {
            Fingerprint = fingerprint;
            NextFuturePublishUtc = nextFuturePublishUtc;
        }

        /// <summary>SHA-256 digest of all matching files' relative paths and content hashes in the folder scope.</summary>
        public string Fingerprint { get; }

        /// <summary>Earliest future publish timestamp (UTC) among matching files in the folder scope, or <c>null</c> if none.</summary>
        public DateTime? NextFuturePublishUtc { get; }
    }
}
