using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// World 的关系相关 API 的局部实现。 关系目标以行内列存储，Add/Remove 关系仅在关系类型位变化时触发 Archetype 迁移； 同表内不同实体可以持有不同的关系目标。
    /// </summary>
    public partial class World
    {
        /// <summary>
        /// 登记所有 World 共用的关系销毁策略，适用于此后销毁的目标。
        /// </summary>
        public void RegisterRelation<T>(RelationTargetDestroyPolicy onTargetDestroyed) where T : struct
        {
            ThrowIfStructuralChangeForbidden();
            RelationType.Create<T>(onTargetDestroyed);
        }

        /// <summary>
        /// 向实体添加或覆盖关系目标（当前 Archetype 已含该关系类型时原地改写，零迁移）。
        /// </summary>
        /// <param name="entity">实体句柄。</param>
        /// <param name="relationType">关系类型。</param>
        /// <param name="target">目标实体。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation AddRelation(Entity entity, RelationType relationType, Entity target)
            => GetEntityComponentOperation(entity).AddRelation(relationType, target);

        /// <summary>
        /// 向实体添加或覆盖泛型关系目标。
        /// </summary>
        /// <typeparam name="T">关系类型的结构体类型。</typeparam>
        /// <param name="entity">实体句柄。</param>
        /// <param name="target">目标实体。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation AddRelation<T>(Entity entity, Entity target) where T : struct
            => AddRelation(entity, RelationType.Create<T>(), target);

        /// <summary>
        /// 从实体移除关系类型（存在时迁移到移除该关系类型后的 Archetype）。
        /// </summary>
        /// <param name="entity">实体句柄。</param>
        /// <param name="relationType">关系类型。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation RemoveRelation(Entity entity, RelationType relationType)
            => GetEntityComponentOperation(entity).RemoveRelation(relationType);

        /// <summary>
        /// 从实体移除泛型关系类型。
        /// </summary>
        /// <typeparam name="T">关系类型的结构体类型。</typeparam>
        /// <param name="entity">实体句柄。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation RemoveRelation<T>(Entity entity) where T : struct
            => RemoveRelation(entity, RelationType.Create<T>());

        /// <summary>
        /// 尝试获取实体指定关系类型的目标实体。 目标实体可能已被销毁（悬挂），调用方应使用 <see cref="IsAlive" /> 校验。
        /// </summary>
        /// <param name="entity">实体句柄。</param>
        /// <param name="relationType">关系类型。</param>
        /// <param name="target">输出目标实体。</param>
        /// <returns>实体存在该关系类型且读取成功返回 true；否则返回 false。</returns>
        public bool TryGetRelationTarget(Entity entity, RelationType relationType, out Entity target)
        {
            target = default;
            if (!EManager.TryGetArchetype(entity, out var archetype, out int archetypeIndex) || archetype == null)
                return false;

            return archetype.TryGetRelationTarget(relationType, archetypeIndex, out target);
        }

        /// <summary>
        /// 尝试获取实体指定泛型关系类型的目标实体。
        /// </summary>
        /// <typeparam name="T">关系类型的结构体类型。</typeparam>
        /// <param name="entity">实体句柄。</param>
        /// <param name="target">输出目标实体。</param>
        /// <returns>实体存在该关系类型且读取成功返回 true；否则返回 false。</returns>
        public bool TryGetRelationTarget<T>(Entity entity, out Entity target) where T : struct
            => TryGetRelationTarget(entity, RelationType.Create<T>(), out target);

        /// <summary>
        /// 查询指定关系类型下目标为 <paramref name="target" /> 的全部实体（按目标索引筛选）。
        /// </summary>
        /// <param name="relationType">关系类型。</param>
        /// <param name="target">目标实体。</param>
        /// <returns>按目标过滤后的实体枚举器。</returns>
        public RelationTargetEntityEnumerator GetEntitiesWithRelation(RelationType relationType, Entity target)
        {
            ThrowIfNotMainThread();
            return EManager.GetEntitiesWithRelation(relationType, target);
        }

        /// <summary>
        /// 查询指定泛型关系类型下目标为 <paramref name="target" /> 的全部实体。
        /// </summary>
        /// <typeparam name="T">关系类型的结构体类型。</typeparam>
        /// <param name="target">目标实体。</param>
        /// <returns>按目标过滤后的实体枚举器。</returns>
        public RelationTargetEntityEnumerator GetEntitiesWithRelation<T>(Entity target) where T : struct
            => GetEntitiesWithRelation(RelationType.Create<T>(), target);

        /// <summary>
        /// 判断当前世界是否有指定类型的关系指向目标实体，不返回来源实体。
        /// </summary>
        /// <param name="relationType">要检查的关系类型。</param>
        /// <param name="target">关系指向的完整目标实体。</param>
        /// <returns>至少有一条匹配关系时返回 true，否则返回 false。</returns>
        public bool HasIncomingRelation(RelationType relationType, Entity target)
        {
            ThrowIfNotMainThread();
            return EManager.HasIncomingRelation(relationType, target);
        }

        /// <summary>
        /// 按泛型关系类型判断是否有实体指向指定目标。
        /// </summary>
        /// <typeparam name="T">关系类型对应的结构体。</typeparam>
        /// <param name="target">关系指向的完整目标实体。</param>
        /// <returns>至少有一条匹配关系时返回 true，否则返回 false。</returns>
        public bool HasIncomingRelation<T>(Entity target) where T : struct
            => HasIncomingRelation(RelationType.Create<T>(), target);

        /// <summary>
        /// 枚举指向指定目标的来源及它们之间的关系；遍历期间不得修改结构。
        /// </summary>
        public IncomingRelationEnumerator GetIncomingRelations(Entity target)
        {
            ThrowIfNotMainThread();
            return EManager.GetIncomingRelations(target);
        }

        /// <summary>
        /// 枚举指定来源实体指向的全部关系及其目标；遍历期间不得修改结构。
        /// </summary>
        /// <param name="source">关系来源实体。</param>
        /// <returns>正向关系枚举器；来源无有效关系时为空。</returns>
        public OutgoingRelationEnumerator GetOutgoingRelations(Entity source)
        {
            ThrowIfNotMainThread();
            return EManager.GetOutgoingRelations(source);
        }

        /// <summary>
        /// 直接读取从来源指向目标的全部关系；没有关系时返回 false 和空掩码。
        /// </summary>
        public bool TryGetRelations(Entity source, Entity target, out RelationMask relations)
        {
            ThrowIfNotMainThread();
            return EManager.TryGetRelations(source, target, out relations);
        }

        /// <summary>
        /// 返回对同一目标同时命中全部指定关系的来源实体；空掩码不返回结果。
        /// </summary>
        public RelationTargetEntityEnumerator GetEntitiesWithAllRelations(RelationMask relations, Entity target)
        {
            ThrowIfNotMainThread();
            return EManager.GetEntitiesWithAllRelations(relations, target);
        }

        /// <summary>
        /// 创建实体并设置指向存活实体的关系。
        /// </summary>
        /// <typeparam name="T">关系类型的结构体类型。</typeparam>
        /// <param name="target">目标实体。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntityWithRelation<T>(Entity target) where T : struct
            => EManager.CreateWithRelation(this, RelationType.Create<T>(), target);

        /// <summary>
        /// 返回所有「任一关系类型的目标实体等于 <paramref name="entity" />」的存活实体（子实体）的零堆结构体枚举器。 显式保留的悬挂关系也会被枚举。 遍历期间不可执行结构变更。
        /// </summary>
        /// <param name="entity">目标实体。</param>
        /// <returns>子实体枚举器。</returns>
        public ChildrenEntityEnumerator GetChildren(Entity entity)
        {
            ThrowIfNotMainThread();
            return EManager.GetChildren(entity);
        }
    }
}