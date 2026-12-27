using System.Collections.Generic;
using System.IO;

namespace MIIS.Cli
{
    public sealed class BuildOptions
    {
        public string SourceDir { get; set; }
        public string OutputDir { get; set; }
        public string BaseUrl { get; set; } = "http://localhost";
        public string BasePath { get; set; } = "/";
        public List<string> ExtensionDirectories { get; } = new List<string>();
        public string CacheFilePath { get; set; }
        public bool Clean { get; set; }
        public bool CopyAssets { get; set; } = true;
        public bool Verbose { get; set; }

        public string ResolvedCacheFilePath =>
            !string.IsNullOrWhiteSpace(CacheFilePath)
                ? Path.GetFullPath(CacheFilePath)
                : Path.Combine(Path.GetFullPath(OutputDir), ".miis-cache.json");
    }
}
