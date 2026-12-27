using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MIISHandler;

namespace MIIS.Cli
{
    /// <summary>
    /// Discovers renderable MIIS pages (.md/.mdh) and static assets within a site directory,
    /// respecting MIIS conventions (TemplatesBasePath, "_" prefix exclusions, project/config exclusions).
    /// </summary>
    public static class SiteDiscoverer
    {
        private static readonly HashSet<string> IgnoredDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", "Properties", ".git", ".vs", "node_modules"
        };

        private static readonly HashSet<string> IgnoredAssetExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".md", ".mdh", ".cs", ".csproj", ".user", ".pdb", ".config", ".sln", ".suo"
        };

        private static readonly HashSet<string> TemplateLayoutExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".html", ".htm"
        };

        public static List<string> DiscoverSourcePages(string siteRoot, string templatesPhysicalRoot)
        {
            string fullRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTemplates = NormalizeDir(templatesPhysicalRoot);
            var pages = new List<string>();

            WalkForPages(fullRoot, fullTemplates, pages);
            pages.Sort(StringComparer.OrdinalIgnoreCase);
            return pages;
        }

        public static List<string> DiscoverStaticAssets(string siteRoot, string templatesPhysicalRoot)
        {
            string fullRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTemplates = NormalizeDir(templatesPhysicalRoot);
            var assets = new List<string>();

            WalkForAssets(fullRoot, fullTemplates, false, assets);
            assets.Sort(StringComparer.OrdinalIgnoreCase);
            return assets;
        }

        public static string GetOutputRelativePath(string siteRoot, string sourceFilePath, string mimeType = "text/html")
        {
            string rel = GetSiteRelativePath(siteRoot, sourceFilePath);
            string dir = Path.GetDirectoryName(rel) ?? string.Empty;
            string nameNoExt = Path.GetFileNameWithoutExtension(rel);
            string ext = MapMimeToExtension(mimeType);
            return string.IsNullOrEmpty(dir) ? nameNoExt + ext : Path.Combine(dir, nameNoExt + ext);
        }

        public static string GetSiteRelativePath(string siteRoot, string fullPath)
        {
            string rootWithSep = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(fullPath);

            if (full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                return full.Substring(rootWithSep.Length);

            return Path.GetFileName(full);
        }

        private static void WalkForPages(string currentDir, string templatesRoot, List<string> pages)
        {
            if (templatesRoot != null && string.Equals(currentDir, templatesRoot, StringComparison.OrdinalIgnoreCase))
                return;

            foreach (string file in Directory.GetFiles(currentDir))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.StartsWith("_", StringComparison.Ordinal))
                    continue;

                string ext = Path.GetExtension(fileName).ToLowerInvariant();
                if (ext == MarkdownFile.MARKDOWN_DEF_EXT || ext == MarkdownFile.HTML_EXT)
                    pages.Add(Path.GetFullPath(file));
            }

            foreach (string subDir in Directory.GetDirectories(currentDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(dirName) || dirName.StartsWith("_", StringComparison.Ordinal) || IgnoredDirNames.Contains(dirName))
                    continue;

                WalkForPages(subDir, templatesRoot, pages);
            }
        }

        private static void WalkForAssets(string currentDir, string templatesRoot, bool insideTemplates, List<string> assets)
        {
            bool isTemplatesNow = insideTemplates ||
                (templatesRoot != null && string.Equals(currentDir, templatesRoot, StringComparison.OrdinalIgnoreCase));

            foreach (string file in Directory.GetFiles(currentDir))
            {
                string fileName = Path.GetFileName(file);
                string ext = Path.GetExtension(fileName).ToLowerInvariant();

                if (IgnoredAssetExtensions.Contains(ext))
                    continue;

                if (isTemplatesNow && TemplateLayoutExtensions.Contains(ext))
                    continue;

                assets.Add(Path.GetFullPath(file));
            }

            foreach (string subDir in Directory.GetDirectories(currentDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(dirName) || IgnoredDirNames.Contains(dirName))
                    continue;

                // Inside Templates, keep asset folders like _common_fonts; outside Templates, skip "_" folders like _data
                if (!isTemplatesNow && dirName.StartsWith("_", StringComparison.Ordinal))
                    continue;

                WalkForAssets(subDir, templatesRoot, isTemplatesNow, assets);
            }
        }

        private static string MapMimeToExtension(string mimeType)
        {
            if (string.IsNullOrWhiteSpace(mimeType))
                return ".html";

            string m = mimeType.Trim().ToLowerInvariant();
            if (m.Contains("xml")) return ".xml";
            if (m.Contains("json")) return ".json";
            if (m == "text/plain") return ".txt";
            return ".html";
        }

        private static string NormalizeDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
