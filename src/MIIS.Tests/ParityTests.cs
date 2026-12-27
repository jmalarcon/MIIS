using System;
using System.IO;
using System.Text;
using System.Web;
using System.Web.Hosting;
using MIIS.Cli;
using Xunit;

namespace MIIS.Tests
{
    public sealed class ParityFixture : IDisposable
    {
        private readonly string _workBase;
        public string TempIisSiteDir { get; }
        public string StaticOutDir { get; }
        public AspNetTestHost IisHost { get; }

        public ParityFixture()
        {
            string testsSiteDir = FindTestsSiteDir();
            _workBase = Path.Combine(Path.GetTempPath(), "miis-parity-" + Guid.NewGuid().ToString("N"));
            TempIisSiteDir = Path.Combine(_workBase, "iis-site");
            StaticOutDir = Path.Combine(_workBase, "static-out");

            // Copy src/Tests + MIIS.Tests.dll to an isolated temp site so ASP.NET ApplicationHost can load AspNetTestHost cleanly
            CopyDirectory(testsSiteDir, TempIisSiteDir);
            string binDir = Path.Combine(TempIisSiteDir, "bin");
            Directory.CreateDirectory(binDir);
            string testAsmPath = typeof(AspNetTestHost).Assembly.Location;
            File.Copy(testAsmPath, Path.Combine(binDir, Path.GetFileName(testAsmPath)), true);

            // Build once with CLI static generator
            var builder = new StaticSiteBuilder();
            BuildResult buildResult = builder.Build(new BuildOptions
            {
                SourceDir = TempIisSiteDir,
                OutputDir = StaticOutDir,
                BaseUrl = "http://localhost",
                BasePath = "/",
                CopyAssets = false,
                Clean = true
            });
            Assert.True(buildResult.Success, string.Join(Environment.NewLine, buildResult.Errors));

            // Create in-process ASP.NET AppDomain hosting the copied Tests site (real HttpContext & WebConfigurationManager)
            IisHost = (AspNetTestHost)ApplicationHost.CreateApplicationHost(
                typeof(AspNetTestHost),
                "/",
                TempIisSiteDir);
        }

        public void Dispose()
        {
            try
            {
                IisHost?.Shutdown();
            }
            catch (Exception)
            {
                // Best-effort AppDomain shutdown on test teardown
            }

            if (Directory.Exists(_workBase))
            {
                try
                {
                    Directory.Delete(_workBase, true);
                }
                catch (Exception)
                {
                    // Best-effort temp folder cleanup (ASP.NET AppDomain may briefly retain DLL locks)
                }
            }
        }

