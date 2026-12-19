using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Entities
{
    internal partial class EntityManager
    {
        /// <summary>
        /// 按目标和来源保存反查关系位；实际关系随实体存放在原型中。
        /// </summary>
        /// <remarks>反查先定位目标编号区间，再按下标枚举，不创建临时集合。 新增或删除记录可能移动后续条目；更新已有关系位不移动条目。</remarks>
        private readonly List<RelationEntry> _incoming = new();

        /// <summary>
        /// 同一目标与来源的关系类型合并在一条记录的位掩码中。
        /// </summary>
        private readonly record struct RelationEntry(Entity Target, Entity Source, ulong Types);

        /// <summary>
        /// 先比较目标和来源的编号，再用版本区分复用编号的实体。
        /// </summary>
        private static int CompareRelation(in RelationEntry entry, Entity target, Entity source)
        {
            int comparison = entry.Target.Id.CompareTo(target.Id);
            if (comparison != 0) return comparison;
            comparison = entry.Source.Id.CompareTo(source.Id);
            if (comparison != 0) return comparison;
            comparison = entry.Target.Version.CompareTo(target.Version);
            return comparison != 0 ? comparison : entry.Source.Version.CompareTo(source.Version);
        }

        /// <summary>
        /// 精确定位实体对；不存在时返回插入位置的按位取反。
        /// </summary>
        private int FindIncomingIndex(Entity target, Entity source)
        {
            int start = 0;
            int end = _incoming.Count - 1;
            while (start <= end)
            {
                int middle = start + ((end - start) >> 1);
                int comparison = CompareRelation(_incoming[middle], target, source);
                if (comparison == 0)
                    return middle;
                if (comparison < 0)
                    start = middle + 1;
                else
                    end = middle - 1;
            }
            return ~start;
        }

        /// <summary>
        /// 登记关系；同一对实体的关系位合并到同一条记录。
        /// </summary>
        private void AddIncomingRelation(ushort type, Entity target, Entity child)
        {
            int index = FindIncomingIndex(target, child);
            ulong bit = 1UL << type;
            if (index < 0)
            {
                _incoming.Insert(~index, new RelationEntry(target, child, bit));
                return;
            }

            var entry = _incoming[index];
            _incoming[index] = entry with { Types = entry.Types | bit };
        }

        /// <summary>
        /// 移除一个关系类型。
        /// </summary>
        private void RemoveIncomingRelation(ushort type, Entity target, Entity child)
            => RemoveIncomingRelations(target, child, 1UL << type);

        /// <summary>
        /// 按完整实体对读取关系掩码，保留关系方向和实体版本。
        /// </summary>
        internal bool TryGetRelations(Entity source, Entity target, out RelationMask relations)
        {
            int index = FindIncomingIndex(target, source);
            relations = index >= 0 ? new RelationMask(_incoming[index].Types) : default;
            return index >= 0;
        }

        /// <summary>
        /// 清除指定的关系位；没有剩余关系时移除记录。
        /// </summary>
        private void RemoveIncomingRelations(Entity target, Entity child, ulong types)
        {
            int index = FindIncomingIndex(target, child);
            if (index < 0)
                return;

            var entry = _incoming[index];
            ulong remaining = entry.Types & ~types;
            if (remaining != 0)
                _incoming[index] = entry with { Types = remaining };
            else
                _incoming.RemoveAt(index);
        }

        /// <summary>
        /// 定位目标编号的区间；枚举时再比对完整目标实体。
        /// </summary>
        private IncomingEnumerator GetIncoming(Entity target, bool reverse = false)
        {
            int start = FindBoundary(target.Id, afterMatches: false);
            int end = FindBoundary(target.Id, afterMatches: true);
            return new(this, target, start, end, reverse);
        }

        /// <summary>
        /// 二分定位相同编号的起点或结束位置。
        /// </summary>
        private int FindBoundary(int id, bool afterMatches)
        {
            int start = 0;
            int end = _incoming.Count;
            while (start < end)
            {
                int middle = start + ((end - start) >> 1);
                int current = _incoming[middle].Target.Id;
                if (current < id || afterMatches && current == id)
                    start = middle + 1;
                else
                    end = middle;
            }
            return start;
        }

        /// <summary>
        /// 原地读取入边；仅销毁流程可倒序移除当前项。
        /// </summary>
        internal struct IncomingEnumerator
        {
            private readonly EntityManager? _owner;
            private readonly Entity _target;
            private readonly int _end;
            private readonly int _step;
            private int _next;

            internal IncomingEnumerator(EntityManager owner, Entity target, int start, int end, bool reverse)
            {
                _owner = owner;
                _target = target;
                _next = reverse ? end - 1 : start;
                _end = reverse ? start - 1 : end;
                _step = reverse ? -1 : 1;
                Current = default;
            }

            public (Entity Source, ulong Types) Current { get; private set; }

            public IncomingEnumerator GetEnumerator() => this;

            public bool MoveNext()
            {
                if (_owner is null)
                    return false;
                while (_next != _end)
                {
                    int index = _next;
                    _next += _step;
                    var entry = _owner._incoming[index];
                    if (entry.Target != _target)
                        continue;
                    Current = (entry.Source, entry.Types);
                    return true;
                }
                return false;
            }
        }

        /// <summary>
        /// 按单个关系类型查询指向目标的实体。
        /// </summary>
        internal RelationTargetEntityEnumerator GetEntitiesWithRelation(RelationType type, Entity target)
            => new(GetIncoming(target), type.TypeIndex);

        /// <summary>
        /// 查询指向同一目标且满足全部指定关系的实体。
        /// </summary>
        internal RelationTargetEntityEnumerator GetEntitiesWithAllRelations(RelationMask relations, Entity target)
            => new(GetIncoming(target), relations.RawValue);

        /// <summary>
        /// 枚举指向目标的来源实体及其关系掩码。
        /// </summary>
        internal IncomingRelationEnumerator GetIncomingRelations(Entity target) => new(GetIncoming(target));

        /// <summary>
        /// 枚举至少有一种关系指向目标的实体。
        /// </summary>
        internal ChildrenEntityEnumerator GetChildren(Entity target) => new(GetIncoming(target));

        /// <summary>
        /// 拒绝空的关系类型以及无效或正在销毁的目标实体。
        /// </summary>
        private void ValidateTarget(RelationType type, Entity target)
        {
            if (type.IsEmpty)
                throw new ArgumentException("关系类型不能为空。", nameof(type));
            if (!IsAlive(target) || _destroyingEntities.Contains(target))
                throw new InvalidOperationException($"关系目标 {target} 无效或正在销毁。");
        }

        /// <summary>
        /// 创建仅含一条关系的实体，目标无效时不分配实体。
        /// </summary>
        internal Entity CreateWithRelation(World world, RelationType type, Entity target)
        {
            world.ThrowIfStructuralChangeForbidden();
            ValidateTarget(type, target);
            var archetype = world.AManager.GetOrCreateArchetype(default, new RelationMask(type));
            var entity = CreateEntity(archetype, out int index);
            WriteRelation(entity, archetype, index, type, target, default);
            return entity;
        }

        /// <summary>
        /// 建立或替换关系并同步反向查询结果。
        /// </summary>
        internal void SetRelation(World world, Entity entity, RelationType type, Entity target)
        {
            var current = GetMutableLocation(world, entity, out int index);
            ValidateTarget(type, target);
            var relations = current?.RelationTypes ?? default;
            Entity previous = default;
            if (current is not null && relations.On(type))
            {
                if (!current.TryGetRelationTarget(type, index, out previous))
                    throw new InvalidOperationException($"无法读取实体 {entity} 的关系目标。");
                if (previous == target)
                    return;
            }
            else
            {
                relations.Add(type);
                current = Move(world, entity, current, ref index, current?.ComponentMask ?? default, relations)!;
            }
            WriteRelation(entity, current, index, type, target, previous);
        }

        /// <summary>
        /// 写入关系目标，并移除旧反向记录、登记新反向记录。
        /// </summary>
        private void WriteRelation(Entity entity, Archetype archetype, int index, RelationType type, Entity target, Entity previous)
        {
            if (!archetype.TrySetRelationTarget(type, index, target))
                throw new InvalidOperationException($"无法写入实体 {entity} 的关系目标。");
            if (!previous.IsEmpty)
                RemoveIncomingRelation(type.TypeIndex, previous, entity);
            AddIncomingRelation(type.TypeIndex, target, entity);
        }

        /// <summary>
        /// 解除指定关系并保留源实体。
        /// </summary>
        internal void RemoveRelation(World world, Entity entity, RelationType type)
        {
            var current = GetMutableLocation(world, entity, out int index);
            if (current is null || !current.TryGetRelationTarget(type, index, out var previous))
                return;
            var relations = current.RelationTypes;
            relations.Remove(type);
            Move(world, entity, current, ref index, current.ComponentMask, relations);
            RemoveIncomingRelation(type.TypeIndex, previous, entity);
        }

        /// <summary>
        /// 目标销毁时一次性解绑指定关系，同步更新原型和反向索引。
        /// </summary>
        private void DetachRelationsOnTargetDestroy(World world, Entity source, Entity target, ulong types)
        {
            var current = GetLocation(source, out int index)!;
            var remaining = new RelationMask(current.RelationTypes.RawValue & ~types);
            Move(world, source, current, ref index, current.ComponentMask, remaining);
            RemoveIncomingRelations(target, source, types);
        }
    }
}