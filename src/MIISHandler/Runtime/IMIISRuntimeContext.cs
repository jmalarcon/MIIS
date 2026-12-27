using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Web.Caching;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Abstracts host-specific services (IIS/HttpContext vs headless/CLI static generation)
    /// so the MIIS rendering pipeline and extensions produce identical HTML in both modes.
    /// </summary>
    public interface IMIISRuntimeContext
    {
        bool IsStaticMode { get; }

        string PhysicalApplicationPath { get; }
        string BaseUrl { get; }
        string Domain { get; }
        string BasePath { get; }

        string CurrentRequestRawUrl { get; }
        string CurrentRequestLocalPath { get; }
        string QueryStringRaw { get; }
        NameValueCollection QueryString { get; }

        bool IsAuthenticated { get; }
        string AuthType { get; }
        string UserName { get; }
        string ClientIp { get; }

        string GetRequestParam(string name);

        /// <summary>
        /// Reads a configuration value from Web.config appSettings (hierarchically for currentFilePath in static mode).
        /// </summary>
        string GetConfigValue(string key, string currentFilePath = null, string defaultValue = "");

        /// <summary>
        /// Maps a virtual ("~/...", "/...") or relative ("./...", "../...", "file.md") path to a physical disk path.
        /// </summary>
        string MapPath(string virtualOrRelativePath, string currentFilePath = null);

        /// <summary>
        /// Returns the site-root-relative URL path (starting with "/") for a physical file inside the site.
        /// </summary>
        string GetAbsolutePath(string physicalPath);

        /// <summary>
        /// Converts a virtual ("~/...") or relative URL path to an application-root-relative URL.
        /// </summary>
        string ToAbsoluteUrl(string path, string currentLocalPath = null);

        /// <summary>
        /// Replaces "~/" and "%7E/" virtual path prefixes with the application root path.
        /// </summary>
        string TransformVirtualPaths(string content);

        /// <summary>
        /// Directories to scan for custom MIIS extension assemblies (Tags, Filters, FMSources).
        /// </summary>
        string[] GetExtensionDirectories();

        object CacheGet(string key);

        void CacheSet(
            string key,
            object value,
            IEnumerable<string> fileDependencies = null,
            IEnumerable<CacheDependency> specialDependencies = null,
            double timeoutSeconds = 0);

        List<string> GetTemplateDependencies(string templatePath);
        void SetTemplateDependencies(string templatePath, List<string> dependencies);
    }
}
