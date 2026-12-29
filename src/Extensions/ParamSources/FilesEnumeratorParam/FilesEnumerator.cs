using System;
using System.Collections.Generic;
using System.IO;
using System.Web;
using System.Web.Caching;
using System.Linq;
using MIISHandler;
using MIISHandler.Runtime;

namespace MIISFilesEnumeratorFMS
{
    /// <summary>
    /// Helper class to retrieve files from folder in different ways
    /// </summary>
    internal static class FilesEnumeratorHelper
    {
        #region constants and private members
        //MIIS file extensions - Only MIIS files (.md or .mdh)
        internal static readonly string[] MIIS_EXTS = new string[] { MarkdownFile.MARKDOWN_DEF_EXT, MarkdownFile.HTML_EXT };
        private static readonly string[] EXCLUDED_FILE_NAMES = new string[] { "index", "default" };
        #endregion

        #region File management methods
        /// <summary>
        /// Returns all the files in an specific folder, excluding files begining with "_" and including only .md or .mdh files.
        /// </summary>
        /// <param name="folderPath">The full path to the folder that contains the files</param>
        /// <param name="topFolderOnly">If true the results will include files into subfolders too</param>
        /// <param name="excludedFileNames">A string array with the names of files (no extension) to exclude from the results</param>
        /// <returns>Returns files in the default order they have in disk. NO further ordering is done</returns>
        private static IEnumerable<MarkdownFile> GetAllFilesFromFolderInternal(string folderPath, bool topFolderOnly, string[] excludedFileNames = null)
        {
            if (!Directory.Exists(folderPath))
            {
                throw new DirectoryNotFoundException("Folder does not exist!!");
            }

            //Search top directory only or all subdirectories too
            SearchOption sfo = topFolderOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;

            DirectoryInfo di = new DirectoryInfo(folderPath);

            //By default exclude default names such as "index" or "default"
            if (excludedFileNames == null)
                excludedFileNames = EXCLUDED_FILE_NAMES;

            var allFiles = (from file in di.EnumerateFiles("*.*", sfo)
                                //Include only MIIS files and exclude files that start with "_" or with a default name (index or default)
                            where !file.Name.StartsWith("_") && MIIS_EXTS.Contains(file.Extension.ToLowerInvariant()) && 
                                  !excludedFileNames.Contains(Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant())
                            select new MarkdownFile(file.FullName)
                           );

            return allFiles;
        }

        /// <summary>
        /// Returns all the files in an specific folder, excluding files begining with "_" and including only .md or .mdh files.
        /// </summary>
        /// <param name="folderPath">The full path to the folder that contains the files</param>
        /// <param name="topFolderOnly">If true the results will include files into subfolders too</param>
        /// <param name="includeDefFiles">If default files should be included (index.md, default.md...). Not included by default, so no index.md ir default.mdh included.</param>
        /// <returns></returns>
        public static IEnumerable<MarkdownFile> GetAllFilesFromFolder(string folderPath, bool topFolderOnly, bool includeDefFiles = false)
        {
            //Try to read from the results cache
            string cacheKey = folderPath + "_files" + "_" + topFolderOnly + "_" + includeDefFiles;
            IEnumerable<MarkdownFile> allFiles = MIISRuntimeContext.Current.CacheGet(cacheKey) as IEnumerable<MarkdownFile>;

            if (allFiles == null)   //Read files from disk if not in the cache
            {
                string[] excludedFileNames = EXCLUDED_FILE_NAMES;  //Default action
                if (includeDefFiles)
                    excludedFileNames = new string[] { };   //Empty: don't exclude anything
                allFiles = GetAllFilesFromFolderInternal(folderPath, topFolderOnly, excludedFileNames).OrderByDescending<MarkdownFile, DateTime>(f => f.Date).ToList();   //Oldest file first (this is the most common way to use them)
                //Add sorted files to cache depending on the folder and the time until the next published file
                AddFileListToCache(folderPath, cacheKey, NumSecondsToNextFilePubDate(allFiles), allFiles, topFolderOnly);
            }

            //Return all the files sorted by date desc (is the default sort order)
            return allFiles;
        }

        /// <summary>
        /// Returns an IEnumerable list of MIISFiles which only includes published and listed (<c>Listed != false</c>) files.
        /// </summary>
        /// <param name="allFiles">A full list of files</param>
        /// <returns></returns>
        public static IEnumerable<MIISFile> OnlyPublished(IEnumerable<MarkdownFile> allFiles)
        {
            return from file in allFiles
                   where file.IsPublished && file.IsListed
                   select new MIISFile(file);
        }

        #endregion

