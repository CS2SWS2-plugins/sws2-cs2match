using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using McMaster.NETCore.Plugins;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Plugins;

const string id = "sws2-cs2match";
var temp = Directory.CreateTempSubdirectory("match-check-");
try
{
    ZipFile.ExtractToDirectory(args.Single(), temp.FullName);
    string plugin = Path.Combine(temp.FullName, id);
    string panorama = Path.Combine(plugin, "workshop", "panorama");
    var layout = System.Xml.Linq.XDocument.Load(Path.Combine(panorama, "layout/custom_game/sws2cs2match/queue128.xml"));
    var labels = layout.Descendants("Label").Where(x => x.Attribute("id") != null)
        .ToDictionary(x => (string)x.Attribute("id")!, x => (string?)x.Attribute("text"));
    if (layout.Descendants("Button").Single(x => (string?)x.Attribute("id") == "sw_close")
        .Element("Label")?.Attribute("id")?.Value != "sw_close_text" || labels["sw_close_text"] != "{s:sw_close_text}")
        throw new InvalidDataException("Missing result close button.");
    for (int slot = 0; slot < 5; slot++)
        for (int mask = 0; mask < 32; mask++)
            for (int row = 0; row < 8; row++)
            {
                string key = $"sw_item{slot}_p{mask}_{row}";
                if (labels[key] != "{s:" + key + "}") throw new InvalidDataException(key);
            }
    if (!File.Exists(Path.Combine(panorama, "styles/custom_game/sws2cs2match/queue128.css")))
        throw new InvalidDataException("Missing avatar stylesheet.");
    var controls = System.Xml.Linq.XDocument.Load(Path.Combine(panorama, "layout/custom_game/sws2cs2match/control.xml"));
    var buttons = controls.Descendants("Button").Select(x => (string)x.Attribute("id")!).ToHashSet();
    if (!buttons.SetEquals(["mc_item0", "mc_item1", "mc_item2", "mc_item3", "mc_item4", "mc_prev", "mc_next", "mc_queue_prev", "mc_queue_next"]))
        throw new InvalidDataException("Control HUD button mismatch.");
    var fields = controls.Descendants("Label").Where(x => x.Attribute("id") != null)
        .ToDictionary(x => (string)x.Attribute("id")!, x => (string?)x.Attribute("text"));
    if (fields.Count != 15 || fields.Any(pair => pair.Value != "{s:" + pair.Key + "}"))
        throw new InvalidDataException("Control HUD dialog variable mismatch.");
    var style = File.ReadAllText(Path.Combine(panorama, "styles/custom_game/sws2cs2match/control.css"));
    if (!style.Contains("horizontal-align: right;")) throw new InvalidDataException("Expected right HUD.");
    string exports = Path.Combine(plugin, "resources", "exports");
    if (Directory.Exists(exports) && Directory.EnumerateFiles(exports, "*.dll").Any())
        throw new InvalidDataException("Match must not re-export shared provider DLLs.");

    foreach (string file in Directory.EnumerateFiles(plugin, "*.dll", SearchOption.AllDirectories))
    {
        var name = AssemblyName.GetAssemblyName(file);
        Console.WriteLine(name.FullName);
        if (!string.IsNullOrEmpty(name.CultureName))
            throw new InvalidDataException($"Unexpected culture in {file}");
    }

    // Model the provider assemblies already loaded by SwiftlyS2 from admin and menus.
    var shared = new List<Type> { typeof(BasePlugin) };
    string providers = temp.CreateSubdirectory("providers").FullName;
    foreach (string file in new[] { "Sws2Cs2Admin.Contracts.dll", "Sws2Cs2Menus.Contracts.dll" })
    {
        string provider = Path.Combine(providers, file);
        File.Copy(Path.Combine(plugin, file), provider);
        shared.AddRange(Assembly.LoadFrom(provider).GetTypes());
    }
    for (int attempt = 0; attempt < 2; attempt++)
    {
        using var loader = PluginLoader.CreateFromAssemblyFile(Path.Combine(plugin, id + ".dll"), shared.ToArray(), config =>
        {
            config.IsUnloadable = true;
            config.LoadInMemory = true;
            config.DefaultContext = AssemblyLoadContext.Default;
            config.PreferSharedTypes = true;
        });
        var type = loader.LoadDefaultAssembly().GetTypes().Single(t => t.IsSubclassOf(typeof(BasePlugin)));
        if (type.GetCustomAttribute<PluginMetadata>()?.Id != id)
            throw new InvalidDataException("Incorrect plugin identity.");
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(f => f.Name is "_admins" or "_menus"))
            if (!shared.Contains(field.FieldType)) throw new InvalidDataException($"Private contract for {field.Name}");
    }
    Console.WriteLine("Plugin discovery and reload passed.");
}
finally
{
    temp.Delete(true);
}
