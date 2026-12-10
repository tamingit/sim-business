namespace Tx.Core.Generator;

public sealed record FeedItem(DateTime At, string Action, string Record, string Location, string Amount);

public sealed record FeedSnapshot(IReadOnlyList<FeedItem> Recent, IReadOnlyDictionary<string, long> Counts);

/// <summary>Recent transactions and per-action counts, read by the web app while the engine runs.</summary>
public sealed class ActivityFeed
{
    private const int Keep = 12;
    private readonly object _lock = new();
    private readonly LinkedList<FeedItem> _recent = new();
    private readonly Dictionary<string, long> _counts = new();

    public void Add(FeedItem item)
    {
        lock (_lock)
        {
            _recent.AddFirst(item);
            if (_recent.Count > Keep) _recent.RemoveLast();
            _counts[item.Action] = _counts.GetValueOrDefault(item.Action) + 1;
        }
    }

    public FeedSnapshot Snapshot()
    {
        lock (_lock)
        {
            return new FeedSnapshot(_recent.ToList(), new Dictionary<string, long>(_counts));
        }
    }
}