        private static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
                File.SetCreationTimeUtc(destFile, File.GetCreationTimeUtc(file));
                File.SetLastWriteTimeUtc(destFile, File.GetLastWriteTimeUtc(file));
            }
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(subDir);
                if (string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                    continue;
                CopyDirectory(subDir, Path.Combine(destDir, name));
            }
        }

        private static string FindTestsSiteDir()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "src", "Tests");
                if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Web.config")))
                    return Path.GetFullPath(candidate);

                candidate = Path.Combine(dir, "Tests");
                if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Web.config")))
                    return Path.GetFullPath(candidate);

                dir = Directory.GetParent(dir)?.FullName;
            }

            throw new DirectoryNotFoundException("Could not locate src/Tests directory from " + AppDomain.CurrentDomain.BaseDirectory);
        }
    }

    /// <summary>
    /// Verifies exact HTML parity between authentic ASP.NET IIS execution (HttpRuntime + MIISHandler)
    /// and CLI static site generation (StaticSiteBuilder) across the full src/Tests fixture site.
    /// </summary>
    public sealed class ParityTests : IClassFixture<ParityFixture>
    {
        private readonly ParityFixture _fixture;

        public ParityTests(ParityFixture fixture)
        {
            _fixture = fixture;
        }

        [Theory]
        [InlineData("index.md", "/", "index.html")]
        [InlineData("liquid.mdh", "/liquid.mdh", "liquid.html")]
        [InlineData("raw.mdh", "/raw.mdh", "raw.html")]
        [InlineData("customtags.md", "/customtags.md", "customtags.html")]
        [InlineData("customfilters.md", "/customfilters.md", "customfilters.html")]
        [InlineData("if-null-filter.md", "/if-null-filter.md", "if-null-filter.html")]
        [InlineData("insertfiles/inheritance.md", "/insertfiles/inheritance.md", "insertfiles/inheritance.html")]
        [InlineData("insertfiles/fragments.md", "/insertfiles/fragments.md", "insertfiles/fragments.html")]
        [InlineData("insertfiles/fpf.md", "/insertfiles/fpf.md", "insertfiles/fpf.html")]
        [InlineData("insertfiles/mixed_md_html.md", "/insertfiles/mixed_md_html.md", "insertfiles/mixed_md_html.html")]
        [InlineData("frontmatter-tests/fm-newline-unix.md", "/frontmatter-tests/fm-newline-unix.md", "frontmatter-tests/fm-newline-unix.html")]
        [InlineData("frontmatter-tests/fm-newline-windows.md", "/frontmatter-tests/fm-newline-windows.md", "frontmatter-tests/fm-newline-windows.html")]
        [InlineData("posts/index.md", "/posts/", "posts/index.html")]
        [InlineData("posts/cli-ref-add.md", "/posts/cli-ref-add.md", "posts/cli-ref-add.html")]
        public void CliStaticHtml_MatchesIisRenderedHtml_Exactly(string sourceRel, string requestVirtualPath, string outputRel)
        {
            string iisHtml = _fixture.IisHost.RenderRequest(sourceRel, requestVirtualPath);
            string staticHtmlPath = Path.Combine(_fixture.StaticOutDir, outputRel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(staticHtmlPath), $"Expected static output file missing: {staticHtmlPath}");

            string cliHtml = File.ReadAllText(staticHtmlPath, Encoding.UTF8);

            Assert.Equal(NormalizeLineEndings(iisHtml), NormalizeLineEndings(cliHtml));
        }

        private static string NormalizeLineEndings(string s)
        {
            return (s ?? string.Empty).Replace("\r\n", "\n").TrimEnd();
        }
    }

    /// <summary>
    /// MarshalByRefObject hosted inside an authentic ASP.NET AppDomain via ApplicationHost.CreateApplicationHost.
    /// Executes MIISHandler.MIISHandler.ProcessRequest with real HttpContext, WebConfigurationManager, and HttpRuntime.
    /// </summary>
    public sealed class AspNetTestHost : MarshalByRefObject
    {
        public string RenderRequest(string physicalRelativeFile, string requestVirtualPath)
        {
            string page = physicalRelativeFile.Replace('\\', '/').TrimStart('/');
            using (var sw = new StringWriter())
            {
                var worker = new CustomRawUrlWorkerRequest(page, requestVirtualPath, sw);
                var ctx = new HttpContext(worker);
                ctx.Response.ContentEncoding = Encoding.UTF8;
                HttpContext.Current = ctx;
                try
                {
                    var handler = new MIISHandler.MIISHandler();
                    handler.ProcessRequest(ctx);
                    ctx.Response.Flush();
                    return worker.GetCapturedUtf8Output();
                }
                finally
                {
                    HttpContext.Current = null;
                }
            }
        }

        public void Shutdown()
        {
            HttpRuntime.UnloadAppDomain();
        }

        private sealed class CustomRawUrlWorkerRequest : SimpleWorkerRequest
        {
            private readonly string _filePath;
            private readonly string _rawUrl;
            private readonly MemoryStream _buffer = new MemoryStream();

            public CustomRawUrlWorkerRequest(string page, string rawUrl, TextWriter output)
                : base(page, string.Empty, output)
            {
                _filePath = "/" + page.TrimStart('/');
                _rawUrl = rawUrl;
            }

            public override string GetFilePath() => _filePath;
            public override string GetPathInfo() => string.Empty;
            public override string GetRawUrl() => _rawUrl;
            public override string GetServerName() => "localhost";
            public override int GetLocalPort() => 80;

            public override void SendResponseFromMemory(byte[] data, int length)
            {
                _buffer.Write(data, 0, length);
            }

            public string GetCapturedUtf8Output()
            {
                return Encoding.UTF8.GetString(_buffer.ToArray());
            }
        }
    }
}
