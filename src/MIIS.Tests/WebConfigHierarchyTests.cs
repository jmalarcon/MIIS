using System;
using System.Collections.Specialized;
using System.IO;
using MIISHandler.Runtime;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Unit tests for <see cref="WebConfigHierarchy"/> configuration precedence and
    /// <see cref="StaticMIISRuntimeContext"/> path and URL mapping.
    /// </summary>
    public sealed class WebConfigHierarchyTests : IDisposable
    {
        private readonly string _tempRoot;

        /// <summary>Creates an isolated temporary directory for synthetic <c>Web.config</c> fixtures.</summary>
        public WebConfigHierarchyTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "miis-cfg-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        /// <summary>Removes the temporary fixture directory after each test.</summary>
        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }

        /// <summary>
        /// Verifies hierarchical <c>Web.config</c> inheritance: root <c>&lt;appSettings&gt;</c>,
        /// <c>&lt;location path="..."&gt;</c> file overrides, subfolder <c>&lt;add&gt;</c>/<c>&lt;remove&gt;</c>,
        /// <c>&lt;clear /&gt;</c>, and ancestor config file discovery.
        /// </summary>
        [Fact]
        public void HierarchicalWebConfig_OverridesRemoveClearAndLocation()
        {
            File.WriteAllText(Path.Combine(_tempRoot, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""SiteTitle"" value=""Root Site"" />
    <add key=""MIIS:Layout"" value=""main.html"" />
    <add key=""GlobalOnly"" value=""keep-me"" />
    <add key=""ToRemove"" value=""initial"" />
  </appSettings>
  <location path=""special.md"">
    <appSettings>
      <add key=""MIIS:Layout"" value=""special.html"" />
    </appSettings>
  </location>
</configuration>");

            string postsDir = Path.Combine(_tempRoot, "posts");
            Directory.CreateDirectory(postsDir);
            File.WriteAllText(Path.Combine(postsDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Layout"" value=""post.html"" />
    <remove key=""ToRemove"" />
  </appSettings>
</configuration>");

            string deepDir = Path.Combine(postsDir, "isolated");
            Directory.CreateDirectory(deepDir);
            File.WriteAllText(Path.Combine(deepDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <clear />
    <add key=""MIIS:Layout"" value=""clean.html"" />
  </appSettings>
</configuration>");

            var hierarchy = new WebConfigHierarchy(_tempRoot);

            string rootFile = Path.Combine(_tempRoot, "index.md");
            string specialFile = Path.Combine(_tempRoot, "special.md");
            string postFile = Path.Combine(postsDir, "a.md");
            string isolatedFile = Path.Combine(deepDir, "b.md");

            Assert.Equal("main.html", hierarchy.GetValue("MIIS:Layout", rootFile));
            Assert.Equal("initial", hierarchy.GetValue("ToRemove", rootFile));

            // <location path="special.md">
            Assert.Equal("special.html", hierarchy.GetValue("MIIS:Layout", specialFile));
            Assert.Equal("Root Site", hierarchy.GetValue("SiteTitle", specialFile));

            // Subfolder override + <remove>
            Assert.Equal("post.html", hierarchy.GetValue("MIIS:Layout", postFile));
            Assert.Equal("Root Site", hierarchy.GetValue("SiteTitle", postFile));
            Assert.Equal("fallback", hierarchy.GetValue("ToRemove", postFile, "fallback"));

            // Subfolder <clear />
            Assert.Equal("clean.html", hierarchy.GetValue("MIIS:Layout", isolatedFile));
            Assert.Equal(string.Empty, hierarchy.GetValue("SiteTitle", isolatedFile));

            // Ancestor config files
            var ancestors = hierarchy.GetAncestorConfigFiles(postFile);
            Assert.Equal(2, ancestors.Count);
        }

        /// <summary>
        /// Verifies <see cref="StaticMIISRuntimeContext"/> normalization of <c>BaseUrl</c>, <c>BasePath</c>,
        /// <c>MapPath</c> (<c>~/</c>, <c>/</c>, <c>./</c>, <c>../</c>), <c>ToAbsoluteUrl</c>, and <c>TransformVirtualPaths</c>.
        /// </summary>
        [Fact]
        public void StaticRuntimeContext_MapsVirtualAndRelativePathsCorrectly()
        {
            string postsDir = Path.Combine(_tempRoot, "posts");
            Directory.CreateDirectory(postsDir);
            string postFile = Path.Combine(postsDir, "hello.md");
            File.WriteAllText(postFile, "# hi");

            var ctx = new StaticMIISRuntimeContext(_tempRoot, "https://example.com/", "/docs");
            ctx.SetCurrentPage(postFile);

            Assert.Equal("https://example.com", ctx.BaseUrl);
            Assert.Equal("example.com", ctx.Domain);
            Assert.Equal("/docs/", ctx.BasePath);
            Assert.Equal("/docs/posts/hello.md", ctx.CurrentRequestRawUrl);

            Assert.Equal(Path.Combine(_tempRoot, "Templates", "main.html"), ctx.MapPath("~/Templates/main.html", postFile));
            Assert.Equal(Path.Combine(_tempRoot, "toc.md"), ctx.MapPath("/toc.md", postFile));
            Assert.Equal(Path.Combine(postsDir, "sub.md"), ctx.MapPath("./sub.md", postFile));
            Assert.Equal(Path.Combine(_tempRoot, "raw.mdh"), ctx.MapPath("../raw.mdh", postFile));

            Assert.Equal("/docs/CSS/site.css", ctx.ToAbsoluteUrl("~/CSS/site.css"));
            Assert.Equal("/docs/posts/img/a.png", ctx.ToAbsoluteUrl("img/a.png"));
            Assert.Equal("href=\"/docs/a\" src=\"/docs/b\"", ctx.TransformVirtualPaths("href=\"~/a\" src=\"%7E/b\""));
        }

        /// <summary>
        /// Verifies <see cref="StaticMIISRuntimeContext.GetConfigValue"/> scopes <c>Web.config</c> lookup to the active page
        /// (matching IIS <c>WebConfigurationManager.AppSettings</c> request scoping) and falls back to <c>currentFilePath</c>
        /// when no active page is set.
        /// </summary>
        [Fact]
        public void StaticRuntimeContext_GetConfigValue_PrefersActivePageAndFallsBackWhenNull()
        {
            string postsDir = Path.Combine(_tempRoot, "posts");
            string authorsDir = Path.Combine(_tempRoot, "_data", "authors");
            Directory.CreateDirectory(postsDir);
            Directory.CreateDirectory(authorsDir);

            File.WriteAllText(Path.Combine(postsDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Layout"" value=""post.html"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(authorsDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Published"" value=""false"" />
    <add key=""MIIS:Layout"" value=""author.html"" />
  </appSettings>
</configuration>");

            string postFile = Path.Combine(postsDir, "article.md");
            string authorFile = Path.Combine(authorsDir, "self.md");
            File.WriteAllText(postFile, "# Article");
            File.WriteAllText(authorFile, "# Author");

            var ctx = new StaticMIISRuntimeContext(_tempRoot);

            // No active page set -> falls back to currentFilePath
            Assert.Equal("false", ctx.GetConfigValue("MIIS:Published", authorFile, "1"));
            Assert.Equal("author.html", ctx.GetConfigValue("MIIS:Layout", authorFile));

            // Active page in posts/ -> ignores _data/authors/Web.config overrides
            ctx.SetCurrentPage(postFile);
            Assert.Equal("1", ctx.GetConfigValue("MIIS:Published", authorFile, "1"));
            Assert.Equal("post.html", ctx.GetConfigValue("MIIS:Layout", authorFile));

            // Active page cleared -> falls back to currentFilePath again
            ctx.SetCurrentPage(null);
            Assert.Equal("false", ctx.GetConfigValue("MIIS:Published", authorFile, "1"));
            Assert.Equal("author.html", ctx.GetConfigValue("MIIS:Layout", authorFile));
        }

        /// <summary>
        /// Verifies <see cref="StaticMIISRuntimeContext.ToAbsoluteUrl"/> resolves relative paths against the owning
        /// page directory (<see cref="StaticMIISRuntimeContext.CurrentPageDirectoryUrl"/>) on flat-file variant URLs
        /// while preserving <c>~/</c> and explicit <c>currentLocalPath</c> overrides.
        /// </summary>
        [Fact]
        public void StaticRuntimeContext_ToAbsoluteUrl_AnchorsToOwningPageDirectoryOnVariantUrls()
        {
            string postsDir = Path.Combine(_tempRoot, "posts");
            Directory.CreateDirectory(postsDir);
            string indexFile = Path.Combine(postsDir, "index.md");
            File.WriteAllText(indexFile, "# Index");

            var ctx = new StaticMIISRuntimeContext(_tempRoot, "https://example.com/", "/docs");
            var qs = new NameValueCollection { ["page"] = "2" };
            ctx.SetCurrentPage(indexFile, "/docs/posts/page/2.html", qs);

            Assert.Equal("/docs/posts/images/pic.webp", ctx.ToAbsoluteUrl("images/pic.webp"));
            Assert.Equal("/docs/images/site.png", ctx.ToAbsoluteUrl("~/images/site.png"));
            Assert.Equal("/docs/custom/sub/images/pic.webp", ctx.ToAbsoluteUrl("images/pic.webp", "/docs/custom/sub/page.html"));
        }
    }
}
