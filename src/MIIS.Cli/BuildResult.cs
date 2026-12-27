using System;
using System.Collections.Generic;

namespace MIIS.Cli
{
    public sealed class BuildResult
    {
        public List<string> RenderedPages { get; } = new List<string>();
        public List<string> SkippedPages { get; } = new List<string>();
        public List<string> UnpublishedPages { get; } = new List<string>();
        public List<string> DeletedOutputs { get; } = new List<string>();
        public int AssetsCopied { get; set; }
        public int AssetsSkipped { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public TimeSpan Elapsed { get; set; }

        public bool Success => Errors.Count == 0;
    }
}
