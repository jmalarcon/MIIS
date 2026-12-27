using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Net;
using System.Web;
using System.Web.Caching;
using IISHelpers;
using IISHelpers.YAML;
using Markdig;
using DotLiquid;
using MIISHandler.Filters;
using MIISHandler.FMSources;
using MIISHandler.Runtime;
using Markdig.Extensions.AutoIdentifiers;

namespace MIISHandler
{
    /// <summary>
    /// Renders the final HTML from Markdown using the spcified template or CSS file
    /// </summary>
    public static class Renderer
    {
        #region Constants
        //This is simply a plain HTML5 file to show the contents inside if there's no template specified, 
        //to ensure at least a valid HTML5 page returned and not just a bunch of HTML tags
        private const string DEFAULT_TEMPLATE =
@"<!doctype html>
<html>
<head>
    <title>{{title}}</title>
    <link rel=""stylesheet"" href=""{{cssfile}}"">
</head>
<body>
{{content}}
</body>
</html>";
        private static readonly string FILE_INCLUDES_PREFIX = "$";  //How to identify includes placeholders in layout files
        private static readonly string FILE_FRAGMENT_PREFIX = "*";  //How to identify fragments placeholders in content files
        #endregion

        #region Initialization
        private static readonly object _initLock = new object();
        private static readonly HashSet<string> _loadedExtensionDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _loadedAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _dotLiquidConfigured = false;

        /// <summary>
        /// Ensures custom extensions are registered from the active runtime context's extension directories
        /// and DotLiquid global conventions (naming, dateformat) are configured.
        /// Safe to call multiple times; in CLI/test mode, call ConfigureDotLiquid() explicitly when switching site roots.
        /// </summary>
        public static void EnsureInitialized()
        {
            IMIISRuntimeContext runtime = MIISRuntimeContext.Current;

            lock (_initLock)
            {
                RegisterCustomExtensionsFromDirectories(runtime.GetExtensionDirectories());

                if (!_dotLiquidConfigured)
                {
                    ConfigureDotLiquidInternal(runtime);
                    _dotLiquidConfigured = true;
                }
            }
        }

        /// <summary>
        /// Configures DotLiquid static conventions (NamingConvention and UseRubyDateFormat)
        /// from the active runtime context's root configuration (or explicit overrides).
        /// </summary>
        public static void ConfigureDotLiquid(string naming = null, string dateFormat = null)
        {
            lock (_initLock)
            {
                ConfigureDotLiquidInternal(MIISRuntimeContext.Current, naming, dateFormat);
                _dotLiquidConfigured = true;
            }
        }

        /// <summary>
        /// Explicitly registers custom MIIS Tags, Filters, and FMSources from an already-loaded assembly.
        /// </summary>
        public static void RegisterExtensionsFromAssembly(Assembly assembly)
        {
            if (assembly == null) return;
            lock (_initLock)
            {
                if (_loadedAssemblies.Add(assembly.FullName))
                {
                    RegisterCustomTagsInAssembly(assembly);
                    RegisterCustomFiltersInAssembly(assembly);
                    RegisterCustomFMSourcesInAssembly(assembly);
                }
            }
        }

        /// <summary>Applies DotLiquid process-wide naming and date-formatting conventions from config or explicit overrides.</summary>
        private static void ConfigureDotLiquidInternal(IMIISRuntimeContext runtime, string namingOverride = null, string dateFormatOverride = null)
        {
            string naming = namingOverride ?? FieldValuesHelper.GetFieldValue("naming", null, "ruby");
            if (string.Equals(naming, "csharp", StringComparison.OrdinalIgnoreCase))
                Template.NamingConvention = new DotLiquid.NamingConventions.CSharpNamingConvention();
            else
                Template.NamingConvention = new DotLiquid.NamingConventions.RubyNamingConvention();

            string dateFormat = dateFormatOverride ?? FieldValuesHelper.GetFieldValue("dateformat", null, "csharp");
            Liquid.UseRubyDateFormat = string.Equals(dateFormat, "ruby", StringComparison.OrdinalIgnoreCase);
        }
        #endregion

