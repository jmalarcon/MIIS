using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MIISHandler;
using MIISHandler.FMSources;
using MIISHandler.Runtime;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Unit tests for <see cref="RelatedPostsParamSrc"/> (<c>!!RelatedPosts</c>):
    /// tag-priority ordering, category backfill without duplicates, case-insensitive matching,
    /// physical-path self-exclusion, taxonomy-scoped <see cref="FolderDependency"/> registration,
    /// and edge-case parameter handling.
    /// </summary>
    public sealed class RelatedPostsTests : IDisposable
    {
        private readonly string _workDir;
        private readonly string _siteDir;
        private readonly string _postsDir;
        private readonly IDisposable _contextScope;

        /// <summary>Creates an isolated temporary site directory and configures a <see cref="StaticMIISRuntimeContext"/>.</summary>
        public RelatedPostsTests()
        {
            _workDir = Path.Combine(Path.GetTempPath(), "miis-related-test-" + Guid.NewGuid().ToString("N"));
            _siteDir = Path.Combine(_workDir, "site");
            _postsDir = Path.Combine(_siteDir, "posts");
            Directory.CreateDirectory(_postsDir);

            File.WriteAllText(Path.Combine(_siteDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:TemplateName"" value=""raw"" />
    <add key=""MIIS:Caching"" value=""false"" />
  </appSettings>
</configuration>");

            var ctx = new StaticMIISRuntimeContext(_siteDir, "https://example.com", "/");
            _contextScope = MIISRuntimeContext.Use(ctx);
        }

        /// <summary>Restores the previous runtime context and deletes the temporary workspace.</summary>
        public void Dispose()
        {
            _contextScope.Dispose();
            if (Directory.Exists(_workDir))
                Directory.Delete(_workDir, true);
        }

        /// <summary>Writes a markdown post file inside <paramref name="relativePath"/> (relative to <c>posts/</c>).</summary>
        private string WritePost(string relativePath, string frontMatter, string body = "Body")
        {
            string fullPath = Path.Combine(_postsDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, "---\n" + frontMatter.Trim() + "\n---\n" + body);
            return fullPath;
        }

        /// <summary>Invokes <see cref="RelatedPostsParamSrc"/> directly for <paramref name="currentFilePath"/> and returns the resolved posts plus the underlying <see cref="MarkdownFile"/>.</summary>
        private (List<MIISFile> Results, MarkdownFile MarkdownFile) ResolveRelated(string currentFilePath, params string[] parameters)
        {
            var ctx = (StaticMIISRuntimeContext)MIISRuntimeContext.Current;
            ctx.SetCurrentPage(currentFilePath);

            var md = new MarkdownFile(currentFilePath);
            var miisFile = new MIISFile(md);
            IFMSource source = new RelatedPostsParamSrc();
            object raw = source.GetValue(miisFile, parameters);
            var list = Assert.IsType<List<MIISFile>>(raw);
            return (list, md);
        }

        /// <summary>
        /// Verifies that tag matches take priority over category matches (even when a category-only match has a newer date),
        /// that posts matching both a tag and a category are not duplicated, that results respect <c>maxCount</c>,
        /// and that a taxonomy-scoped <see cref="FolderDependency"/> is recorded.
        /// </summary>
        [Fact]
        public void TagPriorityThenCategoryFill_RespectsOrderMaxCountAndNoDuplicates()
        {
            string current = WritePost("current.md",
                "title: Current\ndate: 2024-05-10\ntags: [csharp, dotnet]\ncategories: [backend]");

            // Matches BOTH tag and category: must appear once in Pass 1 (tag priority), never duplicated in Pass 2.
            WritePost("tag-and-cat.md",
                "title: TagAndCat\ndate: 2024-05-01\ntags: [dotnet]\ncategories: [backend]");
            WritePost("tag-only.md",
                "title: TagOnly\ndate: 2024-03-01\ntags: [csharp]\ncategories: [other]");
            // Newer than tag matches, but only matches category: must come AFTER tag matches.
            WritePost("cat-newest.md",
                "title: CatNewest\ndate: 2024-06-01\ntags: [java]\ncategories: [backend]");
            WritePost("cat-older.md",
                "title: CatOlder\ndate: 2024-04-01\ntags: [go]\ncategories: [backend]");
            WritePost("unrelated.md",
                "title: Unrelated\ndate: 2024-07-01\ntags: [rust]\ncategories: [frontend]");

            // Default maxCount = 3
            var (defaultResults, md) = ResolveRelated(current, "./");
            Assert.Equal(new[] { "TagAndCat", "TagOnly", "CatNewest" }, defaultResults.Select(f => f.Title).ToArray());

            // Verify taxonomy-scoped FolderDependency was registered
            FolderDependency dep = Assert.Single(md.FolderDependencies);
            Assert.True(dep.HasTaxonomyFilter);
            Assert.Equal(new[] { "csharp", "dotnet" }, dep.Tags.ToArray());
            Assert.Equal(new[] { "backend" }, dep.Categories.ToArray());

            // Explicit maxCount = 4 fills the remaining category match without duplicates
            var (fourResults, _) = ResolveRelated(current, "./", "4");
            Assert.Equal(new[] { "TagAndCat", "TagOnly", "CatNewest", "CatOlder" }, fourResults.Select(f => f.Title).ToArray());
        }

        /// <summary>Verifies tag and category matching is case-insensitive.</summary>
        [Fact]
        public void CaseInsensitiveMatching_MatchesTagsAndCategoriesRegardlessOfCase()
        {
            string current = WritePost("current.md",
                "title: Current\ndate: 2024-05-10\ntags: [DotNet]\ncategories: [BackEnd]");
            WritePost("tag-lower.md",
                "title: TagLower\ndate: 2024-04-01\ntags: [dotnet]");
            WritePost("cat-upper.md",
                "title: CatUpper\ndate: 2024-05-01\ncategories: [BACKEND]");

            var (results, _) = ResolveRelated(current, "./", "5");
            Assert.Equal(new[] { "TagLower", "CatUpper" }, results.Select(f => f.Title).ToArray());
        }

        /// <summary>
        /// Verifies self-exclusion compares normalized physical <c>FilePath</c> rather than filename alone,
        /// so a sibling file with the same filename in a subfolder is still included when <c>topFolderOnly=false</c>.
        /// </summary>
        [Fact]
        public void SelfExclusion_UsesNormalizedFilePath_KeepsSameFilenameInSubfolder()
        {
            string current = WritePost("same.md",
                "title: RootSame\ndate: 2024-05-10\ntags: [shared]");
            WritePost("sub/same.md",
                "title: SubSame\ndate: 2024-05-01\ntags: [shared]");

            var (results, _) = ResolveRelated(current, "./", "5", "false");
            Assert.Single(results);
            Assert.Equal("SubSame", results[0].Title);
        }

        /// <summary>Verifies a post with neither tags nor categories returns an empty list and registers zero folder dependencies.</summary>
        [Fact]
        public void NoTagsAndNoCategories_ReturnsEmptyWithoutFolderDependency()
        {
            string current = WritePost("plain.md",
                "title: Plain\ndate: 2024-05-10");
            WritePost("other.md",
                "title: Other\ndate: 2024-05-01\ntags: [news]\ncategories: [general]");

            var (results, md) = ResolveRelated(current, "./", "5");
            Assert.Empty(results);
            Assert.Empty(md.FolderDependencies);
        }

        /// <summary>Verifies <c>maxCount &lt;= 0</c> returns empty without dependencies, and non-numeric <c>maxCount</c> falls back to 3.</summary>
        [Fact]
        public void MaxCountEdgeCases_ZeroOrNegativeReturnsEmpty_InvalidFallsBackToThree()
        {
            string current = WritePost("current.md", "title: Current\ndate: 2024-05-10\ntags: [t]");
            for (int i = 1; i <= 4; i++)
                WritePost($"p{i}.md", $"title: P{i}\ndate: 2024-05-0{i}\ntags: [t]");

            var (zeroResults, zeroMd) = ResolveRelated(current, "./", "0");
            Assert.Empty(zeroResults);
            Assert.Empty(zeroMd.FolderDependencies);

            var (negResults, negMd) = ResolveRelated(current, "./", "-3");
            Assert.Empty(negResults);
            Assert.Empty(negMd.FolderDependencies);

            var (fallbackResults, _) = ResolveRelated(current, "./", "not-a-number");
            Assert.Equal(3, fallbackResults.Count);
        }

        /// <summary>
        /// Verifies unpublished, future-dated, unlisted, underscore-prefixed, and default (<c>index.md</c>) files are excluded,
        /// and that <c>includeDefFiles=true</c> includes <c>index.md</c>.
        /// </summary>
        [Fact]
        public void FiltersOutUnpublishedFutureUnlistedUnderscoreAndDefaultFiles()
        {
            string current = WritePost("current.md", "title: Current\ndate: 2024-05-10\ntags: [news]");
            WritePost("valid.md", "title: Valid\ndate: 2024-05-05\ntags: [news]");
            WritePost("draft.md", "title: Draft\ndate: 2024-05-06\nPublished: false\ntags: [news]");
            WritePost("future.md", "title: Future\ndate: 2099-01-01\ntags: [news]");
            WritePost("unlisted.md", "title: Unlisted\ndate: 2024-05-07\nListed: false\ntags: [news]");
            WritePost("_hidden.md", "title: Hidden\ndate: 2024-05-08\ntags: [news]");
            WritePost("index.md", "title: IndexPost\ndate: 2024-05-09\ntags: [news]");

            var (defaultResults, _) = ResolveRelated(current, "./", "10", "true", "false");
            Assert.Equal(new[] { "Valid" }, defaultResults.Select(f => f.Title).ToArray());

            var (withDefResults, _) = ResolveRelated(current, "./", "10", "true", "true");
            Assert.Equal(new[] { "IndexPost", "Valid" }, withDefResults.Select(f => f.Title).ToArray());
        }

        /// <summary>Verifies <c>topFolderOnly</c> controls whether subdirectory posts are scanned.</summary>
        [Fact]
        public void TopFolderOnly_ControlsSubfolderInclusion()
        {
            string current = WritePost("current.md", "title: Current\ndate: 2024-05-10\ntags: [x]");
            WritePost("top.md", "title: TopPost\ndate: 2024-05-02\ntags: [x]");
            WritePost("nested/child.md", "title: ChildPost\ndate: 2024-05-05\ntags: [x]");

            var (topOnlyResults, _) = ResolveRelated(current, "./", "5", "true");
            Assert.Equal(new[] { "TopPost" }, topOnlyResults.Select(f => f.Title).ToArray());

            var (recursiveResults, _) = ResolveRelated(current, "./", "5", "false");
            Assert.Equal(new[] { "ChildPost", "TopPost" }, recursiveResults.Select(f => f.Title).ToArray());
        }

        /// <summary>Verifies calling <c>!!RelatedPosts</c> without a folder argument throws the expected exception.</summary>
        [Fact]
        public void MissingFolderParameter_ThrowsException()
        {
            string current = WritePost("current.md", "title: Current\ndate: 2024-05-10\ntags: [x]");
            var md = new MarkdownFile(current);
            var miisFile = new MIISFile(md);
            IFMSource source = new RelatedPostsParamSrc();

            var ex = Assert.Throws<Exception>(() => source.GetValue(miisFile));
            Assert.Equal("Folder not specified!!", ex.Message);
        }
    }
}
