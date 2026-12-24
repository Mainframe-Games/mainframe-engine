using System.Text.Json.Serialization;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>What a save holds. The same as in 1.x, so that players keep theirs.</summary>
public sealed record SaveData(int BestCoins = 0);

/// <summary>Source-generated JSON for <see cref="SaveData"/>: no reflection, so saves work trimmed and under AOT.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SaveData))]
internal sealed partial class SaveDataJson : JsonSerializerContext;

/// <summary>The world resource that keeps the best run: loaded at start, written on the save worker when a run collects every coin.</summary>
public sealed class SaveGame
{
    public const string Slot = "best";

    private static readonly SaveSchema<SaveData> Schema = new(SaveDataJson.Default.SaveData, version: 1);

    private readonly SaveServer _saves;

    public SaveGame(SceneTree tree)
    {
        _saves = tree.Servers.GetRequired<SaveServer>();
        var load = _saves.Load(Slot, Schema);
        if (load.IsOk && load.Data is { } data)
            Data = data;
    }

    public SaveData Data { get; private set; } = new();

    /// <summary>Saves that still wait when the game ends are written first.</summary>
    public Task<SaveResult> Save(int coins)
    {
        Data = new SaveData(Math.Max(Data.BestCoins, coins));
        return _saves.SaveAsync(Slot, Data, Schema, new SaveInfo($"Best: {Data.BestCoins} coins"));
    }
}
