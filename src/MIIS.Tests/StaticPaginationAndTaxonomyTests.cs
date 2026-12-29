using System;
using System.Collections.Generic;
using System.IO;
using MIIS.Cli;
using MIISFilesEnumeratorFMS;
using MIISHandler;
using MIISHandler.Runtime;
using Xunit;

namespace MIIS.Tests
{
    /// <summary>
    /// Tests for <see cref="SlugHelper"/>, unified IIS+CLI Liquid helpers (<c>tag_url</c>, <c>categ_url</c>,
    /// <c>paginator.next_page_url</c>/<c>previous_page_url</c>), automatic flat-file pagination/tag/category generation,
    /// granular filtered-folder incremental caching, stale variant cleanup, and 200+ post scalability.
    /// </summary>
    public sealed class StaticPaginationAndTaxonomyTests : IDisposable
    {
        private readonly string _workDir;
        private readonly string _siteDir;
        private readonly string _outDir;

        /// <summary>Creates an isolated temporary workspace for each test.</summary>
        public StaticPaginationAndTaxonomyTests()
        {
            _workDir = Path.Combine(Path.GetTempPath(), "miis-tax-test-" + Guid.NewGuid().ToString("N"));
            _siteDir = Path.Combine(_workDir, "site");
            _outDir = Path.Combine(_workDir, "out");
            Directory.CreateDirectory(Path.Combine(_siteDir, "posts"));
            File.WriteAllText(Path.Combine(_siteDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:TemplateName"" value=""raw"" />
  </appSettings>
</configuration>");
        }

        /// <summary>Deletes the temporary test workspace.</summary>
        public void Dispose()
        {
            if (Directory.Exists(_workDir))
                Directory.Delete(_workDir, true);
        }

        private BuildResult RunBuild(bool clean = false, string basePath = "/")
        {
            var builder = new StaticSiteBuilder();
            return builder.Build(new BuildOptions
            {
                SourceDir = _siteDir,
                OutputDir = _outDir,
                BaseUrl = "https://example.com",
                BasePath = basePath,
                CopyAssets = false,
                Clean = clean
            });
        }

        /// <summary>Verifies <see cref="SlugHelper.Slugify"/> strips diacritics, normalizes punctuation, and produces deterministic fallbacks for non-ASCII labels.</summary>
        [Theory]
        [InlineData("Visual Studio", "visual-studio")]
        [InlineData("Español & Café", "espanol-cafe")]
        [InlineData("  .NET / C#  ", "net-c")]
        [InlineData("NuGet_CLI 2.0", "nuget-cli-2-0")]
        [InlineData("", "")]
        public void Slugify_NormalizesLabelsDeterministically(string input, string expected)
        {
            Assert.Equal(expected, SlugHelper.Slugify(input));
        }

        /// <summary>Verifies non-ASCII-only labels produce non-empty deterministic fallback slugs without collisions.</summary>
        [Fact]
        public void Slugify_NonAsciiOnly_ProducesDeterministicUniqueFallback()
        {
            string s1 = SlugHelper.Slugify("日本語");
            string s2 = SlugHelper.Slugify("한국어");
            Assert.StartsWith("item-", s1);
            Assert.StartsWith("item-", s2);
            Assert.Equal(s1, SlugHelper.Slugify("日本語"));
            Assert.NotEqual(s1, s2);
        }

        /// <summary>
        /// Verifies automatic flat-file pagination (<c>posts/page/1.html..N.html</c>), Liquid <c>next_page_url</c>/<c>previous_page_url</c>,
        /// and automatic deletion of obsolete page files when <c>TotalPages</c> shrinks.
        /// </summary>
        [Fact]
        public void AutomaticPagination_EmitsFlatPages_AndCleansUpWhenPagesShrink()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Paginate"" value=""2"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Paged
paginator: !!PaginatorForFolder ./
---
Page={{paginator.page}}/{{paginator.total_pages}}|Prev={{paginator.previous_page_url}}|Next={{paginator.next_page_url}}
{% for p in paginator.files %}[{{p.title}}]{% endfor %}");

            for (int i = 1; i <= 5; i++)
            {
                File.WriteAllText(Path.Combine(_siteDir, "posts", $"p{i}.md"),
                    $"---\ntitle: Post {i}\ndate: 2024-01-0{i}\n---\nBody {i}");
            }

            BuildResult r1 = RunBuild();
            Assert.True(r1.Success, string.Join(Environment.NewLine, r1.Errors));

            string p1 = Path.Combine(_outDir, "posts", "page", "1.html");
            string p2 = Path.Combine(_outDir, "posts", "page", "2.html");
            string p3 = Path.Combine(_outDir, "posts", "page", "3.html");
            Assert.True(File.Exists(p1));
            Assert.True(File.Exists(p2));
            Assert.True(File.Exists(p3));

            string p1Html = File.ReadAllText(p1);
            string p2Html = File.ReadAllText(p2);
            string p3Html = File.ReadAllText(p3);

            Assert.Contains("Page=1/3|Prev=|Next=/posts/page/2.html", p1Html);
            Assert.Contains("[Post 5][Post 4]", p1Html);
            Assert.Contains("Page=2/3|Prev=/posts/page/1.html|Next=/posts/page/3.html", p2Html);
            Assert.Contains("[Post 3][Post 2]", p2Html);
            Assert.Contains("Page=3/3|Prev=/posts/page/2.html|Next=", p3Html);
            Assert.Contains("[Post 1]", p3Html);

            // Delete 3 posts so TotalPages shrinks from 3 to 1 -> page/2.html and page/3.html must be deleted
            File.Delete(Path.Combine(_siteDir, "posts", "p3.md"));
            File.Delete(Path.Combine(_siteDir, "posts", "p4.md"));
            File.Delete(Path.Combine(_siteDir, "posts", "p5.md"));

            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.True(File.Exists(p1));
            Assert.False(File.Exists(p2));
            Assert.False(File.Exists(p3));
            Assert.Contains("posts/page/2.html", r2.DeletedOutputs);
            Assert.Contains("posts/page/3.html", r2.DeletedOutputs);
        }

        /// <summary>
        /// Verifies automatic flat-file tag and category generation (<c>tag/&lt;slug&gt;.html</c>, <c>categ/&lt;slug&gt;.html</c>),
        /// <c>tag_url</c>/<c>categ_url</c> Liquid filters (anchored to <c>/posts/</c> even inside variant pages),
        /// slug matching (<c>"Visual Studio"</c> -> <c>tag/visual-studio.html</c>), granular filtered-folder incremental skips,
        /// and stale taxonomy deletion when the last matching post is removed.
        /// </summary>
        [Fact]
        public void AutomaticTagsAndCategories_GranularIncrementalAndCleanup()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Blog Index
---
FilterTag={{tag}}|FilterCateg={{categ}}
Posts:{% for p in posts %}[{{p.title}}]{% endfor %}
Tags:{% for t in tags %}<a href=""{{t.name | tag_url}}"">{{t.name}}</a>{% endfor %}
Categs:{% for c in categs %}<a href=""{{c | categ_url}}"">{{c.name}}</a>{% endfor %}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "a1.md"),
                "---\ntitle: Alpha One\ndate: 2024-01-01\ntags: [Visual Studio, alpha]\ncategories: [Guides]\n---\nBody");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "b1.md"),
                "---\ntitle: Beta One\ndate: 2024-01-02\ntags: [beta]\ncategories: [News]\n---\nBody");

            // 1. Initial full build
            BuildResult r1 = RunBuild();
            Assert.True(r1.Success, string.Join(Environment.NewLine, r1.Errors));

            string vsTagPath = Path.Combine(_outDir, "posts", "tag", "visual-studio.html");
            string alphaTagPath = Path.Combine(_outDir, "posts", "tag", "alpha.html");
            string betaTagPath = Path.Combine(_outDir, "posts", "tag", "beta.html");
            string guidesCategPath = Path.Combine(_outDir, "posts", "categ", "guides.html");
            string newsCategPath = Path.Combine(_outDir, "posts", "categ", "news.html");

            Assert.True(File.Exists(vsTagPath));
            Assert.True(File.Exists(alphaTagPath));
            Assert.True(File.Exists(betaTagPath));
            Assert.True(File.Exists(guidesCategPath));
            Assert.True(File.Exists(newsCategPath));

            string vsHtml = File.ReadAllText(vsTagPath);
            Assert.Contains("FilterTag=Visual Studio|FilterCateg=", vsHtml);
            Assert.DoesNotContain("FilterTag=visual-studio", vsHtml);
            Assert.Contains("Posts:[Alpha One]", vsHtml);
            Assert.DoesNotContain("[Beta One]", vsHtml);
            // Verify tag_url and categ_url stay anchored at /posts/ even when rendered inside /posts/tag/visual-studio.html
            Assert.Contains("href=\"/posts/tag/visual-studio.html\"", vsHtml);
            Assert.Contains("href=\"/posts/categ/guides.html\"", vsHtml);
            Assert.Contains("FilterTag=|FilterCateg=Guides", File.ReadAllText(guidesCategPath));

            // 2. No-op incremental run skips everything (0 rendered)
            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Empty(r2.RenderedPages);

            // 3. Add a new post with tag "alpha" and category "News" -> must rebuild tag/alpha.html and categ/news.html
            //    while SKIPPING unrelated tag/beta.html, tag/visual-studio.html, and categ/guides.html!
            File.WriteAllText(Path.Combine(_siteDir, "posts", "a2.md"),
                "---\ntitle: Alpha Two\ndate: 2024-01-03\ntags: [alpha]\ncategories: [News]\n---\nBody");

            BuildResult r3 = RunBuild();
            Assert.True(r3.Success);
            Assert.Contains("posts/tag/alpha.html", r3.RenderedPages);
            Assert.Contains("posts/categ/news.html", r3.RenderedPages);
            Assert.Contains("posts/tag/beta.html", r3.SkippedPages);
            Assert.Contains("posts/tag/visual-studio.html", r3.SkippedPages);
            Assert.Contains("posts/categ/guides.html", r3.SkippedPages);
            Assert.Contains("[Alpha Two]", File.ReadAllText(alphaTagPath));

            // 4. Delete the only post with tag "beta" -> tag/beta.html must be automatically deleted
            File.Delete(Path.Combine(_siteDir, "posts", "b1.md"));

            BuildResult r4 = RunBuild();
            Assert.True(r4.Success);
            Assert.False(File.Exists(betaTagPath));
            Assert.Contains("posts/tag/beta.html", r4.DeletedOutputs);
        }

        /// <summary>Verifies <c>StaticPagination: false</c>, <c>StaticTags: false</c>, and <c>StaticCategs: false</c> opt out of automatic variant emission.</summary>
        [Fact]
        public void OptOutFlags_DisableAutomaticVariantGeneration()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:Paginate"" value=""1"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: OptOut
