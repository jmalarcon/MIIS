using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Caching;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Headless / CLI static-site-generation runtime context.
    /// Provides hierarchical <c>Web.config</c> resolution, virtual/relative path mapping, and per-build in-memory caching
    /// without requiring IIS, <c>HttpContext</c>, or <c>FileSystemWatcher</c>.
    /// </summary>
    public sealed class StaticMIISRuntimeContext : IMIISRuntimeContext
    {
        private readonly string _siteRoot;
        private readonly string _physicalAppPath;
        private readonly string _baseUrl;
        private readonly string _domain;
        private readonly string _basePath;
        private readonly bool _omitHtmlExtensionInUrls;
        private readonly string[] _extensionDirectories;
        private readonly WebConfigHierarchy _configHierarchy;

        // Per-build in-memory caches avoid re-reading templates, front-matter, and folder listings across pages.
        private readonly Dictionary<string, object> _cache =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _templateDependencies =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private string _currentPageFilePath;
        private string _currentRawUrl = "/";
        private string _currentLocalPath = "/";
        private string _queryStringRaw = string.Empty;
        private NameValueCollection _queryString = new NameValueCollection();

        /// <summary>
        /// Initializes a static runtime context for a MIIS site directory.
        /// </summary>
        /// <param name="siteRoot">Physical root directory of the MIIS site.</param>
        /// <param name="baseUrl">Absolute base URL (scheme + host, default <c>http://localhost</c>) for <c>{{baseurl}}</c> and <c>{{domain}}</c>.</param>
        /// <param name="basePath">Virtual root path (default <c>/</c>) substituted for <c>~/</c> links.</param>
        /// <param name="extensionDirectories">Optional additional directories to scan for custom extension DLLs (site <c>bin/</c> is added automatically if present).</param>
        /// <param name="omitHtmlExtensionInUrls">When <c>true</c>, omits trailing <c>.html</c> in generated URLs while still emitting <c>.html</c> files on disk.</param>
        public StaticMIISRuntimeContext(
            string siteRoot,
            string baseUrl = "http://localhost",
            string basePath = "/",
            IEnumerable<string> extensionDirectories = null,
            bool omitHtmlExtensionInUrls = false)
        {
            if (string.IsNullOrWhiteSpace(siteRoot))
                throw new ArgumentException("Site root cannot be null or empty.", nameof(siteRoot));

            _omitHtmlExtensionInUrls = omitHtmlExtensionInUrls;

            _siteRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Keep trailing separator to match HttpRequest.PhysicalApplicationPath semantics.
            _physicalAppPath = _siteRoot + Path.DirectorySeparatorChar;
            _configHierarchy = new WebConfigHierarchy(_siteRoot);

            string normalizedBaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? "http://localhost" : baseUrl.Trim().TrimEnd('/');
            if (Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out Uri parsedUri))
            {
                _baseUrl = $"{parsedUri.Scheme}{Uri.SchemeDelimiter}{parsedUri.Authority}";
                _domain = parsedUri.Authority;
            }
            else
            {
                _baseUrl = normalizedBaseUrl;
                _domain = normalizedBaseUrl;
            }

            _basePath = NormalizeBasePath(basePath);

            var extDirs = new List<string>();
            if (extensionDirectories != null)
            {
                foreach (string dir in extensionDirectories)
                {
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        extDirs.Add(Path.GetFullPath(dir));
                }
            }

            string siteBin = Path.Combine(_siteRoot, "bin");
            if (Directory.Exists(siteBin) && !extDirs.Contains(siteBin, StringComparer.OrdinalIgnoreCase))
                extDirs.Add(siteBin);

            _extensionDirectories = extDirs.ToArray();
        }

        /// <summary>Gets the hierarchical <c>Web.config</c> reader used by this static context.</summary>
        public WebConfigHierarchy ConfigHierarchy => _configHierarchy;

        /// <inheritdoc />
        public bool IsStaticMode => true;
        /// <inheritdoc />
        public bool OmitHtmlExtensionInUrls => _omitHtmlExtensionInUrls;
        /// <inheritdoc />
        public string PhysicalApplicationPath => _physicalAppPath;
        /// <inheritdoc />
        public string BaseUrl => _baseUrl;
        /// <inheritdoc />
        public string Domain => _domain;
        /// <inheritdoc />
        public string BasePath => _basePath;

        /// <inheritdoc />
        public string CurrentRequestRawUrl => _currentRawUrl;
        /// <inheritdoc />
        public string CurrentRequestLocalPath => _currentLocalPath;

        /// <inheritdoc />
        public string CurrentPageDirectoryUrl =>
            _currentPageFilePath != null
                ? VirtualPathHelper.GetDirectory(GetAbsolutePath(_currentPageFilePath))
                : VirtualPathHelper.GetDirectory(_currentLocalPath ?? _basePath);
        /// <inheritdoc />
        public string QueryStringRaw => _queryStringRaw;
        /// <inheritdoc />
        public NameValueCollection QueryString => _queryString;

        /// <inheritdoc />
        public bool IsAuthenticated => false;
        /// <inheritdoc />
        public string AuthType => string.Empty;
        /// <inheritdoc />
        public string UserName => string.Empty;
        /// <inheritdoc />
        public string ClientIp => string.Empty;

        /// <summary>
        /// Sets the active page context before rendering a <see cref="MarkdownFile"/> in static mode,
        /// updating <see cref="CurrentRequestRawUrl"/>, <see cref="CurrentRequestLocalPath"/>, and <see cref="QueryString"/>.
        /// </summary>
        /// <param name="pageFilePath">Physical path of the page being rendered.</param>
        /// <param name="rawUrl">Optional explicit request URL; when omitted, derived from <paramref name="pageFilePath"/> with <c>index</c>/<c>default</c> normalized to directory URLs.</param>
        /// <param name="queryString">Optional query string parameters for the render.</param>
        public void SetCurrentPage(string pageFilePath, string rawUrl = null, NameValueCollection queryString = null)
        {
            _currentPageFilePath = string.IsNullOrWhiteSpace(pageFilePath) ? null : Path.GetFullPath(pageFilePath);
            _queryString = queryString ?? new NameValueCollection();

            if (!string.IsNullOrWhiteSpace(rawUrl))
            {
                int qIdx = rawUrl.IndexOf('?');
                if (qIdx >= 0)
                {
                    _currentLocalPath = rawUrl.Substring(0, qIdx);
                    _queryStringRaw = rawUrl.Substring(qIdx);
                }
                else
                {
                    _currentLocalPath = rawUrl;
                    _queryStringRaw = BuildQueryStringRaw(_queryString);
                }
                _currentRawUrl = _currentLocalPath + _queryStringRaw;
            }
            else if (_currentPageFilePath != null)
            {
                string absPath = GetAbsolutePath(_currentPageFilePath);
                // Match IIS default-document URLs (e.g. /posts/index.md -> /posts/) for parity with MIISFile.URL.
                _currentLocalPath = Regex.Replace(absPath, @"^(.*\/)(index|default)(\.[^\/]+)$", "$1", RegexOptions.IgnoreCase);
                _queryStringRaw = BuildQueryStringRaw(_queryString);
                _currentRawUrl = _currentLocalPath + _queryStringRaw;
            }
            else
            {
                _currentLocalPath = _basePath;
                _queryStringRaw = BuildQueryStringRaw(_queryString);
                _currentRawUrl = _currentLocalPath + _queryStringRaw;
            }
        }

        /// <inheritdoc />
        public string GetRequestParam(string name)
        {
            return _queryString?[name];
        }

        /// <inheritdoc />
        public string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "")
        {
            return _configHierarchy.GetValue(key, _currentPageFilePath ?? currentFilePath, defaultValue);
        }

        /// <inheritdoc />
        public string MapPath(string virtualOrRelativePath, string currentFilePath = null)
        {
            if (string.IsNullOrWhiteSpace(virtualOrRelativePath))
                return _siteRoot;

            string path = virtualOrRelativePath.Trim().Replace('\\', '/');

            if (path.StartsWith("~/", StringComparison.Ordinal))
            {
                string sub = path.Substring(2).Replace('/', Path.DirectorySeparatorChar);
                return Path.GetFullPath(Path.Combine(_siteRoot, sub));
            }

            if (path.StartsWith("/", StringComparison.Ordinal))
            {
                string sub = path.Substring(1).Replace('/', Path.DirectorySeparatorChar);
                return Path.GetFullPath(Path.Combine(_siteRoot, sub));
            }

            // Relative paths (./, ../, filename) resolve against the anchor file's directory rather than site root.
            string anchorFile = currentFilePath ?? _currentPageFilePath;
            string baseDir = _siteRoot;
            if (!string.IsNullOrWhiteSpace(anchorFile))
            {
                string fullAnchor = Path.GetFullPath(anchorFile);
                baseDir = Directory.Exists(fullAnchor) ? fullAnchor : (Path.GetDirectoryName(fullAnchor) ?? _siteRoot);
            }

            string rel = path.Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(baseDir, rel));
        }

        /// <inheritdoc />
        public string GetAbsolutePath(string physicalPath)
        {
            if (string.IsNullOrWhiteSpace(physicalPath))
                return "/";

            string full = Path.GetFullPath(physicalPath);
            if (full.StartsWith(_physicalAppPath, StringComparison.OrdinalIgnoreCase))
            {
                string rel = full.Substring(_physicalAppPath.Length).Replace('\\', '/');
                return _basePath + rel;
            }

            if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), _siteRoot, StringComparison.OrdinalIgnoreCase))
                return _basePath;

            return "/" + full.Replace('\\', '/').TrimStart('/');
        }

        /// <inheritdoc />
        public string ToAbsoluteUrl(string path, string currentLocalPath = null)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith("~/", StringComparison.Ordinal))
                return VirtualPathHelper.Combine(_basePath, path.Substring(2));

            if (path.StartsWith("/", StringComparison.Ordinal))
                return VirtualPathHelper.Combine("/", path.Substring(1));

            string currentFolder = currentLocalPath != null
                ? VirtualPathHelper.GetDirectory(currentLocalPath)
                : CurrentPageDirectoryUrl;
            return VirtualPathHelper.Combine(currentFolder, path);
        }

        /// <inheritdoc />
        public string TransformVirtualPaths(string content)
        {
            if (string.IsNullOrEmpty(content))
                return content;

            content = content.Replace("~/", _basePath);
            // Markdig percent-encodes "~" as "%7E" in link hrefs, matching IISHelpers.WebHelper.TransformVirtualPaths.
            return content.Replace("%7E/", _basePath);
        }

        /// <inheritdoc />
        public string[] GetExtensionDirectories()
        {
            return _extensionDirectories;
        }

        /// <inheritdoc />
        public object CacheGet(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;

            return _cache.TryGetValue(key, out object val) ? val : null;
        }

        /// <inheritdoc />
        public void CacheSet(
            string key,
            object value,
            IEnumerable<string> fileDependencies = null,
            IEnumerable<CacheDependency> specialDependencies = null,
            double timeoutSeconds = 0)
        {
            if (string.IsNullOrEmpty(key))
                return;

            // Static builds are short-lived and single-snapshot, so file/timeout invalidation is handled by BuildManifest instead of watchers.
            _cache[key] = value;
        }

        /// <inheritdoc />
        public List<string> GetTemplateDependencies(string templatePath)
        {
            if (string.IsNullOrEmpty(templatePath))
                return null;

            return _templateDependencies.TryGetValue(templatePath, out List<string> deps) ? deps : null;
        }

        /// <inheritdoc />
        public void SetTemplateDependencies(string templatePath, List<string> dependencies)
        {
            if (string.IsNullOrEmpty(templatePath))
                return;

            _templateDependencies[templatePath] = dependencies != null ? new List<string>(dependencies) : new List<string>();
        }

        /// <summary>Clears all per-build in-memory caches and template dependency records.</summary>
        public void ClearCache()
        {
            _cache.Clear();
            _templateDependencies.Clear();
        }

        private static string NormalizeBasePath(string basePath)
        {
            if (string.IsNullOrWhiteSpace(basePath))
                return "/";

            string normalized = basePath.Trim().Replace('\\', '/');
            if (!normalized.StartsWith("/", StringComparison.Ordinal))
                normalized = "/" + normalized;
            if (!normalized.EndsWith("/", StringComparison.Ordinal))
                normalized += "/";
            return normalized;
        }

        private static string BuildQueryStringRaw(NameValueCollection qs)
        {
            if (qs == null || qs.Count == 0)
                return string.Empty;

            var parts = new List<string>();
            foreach (string key in qs.AllKeys)
            {
                if (string.IsNullOrEmpty(key)) continue;
                string val = qs[key];
                if (!string.IsNullOrWhiteSpace(val))
                    parts.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(val)}");
            }
            return parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts);
        }
    }
}
