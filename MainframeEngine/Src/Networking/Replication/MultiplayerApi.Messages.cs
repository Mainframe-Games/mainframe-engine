using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

/// <summary>An event: a game message has come (docs/networking/replication-of-entities.md#messages). Sent for the types of <see cref="MultiplayerApi.RegisterMessage{T}"/>.</summary>
/// <typeparam name="T">The message type.</typeparam>
/// <param name="Sender">Who sent it: on the server the client, or <see cref="MultiplayerApi.ServerPeerId"/> for its own player; on a client always the server.</param>
/// <param name="Message">The message.</param>
public readonly record struct Received<T>(PeerId Sender, T Message)
    where T : struct, INetworkTransferable;

/// <content>Game messages as events of the world.</content>
public sealed partial class MultiplayerApi
{
    private readonly List<MessageEvents> _messageEvents = [];

    /// <summary>
    /// Registers a game message that systems read as events: <c>EventReader&lt;Received&lt;T&gt;&gt;</c>. Both ends must register the same types in the same order, before
    /// starting. Unlike one of <see cref="Messages"/> it also reaches the peer that sends it where that is meant, so that a game runs the same for the player who
    /// hosts it and offline (<see cref="SendToServer{T}"/>, <see cref="SendToClients{T}"/>).
    /// </summary>
    /// <typeparam name="T">The message type.</typeparam>
    public void RegisterMessage<T>()
        where T : struct, INetworkTransferable
    {
        ThrowIfDisposed();
        Messages.Register<T>();
        _messageEvents.Add(new MessageEvents<T>(this));
    }

    /// <summary>
    /// Sends a game message to the server. The server's own go to itself, as they do offline, when their type is one of <see cref="RegisterMessage{T}"/>: its systems get
    /// them at the start of the next frame, from <see cref="ServerPeerId"/>.
    /// </summary>
    /// <remarks>A system that sends takes <c>ResMut&lt;MultiplayerApi&gt;</c>.</remarks>
    /// <typeparam name="T">The message type.</typeparam>
    /// <param name="message">The message.</param>
    /// <param name="channel">How it travels.</param>
    /// <returns>False when not connected, or when sending failed.</returns>
    public bool SendToServer<T>(in T message, NetChannel channel = NetChannel.Reliable)
        where T : struct, INetworkTransferable
    {
        if (Mode == MultiplayerMode.Client)
            return _bus is not null && (_welcomed || EventsOf<T>() is null) && _bus.Send(_serverPeer, in message, channel);
        return SendToSelf(in message);
    }

    /// <summary>Server: sends a game message to every client that has joined, and to its own systems when the type is one of <see cref="RegisterMessage{T}"/>, as offline.</summary>
    /// <remarks><inheritdoc cref="SendToServer{T}" path="/remarks"/></remarks>
    /// <typeparam name="T">The message type.</typeparam>
    /// <param name="message">The message.</param>
    /// <param name="channel">How it travels.</param>
    public void SendToClients<T>(in T message, NetChannel channel = NetChannel.Reliable)
        where T : struct, INetworkTransferable
    {
        ThrowOnClient();
        SendToSelf(in message);
        for (var i = _readyPeers.Count - 1; i >= 0; i--)
            SendTracked(_readyPeers[i], in message, channel);
    }

    /// <summary>Server: sends a game message to one client that has joined, or to its own systems for <see cref="ServerPeerId"/>.</summary>
    /// <remarks><inheritdoc cref="SendToServer{T}" path="/remarks"/></remarks>
    /// <typeparam name="T">The message type.</typeparam>
    /// <param name="peer">The client, such as the <see cref="Networked.Authority"/> of an entity.</param>
    /// <param name="message">The message.</param>
    /// <param name="channel">How it travels.</param>
    /// <returns>False when there is no such client.</returns>
    public bool SendToClient<T>(PeerId peer, in T message, NetChannel channel = NetChannel.Reliable)
        where T : struct, INetworkTransferable
    {
        ThrowOnClient();
        if (peer == ServerPeerId)
            return SendToSelf(in message);
        if (!_readyPeers.Contains(peer))
            return false;
        SendTracked(peer, in message, channel);
        return true;
    }

    private void ThrowOnClient()
    {
        ThrowIfDisposed();
        if (Mode == MultiplayerMode.Client)
            throw new InvalidOperationException("Only the server sends to clients.");
    }

    private MessageEvents<T>? EventsOf<T>()
        where T : struct, INetworkTransferable
    {
        foreach (var events in _messageEvents)
        {
            if (events is MessageEvents<T> found)
                return found;
        }

        return null;
    }

    private bool SendToSelf<T>(in T message)
        where T : struct, INetworkTransferable
    {
        if (EventsOf<T>() is not { } events)
            return false;
        events.Own.Add(message);
        return true;
    }

    // Whether what a peer says counts yet, or still.
    private bool Hears(PeerId sender)
    {
        if (Mode == MultiplayerMode.Client)
        {
            if (sender != _serverPeer || !_welcomed)
                return false;
            _lastServerMessage = _time;
            return true;
        }

        if (!_peersById.TryGetValue(sender, out var peer) || !peer.Ready || peer.Closing)
            return false;
        peer.LastReceived = _time;
        return true;
    }

    private abstract class MessageEvents
    {
        public abstract void Subscribe(MessageBus bus);

        public abstract void DeliverOwn();
    }

    private sealed class MessageEvents<T>(MultiplayerApi api) : MessageEvents
        where T : struct, INetworkTransferable
    {
        /// <summary>What this peer has sent to itself, for the next frame: a system may be sending while others read.</summary>
        public List<T> Own { get; } = [];

        public override void Subscribe(MessageBus bus) => bus.Subscribe<T>(OnMessage);

        public override void DeliverOwn()
        {
            foreach (ref readonly var message in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Own))
                api._tree.World.SendEvent(new Received<T>(ServerPeerId, message));
            Own.Clear();
        }

        private void OnMessage(in MessageContext context, in T message)
        {
            if (api.Hears(context.Sender))
                api._tree.World.SendEvent(new Received<T>(api.Mode == MultiplayerMode.Client ? ServerPeerId : context.Sender, message));
        }
    }
}
