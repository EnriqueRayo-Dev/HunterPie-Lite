using HunterPie.Core.Observability.Logging;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Monster;

namespace HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy;

public class MHWildsMonsterTargetKeyManager
{
    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly Lock _lock = new();
    private int[]? _questTargetKeys;
    private readonly HashSet<int> _monsterTargetKeys = new();
    private readonly HashSet<int> _completedOpenWorldKeys = new();

    public bool HasQuestTargets()
    {
        lock (_lock)
            return _questTargetKeys is not null;
    }

    public void SetQuestTargets(MHWildsTargetKey[] keys)
    {
        lock (_lock)
        {
            int[] next = keys.Select(it => it.Key).ToArray();
            if (_questTargetKeys is not null && _questTargetKeys.SequenceEqual(next))
                return;

            _questTargetKeys = next;
        }

        _logger.Debug($"updated quest with target keys ({string.Join(',', keys.Select(it => it.Key))})");
    }

    public void ClearQuestTargets()
    {
        lock (_lock)
            _questTargetKeys = null;

        _logger.Debug("cleared quest target keys");
    }

    /// <summary>
    /// Marks all targets of a just-finished quest as completed in open world before clearing quest targets,
    /// preventing finished field-survey damage from bleeding into the next open-world monster.
    /// </summary>
    public void MarkQuestTargetsCompletedAndClear()
    {
        lock (_lock)
        {
            if (_questTargetKeys is not null)
            {
                foreach (int key in _questTargetKeys)
                {
                    if (key != 0)
                        _completedOpenWorldKeys.Add(key);
                }
            }
            _questTargetKeys = null;
        }

        _logger.Debug("marked finished quest targets completed and cleared quest target keys");
    }

    public void AddMonster(int key)
    {
        if (key == 0)
            return;

        lock (_lock)
            _monsterTargetKeys.Add(key);
    }

    public void MarkCompletedOpenWorldMonster(int key)
    {
        if (key == 0)
            return;

        lock (_lock)
            _completedOpenWorldKeys.Add(key);
    }

    public void ClearCompletedOpenWorldMonsters()
    {
        lock (_lock)
            _completedOpenWorldKeys.Clear();
    }

    public void ClearMonsters()
    {
        lock (_lock)
        {
            _monsterTargetKeys.Clear();
            _completedOpenWorldKeys.Clear();
        }
    }

    public bool IsMonster(int targetKey)
    {
        lock (_lock)
            return _monsterTargetKeys.Contains(targetKey);
    }

    public bool IsActiveOpenWorldMonster(int targetKey)
    {
        lock (_lock)
            return _monsterTargetKeys.Contains(targetKey) && !_completedOpenWorldKeys.Contains(targetKey);
    }

    public bool IsQuestTarget(int targetKey)
    {
        lock (_lock)
            return _questTargetKeys?.Contains(targetKey) == true;
    }

    public bool AnyQuestTargetIn(HashSet<int> activeKeys)
    {
        lock (_lock)
        {
            if (_questTargetKeys is null)
                return false;

            for (int i = 0; i < _questTargetKeys.Length; i++)
            {
                if (activeKeys.Contains(_questTargetKeys[i]))
                    return true;
            }
            return false;
        }
    }
}