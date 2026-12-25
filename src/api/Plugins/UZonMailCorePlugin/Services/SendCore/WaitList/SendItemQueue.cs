using UzonMail.CorePlugin.Services.SendCore.Domain;

namespace UzonMail.CorePlugin.Services.SendCore.WaitList;

/// <summary>组内队列。领取和移除共享同一临界区，按发件箱直接定位就绪项。</summary>
public sealed class SendItemQueue
{
    private readonly Lock _sync = new();
    private readonly Dictionary<long, LinkedList<SendItemDescriptor>> _ready = [];
    private readonly Dictionary<long, LinkedListNode<SendItemDescriptor>> _nodes = [];
    private readonly Dictionary<long, SendItemDescriptor> _active = [];
    private readonly Dictionary<long, int> _activeCounts = [];

    public int ReadyCount
    {
        get
        {
            lock (_sync)
                return _nodes.Count;
        }
    }
    public int ActiveCount
    {
        get
        {
            lock (_sync)
                return _active.Count;
        }
    }
    public int Count
    {
        get
        {
            lock (_sync)
                return _nodes.Count + _active.Count;
        }
    }
    public IEnumerable<long> SendingItemIds
    {
        get
        {
            lock (_sync)
                return [.. _nodes.Keys, .. _active.Keys];
        }
    }

    public bool Add(SendItemDescriptor descriptor)
    {
        lock (_sync)
        {
            if (_nodes.ContainsKey(descriptor.Id) || _active.ContainsKey(descriptor.Id))
                return false;
            Enqueue(descriptor);
            return true;
        }
    }

    public bool AddRange(IEnumerable<SendItemDescriptor> descriptors)
    {
        var added = false;
        foreach (var descriptor in descriptors)
            added |= Add(descriptor);
        return added;
    }

    public SendItemDescriptor? AcquireShared() => Acquire(0);

    public SendItemDescriptor? AcquireSpecific(long senderAccountId) => Acquire(senderAccountId);

    public bool Complete(SendItemDescriptor descriptor)
    {
        lock (_sync)
            return RemoveActive(descriptor);
    }

    public bool Release(SendItemDescriptor descriptor)
    {
        lock (_sync)
        {
            if (!RemoveActive(descriptor))
                return false;
            Enqueue(descriptor);
            return true;
        }
    }

    public IReadOnlyList<SendItemDescriptor> GetActiveItems()
    {
        lock (_sync)
            return [.. _active.Values];
    }

    public bool RemovePendingItem(long sendingItemId)
    {
        lock (_sync)
        {
            if (_active.ContainsKey(sendingItemId))
                return false;
            if (_nodes.TryGetValue(sendingItemId, out var node))
                RemoveReady(node);
            return true;
        }
    }

    public bool Contains(long senderAccountId, bool onlySpecific)
    {
        var key = onlySpecific ? senderAccountId : 0;
        lock (_sync)
            return _ready.ContainsKey(key) || _activeCounts.ContainsKey(key);
    }

    public bool ContainsReady(long senderAccountId, bool onlySpecific)
    {
        lock (_sync)
            return _ready.ContainsKey(onlySpecific ? senderAccountId : 0);
    }

    private void Enqueue(SendItemDescriptor descriptor)
    {
        var key = Math.Max(0, descriptor.SenderAccountId);
        if (!_ready.TryGetValue(key, out var list))
            _ready[key] = list = new();
        _nodes.Add(descriptor.Id, list.AddLast(descriptor));
    }

    private SendItemDescriptor? Acquire(long key)
    {
        lock (_sync)
        {
            if (!_ready.TryGetValue(key, out var list))
                return null;
            var node = list.First!;
            RemoveReady(node);
            _active.Add(node.Value.Id, node.Value);
            _activeCounts[key] = _activeCounts.GetValueOrDefault(key) + 1;
            return node.Value;
        }
    }

    private void RemoveReady(LinkedListNode<SendItemDescriptor> node)
    {
        var list = node.List!;
        list.Remove(node);
        _nodes.Remove(node.Value.Id);
        if (list.Count == 0)
            _ready.Remove(Math.Max(0, node.Value.SenderAccountId));
    }

    private bool RemoveActive(SendItemDescriptor descriptor)
    {
        if (
            !_active.TryGetValue(descriptor.Id, out var active)
            || !ReferenceEquals(active, descriptor)
        )
            return false;
        _active.Remove(descriptor.Id);
        var key = Math.Max(0, descriptor.SenderAccountId);
        if (--_activeCounts[key] == 0)
            _activeCounts.Remove(key);
        return true;
    }
}
