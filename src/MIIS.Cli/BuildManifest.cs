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
        public const int CurrentVersion = 1;

        /// <summary>Schema version stored in the manifest file.</summary>
        [DataMember(Name = "version")]
        public int Version { get; set; } = CurrentVersion;

        /// <summary>SHA-256 fingerprint of global build inputs (baseUrl, basePath, DotLiquid conventions, extension DLL hashes).</summary>
        [DataMember(Name = "globalFingerprint")]
        public string GlobalFingerprint { get; set; } = string.Empty;

        /// <summary>Per-page dependency and hash snapshots recorded from the last successful build.</summary>
        [DataMember(Name = "pages")]
        public List<PageManifestEntry> Pages { get; set; } = new List<PageManifestEntry>();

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

    /// <summary>Serialized snapshot of a <see cref="MIISHandler.Runtime.FolderDependency"/> and its content fingerprint.</summary>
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

        /// <summary>SHA-256 fingerprint over all matching MIIS files in the folder scope.</summary>
        [DataMember(Name = "fingerprint")]
        public string Fingerprint { get; set; }

        /// <summary>ISO-8601 UTC timestamp of the earliest future publish date in the folder, if any.</summary>
        [DataMember(Name = "nextFuturePublishUtc")]
        public string NextFuturePublishUtc { get; set; }
    }
}
