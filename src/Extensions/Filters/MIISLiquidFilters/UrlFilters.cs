using DotLiquid;
using System;
using MIISHandler.Runtime;

namespace MIISHandler.Filters
{

    //Needed by MIIS to add the correct reference to DotLiquid
    public class UrlFilterFactory : IFilterFactory
    {
        Type IFilterFactory.GetFilterType()
        {
            return typeof(UrlFilters);
        }
    }

    public static class UrlFilters
    {
        /// <summary>
        /// This filter takes a url relative to the current file and returns a relative URL from the base folder of the site
        /// For example: "images/myimg.png" --> "/documents/support/images/myimg.png"
        /// It supports full absolute URLs (with the protocol and the domain: unchanged), root based URLs with ~/ and relative URLs
        /// </summary>
        /// <param name="input">A string with the path to transform</param>
        public static string RelativeUrl(string input)
        {
            //If it's already an absolute URL, just return it
            if (input.ToLower().StartsWith("http://") || input.ToLower().StartsWith("https://"))
                return input;

            return MIISRuntimeContext.Current.ToAbsoluteUrl(input);
        }

        /// <summary>
        /// This filter takes a url relative to the current file and returns an absolute  URL with protocol and domain included
        /// For example: "images/myimg.png" --> "https://www.mysite.com/documents/support/images/myimg.png"
        /// It supports full absolute URLs (with the protocol and the domain: unchanged), root based URLs with ~/ and relative URLs
        /// </summary>
        /// <param name="input">A string with the path to transform</param>
        public static string AbsoluteUrl(string input)
        {
            //If it's already an absolute URL, just return it
            if (input.ToLower().StartsWith("http://") || input.ToLower().StartsWith("https://"))
                return input;

            //Get the relative URL
            string relUrl = RelativeUrl(input);
            //And transform it to an absolute URL
            return $"{MIISRuntimeContext.Current.BaseUrl}{relUrl}";
        }

        /// <summary>
        /// Builds a clean flat-file tag URL (e.g. <c>/posts/tag/visual-studio.html</c>) that works identically
        /// in static hosting and in IIS with URL Rewrite (<c>^tag/([^/]+?)(\.html)?$</c>).
        /// Exposed in Liquid as <c>{{ tag | tag_url }}</c> or <c>{{ tag.name | tag_url: "/posts/" }}</c>.
        /// </summary>
        /// <param name="input">Tag string or object with a <c>name</c> property.</param>
        /// <param name="baseFolder">Optional base folder URL; defaults to the current page's directory URL.</param>
        public static string TagUrl(object input, string baseFolder = null)
        {
            return BuildTaxonomyUrl(input, baseFolder, "StaticTagRoute", "tag/{slug}.html");
        }

        /// <summary>
        /// Builds a clean flat-file category URL (e.g. <c>/posts/categ/tutorials.html</c>) that works identically
        /// in static hosting and in IIS with URL Rewrite (<c>^categ/([^/]+?)(\.html)?$</c>).
        /// Exposed in Liquid as <c>{{ categ | categ_url }}</c> or <c>{{ categ.name | categ_url: "/posts/" }}</c>.
        /// </summary>
        /// <param name="input">Category string or object with a <c>name</c> property.</param>
        /// <param name="baseFolder">Optional base folder URL; defaults to the current page's directory URL.</param>
        public static string CategUrl(object input, string baseFolder = null)
        {
            return BuildTaxonomyUrl(input, baseFolder, "StaticCategRoute", "categ/{slug}.html");
        }

        /// <summary>Resolves a taxonomy label to a slugged flat-file URL anchored to the page's directory (never nested under <c>/tag/</c> or <c>/categ/</c>).</summary>
        private static string BuildTaxonomyUrl(object input, string baseFolder, string routeConfigKey, string defaultRoute)
        {
            string label = ExtractTaxonomyName(input);
            if (string.IsNullOrWhiteSpace(label))
                return string.Empty;

            IMIISRuntimeContext runtime = MIISRuntimeContext.Current;
            string route = runtime.GetConfigValue(
                FieldValuesHelper.WEB_CONFIG_PARAM_PREFIX + routeConfigKey,
                null,
                runtime.GetConfigValue(routeConfigKey, null, defaultRoute));
            if (string.IsNullOrWhiteSpace(route))
                route = defaultRoute;

            string baseDir;
            if (!string.IsNullOrWhiteSpace(baseFolder))
            {
                baseDir = VirtualPathHelper.AppendTrailingSlash(RelativeUrl(baseFolder.Trim()));
            }
            else
            {
                // Use CurrentPageDirectoryUrl so links rendered inside /posts/tag/foo.html stay anchored at /posts/.
                baseDir = VirtualPathHelper.AppendTrailingSlash(runtime.CurrentPageDirectoryUrl);
            }

            string slug = SlugHelper.Slugify(label);
            string rel = route.Trim().TrimStart('/').Replace("{slug}", slug);
            if (runtime.OmitHtmlExtensionInUrls)
                rel = VirtualPathHelper.StripHtmlExtension(rel);
            return VirtualPathHelper.Combine(baseDir, rel);
        }

        /// <summary>Extracts the string label from either a raw string or an anonymous/indexable taxonomy object with a <c>name</c> property.</summary>
        private static string ExtractTaxonomyName(object input)
        {
            if (input == null)
                return string.Empty;

            if (input is string s)
                return s;

            if (input is IIndexable idx && idx["name"] != null)
                return idx["name"].ToString();

            var nameProp = input.GetType().GetProperty("name") ?? input.GetType().GetProperty("Name");
            if (nameProp != null)
            {
                object val = nameProp.GetValue(input, null);
                if (val != null)
                    return val.ToString();
            }

            return input.ToString();
        }
    }
}