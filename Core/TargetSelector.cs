namespace StressBotBenchmark;

/// <summary>
/// Picks one monster and stays on it until it dies or cannot be hit.
/// Attacking an ID that is gone makes the server drop the current target, so dead monsters must not be picked.
/// </summary>
public sealed class TargetSelector
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan ChaseFor = TimeSpan.FromSeconds(3);
    private const int MaxCandidates = 10;
    private readonly object _gate = new();
    private readonly List<uint> _candidates = new(); // most recently seen last
    private uint _target;
    private DateTime _selectedAt, _hurtAt;

    public void Seen(uint id)
    {
        lock (_gate)
        {
            _candidates.Remove(id);
            _candidates.Add(id);
            if (_candidates.Count > MaxCandidates) _candidates.RemoveAt(_candidates[0] == _target ? 1 : 0);
        }
    }

    /// <summary>A health update: somebody is hitting this monster.</summary>
    public void Hurt(uint id, DateTime now)
    {
        lock (_gate)
        {
            if (id == _target) _hurtAt = now;
        }
        Seen(id);
    }

    public void Died(uint id)
    {
        lock (_gate)
        {
            _candidates.Remove(id);
            if (_target == id) _target = 0;
        }
    }

    /// <summary>Returns the monster to attack, or 0 if none is known.</summary>
    public uint Pick(DateTime now)
    {
        lock (_gate)
        {
            if (_target != 0 && now - _hurtAt >= GiveUpAfter)
            {
                _candidates.Remove(_target);
                _target = 0;
            }
            if (_target == 0 && _candidates.Count > 0)
            {
                _target = _candidates[^1];
                _selectedAt = _hurtAt = now;
            }
            return _target;
        }
    }

    /// <summary>True while the server should be left alone to walk the bot to a new target.</summary>
    public bool IsChasing(DateTime now)
    {
        lock (_gate) return _target != 0 && now - _selectedAt < ChaseFor;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _candidates.Clear();
            _target = 0;
        }
    }
}
