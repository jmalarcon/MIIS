using System;
using System.IO;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Represents a physical folder (and optionally its subdirectories) that a rendered page depends on,
    /// such as folder listings created by <c>FilesFromFolder</c>, <c>PaginatorForFolder</c>,
    /// <c>TagsFromFolder</c>, or <c>CategsFromFolder</c>.
    /// </summary>
    public sealed class FolderDependency : IEquatable<FolderDependency>
    {
        /// <summary>
        /// Creates a normalized folder dependency descriptor.
        /// </summary>
        /// <param name="folderPath">Physical path to the watched folder; normalized via <see cref="Path.GetFullPath(string)"/>.</param>
        /// <param name="topOnly"><c>true</c> to watch only direct children; <c>false</c> to include all subdirectories.</param>
        /// <param name="includeDefaultFiles"><c>true</c> if <c>index</c>/<c>default</c> files are included in the folder scope.</param>
        public FolderDependency(string folderPath, bool topOnly, bool includeDefaultFiles = false)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be null or empty.", nameof(folderPath));

            // Trim trailing separators so equivalent paths compare identically in HashSet/Dictionary keys.
            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
        }

        /// <summary>Normalized full physical path to the watched directory (no trailing separator).</summary>
        public string FolderPath { get; }

        /// <summary>Whether enumeration is restricted to the top directory (<c>true</c>) or includes subdirectories (<c>false</c>).</summary>
        public bool TopOnly { get; }

        /// <summary>Whether default document names (<c>index</c>, <c>default</c>) participate in this folder scope.</summary>
        public bool IncludeDefaultFiles { get; }

        /// <summary>
        /// Compares two folder dependencies using case-insensitive path matching (Windows NTFS semantics)
        /// plus exact <see cref="TopOnly"/> and <see cref="IncludeDefaultFiles"/> flags.
        /// </summary>
        public bool Equals(FolderDependency other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return string.Equals(FolderPath, other.FolderPath, StringComparison.OrdinalIgnoreCase)
                && TopOnly == other.TopOnly
                && IncludeDefaultFiles == other.IncludeDefaultFiles;
        }

        /// <inheritdoc />
        public override bool Equals(object obj) => Equals(obj as FolderDependency);

        /// <inheritdoc />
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
