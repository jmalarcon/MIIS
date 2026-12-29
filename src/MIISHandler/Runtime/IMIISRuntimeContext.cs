using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Web.Caching;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Abstracts host-specific services (IIS/<c>HttpContext</c> vs headless CLI static generation)
    /// so the MIIS rendering pipeline and extensions produce identical HTML in both modes.
    /// </summary>
    public interface IMIISRuntimeContext
    {
        /// <summary>
        /// <c>true</c> when running in headless/CLI static generation mode; <c>false</c> when hosted in IIS/ASP.NET.
        /// Extensions check this to avoid IIS-only constructs such as <c>FileSystemWatcher</c>-backed cache dependencies.
        /// </summary>
        bool IsStaticMode { get; }

        /// <summary>
        /// When <c>true</c>, generated HTML URLs (<c>tag_url</c>, <c>categ_url</c>, <c>paginator.*_url</c>,
        /// and in static mode <c>{{url}}</c> / <c>MIISFile.URL</c>) omit the trailing <c>.html</c> extension.
        /// Always <c>true</c> in dynamic IIS mode; enabled in CLI static mode via <c>--clean-urls</c>.
        /// </summary>
        bool OmitHtmlExtensionInUrls { get; }

        /// <summary>Physical root directory of the MIIS site (with trailing directory separator).</summary>
        string PhysicalApplicationPath { get; }

        /// <summary>Scheme and authority (e.g. <c>https://example.com</c>) used for <c>{{baseurl}}</c> and <c>absolute_url</c>.</summary>
        string BaseUrl { get; }

        /// <summary>Host authority (e.g. <c>example.com</c>) used for <c>{{domain}}</c>.</summary>
        string Domain { get; }

        /// <summary>Normalized virtual root path (always starting and ending with <c>/</c>, e.g. <c>/</c> or <c>/docs/</c>).</summary>
        string BasePath { get; }

        /// <summary>Raw URL of the current request/page (including query string if present), used for <c>{{url}}</c> and <c>{{urlnoext}}</c>.</summary>
        string CurrentRequestRawUrl { get; }

        /// <summary>Local path component of the current request/page (without query string), used as base for relative URL resolution.</summary>
        string CurrentRequestLocalPath { get; }

        /// <summary>
        /// Virtual directory URL (always ending with <c>/</c>, e.g. <c>/posts/</c>) of the underlying source page,
        /// even when serving a rewritten or static variant URL such as <c>/posts/tag/dotnet.html</c> or <c>/posts/page/2.html</c>.
        /// </summary>
        string CurrentPageDirectoryUrl { get; }

        /// <summary>Raw query string (including leading <c>?</c> if non-empty) used for query-string cache-key suffixes.</summary>
        string QueryStringRaw { get; }

        /// <summary>Parsed query string parameters (e.g. <c>tag</c>, <c>categ</c>, <c>page</c>).</summary>
        NameValueCollection QueryString { get; }

        /// <summary>Whether the current HTTP user is authenticated (<c>false</c> in static mode).</summary>
        bool IsAuthenticated { get; }

        /// <summary>Authentication scheme name for the current HTTP user (empty in static mode).</summary>
        string AuthType { get; }

        /// <summary>Authenticated user name (empty in static mode).</summary>
        string UserName { get; }

        /// <summary>Client IP address resolved from proxy headers or <c>REMOTE_ADDR</c> (empty in static mode).</summary>
        string ClientIp { get; }

        /// <summary>
        /// Retrieves a request-scoped parameter (query string, form, cookie, or server variable in IIS; query string in static mode).
        /// </summary>
        /// <param name="name">Parameter name to look up.</param>
        /// <returns>The parameter value, or <c>null</c>/empty if not present.</returns>
        string GetRequestParam(string name);

        /// <summary>
        /// Reads a configuration value from <c>Web.config</c> <c>&lt;appSettings&gt;</c>
        /// (scoped to the active request/page folder, falling back to <paramref name="currentFilePath"/> in static mode when no page is active).
        /// </summary>
        /// <param name="key">Configuration key name.</param>
        /// <param name="currentFilePath">Optional fallback physical path used in static mode when no active page is set.</param>
        /// <param name="defaultValue">Value returned when the key is absent or empty.</param>
        string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "");

        /// <summary>
        /// Maps a virtual (<c>~/...</c>, <c>/...</c>) or relative (<c>./...</c>, <c>../...</c>, <c>file.md</c>) path to a physical disk path.
        /// </summary>
        /// <param name="virtualOrRelativePath">Path to resolve.</param>
        /// <param name="currentFilePath">Optional anchor file used to resolve relative paths outside an HTTP request.</param>
        string MapPath(string virtualOrRelativePath, string currentFilePath = null);

        /// <summary>
        /// Returns the site-root-relative URL path (starting with <c>/</c>) for a physical file inside the site.
        /// </summary>
        string GetAbsolutePath(string physicalPath);

        /// <summary>
        /// Converts a virtual (<c>~/...</c>) or relative URL path to an application-root-relative URL.
        /// </summary>
        /// <param name="path">Input URL path.</param>
        /// <param name="currentLocalPath">Optional local path override used as the base directory for relative paths.</param>
        string ToAbsoluteUrl(string path, string currentLocalPath = null);

        /// <summary>
        /// Replaces <c>~/</c> and Markdig-encoded <c>%7E/</c> virtual path prefixes with the application root path.
        /// </summary>
        string TransformVirtualPaths(string content);

        /// <summary>
        /// Returns directories to scan for custom MIIS extension assemblies (Tags, Filters, FMSources).
        /// </summary>
        string[] GetExtensionDirectories();

        /// <summary>Retrieves a cached object by key, or <c>null</c> on cache miss.</summary>
        object CacheGet(string key);

        /// <summary>
        /// Stores an object in the host cache with optional file, special <see cref="CacheDependency"/>, and timeout expiration.
        /// </summary>
        void CacheSet(
            string key,
            object value,
            IEnumerable<string> fileDependencies = null,
            IEnumerable<CacheDependency> specialDependencies = null,
            double timeoutSeconds = 0);

        /// <summary>Retrieves the cached list of physical file dependencies recorded for a compiled template.</summary>
        List<string> GetTemplateDependencies(string templatePath);

        /// <summary>Stores the list of physical file dependencies recorded for a compiled template.</summary>
        void SetTemplateDependencies(string templatePath, List<string> dependencies);
    }
}
