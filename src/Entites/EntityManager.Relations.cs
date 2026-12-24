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
        /// 反向关系索引的位置版本，仅在增删记录时更新。
        /// </summary>
        private ulong _incomingVersion;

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
        /// <param name="type">要登记的关系类型编号。</param>
        /// <param name="target">关系指向的目标实体。</param>
        /// <param name="child">关系来源实体。</param>
        private void AddIncomingRelation(ushort type, Entity target, Entity child)
        {
            int index = FindIncomingIndex(target, child);
            ulong bit = 1UL << type;
            if (index < 0)
            {
                _incoming.Insert(~index, new RelationEntry(target, child, bit));
                _incomingVersion = unchecked(_incomingVersion + 1);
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
        /// <param name="target">关系指向的目标实体。</param>
        /// <param name="child">关系来源实体。</param>
        /// <param name="types">要移除的关系类型位集。</param>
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
            {
                _incoming.RemoveAt(index);
                _incomingVersion = unchecked(_incomingVersion + 1);
            }
        }

        /// <summary>
        /// 定位目标编号的区间；枚举时再比对完整目标实体。
        /// </summary>
        /// <param name="target">要反查的目标实体。</param>
        /// <param name="reverse">是否按相反顺序枚举。</param>
        /// <param name="resumeOnChange">是否在索引挪位后继续枚举。</param>
        /// <returns>指定目标的关系枚举器。</returns>
        private IncomingEnumerator GetIncoming(Entity target, bool reverse = false, bool resumeOnChange = false)
        {
            int start = FindBoundary(target.Id, afterMatches: false);
            int end = FindBoundary(target.Id, afterMatches: true);
            return new(this, target, start, end, reverse, resumeOnChange);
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
            private readonly int _step;
            private readonly bool _resumeOnChange;
            private int _end;
            private int _next;
            private ulong _version;
            private bool _hasCurrent;
            private bool _finished;

            /// <summary>
            /// 记录初始关系区间、方向和位置版本。
            /// </summary>
            /// <param name="owner">拥有索引的实体管理器。</param>
            /// <param name="target">关系指向的目标实体。</param>
            /// <param name="start">区间起始下标。</param>
            /// <param name="end">区间结束下标，不含该项。</param>
            /// <param name="reverse">是否倒序遍历。</param>
            /// <param name="resumeOnChange">是否在索引挪位后继续。</param>
            internal IncomingEnumerator(EntityManager owner, Entity target, int start, int end, bool reverse, bool resumeOnChange)
            {
                _owner = owner;
                _target = target;
                _next = reverse ? end - 1 : start;
                _end = reverse ? start - 1 : end;
                _step = reverse ? -1 : 1;
                _resumeOnChange = resumeOnChange;
                _version = owner._incomingVersion;
                _hasCurrent = false;
                _finished = false;
                Current = default;
            }

            public (Entity Source, ulong Types) Current { get; private set; }

            public IncomingEnumerator GetEnumerator() => this;

            /// <summary>
            /// 推进到下一条关系，必要时从已返回项之后重新定位。
            /// </summary>
            /// <returns>找到下一条关系时返回 true，否则返回 false。</returns>
            public bool MoveNext()
            {
                if (_owner is null || _finished)
                    return false;
                if (_resumeOnChange && _version != _owner._incomingVersion)
                    Resume(_owner);
                while (_next != _end)
                {
                    int index = _next;
                    _next += _step;
                    var entry = _owner._incoming[index];
                    if (entry.Target != _target)
                        continue;
                    Current = (entry.Source, entry.Types);
                    _hasCurrent = true;
                    return true;
                }
                _finished = true;
                return false;
            }

            /// <summary>
            /// 按当前索引边界和上一条关系的完整排序键恢复遍历。
            /// </summary>
            /// <param name="owner">拥有索引的实体管理器。</param>
            private void Resume(EntityManager owner)
            {
                int start = owner.FindBoundary(_target.Id, afterMatches: false);
                int end = owner.FindBoundary(_target.Id, afterMatches: true);
                _end = _step > 0 ? end : start - 1;
                _version = owner._incomingVersion;
                if (!_hasCurrent)
                {
                    _next = _step > 0 ? start : end - 1;
                    return;
                }

                int index = owner.FindIncomingIndex(_target, Current.Source);
                int next = _step > 0 ? (index >= 0 ? index + 1 : ~index)
                    : (index >= 0 ? index : ~index) - 1;
                _next = Math.Clamp(next, _step > 0 ? start : start - 1,
                    _step > 0 ? end : end - 1);
            }
        }

        /// <summary>
        /// 按单个关系类型查询指向目标的实体。
        /// </summary>
        /// <param name="type">要筛选的关系类型。</param>
        /// <param name="target">关系指向的目标实体。</param>
        /// <returns>索引挪位后可继续读取指定目标的关系枚举器。</returns>
        internal RelationTargetEntityEnumerator GetEntitiesWithRelation(RelationType type, Entity target)
            => new(GetIncoming(target, resumeOnChange: true), type.TypeIndex);

        /// <summary>
        /// 在现有反向关系索引中判断是否有指定类型的关系指向目标。
        /// </summary>
        /// <param name="type">要检查的关系类型。</param>
        /// <param name="target">要检查的完整目标实体。</param>
        /// <returns>至少有一条匹配关系时返回 true，否则返回 false。</returns>
        internal bool HasIncomingRelation(RelationType type, Entity target)
        {
            if (type.IsEmpty || target.IsEmpty)
                return false;

            ulong bit = 1UL << type.TypeIndex;
            for (int i = FindBoundary(target.Id, afterMatches: false); i < _incoming.Count; i++)
            {
                var entry = _incoming[i];
                if (entry.Target.Id != target.Id)
                    break;
                if (entry.Target == target && (entry.Types & bit) != 0)
                    return true;
            }

            return false;
        }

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
        /// 枚举来源实体指向的全部关系及其目标。
        /// </summary>
        /// <param name="source">关系来源实体。</param>
        /// <returns>正向关系枚举器；来源无有效关系时为空。</returns>
        internal OutgoingRelationEnumerator GetOutgoingRelations(Entity source)
        {
            if (!TryGetArchetype(source, out var archetype, out int index) || archetype is null)
                return default;

            return new(archetype, index);
        }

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