        #region Main Methods - Rendering

        public static string RenderLiquidTags(string rawContent, MarkdownFile contextFile)
        {
            EnsureInitialized();
            //Process the content tags (if any) with DotLiquid
            Template parser = Template.Parse(rawContent);
            string res = parser.Render(contextFile.FieldsResolver);
            
            //Check if a custom error has been raised
            CheckParserForSpecialErrors(parser.Errors);
            return res;
        }

        /// <summary>
        /// Renders a source Markdown string to HTML
        /// </summary>
        /// <param name="srcMarkdown">The markdown to convert to HTML</param>
        /// <param name="useEmoji">Wwther to transform or not :emoji: into UTF-8 emojis</param>
        /// <returns>The resulting HTML</returns>
        public static string ConvertMarkdown2Html(string srcMarkdown, bool useEmoji, string extensions = "")
        {
            //Configure markdown conversion
            MarkdownPipelineBuilder mdPipe = new MarkdownPipelineBuilder().UseAdvancedExtensions();

            //Add more extensions
            if (!string.IsNullOrWhiteSpace(extensions))
                mdPipe.Configure(extensions);

            //Remove the indented code block parser (code blocks must always be fenced)
            //This is needed if you want to mix contents from MD and MDH files injected from FPFs and insertfile tags
            //and prevent problems when mixing HTML inside a Markdown file contents
            mdPipe.BlockParsers.Remove(mdPipe.BlockParsers.Find<Markdig.Parsers.IndentedCodeBlockParser>());

            //Add support for non-ASCII characters in the Autolinks for headers
            //Remove the previous AutoIdentifierExtension
            mdPipe.Extensions.Remove(mdPipe.Extensions.Find<AutoIdentifierExtension>());
            //Add AutoIdentifier extension with only AutoLink option
            mdPipe.UseAutoIdentifiers(AutoIdentifierOptions.AutoLink);
            
            //Check if we must generate emojis
            if (useEmoji)
            {
                mdPipe = mdPipe.UseEmojiAndSmiley();
            }

            var pipeline = mdPipe.Build();
            //Convert markdown to HTML
            return Markdig.Markdown.ToHtml(srcMarkdown, pipeline); //Convert to HTML
        }



        /// <summary>
        /// Renders the HTML from the markdown using the templates and parameters specified in web.config
        /// and processing the templates
        /// </summary>
        /// <param name="md">The markdown file information</param>
        /// <param name="raw">If true will force the raw template: only te content, without any extra HTML. 
        /// This is useful for getting the pure, fully processed content of the file, without any extra HTML</param>
        /// <returns>The final HTML to return to the client</returns>
        public static string RenderMarkdownFile(MarkdownFile md)
        {
            EnsureInitialized();
            IMIISRuntimeContext runtime = MIISRuntimeContext.Current;

            string template = DEFAULT_TEMPLATE; //The default template for the final HTML
            string templateFile = GetCurrentTemplateFile(md); //Get the curent template layout path
            if (!string.IsNullOrEmpty(templateFile))
            {
                //If the specified template is "raw" then just return the raw HTML without any wrapping HTML code 
                //(no html, head or body tags). Useful to return special pages with raw content.
                if (templateFile == "raw")
                {
                    template = "{{content}}";
                }
                else
                {
                    List<string> templateDependencies = new List<string>();
                    try
                    {
                        template = ReadTemplate(templateFile, runtime, templateDependencies);    //Read, transform and cache template
                        //Add template file's dependences as dependences for the Markdown file cache too
                        md.AddFileDependencies(templateDependencies);
                    }
                    catch (FileNotFoundException)
                    {
                        throw new Exception("Current template file is not accessible! Check the TemplateName and Layout properties for the site or the current file");
                    }
                    catch (Exception)
                    {
                        throw;
                    }
                }
            }

            //Check if there're fragments in the layout and process them
            template = InjectFragments(template, md, runtime);

            //Process the template with DotLiquid for this file (the {{content}} placeholder is resolved in the MDFieldsResolver
            Template parser = Template.Parse(template);
            string tempContent = parser.Render(md.FieldsResolver);    //The file contents get rendered into the template by the {{content}} placeholder
            CheckParserForSpecialErrors(parser.Errors);

            //Transform virtual paths
            tempContent = runtime.TransformVirtualPaths(tempContent);

            //HACK: remove possible delimiters to prevent the processing of HTML contents inside Markdown files (see MDFieldsResolver.cs)
            //Normal delimiters
            tempContent = tempContent.Replace(MDFieldsResolver.HTML_NO_PROCESSING_DELIMITER_BEGIN, string.Empty).
                Replace(MDFieldsResolver.HTML_NO_PROCESSING_DELIMITER_END, string.Empty);
            //Delimiters inside blocks (shouldn't be located there, but...) that get HTMLEncoded for that reason
            tempContent = tempContent.Replace(WebUtility.HtmlEncode(MDFieldsResolver.HTML_NO_PROCESSING_DELIMITER_BEGIN), string.Empty)
                .Replace(WebUtility.HtmlEncode(MDFieldsResolver.HTML_NO_PROCESSING_DELIMITER_END), string.Empty);

            //Return the final content
            return tempContent;
        }