        #region Caching
        /// <summary>
        /// Adds cache dependencies for the source file depending on the current files being processed.
        /// Records a structured <see cref="FolderDependency"/> (optionally scoped to tags/categories) in all modes,
        /// and attaches IIS <see cref="CacheDependency"/> / <see cref="FolderTreeCacheDependency"/> only when hosted in IIS.
        /// </summary>
        /// <param name="currentFile">The file currently being rendered.</param>
        /// <param name="folderPath">Physical path to the enumerated folder.</param>
        /// <param name="allFiles">Optional list of files used to compute the next future publish timeout.</param>
        /// <param name="topOnly">If only the top folder is being watched.</param>
        /// <param name="includeDefFiles">Whether <c>index</c>/<c>default</c> files participate in the folder scope.</param>
        /// <param name="tags">Optional tag names restricting the recorded <see cref="FolderDependency"/> to matching files.</param>
        /// <param name="categories">Optional category names restricting the recorded <see cref="FolderDependency"/> to matching files.</param>
        public static void AddFileCacheDependencies(
            MIISFile currentFile,
            string folderPath,
            IEnumerable<MarkdownFile> allFiles,
            bool topOnly,
            bool includeDefFiles = false,
            IEnumerable<string> tags = null,
            IEnumerable<string> categories = null)
        {
            //Always record structured folder dependency for incremental static builds
            currentFile.AddFolderDependency(folderPath, topOnly, includeDefFiles, tags, categories);

            //Avoid creating FileSystemWatcher-backed CacheDependencies in short-lived CLI static builds.
            if (!MIISRuntimeContext.Current.IsStaticMode)
            {
                if (topOnly)
                { 
                    //Establish the processed folder as a caching dependency for the current file this FM souce is working on
                    currentFile.AddFileDependency(folderPath);
                }
                else
                {
                    //Add an special FolderTreeCacheDependency to watch all the subfolders
                    currentFile.AddFileDependency(new FolderTreeCacheDependency(folderPath));
                }
            }

            //If any of the files has a (publishing) date later than now, then add the first one as a cache dependency to refresh the listings at that point
            if (allFiles != null)
            {
                double maxDateSecs = NumSecondsToNextFilePubDate(allFiles);
                if (maxDateSecs > 0)
                    currentFile.SetCachingTimeOut(maxDateSecs);
            }
        }

        /// <summary>
        /// Adds the object to the cache
        /// </summary>
        /// <param name="folderPath">The folder to monitor for changes to invalidate the cache</param>
        /// <param name="cacheKey">The cache identifer</param>
        /// <param name="maxDateSecs">Maximum number of seconds to keep the cache alive</param>
        /// <param name="result">The result to cache</param>
        /// <param name="topOnly">If only the top folder is to be watched for changes to invalidate the cache</param>
        public static void AddFileListToCache(string folderPath, string cacheKey, double maxDateSecs, object result, bool topOnly)
        {
            IMIISRuntimeContext runtime = MIISRuntimeContext.Current;
            if (runtime.CacheGet(cacheKey) != null) return;

            if (runtime.IsStaticMode)
            {
                runtime.CacheSet(cacheKey, result);
                return;
            }

            CacheDependency dep;
            if (topOnly)
                dep = new CacheDependency(folderPath);
            else
                dep = new FolderTreeCacheDependency(folderPath);
            
            //If any of the files has a (publishing) date later than now, then add the first one as a cache dependency to refresh the cache at that point
            runtime.CacheSet(cacheKey, result, specialDependencies: new[] { dep }, timeoutSeconds: maxDateSecs);
        }

        /// <summary>
        /// Returns the number of seconds from now to the publish date for the next file not published yet
        /// checking all files publishing dates (if any).
        /// </summary>
        /// <param name="allFiles">An IEnumerable list of files</param>
        /// <returns>Returns 0 if there is no file scheduled to be published in the future</returns>
        public static double NumSecondsToNextFilePubDate(IEnumerable<MarkdownFile> allFiles)
        {
            double maxDateSecs = 0;
            var futureFilesDates = from f in allFiles
                                   where f.IsListed && f.Date > DateTime.Now
                                   select f.Date;
            if (futureFilesDates.Count() > 0)
            {
                maxDateSecs = ((futureFilesDates).Min<DateTime>() - DateTime.Now).TotalSeconds;
            }

            return maxDateSecs;
        }
        #endregion

        #region Other generic aux methods
        /// <summary>
        /// Returns the physical path in the file system from a virtual or relative folder path.
        /// </summary>
        /// <param name="folderRelPath">Relative or virtual path, such as <c>./</c>, <c>/folder/</c>, <c>~/folder/</c>, or <c>../posts/</c>.</param>
        /// <param name="currentFilePath">Optional anchor file path used to resolve relative paths in static mode.</param>
        public static string GetFolderAbsPathFromName(string folderRelPath, string currentFilePath = null)
        {
            //Check if there's a folder specified
            string folder = folderRelPath.Trim();
            //Return absolute path for folder
            return MIISRuntimeContext.Current.MapPath(folder, currentFilePath);
        }

        /// <summary>
        /// Determines if a string value (normally got from params or Front-Matter)
        /// representes a "true" value or not.
        /// Valid "true" values are: "1", "true" and "yes"
        /// </summary>
        /// <param name="val">The value to be checked</param>
        /// <returns>true if is a truthy value according to the criteria</returns>
        internal static bool IsTruthy(string val)
        {
            val = val.ToLowerInvariant();
            return (val == "1" || val == "true" || val == "yes");
        }

        /// <summary>
        /// Determines if a string value (normally got from params or Front-Matter)
        /// representes a "false" value or not.
        /// Valid "false" values are: "0", "false" and "no"
        /// </summary>
        /// <param name="val">The value to be checked</param>
        /// <returns>true if is a truthy value according to the criteria</returns>
        internal static bool IsFalsy(string val)
        {
            return (val == "0" || val == "false" || val == "no");
        }

        #endregion
    }
}
