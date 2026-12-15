using System.Diagnostics.CodeAnalysis;

namespace ExtenderApp.ECS.Entities
{
    /// <summary>按目标索引所有来源，每对实体用一个掩码记录它们的关系类型。</summary>
    internal sealed class RelationTargetIndex
    {
        private readonly Dictionary<Entity, Dictionary<Entity, ulong>> _incoming = new();

        /// <summary>登记从源实体到目标实体的指定关系。</summary>
        internal void AddChild(ushort type, Entity target, Entity child)
        {
            if (!_incoming.TryGetValue(target, out var sources))
                _incoming.Add(target, sources = new());
            sources.TryGetValue(child, out ulong types);
            sources[child] = types | (1UL << type);
        }

        /// <summary>移除一条指向目标的关系。</summary>
        internal void RemoveChild(ushort type, Entity target, Entity child)
            => RemoveTypes(target, child, 1UL << type);

        /// <summary>同时移除两实体间的指定关系类型。</summary>
        internal void RemoveTypes(Entity target, Entity child, ulong types)
        {
            if (!_incoming.TryGetValue(target, out var sources) || !sources.TryGetValue(child, out ulong previous))
                return;
            ulong remaining = previous & ~types;
            if (remaining != 0)
                sources[child] = remaining;
            else
                sources.Remove(child);
            if (sources.Count == 0)
                _incoming.Remove(target);
        }

        /// <summary>获取指向该目标的来源和对应的关系类型。</summary>
        internal bool TryGetChildren(Entity target, [NotNullWhen(true)] out Dictionary<Entity, ulong>? sources)
            => _incoming.TryGetValue(target, out sources);
    }
}