        #endregion

        #region Aux methods

        // Checks the list of errors for special errors that we'd like to rethrow to the main handler
        //As of now, the only custom special exception is NotFoundException that, when raised by an exgension,
        //indicates that the page is not valid and should generate a 404 not found status
        private static void CheckParserForSpecialErrors(List<Exception> errors)
        {
            if (errors.Count == 0)
                return;

            //Check if a NotFoundException has bben raised (normally when a QueryString parameter has an out of range value)
            IEnumerable<Exception> fnfExs = errors.OfType<Renderer.NotFoundException>();
            if (fnfExs.Count<Exception>() > 0)
                throw fnfExs.First<Exception>();
        }

        /// <summary>
        /// Gets the relative path of the template to use with the current file taking into account all the possible parameters/fields that control this setting
        /// </summary>
        /// <returns></returns>
        private static string GetCurrentTemplateFile(MarkdownFile md)
        {
            //Get the template name that is going to be used (Front Matter or configuration), if any.
            string templateName = md.TemplateName;
            if (string.IsNullOrEmpty(templateName) || templateName.ToLowerInvariant() == "none")
                return string.Empty;    //Use the default basic HTML5 template

            if (templateName.ToLowerInvariant() == "raw")
                return "raw";   //Use raw contents, without any wrapping HTML tags

            //The name (or sub-path) for the layout file (.html normaly) to be used
            string layoutName = md.Layout;
            if (string.IsNullOrEmpty(layoutName))
                return string.Empty;    //Use the default basic HTML5 template

            //If both the template folder and the layout are established, then get the base folder for the templates
            //This base path for the templates parameter is only available through Web.config. NOT in the file Front Matter (we're skipping the file in the following call)
            string basePath = MIISRuntimeContext.Current.GetConfigValue(
                FieldValuesHelper.WEB_CONFIG_PARAM_PREFIX + "TemplatesBasePath",
                md.FilePath,
                MIISRuntimeContext.Current.GetConfigValue("TemplatesBasePath", md.FilePath, "~/Templates/"));
            return VirtualPathHelper.AppendTrailingSlash(basePath) + VirtualPathHelper.AppendTrailingSlash(templateName) + layoutName;
        }

