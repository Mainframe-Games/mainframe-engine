using System.Text.Json.Serialization;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>What a save holds.</summary>
public sealed record SaveData(int BestCoins = 0);

/// <summary>Source-generated JSON for <see cref="SaveData"/>: no reflection, so saves work trimmed and under AOT.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SaveData))]
internal sealed partial class SaveDataJson : JsonSerializerContext;

/// <summary>The autoload that keeps the best run: loaded at start, written on the save worker when a run collects every coin.</summary>
public sealed class SaveGame : Node
{
    public const string Slot = "best";

    private static readonly SaveSchema<SaveData> Schema = new(SaveDataJson.Default.SaveData, version: 1);

    public SaveData Data { get; private set; } = new();

    private SaveServer Saves => Tree!.Servers.GetRequired<SaveServer>();

    public Task<SaveResult> Save(int coins)
    {
        Data = new SaveData(Math.Max(Data.BestCoins, coins));
        return Saves.SaveAsync(Slot, Data, Schema, new SaveInfo($"Best: {Data.BestCoins} coins"));
    }

    protected override void OnReady()
    {
        var load = Saves.Load(Slot, Schema);
        if (load.IsOk && load.Data is { } data)
            Data = data;
    }

    protected override void OnExitTree() => Saves.Flush(TimeSpan.FromSeconds(2)); // queued saves reach the disk before the game exits
}
