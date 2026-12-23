using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using TALXIS.DevKit.Build.Dataverse.Tasks.Tests.Support;
using Xunit;

namespace TALXIS.DevKit.Build.Dataverse.Tasks.Tests
{
    /// <summary>
    /// ScriptLibrary deploys either one script named after its file, or every file of a bundler's output folder, named
    /// after its path. The files of a bundle link to each other by relative path, so those names must not change.
    /// </summary>
    public class WebResourceTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "webresource-" + Guid.NewGuid().ToString("N"));
        private readonly FakeBuildEngine _engine = new FakeBuildEngine();

        public WebResourceTests() => Directory.CreateDirectory(_root);

        public void Dispose() => Directory.Delete(_root, true);

        [Theory]
        [InlineData("main.js", "pub_main.js", "main.js")]
        [InlineData("pub_main.js", "pub_main.js", "main.js")]
        [InlineData("other_main.js", "pub_other_main.js", "other_main.js")]
        public void A_single_script_is_named_after_its_file(string file, string name, string displayName)
        {
            var item = Assert.Single(Resolve(true, new TaskItem("bin/" + file)));

            Assert.Equal(name, item.GetMetadata("ResolvedName"));
            Assert.Equal(displayName, item.GetMetadata("DisplayName"));
            Assert.Equal("3", item.GetMetadata("WebResourceType"));
        }

        [Theory]
        [InlineData("pub_/pages/home.html", "pages/home.html", "1")]
        [InlineData("pub_\\pages\\home.css", "pages/home.css", "2")]
        [InlineData("pub_/react.js", "react.js", "3")]
        [InlineData("pub_/img/logo.SVG", "img/logo.SVG", "11")]
        [InlineData("pub_main.js", "main.js", "3")]
        [InlineData("pub_/rolldown-runtime.js", "rolldown-runtime.js", "3")]
        public void A_bundled_file_keeps_its_path_as_name_and_gets_the_type_of_its_extension(string path, string displayName, string type)
        {
            var item = Assert.Single(Resolve(true, Bundled(path)));

            Assert.Equal(path.Replace('\\', '/'), item.GetMetadata("ResolvedName"));
            Assert.Equal(displayName, item.GetMetadata("DisplayName"));
            Assert.Equal(type, item.GetMetadata("WebResourceType"));
            Assert.Empty(_engine.Warnings);
        }

        [Fact]
        public void A_bundled_file_with_another_prefix_is_an_error_unless_prefixes_are_turned_off()
        {
            Assert.Null(Resolve(true, Bundled("other_/home.html")));
            Assert.Contains("'other_/home.html' does not start with 'pub_'", Assert.Single(_engine.Errors));

            Assert.Equal("other_/home.html", Assert.Single(Resolve(false, Bundled("other_/home.html"))).GetMetadata("ResolvedName"));
        }

        [Fact]
        public void A_bundled_file_Dataverse_has_no_type_for_is_left_out_with_a_warning()
        {
            var items = Resolve(true, Bundled("pub_/font.woff2"), Bundled("pub_/home.html"));

            Assert.Equal("pub_/home.html", Assert.Single(items).GetMetadata("ResolvedName"));
            Assert.Contains("pub_/font.woff2", Assert.Single(_engine.Warnings));
        }

        [Theory]
        [InlineData("woff", "2")]
        [InlineData("woff2", "2")]
        [InlineData("ttf", "2")]
        [InlineData("otf", "2")]
        [InlineData("eot", "2")]
        [InlineData("map", "3")]
        [InlineData("wasm", "3")]
        public void Fonts_source_maps_and_wasm_are_only_added_when_the_project_opts_in(string extension, string type)
        {
            var name = "pub_/lib/file." + extension;

            Assert.Empty(Resolve(true, Bundled(name)));
            Assert.Empty(Resolve(true, OptIn(Bundled(name), "svg")));

            var item = Assert.Single(Resolve(true, OptIn(Bundled(name), " ." + extension.ToUpperInvariant() + " ; svg")));
            Assert.Equal(name, item.GetMetadata("ResolvedName"));
            Assert.Equal(type, item.GetMetadata("WebResourceType"));
        }

        [Fact]
        public void A_left_out_font_says_how_to_add_it_and_a_source_map_is_left_out_silently()
        {
            Assert.Empty(Resolve(true, Bundled("pub_/a.woff2"), Bundled("pub_/a.js.map")));

            var warning = Assert.Single(_engine.Warnings);
            Assert.Contains("'pub_/a.woff2'", warning);
            Assert.Contains("include 'woff2' in the WebResourceExtraExtensions", warning);
        }

        [Fact]
        public void Opting_in_to_an_extension_without_a_type_is_one_error()
        {
            Assert.Null(Resolve(true, OptIn(Bundled("pub_/a.js"), "json"), OptIn(Bundled("pub_/b.js"), "json")));
            Assert.Contains("does not support 'json'", Assert.Single(_engine.Errors));
        }

        [Fact]
        public void A_name_Dataverse_may_refuse_is_a_warning()
        {
            Assert.Single(Resolve(true, Bundled("pub_/my page.html")));
            Assert.Contains("pub_/my page.html", Assert.Single(_engine.Warnings));
        }

        [Fact]
        public void Two_projects_that_emit_the_same_bundled_name_are_an_error()
        {
            Assert.Null(Resolve(true, Bundled("pub_/react.js", "a"), Bundled("pub_/React.js", "b")));
            Assert.Contains("produced twice", Assert.Single(_engine.Errors));
        }

        [Fact]
        public void Metadata_has_the_type_a_stable_id_and_the_file_name_Dataverse_exports()
        {
            var first = Generate("first", "pub_/pages/home.html", "1");
            var second = Generate("second", "pub_/pages/home.html", "1");
            var other = Generate("other", "pub_/pages/other.html", "1");

            var id = Guid.Parse(first.Element("WebResourceId").Value);
            Assert.Equal("1", first.Element("WebResourceType").Value);
            Assert.Equal("pub_/pages/home.html", first.Element("Name").Value);
            Assert.Equal("/WebResources/pub_pageshomehtml" + id.ToString().ToUpperInvariant(), first.Element("FileName").Value);
            Assert.Equal(first.ToString(), second.ToString());
            Assert.NotEqual(first.Element("WebResourceId").Value, other.Element("WebResourceId").Value);
        }

        [Fact]
        public void The_exported_file_name_keeps_hyphens()
        {
            var xml = Generate("hyphen", "pub_/rolldown-runtime.js", "3");

            Assert.StartsWith("/WebResources/pub_rolldown-runtimejs", xml.Element("FileName").Value);
        }

        [Fact]
        public void Metadata_of_a_name_without_folders_keeps_its_file_name_format()
        {
            var xml = Generate("flat", "pub_main.js", "3");

            var id = Guid.Parse(xml.Element("WebResourceId").Value);
            Assert.Equal("/WebResources/pub_main.js" + id.ToString().ToUpperInvariant(), xml.Element("FileName").Value);
        }

        [Fact]
        public void Existing_metadata_is_never_changed()
        {
            var path = Path.Combine(_root, "existing.data.xml");
            File.WriteAllText(path, "<mine />");

            Assert.True(NewDataXmlTask(path, "pub_main.js", "3").Execute());

            Assert.Equal("<mine />", File.ReadAllText(path));
        }

        private static ITaskItem Bundled(string name, string project = "app")
        {
            var item = new TaskItem(project + "/dist/" + name);
            item.SetMetadata("WebResourceName", name);
            return item;
        }

        private static ITaskItem OptIn(ITaskItem item, string extensions)
        {
            item.SetMetadata("WebResourceExtraExtensions", extensions);
            return item;
        }

        /// <summary>The resolved items, or null when the task failed.</summary>
        private ITaskItem[] Resolve(bool applyPrefix, params ITaskItem[] files)
        {
            var task = new ResolveWebResourceName { BuildEngine = _engine, Files = files, PublisherPrefix = "pub", ApplyPrefix = applyPrefix };
            return task.Execute() ? task.ResolvedFiles.ToArray() : null;
        }

        private XElement Generate(string folder, string name, string type)
        {
            var path = Path.Combine(_root, folder, name + ".data.xml");
            Assert.True(NewDataXmlTask(path, name, type).Execute(), string.Join(Environment.NewLine, _engine.Errors));
            return XDocument.Load(path).Root;
        }

        private EnsureWebResourceDataXml NewDataXmlTask(string path, string name, string type) => new EnsureWebResourceDataXml
        {
            BuildEngine = _engine,
            DataXmlFile = path,
            WebResourceName = name,
            DisplayName = name,
            WebResourceType = type,
        };
    }
}
