using System.Globalization;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;

namespace MainframeEngine.EditorLink;

/// <summary>
/// The game side of the editor link's adaptive music (protocol 8, <see cref="GameSession"/>): applies the music commands
/// to the <see cref="MusicPlayer"/>s of the tree's world and, while the editor watches, reports the playing instances
/// (<see cref="EditorLinkMessageType.Music"/>) at most every <see cref="ReportInterval"/> and only when something it shows
/// changed. <see cref="EditorCommandKind.ReloadMusic"/> reads a new bake on a worker, then switches every player of that
/// music at its next pass (its next bar 1): the section starts again at its downbeat in the new bake, with the parameters'
/// values kept.
/// </summary>
/// <remarks>Game thread only. Nothing runs while nobody watches and no reload is pending; a report allocates its snapshot.</remarks>
internal sealed class MusicLink(SceneTree tree)
{
    /// <summary>Reports go out at most this often (10 Hz).</summary>
    public const float ReportInterval = 0.1f;

    private readonly List<Reload> _reloads = [];
    private double _sinceReport = ReportInterval;
    private int _reportedHash;
    private bool _mustReport;

    /// <summary>The editor asked for music reports (<see cref="EditorCommandKind.WatchMusic"/>).</summary>
    public bool Watching { get; private set; }

    /// <summary>Reloads waiting for their bake to load or for a player's next pass (tests).</summary>
    internal int PendingReloads => _reloads.Count;