        /// <summary>
        /// Reads a template from cache if available. If not, reads it from disk.
        /// Substitutes the template fields such as {basefolder}, before caching the result
        /// </summary>
        /// <param name="filePath">Path to the template</param>
        /// <param name="ctx">The current request context (needed in in order to transform virtual paths)</param>
        /// <param name="isInclude">true to indicate that the current template is a fragment of other template, so that is excludes content and other fragments from processing</param>
        /// <returns>The text contents of the template</returns>
        /// <exception cref="System.Security.SecurityException">Thrown if the app has no read access to the requested file</exception>
        /// <exception cref="System.IO.FileNotFoundException">Thrown when the requested file does not exist</exception>
        private static string ReadTemplate(string templateVirtualPath, IMIISRuntimeContext runtime, List<string> cacheDependencies, List<string> graph = null, bool isInclude = false)
        {
            string templatePath = runtime.MapPath(templateVirtualPath);
            string cachedContent = runtime.CacheGet(templatePath) as string;   //Templates are always cached for performance reasons (no switch/parameter to disable it)
            if (string.IsNullOrEmpty(cachedContent))
            {
                //Check for circular references
                if (graph != null)
                {
                    //Check if current file is already on the graph
                    //if it is, then we have a circular reference
                    if (graph.Contains(templatePath))
                    {
                        throw new CircularReferenceException( String.Format("Template not valid!\nThe file '{0}' is a circular reference: {1}", templateVirtualPath, String.Join(" >\n ", graph.ToArray())) );
                    }
                    graph.Add(templatePath);    //Add current include to the graph to track circular references
                }

                var templateContents = IOHelper.ReadTextFromFile(templatePath);  //Read template contents from disk

                //Add current file as cache dependency (the read process will add the fragments if needed)
                if (!cacheDependencies.Contains(templatePath))
                    cacheDependencies.Add(templatePath);

                string phValue;    //The value to substitute the placeholder

                /////////////////////////////////////////////
                // Process template inheritance (if any)
                /////////////////////////////////////////////

                //Check if there's Front-Matter or not
                string strFM = SimpleYAMLParser.GetFrontMatterFromContent(templateContents);
                //If FM is present
                if (strFM != SimpleYAMLParser.EMPTY_FRONT_MATTER)
                {
                    //Remove the FM
                    templateContents = SimpleYAMLParser.RemoveFrontMatterFromContent(templateContents);
                    //get the Layout field from the current template's FM
                    SimpleYAMLParser yaml = new SimpleYAMLParser(strFM);
                    string layout = yaml["layout"];
                   //If there's a layout specified, use it as the base layout for the current template
                    if (!string.IsNullOrEmpty(layout))
                    {
                        //Process the layout
                        string parentTemplateVPath = VirtualPathHelper.RemoveTrailingSlash(VirtualPathHelper.GetDirectory(templateVirtualPath)) + "/" + layout;
                        string parentTemplateContent = ReadTemplate(parentTemplateVPath, runtime, cacheDependencies, graph);
                        //Substitute the content field in the parent layout, with the current template's content
                        templateContents = TemplatingHelper.ReplacePlaceHolder(parentTemplateContent, "content", templateContents);
                    }
                }


                ////////////////////////////////////////////
                //Search for includes in the current file and substitute them, before substituting any other placeholder
                ////////////////////////////////////////////
                string[] includes = TemplatingHelper.GetAllPlaceHolderNames(templateContents, "", FILE_INCLUDES_PREFIX);
                
                //Substitute includes with their contents
                foreach (string include in includes)
                {
                    string includeFileName = VirtualPathHelper.RemoveTrailingSlash(VirtualPathHelper.GetDirectory(templateVirtualPath)) + "/" + include.Substring(FILE_INCLUDES_PREFIX.Length);  //The current template file folder + the include filename
                    try
                    {
                        //Initialize graph to detect circular references
                        List<string> newGraph;
                        if (graph == null)
                        {
                            newGraph = new List<string>()
                            {
                                templatePath
                            };
                        }
                        else
                        {
                            newGraph = graph;
                        }
                        phValue = ReadTemplate(includeFileName, runtime, cacheDependencies, newGraph, true);    //Insert the raw contents of the include (no processing!)
                    }
                    catch(CircularReferenceException crex)
                    {
                        throw crex;
                    }
                    catch   //If it fails, simply do nothing and show the error
                    {
                        phValue = String.Format("<!-- Include file '{0}' not found  -->", includeFileName);
                    }
                    templateContents = TemplatingHelper.ReplacePlaceHolder(templateContents, include, phValue);
                }


                if (!isInclude)
                {
                    //After inserting all the "includes", check if there's a content placeholder present (mandatory)
                    if ( !TemplatingHelper.IsPlaceHolderPresent(templateContents, "content") )
                    {
                        throw new Exception("Invalid template '" + templateVirtualPath + "': The " + TemplatingHelper.GetPlaceholderName("content") + " placeholder must be present!");
                    }

                    //////////////////////////////
                    //Replace template-specific fields
                    //////////////////////////////
                    //Legacy "basefolder" placeholder (now "~/" it's recommended)
                    templateContents = TemplatingHelper.ReplacePlaceHolder(templateContents, "basefolder", "~/");
                    //Template base folder
                    templateContents = TemplatingHelper.ReplacePlaceHolder(templateContents, "templatebasefolder",
                        VirtualPathHelper.RemoveTrailingSlash(VirtualPathHelper.GetDirectory(runtime.ToAbsoluteUrl(templateVirtualPath))));

                    //Transform virtual paths into absolute to the root paths (This is done only once per file if cached)
                    templateContents = runtime.TransformVirtualPaths(templateContents);

                    //If it's the main file, add result to cache with dependency on the file(s)
                    //Templates are cached ALWAYS, and this is not dependent on the caching parameter (that one is only for MarkDown or MDH files)
                    runtime.CacheSet(templatePath, templateContents, cacheDependencies);
                    //Keep a list of template's dependencies to reuse when not reading from cache
                    runtime.SetTemplateDependencies(templatePath, new List<string>(cacheDependencies));
                }

                return templateContents; //Return content
            }
            else
            {
                //Get dependencies for this template
                List<string> cachedDeps = runtime.GetTemplateDependencies(templatePath);
                if (cachedDeps != null)
                    cacheDependencies.AddRange(cachedDeps);
                return cachedContent;   //Return directly from cache
            }
        }

