using System.Reflection;

namespace Flowshop.BuildingBlocks.Messaging;

/// <summary>
/// Something that happened (an event) or should happen (a command) that is handled after the
/// current transaction commits, possibly by another module, possibly on another app instance.
/// Mark every message with <see cref="MessageTypeAttribute"/>: the name is what gets stored,
/// so classes can be renamed or moved without breaking messages already in the outbox.
/// </summary>
public interface IMessage;

[AttributeUsage(AttributeTargets.Class)]
public sealed class MessageTypeAttribute(string name) : Attribute
{
    /// <summary>Stable, versioned name, e.g. "tenancy.store-went-live.v1".</summary>
    public string Name { get; } = name;

    public static string NameOf(Type type) =>
        type.GetCustomAttribute<MessageTypeAttribute>()?.Name
        ?? throw new InvalidOperationException($"{type.Name} needs a [MessageType(\"...\")] attribute.");
}

/// <summary>
/// Handles one message type. Delivery is at-least-once (a crash after handling but before the
/// outbox row is marked done means it runs again), so handlers must be safe to repeat.
/// </summary>
public interface IMessageHandler<in TMessage> where TMessage : IMessage
{
    Task HandleAsync(TMessage message, CancellationToken ct);
}

/// <summary>Maps stored message names back to .NET types. Filled by AddMessageType / AddMessageHandler.</summary>
public sealed class MessageTypeRegistry
{
    private readonly Dictionary<string, Type> _types = new(StringComparer.Ordinal);

    public void Add(Type type) => _types[MessageTypeAttribute.NameOf(type)] = type;

    public Type? Find(string name) => _types.GetValueOrDefault(name);
}
