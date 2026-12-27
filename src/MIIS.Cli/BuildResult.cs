using System;
using System.Collections.Generic;

namespace MIIS.Cli
{
    /// <summary>
    /// Summary of a completed <see cref="StaticSiteBuilder.Build"/> invocation,
    /// reporting rendered, skipped, unpublished, deleted, asset, and error counts.
    /// </summary>
    public sealed class BuildResult
    {
        /// <summary>Site-relative source paths of pages rendered during this build.</summary>
        public List<string> RenderedPages { get; } = new List<string>();

        /// <summary>Site-relative source paths of published pages skipped because all tracked dependencies were unchanged.</summary>
        public List<string> SkippedPages { get; } = new List<string>();

        /// <summary>Site-relative source paths skipped from standalone output because <c>Published: false</c>, future <c>Date</c>, or <c>IsComponent: true</c>.</summary>
        public List<string> UnpublishedPages { get; } = new List<string>();

        /// <summary>Output-relative paths deleted because their source page was removed, unpublished, became a component, or changed MIME extension.</summary>
        public List<string> DeletedOutputs { get; } = new List<string>();

        /// <summary>Number of static asset files copied to the output directory.</summary>
        public int AssetsCopied { get; set; }

        /// <summary>Number of static asset files skipped because the destination already matched size and timestamp.</summary>
        public int AssetsSkipped { get; set; }

        /// <summary>Per-page rendering error messages encountered during the build.</summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>Total wall-clock duration of the build.</summary>
        public TimeSpan Elapsed { get; set; }

        /// <summary><c>true</c> if the build completed with zero page errors.</summary>
        public bool Success => Errors.Count == 0;
    }
}
