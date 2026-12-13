namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 关系目标索引：按「关系类型 + 目标实体」维护指向该目标的子实体集合，避免按目标查询时全表扫描。
    /// 每种真实关系类型维护一张子实体表；另以类型索引 0（AnyRelation）维护跨类型合并计数表，供 GetChildren 使用。
    /// 语义约定：
    /// - 目标销毁后行内目标值不清除（悬挂惰性），对应列表保留，直到子实体销毁或关系被改写/移除；
    /// - 仅主线程访问，无需并发保护。
    /// </summary>
    internal sealed class RelationTargetIndex
    {
        /// <summary>
        /// 合并表（跨全部关系类型）使用的键类型索引。
        /// </summary>
        internal const ushort AnyRelation = 0;

        private readonly struct Key : IEquatable<Key>
        {
            public readonly ushort RelationTypeIndex;
            public readonly Entity Target;

            public Key(ushort relationTypeIndex, Entity target)
            {
                RelationTypeIndex = relationTypeIndex;
                Target = target;
            }

            public bool Equals(Key other) => RelationTypeIndex == other.RelationTypeIndex && Target == other.Target;

            public override bool Equals(object? obj) => obj is Key other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(RelationTypeIndex, Target);
        }

        /// <summary>
        /// 按关系类型的子实体表。
        /// </summary>
        private readonly Dictionary<Key, HashSet<Entity>> _lists = new();

        /// <summary>
        /// 跨类型合并表：子实体 → 指向同一目标的关系类型数量。
        /// </summary>
        private readonly Dictionary<Key, Dictionary<Entity, int>> _merged = new();

        /// <summary>
        /// 将子实体登记到指定关系类型的目标下（同时维护跨类型合并表）。
        /// </summary>
        public void AddChild(ushort relationTypeIndex, Entity target, Entity child)
        {
            if (target.IsEmpty)
                return;

            Add(relationTypeIndex, target, child);
            if (relationTypeIndex != AnyRelation)
                AddMerged(target, child);
        }

        /// <summary>
        /// 将子实体从指定关系类型的目标下移除（同时维护跨类型合并表）。
        /// </summary>
        public void RemoveChild(ushort relationTypeIndex, Entity target, Entity child)
        {
            if (target.IsEmpty)
                return;

            Remove(relationTypeIndex, target, child);
            if (relationTypeIndex != AnyRelation)
                RemoveMerged(target, child);
        }

        /// <summary>
        /// 获取跨类型合并的子实体集合（GetChildren 语义：任一关系类型目标指向 target）。
        /// </summary>
        public bool TryGetChildren(Entity target, out Dictionary<Entity, int>? children)
            => _merged.TryGetValue(new(AnyRelation, target), out children);

        /// <summary>
        /// 获取指定关系类型下目标为 target 的子实体集合。
        /// </summary>
        public bool TryGetChildren(ushort relationTypeIndex, Entity target, out HashSet<Entity>? children)
            => _lists.TryGetValue(new(relationTypeIndex, target), out children);

        private void Add(ushort relationTypeIndex, Entity target, Entity child)
        {
            var key = new Key(relationTypeIndex, target);
            if (!_lists.TryGetValue(key, out var list))
            {
                list = new HashSet<Entity>();
                _lists.Add(key, list);
            }

            list.Add(child);
        }

        private void Remove(ushort relationTypeIndex, Entity target, Entity child)
        {
            var key = new Key(relationTypeIndex, target);
            if (!_lists.TryGetValue(key, out var list))
                return;

            list.Remove(child);
            if (list.Count == 0)
                _lists.Remove(key);
        }

        private void AddMerged(Entity target, Entity child)
        {
            var key = new Key(AnyRelation, target);
            if (!_merged.TryGetValue(key, out var counts))
            {
                counts = new Dictionary<Entity, int>();
                _merged.Add(key, counts);
            }

            counts.TryGetValue(child, out var count);
            counts[child] = count + 1;
        }

        private void RemoveMerged(Entity target, Entity child)
        {
            var key = new Key(AnyRelation, target);
            if (!_merged.TryGetValue(key, out var counts))
                return;

            if (!counts.TryGetValue(child, out var count))
                return;

            if (count <= 1)
            {
                counts.Remove(child);
                if (counts.Count == 0)
                    _merged.Remove(key);
            }
            else
            {
                counts[child] = count - 1;
            }
        }
    }
}
