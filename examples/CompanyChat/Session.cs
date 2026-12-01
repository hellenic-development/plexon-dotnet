using Plexon;

namespace CompanyChat;

/// <summary>One customer's visit: the handle Plexon knows the customer by and the conversation so far.</summary>
internal sealed class Session(string handle)
{
    private readonly Lock _mu = new();
    private int _busy;
    private long _lastSeen;

    // _views holds, by the reply's place in Conv, what the page needs to show a reply that used the
    // web again. The model never reads it: its history stays plain text. Only a turn writes it,
    // under the busy flag, the same as Conv; _mu is for /api/history, which reads it while a turn
    // runs.
    private Dictionary<int, View>? _views;

    /// <summary>The handle Plexon knows the customer by. It is not a secret: it is sent to Plexon and written to the log.</summary>
    public string Handle { get; } = handle;

    public Conversation Conv { get; } = new();

    /// <summary>
    /// Set once the reply of a one-call turn the web served is kept, so later turns that can reach
    /// the web are told that reply stands. Only a turn and a reset touch it, both under the busy flag.
    /// </summary>
    public bool Searched { get; set; }

    /// <summary>When the visitor was last seen, in Unix seconds.</summary>
    public long LastSeen
    {
        get => Interlocked.Read(ref _lastSeen);
        set => Interlocked.Exchange(ref _lastSeen, value);
    }

    /// <summary>True while a turn or a reset runs.</summary>
    public bool Busy => Volatile.Read(ref _busy) != 0;

    /// <summary>Takes the busy flag; false when a turn already holds it.</summary>
    public bool TryTake() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;

    public void Release() => Volatile.Write(ref _busy, 0);

    /// <summary>
    /// Stores the view of the reply at index <paramref name="i"/> of the conversation. An empty view
    /// deletes the entry, so an old view never survives under an index a later reply took.
    /// </summary>
    public void KeepView(int i, View v)
    {
        lock (_mu)
        {
            if (v.IsEmpty)
            {
                _views?.Remove(i);
                return;
            }
            _views ??= [];
            _views[i] = v;
        }
    }

    /// <summary>Forgets the views from index <paramref name="n"/> of the conversation on, as <c>Conv.Truncate(n)</c> forgets the messages.</summary>
    public void DropViews(int n)
    {
        lock (_mu)
        {
            _views?.Keys.Where(i => i >= n).ToList().ForEach(i => _views.Remove(i));
        }
    }

    public View ViewAt(int i)
    {
        lock (_mu)
        {
            return _views is not null && _views.TryGetValue(i, out var v) ? v : View.None;
        }
    }
}
