using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace PathfinderSaveParser.Services;

/// <summary>Spell names as the game displays them, in one of its languages.</summary>
public sealed class SpellNames
{
    private const string DefaultLanguage = "enGB";

    private readonly JObject _names;

    public string Language { get; }

    /// <param name="language">A game locale such as frFR. Uses the game's current one when null.</param>
    public SpellNames(string? language = null)
    {
        var all = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spell_names.json")));
        language ??= OperatingSystem.IsWindows() ? GameLanguage() : null;
        Language = language != null && all.ContainsKey(language) ? language : DefaultLanguage;
        _names = (JObject)all[Language]!;
    }

    public string? Find(string blueprintId) => _names.Value<string>(blueprintId);

    // Saves do not record the language. The game keeps it in its Unity preferences, as null-terminated bytes.
    [SupportedOSPlatform("windows")]
    private static string? GameLanguage() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Owlcat Games\Pathfinder Kingmaker", "LocalePref_h3990592140", null)
            is byte[] value ? Encoding.UTF8.GetString(value).TrimEnd('\0') : null;
}
