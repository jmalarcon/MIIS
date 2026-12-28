using System;
using System.Collections.Generic;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Host-independent virtual path helpers that work identically with or without <c>HttpRuntime</c>.
    /// Needed because <c>System.Web.VirtualPathUtility.ToAbsolute</c> throws when
    /// <c>HttpRuntime.AppDomainAppVirtualPath</c> is <c>null</c> in CLI/headless mode.
    /// </summary>
    public static class VirtualPathHelper
    {
        /// <summary>Ensures <paramref name="virtualPath"/> ends with a forward slash (<c>/</c>).</summary>
        public static string AppendTrailingSlash(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath))
                return "/";

            return virtualPath.EndsWith("/", StringComparison.Ordinal) ? virtualPath : virtualPath + "/";
        }

        /// <summary>Removes a trailing forward slash from <paramref name="virtualPath"/>.</summary>
        public static string RemoveTrailingSlash(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath))
                return string.Empty;

            if (virtualPath == "/" || virtualPath == "~/")
                return virtualPath == "/" ? string.Empty : "~";

            return virtualPath.EndsWith("/", StringComparison.Ordinal)
                ? virtualPath.Substring(0, virtualPath.Length - 1)
                : virtualPath;
        }

        /// <summary>
        /// Returns the directory portion of <paramref name="virtualPath"/> including its trailing slash,
        /// or <c>/</c> if no slash is present.
        /// </summary>
        public static string GetDirectory(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath))
                return "/";

            string normalized = virtualPath.Replace('\\', '/');
            int lastSlash = normalized.LastIndexOf('/');
            if (lastSlash < 0)
                return "/";

            return normalized.Substring(0, lastSlash + 1);
        }

        /// <summary>
        /// Combines a base virtual directory (e.g. <c>/posts/</c> or <c>~/Templates/readthedocs/</c>)
        /// with a relative or rooted path and resolves <c>.</c> and <c>..</c> segments.
        /// </summary>
        public static string Combine(string baseDirectory, string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
                return baseDirectory ?? "/";

            string rel = relativePath.Replace('\\', '/');

            if (rel.StartsWith("~/", StringComparison.Ordinal))
                return NormalizeSegments("~/", rel.Substring(2));

            if (rel.StartsWith("/", StringComparison.Ordinal))
                return NormalizeSegments("/", rel.Substring(1));

            string baseDir = (baseDirectory ?? "/").Replace('\\', '/');
            string prefix = "/";
            string baseBody = baseDir;

            if (baseDir.StartsWith("~/", StringComparison.Ordinal))
            {
                prefix = "~/";
                baseBody = baseDir.Substring(2);
            }
            else if (baseDir.StartsWith("/", StringComparison.Ordinal))
            {
                prefix = "/";
                baseBody = baseDir.Substring(1);
            }

            if (!string.IsNullOrEmpty(baseBody) && !baseBody.EndsWith("/", StringComparison.Ordinal))
                baseBody += "/";

            return NormalizeSegments(prefix, baseBody + rel);
        }

        /// <summary>
        /// Maps a Front-Matter MIME type to the corresponding static output file extension (with leading dot).
        /// Single source of truth shared between <c>MIISHandler</c> (Liquid fields in static mode) and <c>MIIS.Cli</c> (output file emission).
        /// </summary>
        /// <param name="mimeType">Front-Matter MIME type (e.g. <c>text/html</c>, <c>application/atom+xml</c>, <c>text/plain</c>).</param>
        /// <returns>Output file extension including leading dot (<c>.html</c>, <c>.xml</c>, <c>.json</c>, or <c>.txt</c>).</returns>
        public static string MapMimeToExtension(string mimeType)
        {
            if (string.IsNullOrWhiteSpace(mimeType))
                return ".html";

            string m = mimeType.Trim().ToLowerInvariant();
            if (m.Contains("xml")) return ".xml";
            if (m.Contains("json")) return ".json";
            if (m == "text/plain") return ".txt";
            return ".html";
        }

        /// <summary>
        /// Replaces a trailing MIIS source extension (<c>.md</c> or <c>.mdh</c>) on a URL path with the mapped static
        /// output extension for <paramref name="mimeType"/>, preserving any query string or fragment suffix.
        /// Directory URLs (such as <c>/</c> or <c>/posts/</c>) are returned unchanged.
        /// </summary>
        public static string ReplaceMiisExtension(string url, string mimeType)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            int suffixIdx = url.IndexOfAny(new[] { '?', '#' });
            string pathPart = suffixIdx >= 0 ? url.Substring(0, suffixIdx) : url;
            string suffixPart = suffixIdx >= 0 ? url.Substring(suffixIdx) : string.Empty;

            if (pathPart.EndsWith(MarkdownFile.MARKDOWN_DEF_EXT, StringComparison.OrdinalIgnoreCase))
            {
                return pathPart.Substring(0, pathPart.Length - MarkdownFile.MARKDOWN_DEF_EXT.Length)
                    + MapMimeToExtension(mimeType)
                    + suffixPart;
            }

            if (pathPart.EndsWith(MarkdownFile.HTML_EXT, StringComparison.OrdinalIgnoreCase))
            {
                return pathPart.Substring(0, pathPart.Length - MarkdownFile.HTML_EXT.Length)
                    + MapMimeToExtension(mimeType)
                    + suffixPart;
            }

            return url;
        }

        /// <summary>Resolves <c>.</c> and <c>..</c> path segments while preserving the root prefix and trailing slash.</summary>
        private static string NormalizeSegments(string prefix, string pathBody)
        {
            bool trailingSlash = pathBody.EndsWith("/", StringComparison.Ordinal);
            string[] parts = pathBody.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var stack = new Stack<string>();

            foreach (string part in parts)
            {
                if (part == ".")
                    continue;
                if (part == "..")
                {
                    // Clamp at site root rather than throwing on excess ".." segments.
                    if (stack.Count > 0)
                        stack.Pop();
                    continue;
                }
                stack.Push(part);
            }

            string[] resolved = stack.ToArray();
            Array.Reverse(resolved);
            string joined = string.Join("/", resolved);
            if (trailingSlash && joined.Length > 0)
                joined += "/";

            return prefix + joined;
        }
    }
}