    /// <summary>Applies a music command; false when <paramref name="command"/> is not one.</summary>
    public bool Apply(in EditorLinkCommand command)
    {
        switch (command.Kind)
        {
            case EditorCommandKind.WatchMusic:
                Watching = true;
                _mustReport = true;
                return true;
            case EditorCommandKind.UnwatchMusic:
                Watching = false;
                return true;
            case EditorCommandKind.SetMusicParameter:
                if (Split(command.Argument, 3) is [var entity, var name, var value] && Find(entity) is { } player)
                {
                    if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        player.SetParameter(name, number);
                    else
                        player.SetParameter(name, value);
                }

                return true;
            case EditorCommandKind.TriggerMusicStinger:
                if (Split(command.Argument, 2) is [var stingerPlayer, var stinger] && Find(stingerPlayer) is { } stung)
                    stung.TriggerStinger(stinger);
                return true;
            case EditorCommandKind.GoToMusicSection:
                if (Split(command.Argument, 2) is [var sectionPlayer, var section] && Find(sectionPlayer) is { } moved)
                    moved.GoToSection(section);
                return true;
            case EditorCommandKind.ReloadMusic:
                StartReload(command.Argument);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Once per frame: finishes reloads and, while watched, reports at <see cref="ReportInterval"/>.</summary>
    public void Update(double delta, EditorLinkClient? link)
    {
        if (_reloads.Count > 0)
            UpdateReloads();
        if (!Watching || link is null)
            return;
        _sinceReport += delta;
        if (_sinceReport < ReportInterval && !_mustReport)
            return;
        _sinceReport = 0f;
        var server = tree.Servers.Get<AudioServer>();
        var hash = Hash(server);
        if (!_mustReport && hash == _reportedHash)
            return;
        _mustReport = false;
        _reportedHash = hash;
        link.ReportMusic(Snapshot(tree.World, server));
    }

    /// <summary>What the editor is shown of the music of every entity (at most <see cref="EditorLinkProtocol.MaxMusicInstances"/>).</summary>
    internal static EditorLinkMusicInstance[] Snapshot(World world, AudioServer? server)
    {
        if (server is null)
            return [];
        var list = new List<EditorLinkMusicInstance>(server.MusicInstances.Count);
        foreach (var instance in server.MusicInstances)
        {
            if (!world.IsAlive(instance.Player) || instance.Director is not { } director || list.Count == EditorLinkProtocol.MaxMusicInstances)
                continue;
            var plan = director.Plan;
            var position = instance.GetPosition();
            var parameters = new (string, float)[Math.Min(director.Parameters.Count, EditorLinkProtocol.MaxMusicParameters)];
            for (var i = 0; i < parameters.Length; i++)
                parameters[i] = (director.Parameters.NameOf(i), director.Parameters.GetValue(i));
            var layers = new (string, float)[plan.Layers.Length];
            for (var l = 0; l < layers.Length; l++)
                layers[l] = (plan.Layers[l].Id, director.LayerGainDb(l));
            var music = instance.Music!;
            list.Add(new EditorLinkMusicInstance
            {
                Player = instance.Player,
                Name = WorldInspector.NameOf(world, instance.Player),
                Music = music.Uid ?? music.Manifest.Uid,
                Song = music.Manifest.Song ?? "",
                Section = position.Section ?? "",
                Bar = position.Bar,
                Beat = position.Beat,
                Seconds = (float)position.Seconds,
                Pending = instance.PendingTransition ?? "",
                PendingSeconds = instance.PendingSeconds,
                Parameters = parameters,
                Layers = layers,
            });
        }

        return [.. list];
    }

    // What a report shows, hashed without allocating: when it is unchanged, nothing is sent.
    private static int Hash(AudioServer? server)
    {
        var hash = new HashCode();
        if (server is null)
            return 0;
        foreach (var instance in server.MusicInstances)
        {
            if (instance.Player == default || instance.Director is not { } director)
                continue;
            var position = instance.GetPosition();
            hash.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(instance));
            hash.Add(position.Section);
            hash.Add(position.Bar);
            hash.Add(position.Beat);
            hash.Add(director.PendingSection);
            hash.Add((int)(instance.PendingSeconds * 10));
            for (var i = 0; i < director.Parameters.Count; i++)
                hash.Add((int)MathF.Round(director.Parameters.GetValue(i) * 1000));
            for (var l = 0; l < director.Plan.Layers.Length; l++)
                hash.Add((int)MathF.Round(director.LayerGainDb(l) * 10));
        }

        return hash.ToHashCode();
    }

    private AdaptiveMusicInstance? Find(string entity)
    {
        if (ulong.TryParse(entity, NumberStyles.None, CultureInfo.InvariantCulture, out var bits) &&
            tree.World.MusicPlayers.Of(Entity.FromBits(bits)) is { } music)
            return music;
        Log.Warning($"[EditorLink] No MusicPlayer at the entity '{entity}'; the music command is ignored.");
        return null;
    }

    private static string[]? Split(string argument, int parts)
    {
        var fields = (argument ?? "").Split(EditorLinkProtocol.MusicArgumentSeparator);
        return fields.Length == parts ? fields : null;
    }

    // ── Reload after a bake ───────────────────────────────────────────────────────────────────────────────────

    private void StartReload(string argument)
    {
        var fields = (argument ?? "").Split(EditorLinkProtocol.MusicArgumentSeparator);
        var uid = fields[0];
        var projectFolder = fields.Length > 1 ? fields[1] : "";
        var players = new List<AdaptiveMusicInstance>();
        foreach (var chunk in tree.World.Query<MusicPlayer>())
        {
            foreach (var entity in chunk.Entities)
            {
                if (tree.World.MusicPlayers.Of(entity) is { } player && Plays(player, uid))
                    players.Add(player);
            }
        }

        if (players.Count == 0)
            return; // nothing plays that music here
        var relative = AssetDatabase.Current.GetPath(uid) ?? players[0].Music!.ResourcePath;
        if (string.IsNullOrEmpty(relative))
        {
            Log.Warning($"[EditorLink] Reload music: '{uid}' has no file in this game; restart it to hear the new bake.");
            return;
        }

        var full = projectFolder.Length > 0 ? Path.GetFullPath(relative, projectFolder) : AssetDatabase.Current.ToAbsolutePath(relative);
        _reloads.RemoveAll(r => r.Uid == uid); // a newer bake replaces one still loading
        var reload = new Reload(uid, players, Task.Run(() =>
        {
            var music = projectFolder.Length > 0 ? AdaptiveMusic.LoadFromProject(full, projectFolder) : AdaptiveMusic.Load(full);
            music.Preload();
            return music;
        }));
        _reloads.Add(reload);
    }

    private static bool Plays(AdaptiveMusicInstance player, string uid) =>
        player.Player != default && player.Music is { } music && (music.Uid ?? music.Manifest.Uid) == uid;

    private void UpdateReloads()
    {
        for (var r = _reloads.Count - 1; r >= 0; r--)
        {
            var reload = _reloads[r];
            if (!reload.Load.IsCompleted)
                continue;
            if (!reload.Load.IsCompletedSuccessfully)
            {
                Log.Warning($"[EditorLink] Reload music '{reload.Uid}' failed: {reload.Load.Exception?.GetBaseException().Message}");
                _reloads.RemoveAt(r);
                continue;
            }

            var music = reload.Load.Result;
            for (var p = reload.Players.Count - 1; p >= 0; p--)
            {
                var player = reload.Players[p];
                if (!Plays(player, reload.Uid))
                {
                    reload.Drop(p); // its entity is gone, or plays something else now
                    continue;
                }

                if (player.Playing && !reload.AtBoundary(p))
                    continue; // waits for its next pass
                tree.World.MusicPlayers.Swap(player.Player, music);
                reload.Drop(p);
            }

            if (reload.Players.Count == 0)
            {
                _reloads.RemoveAt(r);
                Log.Info($"[EditorLink] Reloaded adaptive music '{music.ResourceName}' from the new bake.");
            }
        }
    }

    // One bake loading for the players of its music; each player switches at its next bar 1 (a pass start).
    private sealed class Reload
    {
        private readonly List<bool> _boundary = [];
        private readonly List<Action<int>> _handlers = [];

        public Reload(string uid, List<AdaptiveMusicInstance> players, Task<AdaptiveMusic> load)
        {
            Uid = uid;
            Players = players;
            Load = load;
            foreach (var player in players)
            {
                _boundary.Add(false);
                Action<int> handler = bar =>
                {
                    if (bar == 1 && Load.IsCompleted && Players.IndexOf(player) is var at and >= 0)
                        _boundary[at] = true;
                };
                _handlers.Add(handler);
                player.Bar += handler;
            }
        }

        public string Uid { get; }

        public List<AdaptiveMusicInstance> Players { get; }

        public Task<AdaptiveMusic> Load { get; }

        public bool AtBoundary(int index) => _boundary[index];

        public void Drop(int index)
        {
            Players[index].Bar -= _handlers[index];
            Players.RemoveAt(index);
            _boundary.RemoveAt(index);
            _handlers.RemoveAt(index);
        }
    }
}
