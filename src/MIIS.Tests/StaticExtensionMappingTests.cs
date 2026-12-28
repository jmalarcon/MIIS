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

        /// <summary>Verifies <see cref="VirtualPathHelper.MapMimeToExtension"/> maps standard MIME types to output extensions.</summary>
        [Theory]
        [InlineData(null, ".html")]
        [InlineData("", ".html")]
        [InlineData("text/html", ".html")]
        [InlineData("application/atom+xml", ".xml")]
        [InlineData("application/xml", ".xml")]
        [InlineData("application/json", ".json")]
        [InlineData("text/plain", ".txt")]
        public void MapMimeToExtension_MapsExpectedExtensions(string mime, string expectedExt)
        {
            Assert.Equal(expectedExt, VirtualPathHelper.MapMimeToExtension(mime));
        }

        /// <summary>Verifies <see cref="VirtualPathHelper.ReplaceMiisExtension"/> maps only trailing <c>.md</c>/<c>.mdh</c> while preserving query/fragment and directory URLs.</summary>
        [Theory]
        [InlineData("/posts/hello.md", "text/html", "/posts/hello.html")]
        [InlineData("/posts/feed.mdh", "application/atom+xml", "/posts/feed.xml")]
        [InlineData("/raw.mdh?v=1#top", "text/plain", "/raw.txt?v=1#top")]
        [InlineData("/posts/", "text/html", "/posts/")]
        [InlineData("/", "text/html", "/")]
        [InlineData("/assets/logo.png", "text/html", "/assets/logo.png")]
        public void ReplaceMiisExtension_RewritesOnlyMiisSourceExtensions(string inputUrl, string mime, string expectedUrl)
        {
            Assert.Equal(expectedUrl, VirtualPathHelper.ReplaceMiisExtension(inputUrl, mime));
        }

        /// <summary>
        /// Verifies that in static mode <c>{{url}}</c>, <c>{{filename}}</c>, <c>{{fileext}}</c>,
        /// <see cref="MIISFile.URL"/>, and <see cref="MIISFile.FileName"/> emit the mapped output extension
        /// while <see cref="MIISFile.FilePath"/> stays the real disk path.
        /// </summary>
        [Theory]
        [InlineData("posts/article.md", "text/html", "/posts/article.html", "article.html", ".html")]
        [InlineData("notes/plain.mdh", "text/plain", "/notes/plain.txt", "plain.txt", ".txt")]
        [InlineData("feeds/atom.mdh", "application/atom+xml", "/feeds/atom.xml", "atom.xml", ".xml")]
        [InlineData("api/data.mdh", "application/json", "/api/data.json", "data.json", ".json")]
        [InlineData("posts/index.md", "text/html", "/posts/", "index.html", ".html")]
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
