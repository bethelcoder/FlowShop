using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Flowshop.Modules.Themes;

/// <summary>One theme's description and settings schema, from themes/{name}/config/theme.json.</summary>
public sealed record ThemeManifest(
    string Id,
    string Name,
    string Description,
    string BestFor,
    ThemePreview Preview,
    IReadOnlyList<ThemeSetting> Settings);

public sealed record ThemePreview(string Background, string Accent, string Ink);

/// <summary>A setting a merchant can change without touching code. Types: color, text, image, checkbox, select.</summary>
public sealed record ThemeSetting(
    string Id,
    string Type,
    string Label,
    string Default,
    int? MaxLength = null,
    string? Pattern = null,
    string? Placeholder = null,
    string? Help = null,
    IReadOnlyList<ThemeSettingOption>? Options = null);

public sealed record ThemeSettingOption(string Value, string Label);

public sealed record ThemeSettingsResult(IReadOnlyDictionary<string, string> Values, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>Lists the built-in themes and validates merchants' setting values against each theme's schema.</summary>
public sealed partial class ThemeCatalog(IOptions<ThemeOptions> options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, (DateTime Modified, ThemeManifest Manifest)> _cache = new();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex SafeName();

    public IReadOnlyList<ThemeManifest> List()
    {
        if (!Directory.Exists(options.Value.ThemesRoot)) return [];
        return Directory.EnumerateDirectories(options.Value.ThemesRoot)
            .Select(Path.GetFileName)
            .Select(name => Find(name!))
            .OfType<ThemeManifest>()
            .OrderBy(t => t.Id == "starter" ? 0 : 1).ThenBy(t => t.Name)
            .ToList();
    }

    public ThemeManifest? Find(string themeId)
    {
        if (!SafeName().IsMatch(themeId)) return null;
        var path = Path.Combine(options.Value.ThemesRoot, themeId, "config", "theme.json");
        if (!File.Exists(path)) return null;

        var modified = File.GetLastWriteTimeUtc(path);
        if (_cache.TryGetValue(path, out var cached) && cached.Modified == modified) return cached.Manifest;

        var manifest = JsonSerializer.Deserialize<ThemeManifest>(File.ReadAllText(path), Json)
            ?? throw new ThemeRenderException($"Empty theme manifest for '{themeId}'.");
        manifest = manifest with { Id = themeId };
        _cache[path] = (modified, manifest);
        return manifest;
    }

    /// <summary>
    /// Checks submitted values against the theme's schema. Unknown keys are dropped; missing keys get the default.
    /// <paramref name="isAllowedImageUrl"/> decides which image URLs are acceptable (normally: our own storage only).
    /// </summary>
    public ThemeSettingsResult Validate(ThemeManifest theme, IReadOnlyDictionary<string, string?>? input, Func<string, bool> isAllowedImageUrl)
    {
        var values = new Dictionary<string, string>();
        var errors = new List<string>();

        foreach (var setting in theme.Settings)
        {
            var raw = input is not null && input.TryGetValue(setting.Id, out var v) ? v?.Trim() : null;
            var value = raw ?? setting.Default;

            switch (setting.Type)
            {
                case "color":
                    if (!HexColor().IsMatch(value)) { errors.Add($"{setting.Label}: use a colour like #0b6e4f."); continue; }
                    value = value.ToLowerInvariant();
                    break;
                case "checkbox":
                    if (value is not ("true" or "false")) { errors.Add($"{setting.Label}: must be on or off."); continue; }
                    break;
                case "select":
                    if (setting.Options is null || setting.Options.All(o => o.Value != value)) { errors.Add($"{setting.Label}: pick one of the options."); continue; }
                    break;
                case "image":
                    if (value.Length > 0 && !isAllowedImageUrl(value)) { errors.Add($"{setting.Label}: upload the image instead of linking to it."); continue; }
                    break;
                case "text":
                    if (value.Length > (setting.MaxLength ?? 200)) { errors.Add($"{setting.Label}: keep it under {setting.MaxLength ?? 200} characters."); continue; }
                    if (value.Length > 0 && setting.Pattern is not null && !Regex.IsMatch(value, setting.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(50)))
                    { errors.Add($"{setting.Label}: {setting.Help ?? "that doesn't look right."}"); continue; }
                    break;
                default:
                    errors.Add($"Theme setting {setting.Id} has an unknown type '{setting.Type}'.");
                    continue;
            }

            values[setting.Id] = value;
        }

        return new ThemeSettingsResult(values, errors);
    }

    /// <summary>Stored values (strings) → typed Liquid values, with defaults for anything missing (e.g. after a theme switch).</summary>
    public IReadOnlyDictionary<string, object> ToLiquid(string themeId, IReadOnlyDictionary<string, string> stored)
    {
        var result = new Dictionary<string, object>();
        var theme = Find(themeId);
        if (theme is null) return result;

        foreach (var setting in theme.Settings)
        {
            var value = stored.TryGetValue(setting.Id, out var v) ? v : setting.Default;
            result[setting.Id] = setting.Type == "checkbox" ? value == "true" : value;
        }
        return result;
    }
}
