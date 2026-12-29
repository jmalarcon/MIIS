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

        private static readonly Dictionary<string, string[]> CompatibleExtensions =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [".xsl"] = new[] { ".xsl", ".xslt" },
                [".html"] = new[] { ".html", ".htm" },
                [".xml"] = new[] { ".xml", ".rss", ".atom" },
                [".yml"] = new[] { ".yml", ".yaml" },
                [".js"] = new[] { ".js", ".mjs" }
            };

        /// <summary>
        /// Maps a Front-Matter MIME type to the corresponding static output file extension (with leading dot).
        /// Single source of truth shared between <c>MIISHandler</c> (Liquid fields in static mode) and <c>MIIS.Cli</c> (output file emission).
        /// </summary>
        /// <param name="mimeType">Front-Matter MIME type (e.g. <c>text/html</c>, <c>application/atom+xml</c>, <c>application/xslt+xml</c>, <c>text/plain</c>).</param>
        /// <returns>Output file extension including leading dot (e.g. <c>.html</c>, <c>.xml</c>, <c>.xsl</c>, <c>.svg</c>, <c>.json</c>, <c>.txt</c>).</returns>
        public static string MapMimeToExtension(string mimeType)
        {
            if (string.IsNullOrWhiteSpace(mimeType))
                return ".html";

            string m = mimeType.Trim().ToLowerInvariant();
            int semi = m.IndexOf(';');
            if (semi >= 0)
                m = m.Substring(0, semi).Trim();

            switch (m)
            {
                case "application/xslt+xml":
                case "text/xsl":
                case "application/xsl":
                    return ".xsl";
                case "image/svg+xml":
                    return ".svg";
                case "application/xhtml+xml":
                case "text/html":
                    return ".html";
                case "text/css":
                    return ".css";
                case "application/javascript":
                case "text/javascript":
                case "application/x-javascript":
                    return ".js";
                case "text/csv":
                    return ".csv";
                case "text/yaml":
                case "application/yaml":
                case "application/x-yaml":
                    return ".yml";
                case "text/plain":
                    return ".txt";
            }

            if (m.Contains("xml")) return ".xml";
            if (m.Contains("json")) return ".json";
            return ".html";
        }

        /// <summary>
        /// Removes a trailing <c>.html</c> extension from a URL path while preserving any query string or fragment.
        /// Non-HTML extensions (e.g. <c>.xml</c>, <c>.json</c>, <c>.txt</c>) and directory URLs are returned unchanged.
        /// </summary>
        public static string StripHtmlExtension(string url)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            int suffixIdx = url.IndexOfAny(new[] { '?', '#' });
            string pathPart = suffixIdx >= 0 ? url.Substring(0, suffixIdx) : url;
            string suffixPart = suffixIdx >= 0 ? url.Substring(suffixIdx) : string.Empty;

            if (pathPart.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                return pathPart.Substring(0, pathPart.Length - ".html".Length) + suffixPart;

            return url;
        }

        /// <summary>
        /// Replaces a trailing MIIS source extension (<c>.md</c> or <c>.mdh</c>) on a URL path or filename with the mapped static
        /// output extension for <paramref name="mimeType"/>, de-duplicating when the stem already ends with the mapped extension
        /// or a MIME-compatible alias (e.g. <c>sitemap.xml.mdh</c> -> <c>sitemap.xml</c>, <c>sitemap.xslt.mdh</c> -> <c>sitemap.xslt</c>),
        /// and preserving any query string or fragment suffix.
        /// When <paramref name="omitHtmlExtension"/> is <c>true</c>, trailing <c>.html</c> is omitted from the resulting URL while
        /// non-HTML extensions (<c>.xml</c>, <c>.json</c>, <c>.txt</c>, etc.) are preserved.
        /// Directory URLs (such as <c>/</c> or <c>/posts/</c>) are returned unchanged.
        /// </summary>
        public static string ReplaceMiisExtension(string url, string mimeType, bool omitHtmlExtension = false)
        {
            if (string.IsNullOrEmpty(url))
                return url;

            int suffixIdx = url.IndexOfAny(new[] { '?', '#' });
            string pathPart = suffixIdx >= 0 ? url.Substring(0, suffixIdx) : url;
            string suffixPart = suffixIdx >= 0 ? url.Substring(suffixIdx) : string.Empty;

            string mappedPath = null;
            if (pathPart.EndsWith(MarkdownFile.MARKDOWN_DEF_EXT, StringComparison.OrdinalIgnoreCase))
            {
                string stem = pathPart.Substring(0, pathPart.Length - MarkdownFile.MARKDOWN_DEF_EXT.Length);
                mappedPath = AppendOutputExtension(stem, mimeType);
            }
            else if (pathPart.EndsWith(MarkdownFile.HTML_EXT, StringComparison.OrdinalIgnoreCase))
            {
                string stem = pathPart.Substring(0, pathPart.Length - MarkdownFile.HTML_EXT.Length);
                mappedPath = AppendOutputExtension(stem, mimeType);
            }

            if (mappedPath != null)
            {
                if (omitHtmlExtension)
                    mappedPath = StripHtmlExtension(mappedPath);
                return mappedPath + suffixPart;
            }

            return omitHtmlExtension ? StripHtmlExtension(url) : url;
        }

        /// <summary>
        /// Appends the mapped static output extension for <paramref name="mimeType"/> to <paramref name="stem"/>
        /// unless its filename already ends with the mapped extension or a MIME-compatible alias.
        /// </summary>
        private static string AppendOutputExtension(string stem, string mimeType)
        {
            string mappedExt = MapMimeToExtension(mimeType);
            int lastSlash = stem.LastIndexOfAny(new[] { '/', '\\' });
            string fileNameStem = lastSlash >= 0 ? stem.Substring(lastSlash + 1) : stem;

            if (CompatibleExtensions.TryGetValue(mappedExt, out string[] candidates))
            {
                foreach (string candidate in candidates)
                {
                    if (fileNameStem.Length > candidate.Length
                        && fileNameStem.EndsWith(candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        return stem;
                    }
                }
            }
            else if (fileNameStem.Length > mappedExt.Length
                && fileNameStem.EndsWith(mappedExt, StringComparison.OrdinalIgnoreCase))
            {
                return stem;
            }

            return stem + mappedExt;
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
