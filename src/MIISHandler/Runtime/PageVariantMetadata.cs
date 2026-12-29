using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Captures folder-enumeration parameters recorded when <c>FilesFromFolder</c> executes during page rendering.
    /// </summary>
    public sealed class FolderQueryMetadata
    {
        /// <summary>Initializes a new folder query descriptor.</summary>
        public FolderQueryMetadata(string folderPath, bool topOnly, bool includeDefaultFiles)
        {
            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
        }

        /// <summary>Normalized physical folder path enumerated by the page.</summary>
        public string FolderPath { get; }

        /// <summary>Whether only top-level files were enumerated.</summary>
        public bool TopOnly { get; }

        /// <summary>Whether <c>index</c>/<c>default</c> files were included.</summary>
        public bool IncludeDefaultFiles { get; }
    }

    /// <summary>
    /// Captures pagination metadata recorded when <c>PaginatorForFolder</c> executes during page rendering,
    /// enabling automatic static pagination generation without extra configuration.
    /// </summary>
    public sealed class PaginatorMetadata
    {
        /// <summary>Initializes a new pagination descriptor.</summary>
        public PaginatorMetadata(string folderPath, bool topOnly, bool includeDefaultFiles, int pageSize, int totalPages)
        {
            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
            PageSize = pageSize;
            TotalPages = totalPages;
        }

        /// <summary>Normalized physical folder path being paginated.</summary>
        public string FolderPath { get; }

        /// <summary>Whether pagination covers only top-level files.</summary>
        public bool TopOnly { get; }

        /// <summary>Whether <c>index</c>/<c>default</c> files participate in pagination.</summary>
        public bool IncludeDefaultFiles { get; }

        /// <summary>Number of items per page.</summary>
        public int PageSize { get; }

        /// <summary>Total number of generated pages (1..TotalPages).</summary>
        public int TotalPages { get; }
    }

    /// <summary>
    /// Captures distinct tag or category values recorded when <c>TagsFromFolder</c> or <c>CategsFromFolder</c>
    /// executes during page rendering, enabling automatic static taxonomy page generation.
    /// </summary>
    public sealed class TaxonomyMetadata
    {
        /// <summary>Initializes a new taxonomy descriptor with deduplicated values.</summary>
        public TaxonomyMetadata(string folderPath, bool topOnly, bool includeDefaultFiles, IEnumerable<string> values)
        {
            FolderPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            TopOnly = topOnly;
            IncludeDefaultFiles = includeDefaultFiles;
            Values = (values ?? Enumerable.Empty<string>())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(v => v, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Normalized physical folder path scanned for taxonomy values.</summary>
        public string FolderPath { get; }

        /// <summary>Whether only top-level files were scanned.</summary>
        public bool TopOnly { get; }

        /// <summary>Whether <c>index</c>/<c>default</c> files were included.</summary>
        public bool IncludeDefaultFiles { get; }

        /// <summary>Sorted distinct raw taxonomy values (tag or category names).</summary>
        public IReadOnlyList<string> Values { get; }
    }
}
