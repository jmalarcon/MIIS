using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MIIS.Cli;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Unit tests for <see cref="SiteDiscoverer"/> page and static asset discovery rules,
    /// including dotfile/dotfolder exclusions, <c>.well-known</c> preservation, and project/OS tooling exclusions.
    /// </summary>
    public sealed class SiteDiscovererTests : IDisposable
    {
        private readonly string _siteDir;
        private readonly string _templatesDir;

        public SiteDiscovererTests()
        {
            _siteDir = Path.Combine(Path.GetTempPath(), "miis-discover-test-" + Guid.NewGuid().ToString("N"));
            _templatesDir = Path.Combine(_siteDir, "Templates");
            Directory.CreateDirectory(_siteDir);
            Directory.CreateDirectory(_templatesDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_siteDir))
                Directory.Delete(_siteDir, true);
        }

        [Fact]
        public void DiscoverStaticAssets_ExcludesDotFilesDotDirsAndToolingFiles_PreservesWellKnownAndWebAssets()
        {
            // Should be excluded: dot-prefixed directories (except .well-known)
            WriteFile(".vscode/settings.json", "{}");
            WriteFile(".vscode/extensions.json", "{}");
            WriteFile(".git/config", "[core]");
            WriteFile(".vs/slnx.sqlite", "db");
            WriteFile(".github/workflows/ci.yml", "name: ci");
            WriteFile(".idea/workspace.xml", "<project/>");
            WriteFile("sub/.hidden-dir/file.txt", "secret");

            // Should be excluded: dot-prefixed files
            WriteFile(".gitignore", "bin/");
            WriteFile(".gitattributes", "* text=auto");
            WriteFile(".editorconfig", "root = true");
            WriteFile(".env", "SECRET=1");
            WriteFile(".DS_Store", "mac");
            WriteFile("assets/.DS_Store", "mac");

            // Should be excluded: project and OS tooling files
            WriteFile("jsconfig.json", "{}");
            WriteFile("tsconfig.json", "{}");
            WriteFile("package.json", "{}");
            WriteFile("package-lock.json", "{}");
            WriteFile("pnpm-lock.yaml", "lockfileVersion: 9");
            WriteFile("yarn.lock", "");
            WriteFile("Thumbs.db", "thumbs");
            WriteFile("desktop.ini", "[.ShellClassInfo]");
            WriteFile("Directory.Build.props", "<Project/>");
            WriteFile("Directory.Build.targets", "<Project/>");
            WriteFile("scripts/jsconfig.json", "{}");

            // Should be included: .well-known and normal web assets
            WriteFile(".well-known/security.txt", "Contact: mailto:sec@example.com");
            WriteFile(".well-known/acme-challenge/token123", "token");
            WriteFile("assets/site.css", "body {}");
            WriteFile("scripts/app.js", "console.log('ok');");
            WriteFile("manifest.json", "{}");
            WriteFile("Templates/_common_fonts/font.woff2", "font");
            WriteFile("Templates/main.html", "<html/>"); // excluded as template layout

            List<string> assets = SiteDiscoverer.DiscoverStaticAssets(_siteDir, _templatesDir)
                .Select(p => SiteDiscoverer.GetSiteRelativePath(_siteDir, p).Replace('\\', '/'))
                .ToList();

            Assert.Contains(".well-known/security.txt", assets);
            Assert.Contains(".well-known/acme-challenge/token123", assets);
            Assert.Contains("assets/site.css", assets);
            Assert.Contains("scripts/app.js", assets);
            Assert.Contains("manifest.json", assets);
            Assert.Contains("Templates/_common_fonts/font.woff2", assets);

            Assert.Equal(6, assets.Count);
        }

        [Fact]
        public void DiscoverSourcePages_ExcludesDotFilesAndDotDirs_PreservesWellKnown()
        {
            WriteFile("index.md", "# Home");
            WriteFile(".hidden.md", "# Hidden");
            WriteFile(".vscode/notes.md", "# Notes");
            WriteFile(".github/README.md", "# CI");
            WriteFile(".well-known/security.txt.mdh", "Contact: mailto:sec@example.com");

            List<string> pages = SiteDiscoverer.DiscoverSourcePages(_siteDir, _templatesDir)
                .Select(p => SiteDiscoverer.GetSiteRelativePath(_siteDir, p).Replace('\\', '/'))
                .ToList();

            Assert.Contains("index.md", pages);
            Assert.Contains(".well-known/security.txt.mdh", pages);
            Assert.Equal(2, pages.Count);
        }

        private void WriteFile(string relativePath, string content)
        {
            string fullPath = Path.Combine(_siteDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, content);
        }
    }
}
