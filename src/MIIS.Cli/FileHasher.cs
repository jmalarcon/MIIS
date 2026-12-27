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
    /// ensuring each file or watched folder is hashed at most once even when referenced by many pages.
    /// </summary>
    internal sealed class FileHasher
    {
        private static readonly string[] MiisExtensions = { MarkdownFile.MARKDOWN_DEF_EXT, MarkdownFile.HTML_EXT };
        private static readonly HashSet<string> DefaultFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index", "default" };

        private readonly Dictionary<string, string> _fileHashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FolderDependency, FolderFingerprintResult> _folderCache = new Dictionary<FolderDependency, FolderFingerprintResult>();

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
        /// Computes a deterministic fingerprint over all MIIS files matching <paramref name="dep"/>
        /// (same extension, <c>_</c>-prefix, and default-file rules as <c>FilesEnumeratorHelper</c>),
        /// along with the earliest future publish date so scheduled posts trigger invalidation on time.
        /// </summary>
        public FolderFingerprintResult ComputeFolderFingerprint(FolderDependency dep, DateTime nowLocal)
        {
            if (_folderCache.TryGetValue(dep, out FolderFingerprintResult cached))
                return cached;

            if (!Directory.Exists(dep.FolderPath))
            {
                var missing = new FolderFingerprintResult("MISSING", null);
                _folderCache[dep] = missing;
                return missing;
            }

            SearchOption searchOpt = dep.TopOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
            var matchingFiles = Directory.EnumerateFiles(dep.FolderPath, "*.*", searchOpt)
                .Where(f =>
                {
                    string name = Path.GetFileName(f);
                    if (string.IsNullOrEmpty(name) || name.StartsWith("_", StringComparison.Ordinal))
                        return false;

                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    if (!MiisExtensions.Contains(ext))
                        return false;

                    if (!dep.IncludeDefaultFiles && DefaultFileNames.Contains(Path.GetFileNameWithoutExtension(name)))
                        return false;

                    return true;
                })
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var sb = new StringBuilder();
            DateTime? earliestFutureUtc = null;

            foreach (string file in matchingFiles)
            {
                string rel = file.Substring(dep.FolderPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Replace('\\', '/');
                string hash = HashFile(file);
                sb.Append(rel.ToLowerInvariant()).Append('=').Append(hash).Append('\n');

                // Track the earliest future publish date so a listing page rebuilds once that post becomes published.
                try
                {
                    var md = new MarkdownFile(file);
                    DateTime pubDate = md.Date;
                    if (pubDate > nowLocal)
                    {
                        DateTime utc = pubDate.ToUniversalTime();
                        if (earliestFutureUtc == null || utc < earliestFutureUtc.Value)
                            earliestFutureUtc = utc;
                    }
                }
                catch
                {
                    // Ignore unreadable front-matter during fingerprinting; rendering will surface any real error.
                }
            }

            var result = new FolderFingerprintResult(HashString(sb.ToString()), earliestFutureUtc);
            _folderCache[dep] = result;
            return result;
        }

        private static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }

    /// <summary>Result of fingerprinting a watched folder scope for incremental build invalidation.</summary>
    internal sealed class FolderFingerprintResult
    {
        public FolderFingerprintResult(string fingerprint, DateTime? nextFuturePublishUtc)
        {
            Fingerprint = fingerprint;
            NextFuturePublishUtc = nextFuturePublishUtc;
        }

        /// <summary>SHA-256 digest of all matching files' relative paths and content hashes in the folder scope.</summary>
        public string Fingerprint { get; }

        /// <summary>Earliest future publish timestamp (UTC) among files in the folder scope, or <c>null</c> if none.</summary>
        public DateTime? NextFuturePublishUtc { get; }
    }
}
