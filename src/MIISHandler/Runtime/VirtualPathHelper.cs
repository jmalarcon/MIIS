using System;
using System.Collections.Generic;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Host-independent virtual path helpers that work identically with or without HttpRuntime.
    /// </summary>
    public static class VirtualPathHelper
    {
        public static string AppendTrailingSlash(string virtualPath)
        {
            if (string.IsNullOrEmpty(virtualPath))
                return "/";

            return virtualPath.EndsWith("/", StringComparison.Ordinal) ? virtualPath : virtualPath + "/";
        }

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
        /// Combines a base virtual directory (e.g. "/posts/" or "~/Templates/readthedocs/")
        /// with a relative or rooted path and resolves "." / ".." segments.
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
