using System.Text.Json.Serialization;
using MainframeEngine;

namespace MyGame;

/// <summary>What a save holds: the game's own record. Add members freely; renaming or removing one needs a new schema
/// version in <see cref="SaveGame"/> and a JsonMigration that rewrites older saves.</summary>
public sealed record SaveData(int Level = 1, int Coins = 0);

/// <summary>Source-generated JSON for <see cref="SaveData"/>: no reflection, so saves work trimmed and under AOT.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SaveData))]
internal sealed partial class SaveDataJson : JsonSerializerContext;

/// <summary>
/// The world resource that keeps the game's <see cref="Data"/> (systems take <c>Res&lt;SaveGame&gt;</c>): loaded at start,
/// <see cref="Save"/>/<see cref="Load"/> over the engine's SaveServer (<c>{user data}/saves/*.mfsave</c>) and an autosave
/// when the player closes the window.
/// </summary>
public sealed class SaveGame
{
    public const string Autosave = "autosave";

    private static readonly SaveSchema<SaveData> Schema = new(SaveDataJson.Default.SaveData, version: 1);

    private readonly SaveServer _saves;

    public SaveGame(SceneTree tree)
    {
        _saves = tree.Servers.GetRequired<SaveServer>();
        Load();
        tree.CloseRequested += SaveNow;
    }

    public SaveData Data { get; set; } = new();

    /// <summary>Saves <see cref="Data"/> on the save worker (no hitch); the task completes on the main thread. Saves still
    /// waiting when the game ends are written first.</summary>
    public Task<SaveResult> Save(string slot = Autosave) => _saves.SaveAsync(slot, Data, Schema, Info);

    /// <summary>Saves before it returns: for when the game is about to end.</summary>
    public void SaveNow() => _saves.Save(Autosave, Data, Schema, Info);

    /// <summary>Loads <paramref name="slot"/> into <see cref="Data"/>; false (Data unchanged) when there is no usable save.</summary>
    public bool Load(string slot = Autosave)
    {
        var load = _saves.Load(slot, Schema);
        if (load.IsOk && load.Data is { } data)
            Data = data;
        else if (load.Status != LoadStatus.NotFound)
            Log.Warning($"[SaveGame] Could not load '{slot}': {load.Status} {load.Error}");
        return load.IsOk;
    }

    private SaveInfo Info => new($"Level {Data.Level}");
}
