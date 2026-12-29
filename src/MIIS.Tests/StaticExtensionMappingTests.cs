using System;
using System.IO;
using MIISHandler;
using MIISHandler.Runtime;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Verifies static-mode MIME-to-extension mapping for <see cref="VirtualPathHelper"/>,
    /// Liquid fields (<c>{{url}}</c>, <c>{{filename}}</c>, <c>{{fileext}}</c>), and <see cref="MIISFile"/>
    /// (<see cref="MIISFile.URL"/>, <see cref="MIISFile.FileName"/>, <see cref="MIISFile.FilePath"/>).
    /// </summary>
    public sealed class StaticExtensionMappingTests : IDisposable
    {
        private readonly string _tempRoot;

        /// <summary>Creates an isolated temporary site directory for static extension mapping tests.</summary>
        public StaticExtensionMappingTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "miis-ext-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
            File.WriteAllText(Path.Combine(_tempRoot, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:TemplateName"" value=""raw"" />
  </appSettings>
</configuration>");
        }

        /// <summary>Deletes the temporary site directory after each test.</summary>
        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, true);
        }

        /// <summary>Verifies <see cref="VirtualPathHelper.MapMimeToExtension"/> maps standard and specific MIME types (including parameters) to output extensions.</summary>
        [Theory]
        [InlineData(null, ".html")]
        [InlineData("", ".html")]
        [InlineData("text/html", ".html")]
        [InlineData("application/xhtml+xml", ".html")]
        [InlineData("application/xslt+xml", ".xsl")]
        [InlineData("application/xslt+xml; charset=utf-8", ".xsl")]
        [InlineData("text/xsl", ".xsl")]
        [InlineData("application/xsl", ".xsl")]
        [InlineData("image/svg+xml", ".svg")]
        [InlineData("text/css", ".css")]
        [InlineData("application/javascript", ".js")]
        [InlineData("text/javascript", ".js")]
        [InlineData("application/x-javascript", ".js")]
        [InlineData("text/csv", ".csv")]
        [InlineData("text/yaml", ".yml")]
        [InlineData("application/yaml", ".yml")]
        [InlineData("application/x-yaml", ".yml")]
        [InlineData("text/plain", ".txt")]
        [InlineData("text/plain; charset=utf-8", ".txt")]
        [InlineData("text/xml", ".xml")]
        [InlineData("application/atom+xml", ".xml")]
        [InlineData("application/xml", ".xml")]
        [InlineData("application/json", ".json")]
        [InlineData("application/ld+json", ".json")]
        public void MapMimeToExtension_MapsExpectedExtensions(string mime, string expectedExt)
        {
            Assert.Equal(expectedExt, VirtualPathHelper.MapMimeToExtension(mime));
        }

        /// <summary>Verifies <see cref="VirtualPathHelper.ReplaceMiisExtension"/> maps only trailing <c>.md</c>/<c>.mdh</c>, de-duplicates matching/alias extensions, and preserves query/fragment and directory URLs.</summary>
        [Theory]
        [InlineData("/posts/hello.md", "text/html", "/posts/hello.html")]
        [InlineData("/posts/feed.mdh", "application/atom+xml", "/posts/feed.xml")]
        [InlineData("/style.mdh", "application/xslt+xml", "/style.xsl")]
        [InlineData("/raw.mdh?v=1#top", "text/plain", "/raw.txt?v=1#top")]
        [InlineData("/sitemap.xml.mdh", "text/xml", "/sitemap.xml")]
        [InlineData("/sitemap.xsl.mdh", "application/xslt+xml", "/sitemap.xsl")]
        [InlineData("/sitemap.xslt.mdh", "application/xslt+xml", "/sitemap.xslt")]
        [InlineData("/sitemap.xsl.mdh?v=1#top", "application/xslt+xml", "/sitemap.xsl?v=1#top")]
        [InlineData("/robots.txt.mdh", "text/plain; charset=utf-8", "/robots.txt")]
        [InlineData("/data.json.mdh", "application/json", "/data.json")]
        [InlineData("/icon.svg.mdh", "image/svg+xml", "/icon.svg")]
        [InlineData("/styles.css.mdh", "text/css", "/styles.css")]
        [InlineData("/app.js.mdh", "application/javascript", "/app.js")]
        [InlineData("/app.mjs.mdh", "application/javascript", "/app.mjs")]
        [InlineData("/config.yaml.mdh", "text/yaml", "/config.yaml")]
        [InlineData("/feed.atom.mdh", "application/atom+xml", "/feed.atom")]
        [InlineData("/feed.rss.mdh", "application/rss+xml", "/feed.rss")]
        [InlineData("/page.htm.md", "text/html", "/page.htm")]
        [InlineData("/v2.0.md", "text/html", "/v2.0.html")]
        [InlineData("/asp.net.md", "text/html", "/asp.net.html")]
        [InlineData("/Sitemap.XML.mdh", "text/xml", "/Sitemap.XML")]
        [InlineData("/.xml.mdh", "text/xml", "/.xml.xml")]
        [InlineData("/posts/", "text/html", "/posts/")]
        [InlineData("/", "text/html", "/")]
        [InlineData("/assets/logo.png", "text/html", "/assets/logo.png")]
        public void ReplaceMiisExtension_RewritesOnlyMiisSourceExtensions(string inputUrl, string mime, string expectedUrl)
        {
            Assert.Equal(expectedUrl, VirtualPathHelper.ReplaceMiisExtension(inputUrl, mime));
        }

        [Theory]
        [InlineData("/posts/hello.md", "text/html", "/posts/hello")]
        [InlineData("/posts/hello.md?v=1#top", "text/html", "/posts/hello?v=1#top")]
        [InlineData("/posts/categ/guides.html", "text/html", "/posts/categ/guides")]
        [InlineData("/posts/feed.mdh", "application/atom+xml", "/posts/feed.xml")]
        [InlineData("/api/data.mdh", "application/json", "/api/data.json")]
        [InlineData("/robots.txt.mdh", "text/plain", "/robots.txt")]
        [InlineData("/posts/", "text/html", "/posts/")]
        [InlineData("/", "text/html", "/")]
        public void ReplaceMiisExtension_OmitHtmlExtension_StripsOnlyHtmlUrls(string inputUrl, string mime, string expectedUrl)
        {
            Assert.Equal(expectedUrl, VirtualPathHelper.ReplaceMiisExtension(inputUrl, mime, omitHtmlExtension: true));
        }

        /// <summary>
        /// Verifies that in static mode <c>{{url}}</c>, <c>{{filename}}</c>, <c>{{fileext}}</c>,
        /// <see cref="MIISFile.URL"/>, and <see cref="MIISFile.FileName"/> emit the mapped output extension
        /// (without duplicating existing compatible extensions) while <see cref="MIISFile.FilePath"/> stays the real disk path.
        /// </summary>
        [Theory]
        [InlineData("posts/article.md", "text/html", "/posts/article.html", "article.html", ".html")]
        [InlineData("notes/plain.mdh", "text/plain", "/notes/plain.txt", "plain.txt", ".txt")]
        [InlineData("feeds/atom.mdh", "application/atom+xml", "/feeds/atom.xml", "atom.xml", ".xml")]
        [InlineData("api/data.mdh", "application/json", "/api/data.json", "data.json", ".json")]
        [InlineData("posts/index.md", "text/html", "/posts/", "index.html", ".html")]
        [InlineData("index.html.md", "text/html", "/", "index.html", ".html")]
        [InlineData("sitemap.xml.mdh", "text/xml", "/sitemap.xml", "sitemap.xml", ".xml")]
        [InlineData("sitemap.xsl.mdh", "application/xslt+xml", "/sitemap.xsl", "sitemap.xsl", ".xsl")]
        [InlineData("sitemap.xslt.mdh", "application/xslt+xml", "/sitemap.xslt", "sitemap.xslt", ".xslt")]
        [InlineData("v2.0.md", "text/html", "/v2.0.html", "v2.0.html", ".html")]
        public void StaticMode_LiquidFieldsAndMIISFile_UseMappedOutputExtension(
            string relPath,
            string mime,
            string expectedUrl,
            string expectedFileName,
            string expectedFileExt)
        {
            string fullPath = Path.Combine(_tempRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllText(fullPath,
                $"---\nTemplateName: raw\nMIME: {mime}\n---\nurl={{{{url}}}}|name={{{{filename}}}}|ext={{{{fileext}}}}");

            var runtime = new StaticMIISRuntimeContext(_tempRoot, "https://example.com", "/");
            using (MIISRuntimeContext.Use(runtime))
            {
                runtime.SetCurrentPage(fullPath);
                var md = new MarkdownFile(fullPath);
                var proxy = new MIISFile(md);

                string rendered = md.FinalHtml.Trim();
                Assert.Contains($"url={expectedUrl}|name={expectedFileName}|ext={expectedFileExt}", rendered);

                Assert.Equal(expectedUrl, proxy.URL);
                Assert.Equal(expectedFileName, proxy.FileName);
                // Real physical path on disk must never be altered by static extension mapping.
                Assert.Equal(fullPath, proxy.FilePath);
            }
        }
    }
}
