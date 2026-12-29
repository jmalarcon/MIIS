using System;

namespace MIIS.Cli
{
    /// <summary>
    /// Entry point for the <c>miis-cli</c> static site generator command-line tool.
    /// </summary>
    internal static class Program
    {
        /// <summary>Parses CLI arguments, executes the requested command, and returns 0 on success or 1 on error.</summary>
        private static int Main(string[] args)
        {
            if (args.Length == 0 || HasFlag(args, "--help") || HasFlag(args, "-h"))
            {
                PrintUsage();
                return 0;
            }

            string command = args[0].ToLowerInvariant();
            if (command != "build")
            {
                Console.Error.WriteLine($"Unknown command '{args[0]}'.");
                PrintUsage();
                return 1;
            }

            if (!TryParseBuildOptions(args, 1, out BuildOptions options, out string error))
            {
                Console.Error.WriteLine(error);
                PrintUsage();
                return 1;
            }

            try
            {
                var builder = new StaticSiteBuilder();
                BuildResult result = builder.Build(options, Console.Out);

                Console.WriteLine(
                    $"MIIS static build complete in {result.Elapsed.TotalMilliseconds:F0}ms: " +
                    $"{result.RenderedPages.Count} rendered, {result.SkippedPages.Count} skipped, " +
                    $"{result.UnpublishedPages.Count} unpublished, {result.DeletedOutputs.Count} deleted, " +
                    $"{result.AssetsCopied} assets copied ({result.AssetsSkipped} unchanged).");

                if (!result.Success)
                {
                    Console.Error.WriteLine($"Build completed with {result.Errors.Count} error(s).");
                    return 1;
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Fatal error: {ex.Message}");
                return 1;
            }
        }

        /// <summary>Parses <c>build</c> subcommand flags into a <see cref="BuildOptions"/> instance.</summary>
        private static bool TryParseBuildOptions(string[] args, int startIndex, out BuildOptions options, out string error)
        {
            options = new BuildOptions();
            error = null;

            for (int i = startIndex; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "--source":
                    case "-s":
                        if (!TryReadValue(args, ref i, out string src, out error)) return false;
                        options.SourceDir = src;
                        break;
                    case "--output":
                    case "-o":
                        if (!TryReadValue(args, ref i, out string dst, out error)) return false;
                        options.OutputDir = dst;
                        break;
                    case "--base-url":
                        if (!TryReadValue(args, ref i, out string baseUrl, out error)) return false;
                        options.BaseUrl = baseUrl;
                        break;
                    case "--base-path":
                        if (!TryReadValue(args, ref i, out string basePath, out error)) return false;
                        options.BasePath = basePath;
                        break;
                    case "--extensions":
                    case "-e":
                        if (!TryReadValue(args, ref i, out string extDir, out error)) return false;
                        options.ExtensionDirectories.Add(extDir);
                        break;
                    case "--cache-file":
                        if (!TryReadValue(args, ref i, out string cacheFile, out error)) return false;
                        options.CacheFilePath = cacheFile;
                        break;
                    case "--clean":
                        options.Clean = true;
                        break;
                    case "--no-assets":
                        options.CopyAssets = false;
                        break;
                    case "--clean-urls":
                        options.CleanUrls = true;
                        break;
                    case "--verbose":
                    case "-v":
                        options.Verbose = true;
                        break;
                    default:
                        error = $"Unknown option '{arg}'.";
                        return false;
                }
            }

            if (string.IsNullOrWhiteSpace(options.SourceDir))
            {
                error = "Missing required option --source <dir>.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(options.OutputDir))
            {
                error = "Missing required option --output <dir>.";
                return false;
            }

            return true;
        }

        /// <summary>Consumes the next CLI argument as the value for the option at <paramref name="index"/>.</summary>
        private static bool TryReadValue(string[] args, ref int index, out string value, out string error)
        {
            if (index + 1 >= args.Length)
            {
                value = null;
                error = $"Missing value for option '{args[index]}'.";
                return false;
            }

            value = args[++index];
            error = null;
            return true;
        }

        /// <summary>Returns <c>true</c> if <paramref name="flag"/> appears anywhere in <paramref name="args"/>.</summary>
        private static bool HasFlag(string[] args, string flag)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Writes CLI usage and option reference to standard output.</summary>
        private static void PrintUsage()
        {
            Console.WriteLine("MIIS Static Site Generator CLI");
            Console.WriteLine("Usage:");
            Console.WriteLine("  miis-cli build --source <siteDir> --output <outDir> [options]");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  -s, --source <dir>       MIIS site root directory (required)");
            Console.WriteLine("  -o, --output <dir>       Static HTML output directory (required)");
            Console.WriteLine("  --base-url <url>         Site base URL (default: http://localhost)");
            Console.WriteLine("  --base-path <path>       Virtual root path for ~/ links (default: /)");
            Console.WriteLine("  -e, --extensions <dir>   Additional extension DLL directory (repeatable)");
            Console.WriteLine("  --cache-file <path>      Incremental build manifest path (default: <outDir>/.miis-cache.json)");
            Console.WriteLine("  --clean                  Ignore incremental cache and perform full rebuild");
            Console.WriteLine("  --no-assets              Skip copying static assets");
            Console.WriteLine("  --clean-urls             Omit .html extension in generated URLs (files still emit as .html)");
            Console.WriteLine("  -v, --verbose            Print detailed render/skip/delete logs");
        }
    }
}
