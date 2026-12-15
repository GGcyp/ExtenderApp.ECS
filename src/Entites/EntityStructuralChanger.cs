using ExtenderApp.ECS.Archetypes;

namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 统一管理实体迁移、关系索引和销毁策略。
    /// </summary>
    internal sealed class EntityStructuralChanger
    {
        private readonly World _world;
        private readonly EntityManager _entities;
        private readonly HashSet<Entity> _destroying = new();
        private RelationMask _configured;
        private RelationMask _cascade;
        private RelationMask _keep;

        /// <summary>
        /// 是否正在处理实体销毁或派发销毁通知。
        /// </summary>
        internal bool IsDestroying => _destroying.Count != 0;

        /// <summary>
        /// 绑定世界及其实体存储。
        /// </summary>
        internal EntityStructuralChanger(World world)
        {
            _world = world;
            _entities = world.EManager;
        }

        /// <summary>
        /// 获取存活实体的位置。没有组件和关系的实体可以没有原型。
        /// </summary>
        internal Archetype? GetLocation(Entity entity, out int index)
        {
            if (!_entities.TryGetArchetype(entity, out var archetype, out index))
                throw new InvalidOperationException($"无法获取实体组件原型。 {entity}");
            return archetype;
        }

        private Archetype? GetMutableLocation(Entity entity, out int index)
        {
            _world.ThrowIfStructuralChangeForbidden();
            if (_destroying.Contains(entity))
                throw new InvalidOperationException($"实体 {entity} 正在销毁，无法修改其结构。");
            return GetLocation(entity, out index);
        }

        /// <summary>
        /// 添加缺少的组件并返回有效的目标行。
        /// </summary>
        internal Archetype AddComponents(Entity entity, ComponentMask additions, out int index)
        {
            var current = GetMutableLocation(entity, out index);
            if (current is not null)
            {
                var mask = current.ComponentMask;
                mask.SetComponents(additions);
                additions = mask;
            }
            return Move(entity, current, ref index, additions, current?.RelationTypes ?? default)!;
        }

        /// <summary>
        /// 回放组件写入，空载荷仅补齐组件，不覆盖已有值。
        /// </summary>
        internal void WriteComponent(Entity entity, ComponentType type, ReadOnlySpan<byte> value)
        {
            var archetype = AddComponents(entity, new ComponentMask(type), out int index);
            if (value.IsEmpty || type.IsEmptyComponent)
                return;
            if (!archetype.TryGetChunk(type, index, out var chunk, out int localIndex))
                throw new InvalidOperationException($"找不到实体 {entity} 的组件列 {type}。");
            chunk.CopiedUnsafe(localIndex, value, value.Length);
        }

        /// <summary>
        /// 删除已有组件，保留其他组件及关系。
        /// </summary>
        internal void RemoveComponent(Entity entity, ComponentType type)
        {
            var current = GetMutableLocation(entity, out int index);
            if (current is null || !current.ComponentMask.On(type))
                return;
            var mask = current.ComponentMask;
            mask.Remove(type);
            Move(entity, current, ref index, mask, current.RelationTypes);
        }

        /// <summary>
        /// 替换组件集合并保留原有关系。
        /// </summary>
        internal void ChangeMask(Entity entity, in ComponentMask mask)
        {
            var current = GetMutableLocation(entity, out int index);
            Move(entity, current, ref index, mask, current?.RelationTypes ?? default);
        }

        private Archetype? Move(Entity entity, Archetype? current, ref int index,
            in ComponentMask components, in RelationMask relations)
        {
            if (current is not null && current.ComponentMask == components && current.RelationTypes.Equals(relations))
                return current;

            var next = components.IsEmpty && relations.IsEmpty
                ? null : _world.AManager.GetOrCreateArchetype(components, relations);
            if (ReferenceEquals(current, next))
                return current;

            int destination = next?.AddEntity(entity) ?? -1;
            if (current is not null)
            {
                Entity swapped;
                bool removed = next is null
                    ? current.TryRemoveEntity(index, out swapped)
                    : current.TryCopyToAndRemove(index, next, destination, out swapped);
                if (!removed)
                {
                    next?.TryRemoveEntity(destination, out _);
                    throw new InvalidOperationException($"实体 {entity} 的原型迁移失败。");
                }
                if (!swapped.IsEmpty && !_entities.TryChangedArchetypeIndex(swapped, index))
                    throw new InvalidOperationException($"无法更新交换实体 {swapped} 的位置。");
            }
            if (!_entities.TryChangedArchetype(entity, next, destination))
                throw new InvalidOperationException($"无法更新实体 {entity} 的原型。");
            index = destination;
            return next;
        }

        /// <summary>
        /// 指定关系目标销毁时的处理方式，仅对本世界生效。
        /// </summary>
        internal void RegisterRelation(RelationType type, RelationTargetDestroyPolicy policy)
        {
            _world.ThrowIfStructuralChangeForbidden();
            if (!Enum.IsDefined(policy))
                throw new ArgumentOutOfRangeException(nameof(policy), "未知的关系销毁策略。");
            _configured.Add(type);
            _cascade.Remove(type);
            _keep.Remove(type);
            if (policy == RelationTargetDestroyPolicy.CascadeDestroy)
                _cascade.Add(type);
            else if (policy == RelationTargetDestroyPolicy.KeepDangling)
                _keep.Add(type);
        }

        private void ValidateTarget(RelationType type, Entity target)
        {
            if (type.IsEmpty)
                throw new ArgumentException("关系类型不能为空。", nameof(type));
            if (!_entities.IsAlive(target) || _destroying.Contains(target))
                throw new InvalidOperationException($"关系目标 {target} 无效或正在销毁。");
        }

        /// <summary>
        /// 创建仅含一条关系的实体，目标无效时不分配实体。
        /// </summary>
        internal Entity CreateWithRelation(RelationType type, Entity target)
        {
            _world.ThrowIfStructuralChangeForbidden();
            ValidateTarget(type, target);
            var archetype = _world.AManager.GetOrCreateArchetype(default, new RelationMask(type));
            var entity = _entities.CreateEntity(archetype, out int index);
            WriteRelation(entity, archetype, index, type, target, default);
            return entity;
        }

        /// <summary>
        /// 建立或替换关系并同步反向查询结果。
        /// </summary>
        internal void SetRelation(Entity entity, RelationType type, Entity target)
        {
            var current = GetMutableLocation(entity, out int index);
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
                current = Move(entity, current, ref index, current?.ComponentMask ?? default, relations)!;
            }
            WriteRelation(entity, current, index, type, target, previous);
        }

        private void WriteRelation(Entity entity, Archetype archetype, int index, RelationType type, Entity target, Entity previous)
        {
            if (!archetype.TrySetRelationTarget(type, index, target))
                throw new InvalidOperationException($"无法写入实体 {entity} 的关系目标。");
            if (!previous.IsEmpty)
                _entities.RelationIndex.RemoveChild(type.TypeIndex, previous, entity);
            _entities.RelationIndex.AddChild(type.TypeIndex, target, entity);
        }

        /// <summary>
        /// 解除指定关系并保留源实体。
        /// </summary>
        internal void RemoveRelation(Entity entity, RelationType type)
        {
            var current = GetMutableLocation(entity, out int index);
            if (current is null || !current.TryGetRelationTarget(type, index, out var previous))
                return;
            var relations = current.RelationTypes;
            relations.Remove(type);
            Move(entity, current, ref index, current.ComponentMask, relations);
            _entities.RelationIndex.RemoveChild(type.TypeIndex, previous, entity);
        }

        /// <summary>
        /// 销毁实体及需要级联的源实体，所有监听异常在清理完成后统一报告。
        /// </summary>
        internal void Destroy(ReadOnlySpan<Entity> entities, bool cascade)
        {
            _world.ThrowIfStructuralChangeForbidden();
            List<Exception>? errors = null;
            List<Entity>? pending = null;
            foreach (var entity in entities)
            {
                if (entity.IsEmpty || !_destroying.Add(entity))
                    continue;
                try
                {
                    DestroyOne(entity, cascade, ref pending, ref errors);
                    if (pending is { } queue)
                    {
                        for (int i = 0; i < queue.Count; i++)
                            DestroyOne(queue[i], cascade, ref pending, ref errors);
                    }
                }
                finally
                {
                    _destroying.Remove(entity);
                    if (pending is not null)
                    {
                        foreach (var source in pending)
                            _destroying.Remove(source);
                        pending.Clear();
                    }
                }
            }
            if (errors is not null)
                throw new AggregateException("实体已销毁，但销毁监听器发生异常。", errors);
        }

        private void DestroyOne(Entity target, bool cascade, ref List<Entity>? pending, ref List<Exception>? errors)
        {
            if (!_entities.IsAlive(target))
                return;
            if (_entities.RelationIndex.TryGetChildren(target, out var sources))
            {
                ulong cascadeMask = _cascade.RawValue | (cascade ? ~_configured.RawValue : 0UL);
                foreach (var (source, types) in sources)
                {
                    if (_destroying.Contains(source))
                        continue;
                    if ((types & cascadeMask) != 0)
                    {
                        _destroying.Add(source);
                        (pending ??= new()).Add(source);
                    }
                    else if ((types & ~_keep.RawValue) != 0)
                    {
                        Detach(source, target, types & ~_keep.RawValue);
                    }
                }
            }

            var current = GetLocation(target, out int index);
            if (current is not null)
                _world.DestroyListenerManager.NotifyDestroyed(current, index, ref errors);
            _entities.Release(target);
        }

        private void Detach(Entity source, Entity target, ulong types)
        {
            var current = GetLocation(source, out int index)!;
            var remaining = new RelationMask(current.RelationTypes.RawValue & ~types);
            Move(source, current, ref index, current.ComponentMask, remaining);
            _entities.RelationIndex.RemoveTypes(target, source, types);
        }
    }
}