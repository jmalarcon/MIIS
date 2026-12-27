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
    /// Default IIS/ASP.NET runtime context backed by HttpContext.Current, HttpRuntime.Cache, and WebConfigurationManager.
    /// Preserves exact legacy IIS behavior.
    /// </summary>
    public sealed class HttpMIISRuntimeContext : IMIISRuntimeContext
    {
        public static readonly HttpMIISRuntimeContext Instance = new HttpMIISRuntimeContext();

        private HttpMIISRuntimeContext()
        {
        }

        public bool IsStaticMode => false;

        public string PhysicalApplicationPath => HttpContext.Current.Request.PhysicalApplicationPath;

        public string BaseUrl
        {
            get
            {
                var url = HttpContext.Current.Request.Url;
                return $"{url.Scheme}{Uri.SchemeDelimiter}{url.Authority}";
            }
        }

        public string Domain => HttpContext.Current.Request.Url.Authority;

        public string BasePath => VirtualPathUtility.ToAbsolute("~/");

        public string CurrentRequestRawUrl => HttpContext.Current.Request.RawUrl;

        public string CurrentRequestLocalPath => HttpContext.Current.Request.Url.LocalPath;

        public string QueryStringRaw => HttpContext.Current.Request.Url.Query;

        public NameValueCollection QueryString => HttpContext.Current.Request.QueryString;

        public bool IsAuthenticated => HttpContext.Current.User.Identity.IsAuthenticated;

        public string AuthType => HttpContext.Current.User.Identity.AuthenticationType;

        public string UserName => HttpContext.Current.User.Identity.Name;

        public string ClientIp => WebHelper.GetIPAddress();

        public string GetRequestParam(string name)
        {
            return HttpContext.Current.Request.Params[name];
        }

        public string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "")
        {
            return WebHelper.GetParamValue(key, defaultValue);
        }

        public string MapPath(string virtualOrRelativePath, string currentFilePath = null)
        {
            return HttpContext.Current.Server.MapPath(virtualOrRelativePath);
        }

        public string GetAbsolutePath(string physicalPath)
        {
            return WebHelper.GetAbsolutePath(physicalPath);
        }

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

        public string TransformVirtualPaths(string content)
        {
            return WebHelper.TransformVirtualPaths(content);
        }

        public string[] GetExtensionDirectories()
        {
            string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
            return Directory.Exists(binPath) ? new[] { binPath } : new string[0];
        }

        public object CacheGet(string key)
        {
            return HttpRuntime.Cache[key];
        }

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

        public List<string> GetTemplateDependencies(string templatePath)
        {
            return HttpContext.Current?.Application[templatePath] as List<string>;
        }

        public void SetTemplateDependencies(string templatePath, List<string> dependencies)
        {
            if (HttpContext.Current?.Application != null)
            {
                HttpContext.Current.Application[templatePath] = dependencies;
            }
        }

        private static CacheDependency BuildCacheDependency(
            IEnumerable<string> fileDependencies,
            IEnumerable<CacheDependency> specialDependencies)
        {
            string[] files = fileDependencies?.Distinct().ToArray();
            CacheDependency[] specials = specialDependencies?.ToArray();

            CacheDependency fileDep = (files != null && files.Length > 0) ? new CacheDependency(files) : null;

            if (specials == null || specials.Length == 0)
                return fileDep;

            var aggregate = new AggregateCacheDependency();
            aggregate.Add(specials);
            if (fileDep != null)
                aggregate.Add(fileDep);
            return aggregate;
        }
    }
}
