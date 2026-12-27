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
    /// Memoized SHA-256 file hasher and folder-scope fingerprinter for a single build invocation.
    /// </summary>
    internal sealed class FileHasher
    {
        private static readonly string[] MiisExtensions = { MarkdownFile.MARKDOWN_DEF_EXT, MarkdownFile.HTML_EXT };
        private static readonly HashSet<string> DefaultFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index", "default" };

        private readonly Dictionary<string, string> _fileHashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FolderDependency, FolderFingerprintResult> _folderCache = new Dictionary<FolderDependency, FolderFingerprintResult>();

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

        public static string HashString(string text)
        {
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
                return ToHex(sha.ComputeHash(bytes));
            }
        }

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

                // Check if this file has a future publish date so the listing invalidates when that date passes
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
                    // Ignore unreadable front-matter during fingerprinting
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

    internal sealed class FolderFingerprintResult
    {
        public FolderFingerprintResult(string fingerprint, DateTime? nextFuturePublishUtc)
        {
            Fingerprint = fingerprint;
            NextFuturePublishUtc = nextFuturePublishUtc;
        }

        public string Fingerprint { get; }
        public DateTime? NextFuturePublishUtc { get; }
    }
}
