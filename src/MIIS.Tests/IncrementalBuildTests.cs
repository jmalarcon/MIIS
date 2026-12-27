using System;
using System.IO;
using MIIS.Cli;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Integration tests for <see cref="StaticSiteBuilder"/> incremental builds, dependency invalidation
    /// (templates, includes, components, folder listings, subfolder <c>Web.config</c>, probed <c>*fragments</c>),
    /// MIME-based output extensions, and stale output cleanup.
    /// </summary>
    public sealed class IncrementalBuildTests : IDisposable
    {
        private readonly string _workDir;
        private readonly string _siteDir;
        private readonly string _outDir;

        /// <summary>Creates an isolated temporary MIIS mini-site fixture before each test.</summary>
        public IncrementalBuildTests()
        {
            _workDir = Path.Combine(Path.GetTempPath(), "miis-inc-test-" + Guid.NewGuid().ToString("N"));
            _siteDir = Path.Combine(_workDir, "site");
            _outDir = Path.Combine(_workDir, "out");
            CreateMiniSite();
        }

        /// <summary>Cleans up the temporary mini-site and build output directories.</summary>
        public void Dispose()
        {
            if (Directory.Exists(_workDir))
                Directory.Delete(_workDir, true);
        }

        /// <summary>Populates a minimal MIIS site exercising layouts, includes, components, fragments, FPFs, raw pages, assets, and folder listings.</summary>
        private void CreateMiniSite()
        {
            Directory.CreateDirectory(Path.Combine(_siteDir, "Templates", "basic", "includes"));
            Directory.CreateDirectory(Path.Combine(_siteDir, "Templates", "basic", "components"));
            Directory.CreateDirectory(Path.Combine(_siteDir, "Templates", "basic", "css"));
            Directory.CreateDirectory(Path.Combine(_siteDir, "posts"));
            Directory.CreateDirectory(Path.Combine(_siteDir, "assets"));

            File.WriteAllText(Path.Combine(_siteDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""SiteTitle"" value=""MiniSite"" />
    <add key=""MIIS:TemplateName"" value=""basic"" />
    <add key=""MIIS:Layout"" value=""main.html"" />
    <add key=""MIIS:toc"" value=""~/toc.md"" />
    <add key=""MIIS:Caching"" value=""false"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "Templates", "basic", "includes", "header.html"),
                "<header>{{SiteTitle}}</header>");
            File.WriteAllText(Path.Combine(_siteDir, "Templates", "basic", "main.html"),
                "<html><body>{{$includes/header.html}}<nav>{{toc}}</nav><aside>{{*-side}}</aside><main>{{content}}</main></body></html>");
            File.WriteAllText(Path.Combine(_siteDir, "Templates", "basic", "components", "box.html"),
                "<div class=\"box\"><h3>{{heading}}</h3>{{content}}</div>");
            File.WriteAllText(Path.Combine(_siteDir, "Templates", "basic", "css", "style.css"),
                "body { color: #111; }");
            File.WriteAllText(Path.Combine(_siteDir, "assets", "logo.txt"), "logo-bytes");

            File.WriteAllText(Path.Combine(_siteDir, "toc.md"), "---\nPublished: false\n---\n- Home");
            File.WriteAllText(Path.Combine(_siteDir, "comp.md"),
                "---\nPublished: false\nIsComponent: true\nlayout: components/box.html\nheading: Box Title\n---\nBox body");

            File.WriteAllText(Path.Combine(_siteDir, "index.md"),
                "---\ntitle: Home\nbox: comp.md\n---\n# Welcome\n{{box}}");
            File.WriteAllText(Path.Combine(_siteDir, "about.md"),
                "---\ntitle: About\n---\n# About page");
            File.WriteAllText(Path.Combine(_siteDir, "rawpage.mdh"),
                "---\nTemplateName: raw\n---\n<p>Raw content</p>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
  </appSettings>
</configuration>");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"),
                "---\ntitle: Blog\n---\n{% for p in posts %}- {{p.title}}\n{% endfor %}");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "post1.md"),
                "---\ntitle: First Post\ndate: 2024-01-01\n---\nHello 1");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "post2.md"),
                "---\ntitle: Second Post\ndate: 2024-02-01\n---\nHello 2");
        }

        /// <summary>Runs <see cref="StaticSiteBuilder.Build"/> against the temporary mini-site.</summary>
        private BuildResult RunBuild(bool clean = false)
        {
            var builder = new StaticSiteBuilder();
            return builder.Build(new BuildOptions
            {
                SourceDir = _siteDir,
                OutputDir = _outDir,
                Clean = clean
            });
        }

        /// <summary>Verifies an initial full build writes expected outputs and a subsequent unchanged run skips all pages and assets.</summary>
        [Fact]
        public void FullBuild_ThenNoOp_SkipsAllPagesAndAssets()
        {
            BuildResult r1 = RunBuild();
            Assert.True(r1.Success);
            Assert.Equal(6, r1.RenderedPages.Count); // index, about, rawpage, posts/index, post1, post2
            Assert.Equal(2, r1.UnpublishedPages.Count); // toc.md, comp.md
            Assert.Equal(2, r1.AssetsCopied); // Templates/basic/css/style.css, assets/logo.txt
            Assert.False(File.Exists(Path.Combine(_outDir, "toc.html")));
            Assert.False(File.Exists(Path.Combine(_outDir, "comp.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, ".miis-cache.json")));

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Empty(r2.RenderedPages);
            Assert.Equal(6, r2.SkippedPages.Count);
            Assert.Equal(0, r2.AssetsCopied);
            Assert.Equal(2, r2.AssetsSkipped);
        }

        /// <summary>Verifies editing a single leaf page rebuilds only that page and skips all others.</summary>
        [Fact]
        public void EditLeafPage_RebuildsOnlyThatPage()
        {
            RunBuild();

            File.WriteAllText(Path.Combine(_siteDir, "about.md"), "---\ntitle: About v2\n---\n# Updated About");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Single(r2.RenderedPages);
            Assert.Equal("about.md", r2.RenderedPages[0]);
            Assert.Equal(5, r2.SkippedPages.Count);
            Assert.Contains("Updated About", File.ReadAllText(Path.Combine(_outDir, "about.html")));
        }

        /// <summary>Verifies editing a template <c>$include</c> rebuilds every page using that template while skipping <c>TemplateName: raw</c> pages.</summary>
        [Fact]
        public void EditTemplateInclude_RebuildsOnlyPagesUsingTemplate_SkipsRawPage()
        {
            RunBuild();

            File.WriteAllText(Path.Combine(_siteDir, "Templates", "basic", "includes", "header.html"),
                "<header>NEW {{SiteTitle}}</header>");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Equal(5, r2.RenderedPages.Count);
            Assert.DoesNotContain("rawpage.mdh", r2.RenderedPages);
            Assert.Contains("rawpage.mdh", r2.SkippedPages);
            Assert.Contains("NEW MiniSite", File.ReadAllText(Path.Combine(_outDir, "index.html")));
        }

        /// <summary>Verifies editing an <c>IsComponent: true</c> file rebuilds only pages that embed it.</summary>
        [Fact]
        public void EditSharedComponent_RebuildsOnlyReferencingPage()
        {
            RunBuild();

            File.WriteAllText(Path.Combine(_siteDir, "comp.md"),
                "---\nPublished: false\nIsComponent: true\nlayout: components/box.html\nheading: Updated Box\n---\nNew body");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Single(r2.RenderedPages);
            Assert.Equal("index.md", r2.RenderedPages[0]);
            Assert.Contains("Updated Box", File.ReadAllText(Path.Combine(_outDir, "index.html")));
        }

        /// <summary>Verifies adding and deleting a post invalidates the folder-listing index page and deletes the removed post's output.</summary>
        [Fact]
        public void AddAndDeletePostInWatchedFolder_RebuildsListingAndCleansUpDeletedOutput()
        {
            RunBuild();

            // Add post3.md
            string post3 = Path.Combine(_siteDir, "posts", "post3.md");
            File.WriteAllText(post3, "---\ntitle: Third Post\ndate: 2024-03-01\n---\nHello 3");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Equal(2, r2.RenderedPages.Count);
            Assert.Contains("posts/post3.md", r2.RenderedPages);
            Assert.Contains("posts/index.md", r2.RenderedPages);
            Assert.Contains("Third Post", File.ReadAllText(Path.Combine(_outDir, "posts", "index.html")));

            // Delete post3.md
            File.Delete(post3);
            BuildResult r3 = RunBuild();
            Assert.True(r3.Success);
            Assert.Single(r3.RenderedPages);
            Assert.Equal("posts/index.md", r3.RenderedPages[0]);
            Assert.Single(r3.DeletedOutputs);
            Assert.Equal("posts/post3.html", r3.DeletedOutputs[0]);
            Assert.False(File.Exists(Path.Combine(_outDir, "posts", "post3.html")));
            Assert.DoesNotContain("Third Post", File.ReadAllText(Path.Combine(_outDir, "posts", "index.html")));
        }

        /// <summary>Verifies editing a subfolder <c>Web.config</c> invalidates only pages under that subfolder.</summary>
        [Fact]
        public void EditSubfolderWebConfig_RebuildsOnlySubfolderPages()
        {
            RunBuild();

            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""SiteTitle"" value=""Blog Subsite"" />
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
  </appSettings>
</configuration>");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Equal(3, r2.RenderedPages.Count);
            Assert.All(r2.RenderedPages, p => Assert.StartsWith("posts/", p));
            Assert.Contains("Blog Subsite", File.ReadAllText(Path.Combine(_outDir, "posts", "post1.html")));
        }

        /// <summary>Verifies creating a previously missing optional <c>*fragment</c> file invalidates its parent page via probed dependencies.</summary>
        [Fact]
        public void CreateOptionalFragmentFile_InvalidatesParentPage()
        {
            RunBuild();

            File.WriteAllText(Path.Combine(_siteDir, "about-side.md"), "---\nPublished: false\n---\nSide Fragment!");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Single(r2.RenderedPages);
            Assert.Equal("about.md", r2.RenderedPages[0]);
            Assert.Contains("Side Fragment!", File.ReadAllText(Path.Combine(_outDir, "about.html")));
        }

        /// <summary>Verifies flipping a previously published page to <c>Published: false</c> deletes its stale output file.</summary>
        [Fact]
        public void UnpublishingExistingPage_DeletesItsOutput()
        {
            RunBuild();
            Assert.True(File.Exists(Path.Combine(_outDir, "about.html")));

            File.WriteAllText(Path.Combine(_siteDir, "about.md"), "---\nPublished: false\ntitle: About\n---\nHidden");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.False(File.Exists(Path.Combine(_outDir, "about.html")));
            Assert.Contains("about.html", r2.DeletedOutputs);
        }

        /// <summary>Verifies <see cref="BuildOptions.Clean"/> bypasses the manifest and re-renders every published page.</summary>
        [Fact]
        public void CleanFlag_ForcesFullRebuild()
        {
            RunBuild();

            BuildResult r2 = RunBuild(clean: true);
            Assert.True(r2.Success);
            Assert.Equal(6, r2.RenderedPages.Count);
            Assert.Empty(r2.SkippedPages);
        }

        /// <summary>Verifies non-HTML Front-Matter <c>MIME</c> values emit mapped extensions (e.g. <c>.xml</c>) and delete stale outputs when <c>MIME</c> changes.</summary>
        [Fact]
        public void NonHtmlMimeType_EmitsMappedExtension_AndCleansUpOnMimeChange()
        {
            string feedPath = Path.Combine(_siteDir, "feed.mdh");
            File.WriteAllText(feedPath, "---\nTemplateName: raw\nMIME: application/atom+xml\n---\n<feed/>");

            BuildResult r1 = RunBuild();
            Assert.True(r1.Success);
            Assert.True(File.Exists(Path.Combine(_outDir, "feed.xml")));
            Assert.False(File.Exists(Path.Combine(_outDir, "feed.html")));
            Assert.Equal("<feed/>", File.ReadAllText(Path.Combine(_outDir, "feed.xml")));

            // Change MIME to default HTML -> emits feed.html and deletes stale feed.xml
            File.WriteAllText(feedPath, "---\nTemplateName: raw\n---\n<p>html</p>");

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.True(File.Exists(Path.Combine(_outDir, "feed.html")));
            Assert.False(File.Exists(Path.Combine(_outDir, "feed.xml")));
            Assert.Contains("feed.xml", r2.DeletedOutputs);
        }
    }
}
