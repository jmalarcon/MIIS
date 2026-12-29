using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Web;
using System.Web.Caching;
using IISHelpers;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Default IIS/ASP.NET runtime context backed by <see cref="HttpContext.Current"/>,
    /// <see cref="HttpRuntime.Cache"/>, and <c>WebConfigurationManager</c>.
    /// Preserves exact legacy IIS behavior.
    /// </summary>
    public sealed class HttpMIISRuntimeContext : IMIISRuntimeContext
    {
        /// <summary>Singleton instance used whenever no explicit runtime override is active.</summary>
        public static readonly HttpMIISRuntimeContext Instance = new HttpMIISRuntimeContext();

        private HttpMIISRuntimeContext()
        {
        }

        /// <inheritdoc />
        public bool IsStaticMode => false;

        /// <inheritdoc />
        public bool OmitHtmlExtensionInUrls => true;

        /// <inheritdoc />
        public string PhysicalApplicationPath => HttpContext.Current.Request.PhysicalApplicationPath;

        /// <inheritdoc />
        public string BaseUrl
        {
            get
            {
                var url = HttpContext.Current.Request.Url;
                return $"{url.Scheme}{Uri.SchemeDelimiter}{url.Authority}";
            }
        }

        /// <inheritdoc />
        public string Domain => HttpContext.Current.Request.Url.Authority;

        /// <inheritdoc />
        public string BasePath => VirtualPathUtility.ToAbsolute("~/");

        /// <inheritdoc />
        public string CurrentRequestRawUrl => HttpContext.Current.Request.RawUrl;

        /// <inheritdoc />
        public string CurrentRequestLocalPath => HttpContext.Current.Request.Url.LocalPath;

        /// <inheritdoc />
        public string CurrentPageDirectoryUrl =>
            VirtualPathUtility.GetDirectory(VirtualPathUtility.ToAbsolute(HttpContext.Current.Request.FilePath));

        /// <inheritdoc />
        public string QueryStringRaw => HttpContext.Current.Request.Url.Query;

        /// <inheritdoc />
        public NameValueCollection QueryString => HttpContext.Current.Request.QueryString;

        /// <inheritdoc />
        public bool IsAuthenticated => HttpContext.Current.User.Identity.IsAuthenticated;

        /// <inheritdoc />
        public string AuthType => HttpContext.Current.User.Identity.AuthenticationType;

        /// <inheritdoc />
        public string UserName => HttpContext.Current.User.Identity.Name;

        /// <inheritdoc />
        public string ClientIp => WebHelper.GetIPAddress();

        /// <inheritdoc />
        public string GetRequestParam(string name)
        {
            return HttpContext.Current.Request.Params[name];
        }

        /// <inheritdoc />
        public string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "")
        {
            return WebHelper.GetParamValue(key, defaultValue);
        }

        /// <inheritdoc />
        public string MapPath(string virtualOrRelativePath, string currentFilePath = null)
        {
            return HttpContext.Current.Server.MapPath(virtualOrRelativePath);
        }

        /// <inheritdoc />
        public string GetAbsolutePath(string physicalPath)
        {
            return WebHelper.GetAbsolutePath(physicalPath);
        }

        /// <inheritdoc />
        public string ToAbsoluteUrl(string path, string currentLocalPath = null)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            if (path.StartsWith("~/", StringComparison.Ordinal))
                return VirtualPathUtility.ToAbsolute(path);

            string baseLocal = currentLocalPath ?? HttpContext.Current.Request.Url.LocalPath;
            string currentFolderBasepath = VirtualPathUtility.GetDirectory(VirtualPathUtility.ToAbsolute(baseLocal));
            return VirtualPathUtility.Combine(currentFolderBasepath, path);
        }

        /// <inheritdoc />
        public string TransformVirtualPaths(string content)
        {
            return WebHelper.TransformVirtualPaths(content);
        }

        /// <inheritdoc />
        public string[] GetExtensionDirectories()
        {
            string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
            return Directory.Exists(binPath) ? new[] { binPath } : new string[0];
        }

        /// <inheritdoc />
        public object CacheGet(string key)
        {
            return HttpRuntime.Cache[key];
        }

        /// <inheritdoc />
        public void CacheSet(
            string key,
            object value,
            IEnumerable<string> fileDependencies = null,
            IEnumerable<CacheDependency> specialDependencies = null,
            double timeoutSeconds = 0)
        {
            CacheDependency dep = BuildCacheDependency(fileDependencies, specialDependencies);

            if (timeoutSeconds > 0)
            {
                HttpRuntime.Cache.Insert(
                    key,
                    value,
                    dep,
                    DateTime.UtcNow.AddSeconds(timeoutSeconds),
                    Cache.NoSlidingExpiration);
            }
            else if (dep != null)
            {
                HttpRuntime.Cache.Insert(key, value, dep);
            }
            else
            {
                HttpRuntime.Cache.Insert(key, value);
            }
        }

        /// <inheritdoc />
        public List<string> GetTemplateDependencies(string templatePath)
        {
            return HttpContext.Current?.Application[templatePath] as List<string>;
        }

        /// <inheritdoc />
        public void SetTemplateDependencies(string templatePath, List<string> dependencies)
        {
            if (HttpContext.Current?.Application != null)
            {
                HttpContext.Current.Application[templatePath] = dependencies;
            }
        }

        /// <summary>
        /// Combines physical file dependencies with any custom <see cref="CacheDependency"/> instances
        /// (such as <c>FolderTreeCacheDependency</c>) using <see cref="AggregateCacheDependency"/>.
        /// </summary>
        private static CacheDependency BuildCacheDependency(
            IEnumerable<string> fileDependencies,
            IEnumerable<CacheDependency> specialDependencies)
        {
            string[] files = fileDependencies?.Distinct().ToArray();
            CacheDependency[] specials = specialDependencies?.ToArray();

            CacheDependency fileDep = (files != null && files.Length > 0) ? new CacheDependency(files) : null;

            if (specials == null || specials.Length == 0)
                return fileDep;

            // ASP.NET requires custom CacheDependency subclasses to be composed via AggregateCacheDependency.
            var aggregate = new AggregateCacheDependency();
            aggregate.Add(specials);
            if (fileDep != null)
                aggregate.Add(fileDep);
            return aggregate;
        }
    }
}
