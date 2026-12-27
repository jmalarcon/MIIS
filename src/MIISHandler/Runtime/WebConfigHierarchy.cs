using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Reads ASP.NET Web.config &lt;appSettings&gt; hierarchically from the site root down to a target file's folder,
    /// supporting &lt;add&gt;, &lt;remove&gt;, &lt;clear&gt;, and &lt;location path="..."&gt; overrides.
    /// </summary>
    public sealed class WebConfigHierarchy
    {
        private readonly string _siteRoot;
        private readonly Dictionary<string, ParsedWebConfig> _parsedConfigs =
            new Dictionary<string, ParsedWebConfig>(StringComparer.OrdinalIgnoreCase);

        public WebConfigHierarchy(string siteRoot)
        {
            if (string.IsNullOrWhiteSpace(siteRoot))
                throw new ArgumentException("Site root cannot be null or empty.", nameof(siteRoot));

            _siteRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// Gets the effective appSettings value for the given key in the context of currentFilePath,
        /// or defaultValue if missing/empty.
        /// </summary>
        public string GetValue(string key, string currentFilePath = null, string defaultValue = "")
        {
            if (string.IsNullOrEmpty(key))
                return defaultValue;

            Dictionary<string, string> settings = GetEffectiveSettings(currentFilePath);
            if (settings.TryGetValue(key, out string val) && !string.IsNullOrEmpty(val))
                return val.Trim();

            return defaultValue;
        }

        /// <summary>
        /// Returns all existing Web.config file paths in the ancestor chain from site root to currentFilePath's directory.
        /// </summary>
        public List<string> GetAncestorConfigFiles(string currentFilePath)
        {
            var result = new List<string>();
            foreach (string dir in GetDirectoryChain(currentFilePath))
            {
                string configPath = Path.Combine(dir, "Web.config");
                if (File.Exists(configPath))
                    result.Add(Path.GetFullPath(configPath));
            }
            return result;
        }

        /// <summary>
        /// Computes the merged appSettings dictionary from site root down to currentFilePath.
        /// </summary>
        public Dictionary<string, string> GetEffectiveSettings(string currentFilePath)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string normalizedFile = NormalizeTargetFilePath(currentFilePath);

            foreach (string dir in GetDirectoryChain(normalizedFile))
            {
                string configPath = Path.Combine(dir, "Web.config");
                if (!File.Exists(configPath))
                    continue;

                ParsedWebConfig parsed = GetOrParse(configPath);
                ApplyOperations(merged, parsed.RootOperations);

                if (parsed.LocationSections.Count > 0 && normalizedFile != null)
                {
                    string relFromDir = GetRelativePath(dir, normalizedFile);
                    if (relFromDir != null)
                    {
                        foreach (LocationSection loc in parsed.LocationSections)
                        {
                            if (LocationMatches(loc.Path, relFromDir))
                                ApplyOperations(merged, loc.Operations);
                        }
                    }
                }
            }

            return merged;
        }

        private IEnumerable<string> GetDirectoryChain(string currentFilePath)
        {
            var chain = new List<string>();
            string targetDir = _siteRoot;

            if (!string.IsNullOrWhiteSpace(currentFilePath))
            {
                string full = Path.GetFullPath(currentFilePath);
                targetDir = Directory.Exists(full) ? full : (Path.GetDirectoryName(full) ?? _siteRoot);
                targetDir = targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            if (!IsSameOrUnder(targetDir, _siteRoot))
            {
                chain.Add(_siteRoot);
                return chain;
            }

            string cursor = targetDir;
            while (!string.IsNullOrEmpty(cursor))
            {
                chain.Add(cursor);
                if (string.Equals(cursor, _siteRoot, StringComparison.OrdinalIgnoreCase))
                    break;

                DirectoryInfo parent = Directory.GetParent(cursor);
                cursor = parent?.FullName?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            chain.Reverse();
            return chain;
        }

        private ParsedWebConfig GetOrParse(string configPath)
        {
            string fullPath = Path.GetFullPath(configPath);
            if (_parsedConfigs.TryGetValue(fullPath, out ParsedWebConfig cached))
                return cached;

            var parsed = new ParsedWebConfig();
            try
            {
                XDocument doc = XDocument.Load(fullPath);
                XElement configRoot = doc.Root;
                if (configRoot != null)
                {
                    XElement appSettings = configRoot.Element("appSettings");
                    if (appSettings != null)
                        ParseAppSettings(appSettings, parsed.RootOperations);

                    foreach (XElement location in configRoot.Elements("location"))
                    {
                        string locPath = (string)location.Attribute("path");
                        XElement locAppSettings = location.Element("appSettings");
                        if (locAppSettings == null)
                            continue;

                        var section = new LocationSection(NormalizeLocationPath(locPath));
                        ParseAppSettings(locAppSettings, section.Operations);
                        parsed.LocationSections.Add(section);
                    }
                }
            }
            catch
            {
                // Ignore malformed Web.config sections rather than crashing discovery
            }

            _parsedConfigs[fullPath] = parsed;
            return parsed;
        }

        private static void ParseAppSettings(XElement appSettingsElement, List<SettingOp> ops)
        {
            foreach (XElement child in appSettingsElement.Elements())
            {
                string localName = child.Name.LocalName.ToLowerInvariant();
                switch (localName)
                {
                    case "clear":
                        ops.Add(new SettingOp(SettingOpKind.Clear, null, null));
                        break;
                    case "remove":
                        string remKey = (string)child.Attribute("key");
                        if (!string.IsNullOrEmpty(remKey))
                            ops.Add(new SettingOp(SettingOpKind.Remove, remKey, null));
                        break;
                    case "add":
                        string addKey = (string)child.Attribute("key");
                        string addVal = (string)child.Attribute("value") ?? string.Empty;
                        if (!string.IsNullOrEmpty(addKey))
                            ops.Add(new SettingOp(SettingOpKind.Add, addKey, addVal));
                        break;
                }
            }
        }

        private static void ApplyOperations(Dictionary<string, string> target, List<SettingOp> ops)
        {
            foreach (SettingOp op in ops)
            {
                switch (op.Kind)
                {
                    case SettingOpKind.Clear:
                        target.Clear();
                        break;
                    case SettingOpKind.Remove:
                        target.Remove(op.Key);
                        break;
                    case SettingOpKind.Add:
                        target[op.Key] = op.Value;
                        break;
                }
            }
        }

        private static string NormalizeTargetFilePath(string currentFilePath)
        {
            if (string.IsNullOrWhiteSpace(currentFilePath))
                return null;
            return Path.GetFullPath(currentFilePath);
        }

        private static bool IsSameOrUnder(string candidateDir, string rootDir)
        {
            if (string.Equals(candidateDir, rootDir, StringComparison.OrdinalIgnoreCase))
                return true;

            string rootWithSep = rootDir + Path.DirectorySeparatorChar;
            return candidateDir.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetRelativePath(string baseDir, string targetPath)
        {
            string baseWithSep = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!targetPath.StartsWith(baseWithSep, StringComparison.OrdinalIgnoreCase))
                return null;

            return targetPath.Substring(baseWithSep.Length).Replace('\\', '/');
        }

        private static string NormalizeLocationPath(string locPath)
        {
            if (string.IsNullOrWhiteSpace(locPath))
                return string.Empty;
            return locPath.Trim().Replace('\\', '/').Trim('/');
        }

        private static bool LocationMatches(string normalizedLocPath, string relFromDir)
        {
            if (string.IsNullOrEmpty(normalizedLocPath))
                return true;

            if (string.Equals(relFromDir, normalizedLocPath, StringComparison.OrdinalIgnoreCase))
                return true;

            return relFromDir.StartsWith(normalizedLocPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        private enum SettingOpKind { Clear, Remove, Add }

        private sealed class SettingOp
        {
            public SettingOp(SettingOpKind kind, string key, string value)
            {
                Kind = kind;
                Key = key;
                Value = value;
            }

            public SettingOpKind Kind { get; }
            public string Key { get; }
            public string Value { get; }
        }

        private sealed class LocationSection
        {
            public LocationSection(string path)
            {
                Path = path;
                Operations = new List<SettingOp>();
            }

            public string Path { get; }
            public List<SettingOp> Operations { get; }
        }

        private sealed class ParsedWebConfig
        {
            public List<SettingOp> RootOperations { get; } = new List<SettingOp>();
            public List<LocationSection> LocationSections { get; } = new List<LocationSection>();
        }
    }
}
