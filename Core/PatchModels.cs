using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace BongoCatPatcher;

public sealed record PatchOptions(
    bool AutoOpenChests = true,
    bool AutoGrantPromos = true,
    bool AutoExchangeDuplicates = true,
    bool AutoClaimPawPass = true,
    bool MarketIntegration = true)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static PatchOptions LoadSaved()
    {
        try
        {
            string path = GameLocator.GetPatcherSettingsJsonPath();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<PatchOptions>(json);
                if (loaded != null)
                    return loaded;
            }
        }
        catch
        {
            // Ignore malformed settings file and return defaults
        }

        return new PatchOptions();
    }

    public void Save()
    {
        try
        {
            string path = GameLocator.GetPatcherSettingsJsonPath();
            string tmpPath = path + ".tmp";
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            // Non-critical persistence failure
        }
    }
}

public sealed record PatchStatus(
    bool IsPatched,
    bool AutoOpenChests,
    bool AutoGrantPromos,
    bool AutoExchangeDuplicates,
    bool AutoClaimPawPass,
    bool MarketIntegration = false)
{
    public static PatchStatus Unpatched { get; } = new(false, false, false, false, false, false);

    public int EnabledAutomationsCount =>
        (AutoOpenChests ? 1 : 0) +
        (AutoGrantPromos ? 1 : 0) +
        (AutoExchangeDuplicates ? 1 : 0) +
        (AutoClaimPawPass ? 1 : 0) +
        (MarketIntegration ? 1 : 0);
}
