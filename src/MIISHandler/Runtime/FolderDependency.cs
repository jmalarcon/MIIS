using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Represents a physical folder (and optionally its subdirectories) that a rendered page depends on,
    /// such as folder listings created by <c>FilesFromFolder</c>, <c>PaginatorForFolder</c>,
    /// <c>TagsFromFolder</c>, <c>CategsFromFolder</c>, or <c>RelatedPosts</c>.
    /// </summary>
    public sealed class FolderDependency : IEquatable<FolderDependency>
    {
        private static readonly string[] EmptyValues = new string[0];

        /// <summary>
        /// Creates a normalized folder dependency descriptor with optional taxonomy filters.
        /// </summary>
        /// <param name="folderPath">Physical path to the watched folder; normalized via <see cref="Path.GetFullPath(string)"/>.</param>
        /// <param name="topOnly"><c>true</c> to watch only direct children; <c>false</c> to include all subdirectories.</param>
        /// <param name="includeDefaultFiles"><c>true</c> if <c>index</c>/<c>default</c> files are included in the folder scope.</param>
        /// <param name="tags">Optional tag names restricting this dependency to files sharing at least one tag (case-insensitive).</param>
        /// <param name="categories">Optional category names restricting this dependency to files sharing at least one category (case-insensitive).</param>
        public FolderDependency(
            string folderPath,
            bool topOnly,
            bool includeDefaultFiles = false,
            IEnumerable<string> tags = null,
            IEnumerable<string> categories = null)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be null or empty.", nameof(folderPath));

            // Trim trailing separators so equivalent paths compare identically in HashSet/Dictionary keys.
            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
            Tags = NormalizeTaxonomyValues(tags);
            Categories = NormalizeTaxonomyValues(categories);
        }

        /// <summary>Normalized full physical path to the watched directory (no trailing separator).</summary>
        public string FolderPath { get; }

        /// <summary>Whether enumeration is restricted to the top directory (<c>true</c>) or includes subdirectories (<c>false</c>).</summary>
        public bool TopOnly { get; }

        /// <summary>Whether default document names (<c>index</c>, <c>default</c>) participate in this folder scope.</summary>
        public bool IncludeDefaultFiles { get; }

        /// <summary>Normalized (trimmed, lowercased, deduplicated, sorted) tag filter list, or empty when unfiltered by tags.</summary>
        public IReadOnlyList<string> Tags { get; }

        /// <summary>Normalized (trimmed, lowercased, deduplicated, sorted) category filter list, or empty when unfiltered by categories.</summary>
        public IReadOnlyList<string> Categories { get; }

        /// <summary><c>true</c> when this folder dependency is scoped to one or more tags or categories.</summary>
        public bool HasTaxonomyFilter => Tags.Count > 0 || Categories.Count > 0;

        /// <summary>
        /// Compares two folder dependencies using case-insensitive path matching (Windows NTFS semantics),
        /// exact <see cref="TopOnly"/> and <see cref="IncludeDefaultFiles"/> flags, and case-insensitive taxonomy filter sequences.
        /// </summary>
        public bool Equals(FolderDependency other)
        {
            if (ReferenceEquals(null, other)) return false;
            if (ReferenceEquals(this, other)) return true;
            return string.Equals(FolderPath, other.FolderPath, StringComparison.OrdinalIgnoreCase)
                && TopOnly == other.TopOnly
                && IncludeDefaultFiles == other.IncludeDefaultFiles
                && Tags.SequenceEqual(other.Tags, StringComparer.OrdinalIgnoreCase)
                && Categories.SequenceEqual(other.Categories, StringComparer.OrdinalIgnoreCase);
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
                hash = (hash * 397) ^ Tags.Count;
                for (int i = 0; i < Tags.Count; i++)
                    hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Tags[i]);
                hash = (hash * 397) ^ Categories.Count;
                for (int i = 0; i < Categories.Count; i++)
                    hash = (hash * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(Categories[i]);
                return hash;
            }
        }

        private static IReadOnlyList<string> NormalizeTaxonomyValues(IEnumerable<string> values)
        {
            if (values == null)
                return EmptyValues;

            string[] normalized = values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return normalized.Length == 0 ? EmptyValues : normalized;
        }
    }
}
