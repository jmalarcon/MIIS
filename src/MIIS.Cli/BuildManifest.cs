using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace MIIS.Cli
{
    [DataContract]
    public sealed class BuildManifest
    {
        public const int CurrentVersion = 1;

        [DataMember(Name = "version")]
        public int Version { get; set; } = CurrentVersion;

        [DataMember(Name = "globalFingerprint")]
        public string GlobalFingerprint { get; set; } = string.Empty;

        [DataMember(Name = "pages")]
        public List<PageManifestEntry> Pages { get; set; } = new List<PageManifestEntry>();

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
                return null;
            }
        }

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

    [DataContract]
    public sealed class PageManifestEntry
    {
        [DataMember(Name = "sourceRelativePath")]
        public string SourceRelativePath { get; set; }

        [DataMember(Name = "sourceHash")]
        public string SourceHash { get; set; }

        [DataMember(Name = "outputRelativePath")]
        public string OutputRelativePath { get; set; }

        [DataMember(Name = "outputHash")]
        public string OutputHash { get; set; }

        [DataMember(Name = "isPublished")]
        public bool IsPublished { get; set; }

        [DataMember(Name = "isComponent")]
        public bool IsComponent { get; set; }

        [DataMember(Name = "scheduledPublishUtc")]
        public string ScheduledPublishUtc { get; set; }

        [DataMember(Name = "disableCache")]
        public bool DisableCache { get; set; }

        [DataMember(Name = "fileDependencies")]
        public List<FileHashEntry> FileDependencies { get; set; } = new List<FileHashEntry>();

        [DataMember(Name = "probedFileDependencies")]
        public List<string> ProbedFileDependencies { get; set; } = new List<string>();

        [DataMember(Name = "folderDependencies")]
        public List<FolderDependencyEntry> FolderDependencies { get; set; } = new List<FolderDependencyEntry>();
    }

    [DataContract]
    public sealed class FileHashEntry
    {
        [DataMember(Name = "path")]
        public string Path { get; set; }

        [DataMember(Name = "sha256")]
        public string Sha256 { get; set; }
    }

    [DataContract]
    public sealed class FolderDependencyEntry
    {
        [DataMember(Name = "folderPath")]
        public string FolderPath { get; set; }

        [DataMember(Name = "topOnly")]
        public bool TopOnly { get; set; }

        [DataMember(Name = "includeDefaultFiles")]
        public bool IncludeDefaultFiles { get; set; }

        [DataMember(Name = "fingerprint")]
        public string Fingerprint { get; set; }

        [DataMember(Name = "nextFuturePublishUtc")]
        public string NextFuturePublishUtc { get; set; }
    }
}
