using System;
using System.Collections.Generic;
using System.IO;
using MIISHandler;
using MIISHandler.Runtime;

namespace MIIS.Cli
{
    /// <summary>
    /// Discovers renderable MIIS pages (<c>.md</c>/<c>.mdh</c>) and static assets within a site directory,
    /// respecting MIIS conventions (<c>TemplatesBasePath</c>, <c>_</c>-prefixed exclusions, and ASP.NET project/config exclusions).
    /// </summary>
    public static class SiteDiscoverer
    {
        private static readonly HashSet<string> IgnoredDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", "Properties", "node_modules"
        };

        private static readonly HashSet<string> AllowedDotDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".well-known"
        };

        private static readonly HashSet<string> IgnoredAssetExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".md", ".mdh", ".cs", ".csproj", ".user", ".pdb", ".config", ".sln", ".suo"
        };

        private static readonly HashSet<string> IgnoredAssetFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "jsconfig.json",
            "tsconfig.json",
            "package.json",
            "package-lock.json",
            "pnpm-lock.yaml",
            "yarn.lock",
            "Thumbs.db",
            "desktop.ini",
            "Directory.Build.props",
            "Directory.Build.targets"
        };

        private static readonly HashSet<string> TemplateLayoutExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".html", ".htm"
        };

        /// <summary>
        /// Recursively discovers all candidate <c>.md</c> and <c>.mdh</c> source pages under <paramref name="siteRoot"/>,
        /// skipping <paramref name="templatesPhysicalRoot"/>, ignored build/VCS folders, and <c>_</c>-prefixed directories (such as <c>_data/</c>).
        /// Files whose names start with <c>_</c> are discovered (matching IIS) unless they set <c>Published: false</c> or <c>IsComponent: true</c>.
        /// </summary>
        public static List<string> DiscoverSourcePages(string siteRoot, string templatesPhysicalRoot)
        {
            string fullRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTemplates = NormalizeDir(templatesPhysicalRoot);
            var pages = new List<string>();

            WalkForPages(fullRoot, fullTemplates, pages);
            pages.Sort(StringComparer.OrdinalIgnoreCase);
            return pages;
        }

        /// <summary>
        /// Recursively discovers static asset files (CSS, JS, images, fonts, etc.) to copy to the output directory,
        /// excluding MIIS source pages, ASP.NET build/config files, and <c>.html</c>/<c>.htm</c> layout files inside <paramref name="templatesPhysicalRoot"/>.
        /// </summary>
        public static List<string> DiscoverStaticAssets(string siteRoot, string templatesPhysicalRoot)
        {
            string fullRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullTemplates = NormalizeDir(templatesPhysicalRoot);
            var assets = new List<string>();

            WalkForAssets(fullRoot, fullTemplates, false, assets);
            assets.Sort(StringComparer.OrdinalIgnoreCase);
            return assets;
        }

        /// <summary>
        /// Computes the output-relative file path for a rendered page, mapping its Front-Matter <paramref name="mimeType"/>
        /// to the corresponding extension via <see cref="VirtualPathHelper.ReplaceMiisExtension"/> (de-duplicating existing extensions).
        /// </summary>
        public static string GetOutputRelativePath(string siteRoot, string sourceFilePath, string mimeType = "text/html")
        {
            string rel = GetSiteRelativePath(siteRoot, sourceFilePath);
            string dir = Path.GetDirectoryName(rel) ?? string.Empty;
            string outFileName = VirtualPathHelper.ReplaceMiisExtension(Path.GetFileName(rel), mimeType);
            return string.IsNullOrEmpty(dir) ? outFileName : Path.Combine(dir, outFileName);
        }

        /// <summary>Returns the path of <paramref name="fullPath"/> relative to <paramref name="siteRoot"/>.</summary>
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
                if (IsIgnoredDotFile(fileName))
                    continue;

                string ext = Path.GetExtension(fileName).ToLowerInvariant();
                if (ext == MarkdownFile.MARKDOWN_DEF_EXT || ext == MarkdownFile.HTML_EXT)
                    pages.Add(Path.GetFullPath(file));
            }

            foreach (string subDir in Directory.GetDirectories(currentDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(dirName) || dirName.StartsWith("_", StringComparison.Ordinal) || IsIgnoredDirectory(dirName))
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
                if (IsIgnoredDotFile(fileName) || IgnoredAssetFileNames.Contains(fileName))
                    continue;

                string ext = Path.GetExtension(fileName).ToLowerInvariant();

                if (IgnoredAssetExtensions.Contains(ext))
                    continue;

                // Layout and $include HTML files inside Templates/ are consumed at build time and should not be published as raw assets.
                if (isTemplatesNow && TemplateLayoutExtensions.Contains(ext))
                    continue;

                assets.Add(Path.GetFullPath(file));
            }

            foreach (string subDir in Directory.GetDirectories(currentDir))
            {
                string dirName = Path.GetFileName(subDir);
                if (IsIgnoredDirectory(dirName))
                    continue;

                // Inside Templates, keep "_" asset folders (e.g. _common_fonts); outside Templates, skip "_" data folders (e.g. _data).
                if (!isTemplatesNow && dirName.StartsWith("_", StringComparison.Ordinal))
                    continue;

                WalkForAssets(subDir, templatesRoot, isTemplatesNow, assets);
            }
        }

        private static bool IsIgnoredDirectory(string dirName)
        {
            if (string.IsNullOrEmpty(dirName) || IgnoredDirNames.Contains(dirName))
                return true;

            if (dirName.StartsWith(".", StringComparison.Ordinal) && !AllowedDotDirNames.Contains(dirName))
                return true;

            return false;
        }

        private static bool IsIgnoredDotFile(string fileName)
        {
            return string.IsNullOrEmpty(fileName) || fileName.StartsWith(".", StringComparison.Ordinal);
        }

        private static string NormalizeDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
