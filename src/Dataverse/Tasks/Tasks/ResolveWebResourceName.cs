using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

/// <summary>
/// Works out the Dataverse name, display name and type of every web resource file.
/// A file without WebResourceName metadata is named after its file name, with the publisher prefix added when missing.
/// A file with it (ScriptLibrary's WebResourceOutputDir) already has its full name: the files of a bundle link to each
/// other by relative path, so the name is only validated, never changed.
/// </summary>
public class ResolveWebResourceName : Task
{
    private const string StyleSheetType = "2";
    private const string ScriptType = "3";

    // https://learn.microsoft.com/power-apps/developer/model-driven-apps/web-resources#web-resource-types
    // Without .xap (Silverlight) and .resx, which also needs a language code.
    private static readonly Dictionary<string, string> TypesByExtension =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".htm"] = "1",
            [".html"] = "1",
            [".css"] = StyleSheetType,
            [".js"] = ScriptType,
            [".xml"] = "4",
            [".png"] = "5",
            [".jpg"] = "6",
            [".jpeg"] = "6",
            [".gif"] = "7",
            [".xsl"] = "9",
            [".xslt"] = "9",
            [".ico"] = "10",
            [".svg"] = "11",
        };

    // Dataverse has no type for these, so a project has to opt in to each one with WebResourceExtraExtensions. They are
    // stored, and served, as the type given here.
    private static readonly Dictionary<string, string> ExtraTypesByExtension =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".woff"] = StyleSheetType,
            [".woff2"] = StyleSheetType,
            [".ttf"] = StyleSheetType,
            [".otf"] = StyleSheetType,
            [".eot"] = StyleSheetType,
            [".map"] = ScriptType,
            [".wasm"] = ScriptType,
        };

    private static readonly Regex ValidName = new Regex(@"^[A-Za-z0-9_./-]+$", RegexOptions.Compiled);

    private readonly HashSet<string> _reportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    [Required]
    public ITaskItem[] Files { get; set; } = Array.Empty<ITaskItem>();

    [Required]
    public string PublisherPrefix { get; set; } = "";

    public bool ApplyPrefix { get; set; } = true;

    [Output]
    public ITaskItem[] ResolvedFiles { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute()
    {
        try
        {
            string prefix = PublisherPrefix.Trim().ToLowerInvariant();
            var results = new List<ITaskItem>();
            var named = new List<ITaskItem>();

            foreach (var file in Files)
            {
                string fullName = file.GetMetadata("WebResourceName");
                bool isNamed = !string.IsNullOrEmpty(fullName);
                var item = isNamed
                    ? ResolveNamedFile(file.ItemSpec, fullName.Replace('\\', '/'), prefix, ParseExtraExtensions(file.GetMetadata("WebResourceExtraExtensions")))
                    : ResolveByFileName(file.ItemSpec, prefix);

                if (item == null)
                    continue;

                results.Add(item);
                if (isNamed)
                    named.Add(item);

                Log.LogMessage(MessageImportance.Normal,
                    $"ResolveWebResourceName: {file.ItemSpec} -> {item.GetMetadata("ResolvedName")} (DisplayName: {item.GetMetadata("DisplayName")})");
            }

            CheckCollisions(named, results);

            ResolvedFiles = results.ToArray();
            return !Log.HasLoggedErrors;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, true);
            return false;
        }
    }

    private ITaskItem ResolveByFileName(string filePath, string prefix)
    {
        string fileName = Path.GetFileName(filePath);

        if (!ApplyPrefix)
            return NewItem(filePath, fileName, fileName, ScriptType);

        return HasPrefix(fileName, prefix)
            ? NewItem(filePath, fileName, fileName.Substring(prefix.Length + 1), ScriptType)
            : NewItem(filePath, prefix + "_" + fileName, fileName, ScriptType);
    }

    private ITaskItem ResolveNamedFile(string filePath, string name, string prefix, HashSet<string> extraExtensions)
    {
        string extension = Path.GetExtension(name);
        if (!TypesByExtension.TryGetValue(extension, out var type)
            && !(ExtraTypesByExtension.TryGetValue(extension, out type) && extraExtensions.Contains(extension)))
        {
            // Bundlers write source maps by default and the page works without them.
            if (string.Equals(extension, ".map", StringComparison.OrdinalIgnoreCase))
                return null;

            string hint = ExtraTypesByExtension.ContainsKey(extension)
                ? $" To add it anyway, include '{extension.TrimStart('.')}' in the WebResourceExtraExtensions property of the ScriptLibrary project."
                : "";
            Log.LogWarning($"'{name}' is not added to the solution, because Dataverse has no web resource type for '{extension}' files. Anything that links to it will not find it.{hint} File: {filePath}");
            return null;
        }

        if (ApplyPrefix && !HasPrefix(name, prefix))
        {
            Log.LogError($"Web resource '{name}' does not start with '{prefix}_', the PublisherPrefix of the solution. Use the same prefix in the bundler configuration, or set ApplyPublisherPrefixToWebResource to false in the solution project to allow other prefixes. File: {filePath}");
            return null;
        }

        if (!ValidName.IsMatch(name))
        {
            Log.LogWarning($"Dataverse may refuse to import web resource '{name}': use only letters, numbers, underscores, hyphens, periods and slashes. File: {filePath}");
        }

        string displayName = ApplyPrefix ? name.Substring(prefix.Length + 1).TrimStart('/') : name;
        return NewItem(filePath, name, displayName, type);
    }

    private HashSet<string> ParseExtraExtensions(string value)
    {
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var part in value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = part.Trim().TrimStart('.');
            if (name.Length == 0)
                continue;

            string extension = "." + name;
            if (!TypesByExtension.ContainsKey(extension) && !ExtraTypesByExtension.ContainsKey(extension) && _reportedExtensions.Add(extension))
                Log.LogError($"WebResourceExtraExtensions does not support '{name}'. Supported: {string.Join(", ", ExtraTypesByExtension.Keys).Replace(".", "")}.");

            extensions.Add(extension);
        }

        return extensions;
    }

    // Two projects that bundle the same library can both emit e.g. pub_/react.js with different content.
    private void CheckCollisions(List<ITaskItem> named, List<ITaskItem> all)
    {
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in named)
        {
            string name = item.GetMetadata("ResolvedName");
            foreach (var other in all)
            {
                if (!string.Equals(name, other.GetMetadata("ResolvedName"), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.ItemSpec, other.ItemSpec, StringComparison.Ordinal)
                    || !reported.Add(name))
                    continue;

                Log.LogError($"Web resource '{name}' is produced twice: by '{item.ItemSpec}' and by '{other.ItemSpec}'. Build them in one project, or give one of them another name.");
            }
        }
    }

    private static bool HasPrefix(string name, string prefix)
        => name.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase);

    private static ITaskItem NewItem(string filePath, string resolvedName, string displayName, string type)
    {
        var item = new TaskItem(filePath);
        item.SetMetadata("ResolvedName", resolvedName);
        item.SetMetadata("DisplayName", displayName);
        item.SetMetadata("WebResourceType", type);
        return item;
    }
}