paginator: !!PaginatorForFolder ./
StaticPagination: false
StaticTags: false
StaticCategs: false
---
{{posts.size}}|{{tags.size}}|{{categs.size}}|{{paginator.total_pages}}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "p1.md"),
                "---\ntitle: P1\ntags: [t1]\ncategories: [c1]\n---\nBody");

            BuildResult r = RunBuild();
            Assert.True(r.Success);
            Assert.False(Directory.Exists(Path.Combine(_outDir, "posts", "page")));
            Assert.False(Directory.Exists(Path.Combine(_outDir, "posts", "tag")));
            Assert.False(Directory.Exists(Path.Combine(_outDir, "posts", "categ")));
        }

        /// <summary>
        /// Scalability sanity check with 220 posts, 10 tags, 4 categories, and 11 paginated pages:
        /// verifies full build succeeds, no-op rebuild skips all pages/variants, and editing a single post
        /// rebuilds only that post + matching tag/category + index/pagination while skipping all 219 other posts
        /// and all 9 unrelated tags + 3 unrelated categories.
        /// </summary>
        [Fact]
        public void ScalePerformance_220Posts_SkipsUnrelatedPostsAndTaxonomies()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:Paginate"" value=""20"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Scale Blog
paginator: !!PaginatorForFolder ./
---
Count={{posts.size}}|Page={{paginator.page}}/{{paginator.total_pages}}|Tags={{tags.size}}|Categs={{categs.size}}");

            DateTime baseDate = new DateTime(2024, 1, 1);
            for (int i = 0; i < 220; i++)
            {
                string tag = $"tag-{i % 10}";
                string categ = $"cat-{i % 4}";
                string dateStr = baseDate.AddDays(i).ToString("yyyy-MM-dd");
                File.WriteAllText(Path.Combine(_siteDir, "posts", $"post-{i:D3}.md"),
                    $"---\ntitle: Post {i}\ndate: {dateStr}\ntags: [{tag}]\ncategories: [{categ}]\n---\nContent {i}");
            }

            // 1. Full build: 220 posts + index.md + 11 page variants + 10 tag page-1 + 10 tag page-2 + 4 categ page-1 + 8 categ page-2..3 = 264
            BuildResult r1 = RunBuild();
            Assert.True(r1.Success, string.Join(Environment.NewLine, r1.Errors));
            Assert.Equal(264, r1.RenderedPages.Count);

            // 2. No-op incremental build skips all 264 outputs
            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Empty(r2.RenderedPages);
            Assert.Equal(264, r2.SkippedPages.Count);

            // 3. Edit post-000.md (tag-0, cat-0) -> rebuilds post-000, index, 11 pagination pages, tag-0 (2 pages), cat-0 (3 pages) (18 total)
            //    and skips 219 other posts + 9 other tags (18 pages) + 3 other categories (9 pages) (246 skipped)!
            File.WriteAllText(Path.Combine(_siteDir, "posts", "post-000.md"),
                "---\ntitle: Post 0 Updated\ndate: 2024-01-01\ntags: [tag-0]\ncategories: [cat-0]\n---\nUpdated body");

            BuildResult r3 = RunBuild();
            Assert.True(r3.Success);
            Assert.Equal(18, r3.RenderedPages.Count);
            Assert.Equal(246, r3.SkippedPages.Count);
            Assert.Contains("posts/post-000.md", r3.RenderedPages);
            Assert.Contains("posts/tag/tag-0.html", r3.RenderedPages);
            Assert.Contains("posts/tag/tag-0/page/2.html", r3.RenderedPages);
            Assert.Contains("posts/categ/cat-0.html", r3.RenderedPages);
            Assert.Contains("posts/categ/cat-0/page/2.html", r3.RenderedPages);
            Assert.Contains("posts/categ/cat-0/page/3.html", r3.RenderedPages);
            Assert.Contains("posts/tag/tag-1.html", r3.SkippedPages);
            Assert.Contains("posts/tag/tag-1/page/2.html", r3.SkippedPages);
            Assert.Contains("posts/categ/cat-1.html", r3.SkippedPages);
            Assert.Contains("posts/categ/cat-1/page/2.html", r3.SkippedPages);
        }

        /// <summary>
        /// Verifies <c>Listed: false</c> excludes a file from <c>FilesFromFolder</c>, <c>PaginatorForFolder</c>,
        /// <c>TagsFromFolder</c>, and <c>CategsFromFolder</c> while still emitting its standalone output,
        /// and verifies <c>Listed</c> is read from Front-Matter only (never inherited from <c>Web.config</c>).
        /// </summary>
        [Fact]
        public void ListedFalse_ExcludesFromAllFolderSources_StillEmitsOutput_AndNotInheritedFromWebConfig()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Listed"" value=""false"" />
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:Paginate"" value=""5"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Blog
paginator: !!PaginatorForFolder ./
---
Posts={{posts.size}}|Paginated={{paginator.total_files}}|Tags={% for t in tags %}[{{t.name}}]{% endfor %}|Categs={% for c in categs %}[{{c.name}}]{% endfor %}|List={% for p in posts %}[{{p.title}}]{% endfor %}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "normal.md"),
                "---\ntitle: Normal Post\ntags: [visible-tag]\ncategories: [visible-cat]\n---\nHello");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "feed.mdh"),
                "---\ntitle: Atom Feed\nMIME: application/atom+xml\nListed: false\ntags: [hidden-tag]\ncategories: [hidden-cat]\n---\n<feed/>");

            BuildResult r = RunBuild();
            Assert.True(r.Success, string.Join(Environment.NewLine, r.Errors));

            // feed.mdh is still emitted as feed.xml
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "feed.xml")));
            Assert.Equal("<feed/>", File.ReadAllText(Path.Combine(_outDir, "posts", "feed.xml")));

            // normal.md IS listed (Web.config MIIS:Listed=false is ignored), while feed.mdh is excluded everywhere
            string indexHtml = File.ReadAllText(Path.Combine(_outDir, "posts", "index.html"));
            Assert.Contains("Posts=1|Paginated=1|Tags=[visible-tag]|Categs=[visible-cat]|List=[Normal Post]", indexHtml);
            Assert.DoesNotContain("hidden-tag", indexHtml);
            Assert.DoesNotContain("hidden-cat", indexHtml);
            Assert.False(File.Exists(Path.Combine(_outDir, "posts", "tag", "hidden-tag.html")));
            Assert.False(File.Exists(Path.Combine(_outDir, "posts", "categ", "hidden-cat.html")));
        }

        /// <summary>
        /// Verifies that <c>_</c>-prefixed files (such as <c>_feed.mdh</c>) are emitted by <c>miis-cli</c>
        /// (unless <c>Published: false</c> or <c>IsComponent: true</c>) while remaining excluded from folder listings.
        /// </summary>
        [Fact]
        public void UnderscorePrefixedFile_EmitsStaticOutput_ButExcludedFromFolderListings()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"),
                "---\ntitle: Index\n---\nCount={{posts.size}}|Items={% for p in posts %}[{{p.title}}]{% endfor %}");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "post1.md"),
                "---\ntitle: Post One\n---\nBody");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "_feed.mdh"),
                "---\ntitle: Underscore Feed\nMIME: application/atom+xml\n---\n<atom/>");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "_draft.md"),
                "---\ntitle: Hidden Draft\nPublished: false\n---\nSecret");

            BuildResult r = RunBuild();
            Assert.True(r.Success, string.Join(Environment.NewLine, r.Errors));

            // _feed.mdh emits _feed.xml, _draft.md is skipped because Published: false
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "_feed.xml")));
            Assert.False(File.Exists(Path.Combine(_outDir, "posts", "_draft.html")));

            // Neither _feed.mdh nor _draft.md appears in FilesFromFolder
            string indexHtml = File.ReadAllText(Path.Combine(_outDir, "posts", "index.html"));
            Assert.Contains("Count=1|Items=[Post One]", indexHtml);
        }

        /// <summary>
        /// Verifies <c>relative_url</c> and <c>absolute_url</c> resolve relative asset paths against the owning page
        /// directory on index, paginated (<c>page/2.html</c>), tag (<c>tag/&lt;slug&gt;.html</c>), and category
        /// (<c>categ/&lt;slug&gt;.html</c>) pages, for both root and non-root <c>BasePath</c>.
        /// </summary>
        [Theory]
        [InlineData("/", "/posts/images/post.webp", "https://example.com/posts/images/post.webp")]
        [InlineData("/sub/", "/sub/posts/images/post.webp", "https://example.com/sub/posts/images/post.webp")]
        public void RelativeAndAbsoluteUrlFilters_OnPaginationAndTaxonomyVariants_AnchorToOwningPageDirectory(
            string basePath,
            string expectedRel,
            string expectedAbs)
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:posts"" value=""!!FilesFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:Paginate"" value=""1"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Blog Index
paginator: !!PaginatorForFolder ./
---
{% for file in posts %}REL={{ file.image | relative_url }}|ABS={{ file.image | absolute_url }};{% endfor %}
{% for file in paginator.files %}PREL={{ file.image | relative_url }}|PABS={{ file.image | absolute_url }};{% endfor %}
Tags:{% for t in tags %}{{ t.name }}{% endfor %}|Categs:{% for c in categs %}{{ c.name }}{% endfor %}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "p1.md"),
                "---\ntitle: Post 1\ndate: 2024-01-01\nimage: images/post.webp\ntags: [dotnet]\ncategories: [guides]\n---\nBody 1");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "p2.md"),
                "---\ntitle: Post 2\ndate: 2024-01-02\nimage: images/post.webp\ntags: [dotnet]\ncategories: [guides]\n---\nBody 2");

            BuildResult r = RunBuild(clean: true, basePath: basePath);
            Assert.True(r.Success, string.Join(Environment.NewLine, r.Errors));

            string[] outputs =
            {
                Path.Combine(_outDir, "posts", "index.html"),
                Path.Combine(_outDir, "posts", "page", "2.html"),
                Path.Combine(_outDir, "posts", "tag", "dotnet.html"),
                Path.Combine(_outDir, "posts", "categ", "guides.html")
            };

            foreach (string outputPath in outputs)
            {
                Assert.True(File.Exists(outputPath), $"Expected output not found: {outputPath}");
                string html = File.ReadAllText(outputPath);
                Assert.Contains($"REL={expectedRel}|ABS={expectedAbs};", html);
                Assert.Contains($"PREL={expectedRel}|PABS={expectedAbs};", html);
                Assert.DoesNotContain("/page/images/", html);
                Assert.DoesNotContain("/tag/images/", html);
                Assert.DoesNotContain("/categ/images/", html);
            }
        }

        /// <summary>
        /// Verifies that a <c>Web.config</c> with <c>MIIS:published=false</c> inside <c>_data/authors/</c> does not hide
        /// author entries from <c>!!filesFromFolder ~/_data/authors</c> when rendering a page in <c>posts/</c>,
        /// while a non-underscore folder with <c>MIIS:published=false</c> still emits no standalone HTML.
        /// </summary>
        [Fact]
        public void HiddenDataSubfolder_RendersAuthorDataInPosts_WhileHiddenFolderEmitsNoStandaloneHtml()
        {
            string authorsDir = Path.Combine(_siteDir, "_data", "authors");
            string hiddenDir = Path.Combine(_siteDir, "hidden");
            Directory.CreateDirectory(authorsDir);
            Directory.CreateDirectory(hiddenDir);

            File.WriteAllText(Path.Combine(authorsDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:published"" value=""false"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(authorsDir, "self.md"), @"---
name: Jane Doe
bio: Technical writer
image: jane.png
---
Author bio body");

            File.WriteAllText(Path.Combine(hiddenDir, "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:published"" value=""false"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(hiddenDir, "secret.md"), @"---
title: Secret Page
---
Should not be emitted");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:allauthors"" value=""!!filesFromFolder ~/_data/authors"" />
    <add key=""MIIS:author"" value=""self"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "post1.md"), @"---
title: Post With Author
---
{% assign postauthor = allauthors | with_name: author | first %}Author={{ postauthor.name }}|Bio={{ postauthor.bio }}|Img={{ postauthor.image }}");

            BuildResult r = RunBuild();
            Assert.True(r.Success, string.Join(Environment.NewLine, r.Errors));

            string postHtmlPath = Path.Combine(_outDir, "posts", "post1.html");
            Assert.True(File.Exists(postHtmlPath));
            string postHtml = File.ReadAllText(postHtmlPath);
            Assert.Contains("Author=Jane Doe|Bio=Technical writer|Img=jane.png", postHtml);

            Assert.False(File.Exists(Path.Combine(_outDir, "_data", "authors", "self.html")));
            Assert.False(File.Exists(Path.Combine(_outDir, "hidden", "secret.html")));
        }

        /// <summary>
        /// Verifies <see cref="Paginator"/> URL generation for taxonomy-filtered pagination (category and tag),
        /// ensuring page 1 uses <c>categ/{slug}.html</c> / <c>tag/{slug}.html</c> while pages 2..N use
        /// <c>categ/{slug}/page/{page}.html</c> / <c>tag/{slug}/page/{page}.html</c>, anchored to both root and non-root base paths.
        /// </summary>
        [Theory]
        [InlineData("/posts/", "categ", "guias-tecnicas", "/posts/categ/guias-tecnicas.html", "/posts/categ/guias-tecnicas/page/2.html", "/posts/categ/guias-tecnicas/page/3.html")]
        [InlineData("/sub/posts/", "categ", "guias-tecnicas", "/sub/posts/categ/guias-tecnicas.html", "/sub/posts/categ/guias-tecnicas/page/2.html", "/sub/posts/categ/guias-tecnicas/page/3.html")]
        [InlineData("/posts/", "tag", "visual-studio", "/posts/tag/visual-studio.html", "/posts/tag/visual-studio/page/2.html", "/posts/tag/visual-studio/page/3.html")]
        [InlineData("/sub/posts/", "tag", "visual-studio", "/sub/posts/tag/visual-studio.html", "/sub/posts/tag/visual-studio/page/2.html", "/sub/posts/tag/visual-studio/page/3.html")]
        public void Paginator_TaxonomyUrls_Page1UsesTaxonomyRoute_AndSubPagesUsePageRoute(
            string baseDirUrl,
            string kind,
            string slug,
            string expectedP1,
            string expectedP2,
            string expectedP3)
        {
            var dummyFiles = new List<MIISFile> { null, null, null, null, null };
            string firstPageRel = (kind == "tag" ? Paginator.DefaultTagRoute : Paginator.DefaultCategRoute).Replace("{slug}", slug);
            string subPageFormat = (kind == "tag" ? Paginator.DefaultTagPageUrlFormat : Paginator.DefaultCategPageUrlFormat).Replace("{slug}", slug);

            var p1 = new Paginator(dummyFiles, currentPage: 1, pageSize: 2, baseDirUrl, subPageFormat, firstPageRel);
            Assert.Equal(3, p1.TotalPages);
            Assert.Null(p1.PreviousPageUrl);
            Assert.Equal(expectedP2, p1.NextPageUrl);
            Assert.Equal(new[] { expectedP1, expectedP2, expectedP3 }, p1.PageUrls);

            var p2 = new Paginator(dummyFiles, currentPage: 2, pageSize: 2, baseDirUrl, subPageFormat, firstPageRel);
            Assert.Equal(expectedP1, p2.PreviousPageUrl);
            Assert.Equal(expectedP3, p2.NextPageUrl);
            Assert.Equal(new[] { expectedP1, expectedP2, expectedP3 }, p2.PageUrls);

            var p3 = new Paginator(dummyFiles, currentPage: 3, pageSize: 2, baseDirUrl, subPageFormat, firstPageRel);
            Assert.Equal(expectedP2, p3.PreviousPageUrl);
            Assert.Null(p3.NextPageUrl);
        }

        /// <summary>
        /// End-to-end test for paginated category (and tag) static generation:
        /// emits <c>categ/guias-tecnicas.html</c>, <c>categ/guias-tecnicas/page/2.html</c>, and <c>categ/guias-tecnicas/page/3.html</c>,
        /// verifies navigation URLs and <c>relative_url</c> images on all 3 pages (root and non-root <c>--base-path</c>),
        /// verifies incremental no-op skips preserve all 3 pages, and verifies shrinking the category to 2 posts deletes
        /// <c>page/2.html</c> and <c>page/3.html</c> and prunes the empty <c>page/</c> directory.
        /// </summary>
        [Theory]
        [InlineData("/", "/posts")]
        [InlineData("/sub/", "/sub/posts")]
        public void PaginatedCategory_EmitsSubPages_PreservesOnIncrementalSkip_AndCleansUpWhenShrunk(
            string basePath,
            string expectedPrefix)
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Paginate"" value=""2"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Recursos
paginator: !!PaginatorForFolder ./
---
Categ={{categ}}|Tag={{tag}}
Page={{paginator.page}}/{{paginator.total_pages}}|Prev={{paginator.previous_page_url}}|Next={{paginator.next_page_url}}|All={% for u in paginator.page_urls %}[{{u}}]{% endfor %}
Items:{% for p in paginator.files %}[{{p.title}}|IMG={{p.image | relative_url}}]{% endfor %}
Categs:{% for c in categs %}{{c.name}}{% endfor %}|Tags:{% for t in tags %}{{t.name}}{% endfor %}");

            for (int i = 1; i <= 5; i++)
            {
                File.WriteAllText(Path.Combine(_siteDir, "posts", $"g{i}.md"),
                    $"---\ntitle: Guía {i}\ndate: 2024-01-0{i}\nimage: img/g{i}.webp\ncategories: [Guías Técnicas]\ntags: [Diseño Web]\n---\nBody {i}");
            }

            // 1. Initial full build
            BuildResult r1 = RunBuild(clean: true, basePath: basePath);
            Assert.True(r1.Success, string.Join(Environment.NewLine, r1.Errors));

            string categP1 = Path.Combine(_outDir, "posts", "categ", "guias-tecnicas.html");
            string categP2 = Path.Combine(_outDir, "posts", "categ", "guias-tecnicas", "page", "2.html");
            string categP3 = Path.Combine(_outDir, "posts", "categ", "guias-tecnicas", "page", "3.html");
            string tagP1 = Path.Combine(_outDir, "posts", "tag", "diseno-web.html");
            string tagP2 = Path.Combine(_outDir, "posts", "tag", "diseno-web", "page", "2.html");
            string tagP3 = Path.Combine(_outDir, "posts", "tag", "diseno-web", "page", "3.html");

            Assert.True(File.Exists(categP1));
            Assert.True(File.Exists(categP2));
            Assert.True(File.Exists(categP3));
            Assert.True(File.Exists(tagP1));
            Assert.True(File.Exists(tagP2));
            Assert.True(File.Exists(tagP3));

            string expectedCategAll = $"[{expectedPrefix}/categ/guias-tecnicas.html][{expectedPrefix}/categ/guias-tecnicas/page/2.html][{expectedPrefix}/categ/guias-tecnicas/page/3.html]";
            string c1Html = File.ReadAllText(categP1);
            string c2Html = File.ReadAllText(categP2);
            string c3Html = File.ReadAllText(categP3);

            Assert.Contains("Categ=Guías Técnicas|Tag=", c1Html);
            Assert.DoesNotContain("Categ=guias-tecnicas", c1Html);
            Assert.Contains($"Page=1/3|Prev=|Next={expectedPrefix}/categ/guias-tecnicas/page/2.html|All={expectedCategAll}", c1Html);
            Assert.Contains($"[Guía 5|IMG={expectedPrefix}/img/g5.webp][Guía 4|IMG={expectedPrefix}/img/g4.webp]", c1Html);

            Assert.Contains("Categ=Guías Técnicas|Tag=", c2Html);
            Assert.DoesNotContain("Categ=guias-tecnicas", c2Html);
            Assert.Contains($"Page=2/3|Prev={expectedPrefix}/categ/guias-tecnicas.html|Next={expectedPrefix}/categ/guias-tecnicas/page/3.html|All={expectedCategAll}", c2Html);
            Assert.Contains($"[Guía 3|IMG={expectedPrefix}/img/g3.webp][Guía 2|IMG={expectedPrefix}/img/g2.webp]", c2Html);

            Assert.Contains("Categ=Guías Técnicas|Tag=", c3Html);
            Assert.DoesNotContain("Categ=guias-tecnicas", c3Html);
            Assert.Contains($"Page=3/3|Prev={expectedPrefix}/categ/guias-tecnicas/page/2.html|Next=|All={expectedCategAll}", c3Html);
            Assert.Contains($"[Guía 1|IMG={expectedPrefix}/img/g1.webp]", c3Html);

            // Verify tag display label and pagination navigation links as well
            string t1Html = File.ReadAllText(tagP1);
            string t2Html = File.ReadAllText(tagP2);
            Assert.Contains("Categ=|Tag=Diseño Web", t1Html);
            Assert.DoesNotContain("Tag=diseno-web", t1Html);
            Assert.Contains("Categ=|Tag=Diseño Web", t2Html);
            Assert.DoesNotContain("Tag=diseno-web", t2Html);
            Assert.Contains($"Page=2/3|Prev={expectedPrefix}/tag/diseno-web.html|Next={expectedPrefix}/tag/diseno-web/page/3.html", t2Html);

            // 2. Incremental no-op build must skip AND preserve all 3 category pages (and all 3 tag pages)
            BuildResult r2 = RunBuild(clean: false, basePath: basePath);
            Assert.True(r2.Success, string.Join(Environment.NewLine, r2.Errors));
            Assert.Empty(r2.RenderedPages);
            Assert.Empty(r2.DeletedOutputs);
            Assert.Contains("posts/categ/guias-tecnicas.html", r2.SkippedPages);
            Assert.Contains("posts/categ/guias-tecnicas/page/2.html", r2.SkippedPages);
            Assert.Contains("posts/categ/guias-tecnicas/page/3.html", r2.SkippedPages);
            Assert.True(File.Exists(categP1));
            Assert.True(File.Exists(categP2));
            Assert.True(File.Exists(categP3));

            // 3. Shrink category from 5 posts (3 pages) to 2 posts (1 page) -> page/2.html and page/3.html must be deleted
            File.Delete(Path.Combine(_siteDir, "posts", "g3.md"));
            File.Delete(Path.Combine(_siteDir, "posts", "g4.md"));
            File.Delete(Path.Combine(_siteDir, "posts", "g5.md"));

            BuildResult r3 = RunBuild(clean: false, basePath: basePath);
            Assert.True(r3.Success, string.Join(Environment.NewLine, r3.Errors));
            Assert.True(File.Exists(categP1));
            Assert.False(File.Exists(categP2));
            Assert.False(File.Exists(categP3));
            Assert.False(Directory.Exists(Path.Combine(_outDir, "posts", "categ", "guias-tecnicas")));
            Assert.Contains("posts/categ/guias-tecnicas/page/2.html", r3.DeletedOutputs);
            Assert.Contains("posts/categ/guias-tecnicas/page/3.html", r3.DeletedOutputs);
            Assert.False(File.Exists(tagP2));
            Assert.False(File.Exists(tagP3));
            Assert.Contains("posts/tag/diseno-web/page/2.html", r3.DeletedOutputs);
            Assert.Contains("posts/tag/diseno-web/page/3.html", r3.DeletedOutputs);
        }

        /// <summary>
        /// Verifies that <see cref="BuildOptions.CleanUrls"/> (<c>--clean-urls</c>) omits <c>.html</c> in generated URLs
        /// (<c>{{url}}</c>, <c>MIISFile.URL</c>, <c>tag_url</c>, <c>categ_url</c>, <c>paginator.*_url</c>) while still emitting
        /// <c>.html</c> files on disk, keeping non-HTML extensions (e.g. <c>.xml</c>), and invalidating incremental cache when toggled.
        /// </summary>
        [Fact]
        public void CleanUrls_OmitsHtmlInGeneratedUrls_EmitsHtmlFiles_AndInvalidatesCacheWhenToggled()
        {
            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Paginate"" value=""1"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
  </appSettings>
</configuration>");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "index.md"), @"---
title: Blog
paginator: !!PaginatorForFolder ./
---
SelfUrl={{url}}
Next={{paginator.next_page_url}}|All={% for u in paginator.page_urls %}[{{u}}]{% endfor %}
Posts:{% for p in paginator.files %}[{{p.url}}]{% endfor %}
Categs:{% for c in categs %}[{{c | categ_url}}]{% endfor %}
Tags:{% for t in tags %}[{{t | tag_url}}]{% endfor %}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "p1.md"),
                "---\ntitle: Post 1\ndate: 2024-01-01\ncategories: [Guias]\ntags: [DotNet]\n---\nSelf={{url}}");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "p2.md"),
                "---\ntitle: Post 2\ndate: 2024-01-02\ncategories: [Guias]\ntags: [DotNet]\n---\nSelf={{url}}");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "atom.mdh"),
                "---\nTemplateName: raw\nMIME: application/atom+xml\nListed: false\n---\nFeedUrl={{url}}");

            var builder = new StaticSiteBuilder();
            BuildResult cleanResult = builder.Build(new BuildOptions
            {
                SourceDir = _siteDir,
                OutputDir = _outDir,
                BaseUrl = "https://example.com",
                BasePath = "/",
                Clean = true,
                CleanUrls = true
            });
            Assert.True(cleanResult.Success, string.Join(Environment.NewLine, cleanResult.Errors));

            // Physical files still emit with .html (and .xml for non-HTML MIME)
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "index.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "p1.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "p2.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "atom.xml")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "page", "2.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "categ", "guias.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "categ", "guias", "page", "2.html")));
            Assert.True(File.Exists(Path.Combine(_outDir, "posts", "tag", "dotnet.html")));

            string indexHtml = File.ReadAllText(Path.Combine(_outDir, "posts", "index.html"));
            Assert.Contains("Next=/posts/page/2|All=[/posts/page/1][/posts/page/2]", indexHtml);
            Assert.Contains("Posts:[/posts/p2]", indexHtml);
            Assert.Contains("Categs:[/posts/categ/guias]", indexHtml);
            Assert.Contains("Tags:[/posts/tag/dotnet]", indexHtml);

            string p1Html = File.ReadAllText(Path.Combine(_outDir, "posts", "p1.html"));
            Assert.Contains("Self=/posts/p1", p1Html);

            string atomXml = File.ReadAllText(Path.Combine(_outDir, "posts", "atom.xml"));
            Assert.Contains("FeedUrl=/posts/atom.xml", atomXml);

            string categP1Html = File.ReadAllText(Path.Combine(_outDir, "posts", "categ", "guias.html"));
            Assert.Contains("SelfUrl=/posts/categ/guias", categP1Html);
            Assert.Contains("Next=/posts/categ/guias/page/2|All=[/posts/categ/guias][/posts/categ/guias/page/2]", categP1Html);

            // Toggling CleanUrls off must invalidate the global fingerprint and rebuild URLs with .html
            BuildResult defaultResult = builder.Build(new BuildOptions
            {
                SourceDir = _siteDir,
                OutputDir = _outDir,
                BaseUrl = "https://example.com",
                BasePath = "/",
                Clean = false,
                CleanUrls = false
            });
            Assert.True(defaultResult.Success, string.Join(Environment.NewLine, defaultResult.Errors));
            Assert.NotEmpty(defaultResult.RenderedPages);

            string indexHtmlWithExt = File.ReadAllText(Path.Combine(_outDir, "posts", "index.html"));
            Assert.Contains("Categs:[/posts/categ/guias.html]", indexHtmlWithExt);
            Assert.Contains("Tags:[/posts/tag/dotnet.html]", indexHtmlWithExt);
            Assert.Contains("Posts:[/posts/p2.html]", indexHtmlWithExt);
        }

        /// <summary>
        /// Verifies that dynamic IIS mode (<see cref="HttpMIISRuntimeContext"/>, where <c>IsStaticMode == false</c>
        /// and <c>OmitHtmlExtensionInUrls == true</c>) omits <c>.html</c> in <c>tag_url</c>, <c>categ_url</c>,
        /// and <c>PaginatorForFolder</c> URLs.
        /// </summary>
        [Fact]
        public void DynamicMode_TagCategAndPaginatorUrls_OmitHtmlExtension()
        {
            Assert.False(HttpMIISRuntimeContext.Instance.IsStaticMode);
            Assert.True(HttpMIISRuntimeContext.Instance.OmitHtmlExtensionInUrls);

            File.WriteAllText(Path.Combine(_siteDir, "posts", "Web.config"), @"<?xml version=""1.0""?>
<configuration>
  <appSettings>
    <add key=""MIIS:Paginate"" value=""1"" />
    <add key=""MIIS:categs"" value=""!!CategsFromFolder ./"" />
    <add key=""MIIS:tags"" value=""!!TagsFromFolder ./"" />
  </appSettings>
</configuration>");

            string indexPath = Path.Combine(_siteDir, "posts", "index.md");
            File.WriteAllText(indexPath, @"---
title: Blog
paginator: !!PaginatorForFolder ./
---
Next={{paginator.next_page_url}}|All={% for u in paginator.page_urls %}[{{u}}]{% endfor %}
Categs:{% for c in categs %}[{{c | categ_url}}]{% endfor %}
Tags:{% for t in tags %}[{{t | tag_url}}]{% endfor %}");

            File.WriteAllText(Path.Combine(_siteDir, "posts", "p1.md"),
                "---\ntitle: Post 1\ndate: 2024-01-01\ncategories: [Guias]\ntags: [DotNet]\n---\nBody 1");
            File.WriteAllText(Path.Combine(_siteDir, "posts", "p2.md"),
                "---\ntitle: Post 2\ndate: 2024-01-02\ncategories: [Guias]\ntags: [DotNet]\n---\nBody 2");

            // Use a lightweight dynamic-mode context (IsStaticMode=false, OmitHtmlExtensionInUrls=true)
            // backed by the same site files to exercise UrlFilters and PaginatorForParamSrc without HttpContext.
            var staticBacking = new StaticMIISRuntimeContext(_siteDir, "https://example.com", "/", null, omitHtmlExtensionInUrls: true);
            staticBacking.SetCurrentPage(indexPath);
            var dynamicRuntime = new DynamicRuntimeAdapter(staticBacking);

            using (MIISRuntimeContext.Use(dynamicRuntime))
            {
                Renderer.EnsureInitialized();
                Renderer.ConfigureDotLiquid();
                var md = new MarkdownFile(indexPath);
                string html = md.FinalHtml;

                Assert.Contains("Next=/posts/page/2|All=[/posts/page/1][/posts/page/2]", html);
                Assert.Contains("Categs:[/posts/categ/guias]", html);
                Assert.Contains("Tags:[/posts/tag/dotnet]", html);
            }
        }

        private sealed class DynamicRuntimeAdapter : IMIISRuntimeContext
        {
            private readonly IMIISRuntimeContext _inner;
            public DynamicRuntimeAdapter(IMIISRuntimeContext inner) => _inner = inner;

            public bool IsStaticMode => false;
            public bool OmitHtmlExtensionInUrls => true;
            public string PhysicalApplicationPath => _inner.PhysicalApplicationPath;
            public string BaseUrl => _inner.BaseUrl;
            public string Domain => _inner.Domain;
            public string BasePath => _inner.BasePath;
            public string CurrentRequestRawUrl => _inner.CurrentRequestRawUrl;
            public string CurrentRequestLocalPath => _inner.CurrentRequestLocalPath;
            public string CurrentPageDirectoryUrl => _inner.CurrentPageDirectoryUrl;
            public string QueryStringRaw => _inner.QueryStringRaw;
            public System.Collections.Specialized.NameValueCollection QueryString => _inner.QueryString;
            public bool IsAuthenticated => _inner.IsAuthenticated;
            public string AuthType => _inner.AuthType;
            public string UserName => _inner.UserName;
            public string ClientIp => _inner.ClientIp;
            public string GetRequestParam(string name) => _inner.GetRequestParam(name);
            public string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "") => _inner.GetConfigValue(key, currentFilePath, defaultValue);
            public string MapPath(string virtualOrRelativePath, string currentFilePath = null) => _inner.MapPath(virtualOrRelativePath, currentFilePath);
            public string GetAbsolutePath(string physicalPath) => _inner.GetAbsolutePath(physicalPath);
            public string ToAbsoluteUrl(string path, string currentLocalPath = null) => _inner.ToAbsoluteUrl(path, currentLocalPath);
            public string TransformVirtualPaths(string content) => _inner.TransformVirtualPaths(content);
            public string[] GetExtensionDirectories() => _inner.GetExtensionDirectories();
            public object CacheGet(string key) => _inner.CacheGet(key);
            public void CacheSet(string key, object value, IEnumerable<string> fileDependencies = null, IEnumerable<System.Web.Caching.CacheDependency> specialDependencies = null, double timeoutSeconds = 0)
                => _inner.CacheSet(key, value, fileDependencies, specialDependencies, timeoutSeconds);
            public List<string> GetTemplateDependencies(string templatePath) => _inner.GetTemplateDependencies(templatePath);
            public void SetTemplateDependencies(string templatePath, List<string> dependencies) => _inner.SetTemplateDependencies(templatePath, dependencies);
        }
    }
}
