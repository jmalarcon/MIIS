using System;
using System.IO;
using MIIS.Cli;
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

        private BuildResult RunBuild(bool clean = false)
        {
            var builder = new StaticSiteBuilder();
            return builder.Build(new BuildOptions
            {
                SourceDir = _siteDir,
                OutputDir = _outDir,
                BaseUrl = "https://example.com",
                BasePath = "/",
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
            Assert.Contains("Posts:[Alpha One]", vsHtml);
            Assert.DoesNotContain("[Beta One]", vsHtml);
            // Verify tag_url and categ_url stay anchored at /posts/ even when rendered inside /posts/tag/visual-studio.html
            Assert.Contains("href=\"/posts/tag/visual-studio.html\"", vsHtml);
            Assert.Contains("href=\"/posts/categ/guides.html\"", vsHtml);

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

            // 1. Full build: 220 posts + index.md + 11 page variants + 10 tag variants + 4 categ variants = 246
            BuildResult r1 = RunBuild();
            Assert.True(r1.Success, string.Join(Environment.NewLine, r1.Errors));
            Assert.Equal(246, r1.RenderedPages.Count);

            // 2. No-op incremental build skips all 246 outputs
            BuildResult r2 = RunBuild();
            Assert.True(r2.Success);
            Assert.Empty(r2.RenderedPages);
            Assert.Equal(246, r2.SkippedPages.Count);

            // 3. Edit post-000.md (tag-0, cat-0) -> rebuilds post-000, index, 11 pagination pages, tag-0, cat-0 (15 total)
            //    and skips 219 other posts + 9 other tags + 3 other categories (231 skipped)!
            File.WriteAllText(Path.Combine(_siteDir, "posts", "post-000.md"),
                "---\ntitle: Post 0 Updated\ndate: 2024-01-01\ntags: [tag-0]\ncategories: [cat-0]\n---\nUpdated body");

            BuildResult r3 = RunBuild();
            Assert.True(r3.Success);
            Assert.Equal(15, r3.RenderedPages.Count);
            Assert.Equal(231, r3.SkippedPages.Count);
            Assert.Contains("posts/post-000.md", r3.RenderedPages);
            Assert.Contains("posts/tag/tag-0.html", r3.RenderedPages);
            Assert.Contains("posts/categ/cat-0.html", r3.RenderedPages);
            Assert.Contains("posts/tag/tag-1.html", r3.SkippedPages);
            Assert.Contains("posts/categ/cat-1.html", r3.SkippedPages);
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
    }
}