        //Finds fragment placeholders in the template and insert their contents
        //Fragments are placeholders that start with an asterisk("*") to indicate that instead of finding the value we should
        //look for a file with the same name as the current one and with the indicated suffix in their name.
        //If two (.md and .mdh) files exist with that name, the one with the same extension as the current file gets precedence
        //They allow to insert "fragments" of the same resulting file in the template positions we want.
        //The placeholders that they contain will be later parsed and processed as normal fields in the file
        private static string InjectFragments(string layoutHtml, MarkdownFile md, IMIISRuntimeContext runtime)
        {
            string tempContent = layoutHtml;
            string[] fragments = TemplatingHelper.GetAllPlaceHolderNames(tempContent, phPrefix: FILE_FRAGMENT_PREFIX);
            foreach(string fragmentName in fragments)
            {
                string fragmentContent = string.Empty;   //Default empty value
                string fragmentBasePath = runtime.MapPath(Path.GetFileNameWithoutExtension(md.FileName) + fragmentName.Substring(FILE_FRAGMENT_PREFIX.Length), md.FilePath);  //Removing the "*" at the beginning

                string sameExtPath = fragmentBasePath + md.FileExt;
                string altExtPath = fragmentBasePath + ((md.FileExt == MarkdownFile.MARKDOWN_DEF_EXT) ? MarkdownFile.HTML_EXT : MarkdownFile.MARKDOWN_DEF_EXT);

                //Test if a file with the same file extension exists
                string fragmentFileName;
                if (File.Exists(sameExtPath))
                {
                    fragmentFileName = sameExtPath;
                }
                else
                {
                    //Record missing higher-priority fragment path so creating it later invalidates incremental builds
                    md.AddProbedFileDependency(sameExtPath);
                    fragmentFileName = altExtPath;
                    if (!File.Exists(altExtPath))
                        md.AddProbedFileDependency(altExtPath);
                }

                //Try to read the file with fragment
                try
                {
                    md.AddFileDependency(fragmentFileName);

                    MarkdownFile mdFld = new MarkdownFile(fragmentFileName);
                    //Render the file in the context of the parent file, no its own
                    fragmentContent = RenderLiquidTags(mdFld.RawContent, md);   //Render tags in raw content (Markdown or HTML)
                    //If it's Markdown, convert to HTML before substitution
                    if (md.FileExt == MarkdownFile.MARKDOWN_DEF_EXT)
                        fragmentContent = ConvertMarkdown2Html(fragmentContent, md.UseEmoji, md.EnabledMDExtensions);
                    md.MergeDependenciesFrom(mdFld);
                }
                catch
                {
                    //If something is wrong (normally the file does not exist) simply return an empty string
                    //We don't want to force this kind of files to always exist
                    fragmentContent = string.Empty;
                }
                //Replace the placeholder with the value
                tempContent = TemplatingHelper.ReplacePlaceHolder(tempContent, fragmentName, fragmentContent);
            }

            return tempContent;
        }

#region Reflection methods
        //The Namespace that contains custom DotLiquid tags
        private const string CUSTOM_TAGS_NAMESPACE = "MIISHandler.Tags";
        //The Namespace that contains custom DotLiquid filters
        private const string CUSTOM_FILTERS_NAMESPACE = "MIISHandler.Filters";
        //The Namespace that contains custom DotLiquid Front-Matter Sources
        private const string CUSTOM_FMSOURCES_NAMESPACE = "MIISHandler.FMSources";
        
