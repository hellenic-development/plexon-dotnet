namespace Plexon;

/// <summary>
/// Holds the history of one chat. The server keeps none, so something on your side must: this is
/// the smallest thing that does. It is safe for concurrent use.
/// <para>
/// A turn that fails should leave no trace. Take a mark before adding the user's message and go
/// back to it when the call fails:
/// <code>
/// var mark = conversation.Count;
/// conversation.Add(Message.UserText(text));
/// try
/// {
///     var resp = await account.ChatAsync(new ChatRequest { Messages = conversation.GetMessages() });
///     conversation.Add(resp.ToMessage());
/// }
/// catch
/// {
///     conversation.Truncate(mark);
///     throw;
/// }
/// </code>
/// </para>
/// </summary>
public sealed class Conversation
{
    // object, not System.Threading.Lock: the library also targets net8.0.
    private readonly object _mu = new();
    private readonly List<Message> _messages = [];

    /// <summary>How many messages the history holds.</summary>
    public int Count
    {
        get
        {
            lock (_mu)
            {
                return _messages.Count;
            }
        }
    }

    /// <summary>Appends messages.</summary>
    /// <exception cref="ArgumentNullException">The list or one of its messages is null.</exception>
    public void Add(params Message[] messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        foreach (var m in messages)
        {
            ArgumentNullException.ThrowIfNull(m, nameof(messages));
        }
        lock (_mu)
        {
            _messages.AddRange(messages);
        }
    }

    /// <summary>A copy of the history, ready for <see cref="ChatRequest.Messages"/>. It cannot be edited.</summary>
    public IReadOnlyList<Message> GetMessages()
    {
        lock (_mu)
        {
            return [.. _messages];
        }
    }

    /// <summary>Drops every message after the first <paramref name="n"/>. A negative count empties the history.</summary>
    public void Truncate(int n)
    {
        lock (_mu)
        {
            n = Math.Max(n, 0);
            if (n < _messages.Count)
            {
                _messages.RemoveRange(n, _messages.Count - n);
            }
        }
    }

    /// <summary>Empties the history.</summary>
    public void Reset() => Truncate(0);
}
