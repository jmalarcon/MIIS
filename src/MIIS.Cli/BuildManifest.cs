using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace MIIS.Cli
{
    /// <summary>
    /// Persistent incremental build manifest serialized as JSON (default <c>.miis-cache.json</c>).
    /// Uses <see cref="DataContractJsonSerializer"/> to avoid external JSON package dependencies on .NET 4.5.
    /// </summary>
    [DataContract]
    public sealed class BuildManifest
    {
        /// <summary>Schema version; loading a manifest with a different version forces a clean rebuild.</summary>
        public const int CurrentVersion = 3;

        /// <summary>Schema version stored in the manifest file.</summary>
        [DataMember(Name = "version")]
        public int Version { get; set; } = CurrentVersion;

        /// <summary>SHA-256 fingerprint of global build inputs (baseUrl, basePath, DotLiquid conventions, extension DLL hashes).</summary>
        [DataMember(Name = "globalFingerprint")]
        public string GlobalFingerprint { get; set; } = string.Empty;

        /// <summary>Per-page dependency and hash snapshots recorded from the last successful build.</summary>
        [DataMember(Name = "pages")]
        public List<PageManifestEntry> Pages { get; set; } = new List<PageManifestEntry>();

        /// <summary>Per-variant (pagination, tag, category) dependency and hash snapshots recorded from the last successful build.</summary>
        [DataMember(Name = "variants")]
        public List<VariantManifestEntry> Variants { get; set; } = new List<VariantManifestEntry>();

        /// <summary>
        /// Loads an existing manifest from <paramref name="path"/>, returning <c>null</c> if missing,
        /// unreadable, corrupt, or from an incompatible schema version (safely falling back to a full rebuild).
        /// </summary>
        public static BuildManifest Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;

            try
            {
                var serializer = new DataContractJsonSerializer(typeof(BuildManifest));
                using (var stream = File.OpenRead(path))
                {
                    var manifest = serializer.ReadObject(stream) as BuildManifest;
                    if (manifest == null || manifest.Version != CurrentVersion)
                        return null;

                    if (manifest.Pages == null)
                        manifest.Pages = new List<PageManifestEntry>();
                    if (manifest.Variants == null)
                        manifest.Variants = new List<VariantManifestEntry>();

                    return manifest;
                }
            }
            catch
            {
                // Treat corrupt or partial manifests as a cache miss rather than failing the build.
                return null;
            }
        }

        /// <summary>Serializes this manifest as UTF-8 (no BOM) JSON to <paramref name="path"/>.</summary>
        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var serializer = new DataContractJsonSerializer(typeof(BuildManifest));
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, this);
                File.WriteAllText(path, Encoding.UTF8.GetString(ms.ToArray()), new UTF8Encoding(false));
            }
        }
    }

    /// <summary>Cached build state and dependency graph for a single source <c>.md</c>/<c>.mdh</c> page.</summary>
    [DataContract]
    public sealed class PageManifestEntry
    {
        /// <summary>Site-relative source path using forward slashes (e.g. <c>posts/index.md</c>).</summary>
        [DataMember(Name = "sourceRelativePath")]
        public string SourceRelativePath { get; set; }

        /// <summary>SHA-256 hash of the source file contents.</summary>
        [DataMember(Name = "sourceHash")]
        public string SourceHash { get; set; }

        /// <summary>Output-relative path of the generated file (e.g. <c>posts/index.html</c>), or <c>null</c> if unpublished/component.</summary>
        [DataMember(Name = "outputRelativePath")]
        public string OutputRelativePath { get; set; }

        /// <summary>SHA-256 hash of the generated output content so externally modified or deleted outputs are detected.</summary>
        [DataMember(Name = "outputHash")]
        public string OutputHash { get; set; }

        /// <summary>Whether the page was published at the time of the recorded build.</summary>
        [DataMember(Name = "isPublished")]
        public bool IsPublished { get; set; }

        /// <summary>Whether the page was marked <c>IsComponent: true</c> (skipped from standalone output).</summary>
        [DataMember(Name = "isComponent")]
        public bool IsComponent { get; set; }

        /// <summary>ISO-8601 UTC timestamp of a future <c>Date</c> if the page was unpublished solely because its publish date was in the future.</summary>
        [DataMember(Name = "scheduledPublishUtc")]
        public string ScheduledPublishUtc { get; set; }

        /// <summary><c>true</c> if an extension explicitly called <c>DisableCache()</c> or a dynamic request parameter was used.</summary>
        [DataMember(Name = "disableCache")]
        public bool DisableCache { get; set; }

        /// <summary>Physical files read while rendering this page (templates, includes, FPFs, components, insertfile, DataFromFile, ancestor Web.configs).</summary>
        [DataMember(Name = "fileDependencies")]
        public List<FileHashEntry> FileDependencies { get; set; } = new List<FileHashEntry>();

        /// <summary>Physical file paths that did not exist during the last build (optional <c>*fragments</c> and missing ancestor <c>Web.config</c>s).</summary>
        [DataMember(Name = "probedFileDependencies")]
        public List<string> ProbedFileDependencies { get; set; } = new List<string>();

        /// <summary>Watched folder scopes enumerated during rendering (e.g. <c>FilesFromFolder</c>, <c>TagsFromFolder</c>, <c>CategsFromFolder</c>).</summary>
        [DataMember(Name = "folderDependencies")]
        public List<FolderDependencyEntry> FolderDependencies { get; set; } = new List<FolderDependencyEntry>();

        /// <summary>
        /// Persisted pagination/taxonomy variant descriptors detected on this page so skipped parent pages
        /// still know which variants belong to them on incremental no-op runs.
        /// </summary>
        [DataMember(Name = "variantConfig")]
        public PageVariantConfigEntry VariantConfig { get; set; }
    }

    /// <summary>Persisted pagination and taxonomy auto-generation metadata detected for a source page.</summary>
    [DataContract]
    public sealed class PageVariantConfigEntry
    {
        /// <summary>Whether automatic pagination is active for this page.</summary>
        [DataMember(Name = "hasPagination")]
        public bool HasPagination { get; set; }

        /// <summary>Physical folder path being paginated.</summary>
        [DataMember(Name = "paginatorFolder")]
        public string PaginatorFolder { get; set; }

        /// <summary>Whether pagination scans top directory only.</summary>
        [DataMember(Name = "paginatorTopOnly")]
        public bool PaginatorTopOnly { get; set; }

        /// <summary>Whether pagination includes default files (<c>index</c>/<c>default</c>).</summary>
        [DataMember(Name = "paginatorIncludeDefault")]
        public bool PaginatorIncludeDefault { get; set; }

        /// <summary>Total pages emitted for pagination (<c>1..TotalPages</c>).</summary>
        [DataMember(Name = "paginatorTotalPages")]
        public int PaginatorTotalPages { get; set; }

        /// <summary>Route template for pagination pages (default <c>page/{page}.html</c>).</summary>
        [DataMember(Name = "pageRoute")]
        public string PageRoute { get; set; }

        /// <summary>Whether automatic tag page generation is active for this page.</summary>
        [DataMember(Name = "hasTags")]
        public bool HasTags { get; set; }

        /// <summary>Physical folder path scanned for tags.</summary>
        [DataMember(Name = "tagsFolder")]
        public string TagsFolder { get; set; }

        /// <summary>Whether tag scanning is restricted to top directory only.</summary>
        [DataMember(Name = "tagsTopOnly")]
        public bool TagsTopOnly { get; set; }

        /// <summary>Whether tag scanning includes default files.</summary>
        [DataMember(Name = "tagsIncludeDefault")]
        public bool TagsIncludeDefault { get; set; }

        /// <summary>Route template for tag pages (default <c>tag/{slug}.html</c>).</summary>
        [DataMember(Name = "tagRoute")]
        public string TagRoute { get; set; }

        /// <summary>Route template for paginated tag pages 2..N (default <c>tag/{slug}/page/{page}.html</c>).</summary>
        [DataMember(Name = "tagPageRoute")]
        public string TagPageRoute { get; set; }

        /// <summary>Distinct tag slugs active for this page.</summary>
        [DataMember(Name = "tagSlugs")]
        public List<string> TagSlugs { get; set; } = new List<string>();

        /// <summary>Canonical display label per tag slug (e.g. <c>visual-studio</c> to <c>Visual Studio</c>).</summary>
        [DataMember(Name = "tagLabels")]
        public Dictionary<string, string> TagLabels { get; set; } = new Dictionary<string, string>();

        /// <summary>Whether automatic category page generation is active for this page.</summary>
        [DataMember(Name = "hasCategories")]
        public bool HasCategories { get; set; }

        /// <summary>Physical folder path scanned for categories.</summary>
        [DataMember(Name = "categoriesFolder")]
        public string CategoriesFolder { get; set; }

        /// <summary>Whether category scanning is restricted to top directory only.</summary>
        [DataMember(Name = "categoriesTopOnly")]
        public bool CategoriesTopOnly { get; set; }

        /// <summary>Whether category scanning includes default files.</summary>
        [DataMember(Name = "categoriesIncludeDefault")]
        public bool CategoriesIncludeDefault { get; set; }

        /// <summary>Route template for category pages (default <c>categ/{slug}.html</c>).</summary>
        [DataMember(Name = "categRoute")]
        public string CategRoute { get; set; }

        /// <summary>Route template for paginated category pages 2..N (default <c>categ/{slug}/page/{page}.html</c>).</summary>
        [DataMember(Name = "categPageRoute")]
        public string CategPageRoute { get; set; }

        /// <summary>Whether paginated sub-pages (2..N) are allowed for tag/category variants (false when <c>StaticPagination: false</c>).</summary>
        [DataMember(Name = "allowTaxonomyPagination")]
        public bool AllowTaxonomyPagination { get; set; }

        /// <summary>Distinct category slugs active for this page.</summary>
        [DataMember(Name = "categorySlugs")]
        public List<string> CategorySlugs { get; set; } = new List<string>();

        /// <summary>Canonical display label per category slug (e.g. <c>guias-tecnicas</c> to <c>Guías Técnicas</c>).</summary>
        [DataMember(Name = "categoryLabels")]
        public Dictionary<string, string> CategoryLabels { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>Cached build state and granular dependency graph for a generated pagination, tag, or category variant.</summary>
    [DataContract]
    public sealed class VariantManifestEntry
    {
        /// <summary>Unique output-relative path using forward slashes (e.g. <c>posts/tag/dotnet.html</c>).</summary>
        [DataMember(Name = "outputRelativePath")]
        public string OutputRelativePath { get; set; }

        /// <summary>Site-relative path of the parent source page (e.g. <c>posts/index.md</c>).</summary>
        [DataMember(Name = "sourceRelativePath")]
        public string SourceRelativePath { get; set; }

        /// <summary>SHA-256 hash of the parent source page contents.</summary>
        [DataMember(Name = "sourceHash")]
        public string SourceHash { get; set; }

        /// <summary>Variant kind: <c>page</c>, <c>tag</c>, or <c>categ</c>.</summary>
        [DataMember(Name = "kind")]
        public string Kind { get; set; }

        /// <summary>Query string parameter value injected during rendering (page number or taxonomy display label).</summary>
        [DataMember(Name = "queryValue")]
        public string QueryValue { get; set; }

        /// <summary>Optional 1-based page number for paginated taxonomy sub-pages (2..N); null for page 1 or non-paginated variants.</summary>
        [DataMember(Name = "pageNumber")]
        public int? PageNumber { get; set; }

        /// <summary>Detected total paginator pages for a tag/category page-1 variant so skipped variants still plan sub-pages 2..N.</summary>
        [DataMember(Name = "totalPages")]
        public int TotalPages { get; set; }

        /// <summary>SHA-256 hash of the generated variant HTML file.</summary>
        [DataMember(Name = "outputHash")]
        public string OutputHash { get; set; }

        /// <summary><c>true</c> if an extension explicitly disabled caching while rendering this variant.</summary>
        [DataMember(Name = "disableCache")]
        public bool DisableCache { get; set; }

        /// <summary>Physical files read while rendering this variant.</summary>
        [DataMember(Name = "fileDependencies")]
        public List<FileHashEntry> FileDependencies { get; set; } = new List<FileHashEntry>();

        /// <summary>Probed missing file paths (optional fragments and missing ancestor <c>Web.config</c>s).</summary>
        [DataMember(Name = "probedFileDependencies")]
        public List<string> ProbedFileDependencies { get; set; } = new List<string>();

        /// <summary>Watched folder scopes (using filtered fingerprints for tag/category variants).</summary>
        [DataMember(Name = "folderDependencies")]
        public List<FolderDependencyEntry> FolderDependencies { get; set; } = new List<FolderDependencyEntry>();
    }

    /// <summary>Pairs a physical dependency file path with its SHA-256 content hash.</summary>
    [DataContract]
    public sealed class FileHashEntry
    {
        /// <summary>Full physical path to the dependency file.</summary>
        [DataMember(Name = "path")]
        public string Path { get; set; }

        /// <summary>SHA-256 content hash recorded when the page was rendered.</summary>
        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }
    }

    /// <summary>Serialized snapshot of a <see cref="MIISHandler.Runtime.FolderDependency"/> and its (optionally taxonomy-filtered) fingerprint.</summary>
    [DataContract]
    public sealed class FolderDependencyEntry
    {
        /// <summary>Full physical path to the watched directory.</summary>
        [DataMember(Name = "folderPath")]
        public string FolderPath { get; set; }

        /// <summary>Whether only direct children (<c>true</c>) or all subdirectories (<c>false</c>) are watched.</summary>
        [DataMember(Name = "topOnly")]
        public bool TopOnly { get; set; }

        /// <summary>Whether <c>index</c>/<c>default</c> files participate in the watched folder scope.</summary>
        [DataMember(Name = "includeDefaultFiles")]
        public bool IncludeDefaultFiles { get; set; }

        /// <summary>Optional taxonomy filter kind (<c>tag</c> or <c>categ</c>) for granular per-slug invalidation.</summary>
        [DataMember(Name = "filterKind")]
        public string FilterKind { get; set; }

        /// <summary>Optional taxonomy slug paired with <see cref="FilterKind"/>.</summary>
        [DataMember(Name = "filterSlug")]
        public string FilterSlug { get; set; }

        /// <summary>Optional normalized tag filter list restricting this folder fingerprint to files sharing at least one tag.</summary>
        [DataMember(Name = "tags")]
        public List<string> Tags { get; set; }

        /// <summary>Optional normalized category filter list restricting this folder fingerprint to files sharing at least one category.</summary>
        [DataMember(Name = "categories")]
        public List<string> Categories { get; set; }

        /// <summary>SHA-256 fingerprint over all matching MIIS files in the (optionally filtered) folder scope.</summary>
        [DataMember(Name = "fingerprint")]
        public string Fingerprint { get; set; }

        /// <summary>ISO-8601 UTC timestamp of the earliest future publish date in the folder, if any.</summary>
        [DataMember(Name = "nextFuturePublishUtc")]
        public string NextFuturePublishUtc { get; set; }
    }
}