        //The Application variable that flags that the custom tags had beed added
        private const string MIIS_EXTENSIONS_ADDED_FLAG = "__MIISCustomExtensionsAdded";

        //Registers all custom Tags in the assembly passed as a parameter
        private static void RegisterCustomTagsInAssembly(Assembly assembly)
        {
            MethodInfo genericRegisterTag = typeof(Template).GetMethod("RegisterTag"); //Needed to call it as a generic for each tag using reflection

            //Get all custom tags in the MIISHandler.Tags namespace
            var tags = from c in assembly.GetTypes()
                       where c.IsClass && c.Namespace == CUSTOM_TAGS_NAMESPACE 
                             && (c.IsSubclassOf(typeof(Tag)) || c.IsSubclassOf(typeof(Block)))
                       select c;
            //Register each tag
            tags.ToList().ForEach(tag =>
                {
                    //This would be the normal, non-reflection way to do it: Template.RegisterTag<TagClass>("tagclassname");
                    MethodInfo registerTag = genericRegisterTag.MakeGenericMethod(tag);
                    registerTag.Invoke(null, new object[] { tag.Name.ToLowerInvariant() });
                });
        }

        //Registers all custom filters in the assembly passed as a parameter
        private static void RegisterCustomFiltersInAssembly(Assembly assembly)
        {
            //Custom filters are obtained from classes in the Filters namespace that implement the IFilterFactory interface
            var filterFactories = from c in assembly.GetTypes()
                       where c.IsClass && c.Namespace == CUSTOM_FILTERS_NAMESPACE && typeof(IFilterFactory).IsAssignableFrom(c)
                                  select c;
            //Register each filter globally using its factory method (GetFilterType)
            filterFactories.ToList().ForEach( filterFactoryClass =>
                {
                    IFilterFactory ff = (IFilterFactory) Activator.CreateInstance(filterFactoryClass);
                    Template.RegisterFilter(ff.GetFilterType());
                });
        }

