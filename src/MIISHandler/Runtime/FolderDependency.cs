using System;
using System.IO;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Represents a folder (and optionally its subdirectories) that a rendered page depends on
    /// (for example via FilesFromFolder, PaginatorForFolder, TagsFromFolder, or CategsFromFolder).
    /// </summary>
    public sealed class FolderDependency : IEquatable<FolderDependency>
    {
        public FolderDependency(string folderPath, bool topOnly, bool includeDefaultFiles = false)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be null or empty.", nameof(folderPath));

            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
        }

        public string FolderPath { get; }
        public bool TopOnly { get; }
        public bool IncludeDefaultFiles { get; }

        public bool Equals(FolderDependency other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return string.Equals(FolderPath, other.FolderPath, StringComparison.OrdinalIgnoreCase)
                && TopOnly == other.TopOnly
                && IncludeDefaultFiles == other.IncludeDefaultFiles;
        }

        public override bool Equals(object obj) => Equals(obj as FolderDependency);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(FolderPath);
                hash = (hash * 397) ^ TopOnly.GetHashCode();
                hash = (hash * 397) ^ IncludeDefaultFiles.GetHashCode();
                return hash;
            }
        }
    }
}
