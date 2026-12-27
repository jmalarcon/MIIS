using System.Collections.Generic;
using System.IO;

namespace MIIS.Cli
{
    /// <summary>
    /// Configuration options for a <see cref="StaticSiteBuilder"/> static site generation run.
    /// </summary>
    public sealed class BuildOptions
    {
        /// <summary>Physical root directory of the source MIIS site (required).</summary>
        public string SourceDir { get; set; }

        /// <summary>Physical directory where generated static files and assets will be written (required).</summary>
        public string OutputDir { get; set; }

        /// <summary>Absolute base URL (scheme + host) used for <c>{{baseurl}}</c>, <c>{{domain}}</c>, and <c>absolute_url</c>.</summary>
        public string BaseUrl { get; set; } = "http://localhost";

        /// <summary>Virtual root path substituted for <c>~/</c> links (defaults to <c>/</c>).</summary>
        public string BasePath { get; set; } = "/";

        /// <summary>Additional directories to scan for custom MIIS extension DLLs beyond the CLI directory and site <c>bin/</c>.</summary>
        public List<string> ExtensionDirectories { get; } = new List<string>();

        /// <summary>Optional custom path for the incremental build manifest; defaults to <c>&lt;OutputDir&gt;/.miis-cache.json</c>.</summary>
        public string CacheFilePath { get; set; }

        /// <summary>When <c>true</c>, ignores any existing build manifest and forces a full rebuild of all pages and assets.</summary>
        public bool Clean { get; set; }

        /// <summary>When <c>true</c> (default), copies non-page static assets (CSS, JS, images, fonts) to <see cref="OutputDir"/>.</summary>
        public bool CopyAssets { get; set; } = true;

        /// <summary>When <c>true</c>, logs per-page render, skip, invalidation, delete, and asset actions.</summary>
        public bool Verbose { get; set; }

        /// <summary>Resolves the effective full path of the incremental build manifest file.</summary>
        public string ResolvedCacheFilePath =>
            !string.IsNullOrWhiteSpace(CacheFilePath)
                ? Path.GetFullPath(CacheFilePath)
                : Path.Combine(Path.GetFullPath(OutputDir), ".miis-cache.json");
    }
}