        //Registers all custom Front-Matter sources inside the assembly passed as a parameter
        private static void RegisterCustomFMSourcesInAssembly(Assembly assembly)
        {
            //Custom FM sources are obtained from classes in the FMSources namespace that implement the IFMSource interface
            var fmSources = from c in assembly.GetTypes()
                                  where c.IsClass && c.Namespace == CUSTOM_FMSOURCES_NAMESPACE && typeof(IFMSource).IsAssignableFrom(c)
                            select c;
            //Register each FMSource globally using its factory method (GetFilterType)
            fmSources.ToList().ForEach(fmSourceClass =>
            {
            IFMSource fms = (IFMSource)Activator.CreateInstance(fmSourceClass);

                //Register possible fields that will define different caches for the file
                if (fms is IQueryStringDependent)
                {
                    MarkdownFile.AddCachingQueryStringFields(
                            (fms as IQueryStringDependent).GetCachingQueryStringFields()
                        );
                }

                FieldValuesHelper.AddFrontMatterSource(fms.SourceName, fms.GetType());
            });
        }

        /// <summary>
        /// Scans the specified directories for custom MIIS Tags, Filters, and FMSources assemblies,
        /// deduplicating both scanned directories and loaded assemblies across repeated calls.
        /// </summary>
        private static void RegisterCustomExtensionsFromDirectories(string[] directories)
        {
            //Always ensure built-in extensions in MIISHandler itself (e.g. InsertFile) are registered
            Assembly executingAssembly = Assembly.GetExecutingAssembly();
            if (_loadedAssemblies.Add(executingAssembly.FullName))
            {
                RegisterCustomTagsInAssembly(executingAssembly);
                RegisterCustomFiltersInAssembly(executingAssembly);
                RegisterCustomFMSourcesInAssembly(executingAssembly);
            }

            if (directories == null || directories.Length == 0)
                return;

            //The names of the assemblies currently referenced in the app (to prevent checking them for custom Tags)
            AssemblyName[] referencedAssemblies = executingAssembly.GetReferencedAssemblies();
            HashSet<string> referencedAssembliesNames = new HashSet<string>(referencedAssemblies.Select(ra => ra.FullName), StringComparer.OrdinalIgnoreCase);

            foreach (string rawDir in directories)
            {
                if (string.IsNullOrWhiteSpace(rawDir) || !Directory.Exists(rawDir))
                    continue;

                string fullDir = Path.GetFullPath(rawDir);
                if (!_loadedExtensionDirs.Add(fullDir))
                    continue;

                foreach (string dll in Directory.GetFiles(fullDir, "*.dll", SearchOption.AllDirectories))   //Including subdirectories, so you can add the custom tags in subfolders
                {
                    try
                    {
                        Assembly loadedAssembly = Assembly.LoadFrom(dll);
                        //If it's not an assembly referenced by the main app and not already registered
                        if (!referencedAssembliesNames.Contains(loadedAssembly.FullName) && _loadedAssemblies.Add(loadedAssembly.FullName))
                        {
                            RegisterCustomTagsInAssembly(loadedAssembly);
                            RegisterCustomFiltersInAssembly(loadedAssembly);
                            RegisterCustomFMSourcesInAssembly(loadedAssembly);
                        }
                    }
                    catch (FileLoadException)
                    { } // The Assembly has already been loaded.
                    catch (BadImageFormatException)
                    { } // If a BadImageFormatException exception is thrown, the file is not an assembly.
                    catch (ReflectionTypeLoadException)
                    { } // Skip assemblies with missing optional dependencies
                }
            }
        }
#endregion
#endregion

    #region Aux classes
        internal class CircularReferenceException : Exception
        {
            public CircularReferenceException(string msg):base(msg)
            {
            }
        }

        /// <summary>
        /// This class is used to force a 404 exception from custom liquid tags or parameters rendering
        /// </summary>
        public class NotFoundException : System.IO.FileNotFoundException
        {
            public NotFoundException() : base()
            {
            }

            public NotFoundException(string msg) : base(msg)
            {
            }
        }
    #endregion
    }
}
