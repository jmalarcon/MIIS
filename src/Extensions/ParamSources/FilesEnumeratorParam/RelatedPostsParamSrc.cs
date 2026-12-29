using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MIISFilesEnumeratorFMS;

namespace MIISHandler.FMSources
{
    /// <summary>
    /// Front-Matter source (<c>!!RelatedPosts</c>) that returns up to <c>maxCount</c> published, listed posts
    /// from a folder that share at least one tag or category with the current file, prioritizing tag matches
    /// over category matches (each sorted by descending publish date) and registering a taxonomy-scoped
    /// <see cref="Runtime.FolderDependency"/> for granular incremental builds.
    /// </summary>
    public class RelatedPostsParamSrc : IFMSource
    {
        private const int DefaultMaxCount = 3;
        private static readonly string[] EmptyStrings = new string[0];

        /// <inheritdoc />
        string IFMSource.SourceName => "RelatedPosts";

        /// <summary>
        /// Resolves related posts for <paramref name="currentFile"/> from the target folder.
        /// Syntax: <c>!!RelatedPosts &lt;folderName&gt; [maxCount=3] [topFolderOnly=true] [includeDefFiles=false]</c>.
        /// </summary>
        /// <param name="currentFile">The file currently being rendered whose tags, categories, and path drive matching and self-exclusion.</param>
        /// <param name="parameters">Positional arguments: folder path (required), max count, top-folder-only flag, include-default-files flag.</param>
        /// <returns>A <see cref="List{T}"/> of <see cref="MIISFile"/> items (at most <c>maxCount</c>).</returns>
        object IFMSource.GetValue(MIISFile currentFile, params string[] parameters)
        {
            if (parameters == null || parameters.Length == 0 || string.IsNullOrWhiteSpace(parameters[0]))
                throw new Exception("Folder not specified!!");

            // Parameter 2 (optional): maximum number of related posts to return (default 3).
            int maxCount = DefaultMaxCount;
            if (parameters.Length > 1 && !string.IsNullOrWhiteSpace(parameters[1]))
            {
                if (int.TryParse(parameters[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMax))
                {
                    if (parsedMax <= 0)
                        return new List<MIISFile>();
                    maxCount = parsedMax;
                }
            }

            // Parameter 3 (optional): scan only the top directory (default true) or include subdirectories.
            bool topOnly = true;
            if (parameters.Length > 2 && !string.IsNullOrWhiteSpace(parameters[2]))
                topOnly = FilesEnumeratorHelper.IsTruthy(parameters[2].Trim());

            // Parameter 4 (optional): include index/default files (default false).
            bool includeDefFiles = false;
            if (parameters.Length > 3 && !string.IsNullOrWhiteSpace(parameters[3]))
                includeDefFiles = FilesEnumeratorHelper.IsTruthy(parameters[3].Trim());

            if (currentFile == null)
                return new List<MIISFile>();

            string[] currentTags = currentFile.Tags ?? EmptyStrings;
            string[] currentCategories = currentFile.Categories ?? EmptyStrings;

            // If the current file declares neither tags nor categories, skip scanning and register no folder dependency.
            if (currentTags.Length == 0 && currentCategories.Length == 0)
                return new List<MIISFile>();

            string folderPath = FilesEnumeratorHelper.GetFolderAbsPathFromName(parameters[0], currentFile.FilePath);
            IEnumerable<MarkdownFile> allFiles = FilesEnumeratorHelper.GetAllFilesFromFolder(folderPath, topOnly, includeDefFiles);

            var tagSet = new HashSet<string>(currentTags, StringComparer.OrdinalIgnoreCase);
            var categorySet = new HashSet<string>(currentCategories, StringComparer.OrdinalIgnoreCase);
            string currentNormalizedPath = NormalizePath(currentFile.FilePath);

            // Filter allFiles (including future-dated listed posts) to taxonomy matches so IIS cache timeouts
            // only expire early when a future post actually shares a tag or category with this page.
            var matchingAllFiles = new List<MarkdownFile>();
            foreach (MarkdownFile md in allFiles)
            {
                if (!md.IsListed || IsSameFile(md.FilePath, currentNormalizedPath))
                    continue;

                var proxy = new MIISFile(md);
                bool matchesTag = tagSet.Count > 0 && proxy.Tags.Any(t => tagSet.Contains(t));
                bool matchesCategory = !matchesTag && categorySet.Count > 0 && proxy.Categories.Any(c => categorySet.Contains(c));
                if (matchesTag || matchesCategory)
                    matchingAllFiles.Add(md);
            }

            // Register a taxonomy-scoped folder dependency so unrelated post edits do not invalidate this page in CLI.
            FilesEnumeratorHelper.AddFileCacheDependencies(
                currentFile,
                folderPath,
                matchingAllFiles,
                topOnly,
                includeDefFiles,
                currentTags,
                currentCategories);

            // Candidate list is already sorted by Date descending and restricted to published & listed files.
            var publishedCandidates = FilesEnumeratorHelper.OnlyPublished(allFiles)
                .Where(f => !IsSameFile(f.FilePath, currentNormalizedPath))
                .ToList();

            var results = new List<MIISFile>(Math.Min(maxCount, publishedCandidates.Count));
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Pass 1: Prioritize posts sharing at least one tag with the current file.
            if (tagSet.Count > 0)
            {
                foreach (MIISFile candidate in publishedCandidates)
                {
                    if (results.Count >= maxCount)
                        break;

                    if (candidate.Tags.Any(t => tagSet.Contains(t)))
                    {
                        string normalizedPath = NormalizePath(candidate.FilePath);
                        if (normalizedPath == null || seenPaths.Add(normalizedPath))
                            results.Add(candidate);
                    }
                }
            }

            // Pass 2: Fill remaining slots with posts sharing at least one category, avoiding duplicates.
            if (results.Count < maxCount && categorySet.Count > 0)
            {
                foreach (MIISFile candidate in publishedCandidates)
                {
                    if (results.Count >= maxCount)
                        break;

                    string normalizedPath = NormalizePath(candidate.FilePath);
                    if (normalizedPath != null && seenPaths.Contains(normalizedPath))
                        continue;

                    if (candidate.Categories.Any(c => categorySet.Contains(c)))
                    {
                        if (normalizedPath == null || seenPaths.Add(normalizedPath))
                            results.Add(candidate);
                    }
                }
            }

            return results;
        }

        private static string NormalizePath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }

        private static bool IsSameFile(string candidatePath, string currentNormalizedPath)
        {
            if (currentNormalizedPath == null || string.IsNullOrWhiteSpace(candidatePath))
                return false;

            return string.Equals(Path.GetFullPath(candidatePath), currentNormalizedPath, StringComparison.OrdinalIgnoreCase);
        }
    }
}
