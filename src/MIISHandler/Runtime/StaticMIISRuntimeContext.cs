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
    /// Provides hierarchical Web.config resolution, virtual/relative path mapping, and per-build in-memory caching
    /// without requiring IIS, HttpContext, or FileSystemWatcher.
    /// </summary>
    public sealed class StaticMIISRuntimeContext : IMIISRuntimeContext
    {
        private readonly string _siteRoot;
        private readonly string _physicalAppPath;
        private readonly string _baseUrl;
        private readonly string _domain;
        private readonly string _basePath;
        private readonly string[] _extensionDirectories;
        private readonly WebConfigHierarchy _configHierarchy;

        private readonly Dictionary<string, object> _cache =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _templateDependencies =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private string _currentPageFilePath;
        private string _currentRawUrl = "/";
        private string _currentLocalPath = "/";
        private string _queryStringRaw = string.Empty;
        private NameValueCollection _queryString = new NameValueCollection();

        public StaticMIISRuntimeContext(
            string siteRoot,
            string baseUrl = "http://localhost",
            string basePath = "/",
            IEnumerable<string> extensionDirectories = null)
        {
            if (string.IsNullOrWhiteSpace(siteRoot))
                throw new ArgumentException("Site root cannot be null or empty.", nameof(siteRoot));

            _siteRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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

        public WebConfigHierarchy ConfigHierarchy => _configHierarchy;

        public bool IsStaticMode => true;
        public string PhysicalApplicationPath => _physicalAppPath;
        public string BaseUrl => _baseUrl;
        public string Domain => _domain;
        public string BasePath => _basePath;

        public string CurrentRequestRawUrl => _currentRawUrl;
        public string CurrentRequestLocalPath => _currentLocalPath;
        public string QueryStringRaw => _queryStringRaw;
        public NameValueCollection QueryString => _queryString;

        public bool IsAuthenticated => false;
        public string AuthType => string.Empty;
        public string UserName => string.Empty;
        public string ClientIp => string.Empty;

        /// <summary>
        /// Sets the active page context before rendering a MarkdownFile in static mode.
        /// </summary>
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
                // Match IIS default document URLs for index/default files when no explicit rawUrl is given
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

        public string GetRequestParam(string name)
        {
            return _queryString?[name];
        }

        public string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "")
        {
            return _configHierarchy.GetValue(key, currentFilePath ?? _currentPageFilePath, defaultValue);
        }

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

        public string ToAbsoluteUrl(string path, string currentLocalPath = null)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith("~/", StringComparison.Ordinal))
                return VirtualPathHelper.Combine(_basePath, path.Substring(2));

            if (path.StartsWith("/", StringComparison.Ordinal))
                return VirtualPathHelper.Combine("/", path.Substring(1));

            string baseLocal = currentLocalPath ?? _currentLocalPath ?? _basePath;
            string currentFolder = VirtualPathHelper.GetDirectory(baseLocal);
            return VirtualPathHelper.Combine(currentFolder, path);
        }

        public string TransformVirtualPaths(string content)
        {
            if (string.IsNullOrEmpty(content))
                return content;

            content = content.Replace("~/", _basePath);
            return content.Replace("%7E/", _basePath);
        }

        public string[] GetExtensionDirectories()
        {
            return _extensionDirectories;
        }

        public object CacheGet(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;

            return _cache.TryGetValue(key, out object val) ? val : null;
        }

        public void CacheSet(
            string key,
            object value,
            IEnumerable<string> fileDependencies = null,
            IEnumerable<CacheDependency> specialDependencies = null,
            double timeoutSeconds = 0)
        {
            if (string.IsNullOrEmpty(key))
                return;

            _cache[key] = value;
        }

        public List<string> GetTemplateDependencies(string templatePath)
        {
            if (string.IsNullOrEmpty(templatePath))
                return null;

            return _templateDependencies.TryGetValue(templatePath, out List<string> deps) ? deps : null;
        }

        public void SetTemplateDependencies(string templatePath, List<string> dependencies)
        {
            if (string.IsNullOrEmpty(templatePath))
                return;

            _templateDependencies[templatePath] = dependencies != null ? new List<string>(dependencies) : new List<string>();
        }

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
