using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace MIISHandler.Runtime
{
    /// <summary>
    /// Reads ASP.NET <c>Web.config</c> <c>&lt;appSettings&gt;</c> hierarchically from the site root down to a target file's folder,
    /// mirroring IIS configuration inheritance including <c>&lt;add&gt;</c>, <c>&lt;remove&gt;</c>, <c>&lt;clear&gt;</c>,
    /// and <c>&lt;location path="..."&gt;</c> overrides.
    /// </summary>
    public sealed class WebConfigHierarchy
    {
        private readonly string _siteRoot;
        private readonly Dictionary<string, ParsedWebConfig> _parsedConfigs =
            new Dictionary<string, ParsedWebConfig>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Initializes a hierarchical <c>Web.config</c> reader rooted at <paramref name="siteRoot"/>.
        /// </summary>
        /// <param name="siteRoot">Physical root directory of the MIIS site.</param>
        public WebConfigHierarchy(string siteRoot)
        {
            if (string.IsNullOrWhiteSpace(siteRoot))
                throw new ArgumentException("Site root cannot be null or empty.", nameof(siteRoot));

            _siteRoot = Path.GetFullPath(siteRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// Gets the effective <c>appSettings</c> value for <paramref name="key"/> in the context of
        /// <paramref name="currentFilePath"/>, or <paramref name="defaultValue"/> if missing or empty.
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
        /// Returns all existing <c>Web.config</c> physical paths in the ancestor chain from site root
        /// down to <paramref name="currentFilePath"/>'s directory.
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
        /// Computes the merged <c>appSettings</c> dictionary from site root down to <paramref name="currentFilePath"/>,
        /// applying each directory's top-level <c>&lt;appSettings&gt;</c> followed by any matching <c>&lt;location&gt;</c> sections.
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
                // Top-level <appSettings> applies to this directory and all descendants first.
                ApplyOperations(merged, parsed.RootOperations);

                // <location path="..."> sections refine settings for matching subpaths within this directory.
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

        /// <summary>Returns directories ordered from site root down to the directory containing <paramref name="currentFilePath"/>.</summary>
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

            // If target lies outside the site root, fall back to root Web.config only.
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

        /// <summary>Loads and caches the parsed <c>appSettings</c> operations for a single <c>Web.config</c> file.</summary>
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
                // Tolerate malformed/non-MIIS Web.config files rather than aborting site discovery.
            }

            _parsedConfigs[fullPath] = parsed;
            return parsed;
        }

        /// <summary>Preserves declaration order of <c>&lt;clear&gt;</c>, <c>&lt;remove&gt;</c>, and <c>&lt;add&gt;</c> elements.</summary>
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

        /// <summary>Replays parsed <c>appSettings</c> operations onto <paramref name="target"/> in order.</summary>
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

        /// <summary>Matches either an exact file/folder path or any descendant under the <c>&lt;location&gt;</c> prefix.</summary>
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
