using System;
using System.Linq;
using System.Collections.Generic;
using DotLiquid;
using MIISHandler;
using MIISHandler.Runtime;

namespace MIISFilesEnumeratorFMS
{
    /// <summary>
    /// DotLiquid <see cref="Drop"/> exposing paginated file slices, page counts, and unified IIS+CLI
    /// flat-file pagination URLs (e.g. <c>/posts/page/2.html</c>).
    /// </summary>
    public class Paginator : Drop
    {
        /// <summary>Default flat-file pagination route pattern relative to the current page's directory.</summary>
        public const string DefaultPageUrlFormat = "page/{page}.html";

        /// <summary>Default flat-file tag route pattern relative to the current page's directory.</summary>
        public const string DefaultTagRoute = "tag/{slug}.html";

        /// <summary>Default flat-file category route pattern relative to the current page's directory.</summary>
        public const string DefaultCategRoute = "categ/{slug}.html";

        /// <summary>Default flat-file paginated tag route pattern (pages 2..N) relative to the current page's directory.</summary>
        public const string DefaultTagPageUrlFormat = "tag/{slug}/page/{page}.html";

        /// <summary>Default flat-file paginated category route pattern (pages 2..N) relative to the current page's directory.</summary>
        public const string DefaultCategPageUrlFormat = "categ/{slug}/page/{page}.html";

        private readonly string _baseDirUrl;
        private readonly string _firstPageUrl;

        /// <summary>Initializes a paginator with the default page URL route (<c>page/{page}.html</c>).</summary>
        public Paginator(IEnumerable<MIISFile> allFiles, int currentPage, int pageSize)
            : this(allFiles, currentPage, pageSize, "/", DefaultPageUrlFormat, null)
        {
        }

        /// <summary>
        /// Initializes a paginator with explicit base directory URL and route template for clean flat-file links
        /// that work identically in IIS (via URL Rewrite) and CLI static output.
        /// </summary>
        /// <param name="allFiles">All matching published files in display order.</param>
        /// <param name="currentPage">1-based page number to slice.</param>
        /// <param name="pageSize">Items per page (defaults to 10 when 0).</param>
        /// <param name="baseDirUrl">Virtual directory URL of the paginated page (e.g. <c>/posts/</c>).</param>
        /// <param name="pageUrlFormat">Route pattern containing <c>{page}</c> (defaults to <c>page/{page}.html</c>).</param>
        public Paginator(IEnumerable<MIISFile> allFiles, int currentPage, int pageSize, string baseDirUrl, string pageUrlFormat)
            : this(allFiles, currentPage, pageSize, baseDirUrl, pageUrlFormat, null)
        {
        }

        /// <summary>
        /// Initializes a paginator with explicit base directory URL, route template for pages 2..N, and optional
        /// page-1 route override (used for category/tag pagination where page 1 is <c>categ/{slug}.html</c> or <c>tag/{slug}.html</c>).
        /// </summary>
        /// <param name="allFiles">All matching published files in display order.</param>
        /// <param name="currentPage">1-based page number to slice.</param>
        /// <param name="pageSize">Items per page (defaults to 10 when 0).</param>
        /// <param name="baseDirUrl">Virtual directory URL of the paginated page (e.g. <c>/posts/</c>).</param>
        /// <param name="pageUrlFormat">Route pattern containing <c>{page}</c> (defaults to <c>page/{page}.html</c>).</param>
        /// <param name="firstPageUrl">Optional relative URL for page 1 (e.g. <c>categ/guides.html</c>); when null/empty, page 1 uses <paramref name="pageUrlFormat"/>.</param>
        public Paginator(IEnumerable<MIISFile> allFiles, int currentPage, int pageSize, string baseDirUrl, string pageUrlFormat, string firstPageUrl)
        {
            if (pageSize == 0) pageSize = 10;
            this.PerPage = pageSize < 0 ? Math.Abs(pageSize) : pageSize;
            _baseDirUrl = VirtualPathHelper.AppendTrailingSlash(string.IsNullOrWhiteSpace(baseDirUrl) ? "/" : baseDirUrl);
            this.PageUrlFormat = string.IsNullOrWhiteSpace(pageUrlFormat) ? DefaultPageUrlFormat : pageUrlFormat.Trim().TrimStart('/');
            _firstPageUrl = string.IsNullOrWhiteSpace(firstPageUrl) ? null : firstPageUrl.Trim().TrimStart('/');

            //Number of files
            this.TotalFiles = allFiles.Count();
            //Number of pages
            this.TotalPages = (this.TotalFiles / this.PerPage) + ((this.TotalFiles % this.PerPage == 0) ? 0 : 1);
            //Current page
            if (currentPage <= 0 || currentPage > this.TotalPages)
                throw new Renderer.NotFoundException("Page out of range");

            this.Page = currentPage;

            //Return only the files that belong to the current pagination page
            this.Files = allFiles.Skip((this.Page - 1) * this.PerPage).Take(this.PerPage).ToList<MIISFile>();
        }

        //Files/Posts available for the current page
        //We have "files" and "posts" (to ease the use for Jekyll users). 
        //Both are the same but the "good" one is "files" and that's the recommended one
        public List<MIISFile> Files { get; private set; }
        public List<MIISFile> Posts { get { return Files; } }

        //Number of posts per page
        public int PerPage { get; private set; }
        
        //Total number of files/posts
        public int TotalFiles { get; private set; }
        public int TotalPosts { get { return TotalFiles; } }
        
        //Total number of pages in the pagination
        public int TotalPages { get; private set; }
        
        //The number of the current page
        public int Page { get; private set; }

        /// <summary>Route template relative to the page's folder (e.g. <c>page/{page}.html</c>).</summary>
        public string PageUrlFormat { get; private set; }
        
        //The number of the previous page, or null if no previous page exists
        public int? PreviousPage
        {
            get
            {
                if (this.Page == 1)
                    return null;
                return this.Page - 1;
            }
        }

        //The number of the next page, or null if no next page exists
        public int? NextPage
        {
            get
            {
                if (this.Page == this.TotalPages)
                    return null;
                return this.Page + 1;
            }
        }

        /// <summary>Clean flat-file URL for the previous page (e.g. <c>/posts/page/1.html</c>), or <c>null</c> on page 1.</summary>
        public string PreviousPageUrl => this.PreviousPage.HasValue ? GetPageUrl(this.PreviousPage.Value) : null;

        /// <summary>Clean flat-file URL for the next page (e.g. <c>/posts/page/2.html</c>), or <c>null</c> on the last page.</summary>
        public string NextPageUrl => this.NextPage.HasValue ? GetPageUrl(this.NextPage.Value) : null;

        /// <summary>Ordered list of flat-file URLs for pages <c>1..TotalPages</c> for Liquid pagination bars.</summary>
        public List<string> PageUrls
        {
            get
            {
                var urls = new List<string>(this.TotalPages);
                for (int i = 1; i <= this.TotalPages; i++)
                    urls.Add(GetPageUrl(i));
                return urls;
            }
        }

        /// <summary>Builds the flat-file URL for a specific 1-based <paramref name="pageNumber"/> (e.g. <c>/posts/page/2.html</c> or <c>/posts/categ/guides.html</c>).</summary>
        public string GetPageUrl(int pageNumber)
        {
            if (pageNumber == 1 && !string.IsNullOrEmpty(_firstPageUrl))
                return VirtualPathHelper.Combine(_baseDirUrl, _firstPageUrl);

            string rel = this.PageUrlFormat.Replace("{page}", pageNumber.ToString());
            return VirtualPathHelper.Combine(_baseDirUrl, rel);
        }
    }
}
