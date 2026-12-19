using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// CurrentWorld 的实体相关 API 的局部实现。 提供实体的创建与销毁操作，并在主线程上执行安全检查。
    /// </summary>
    public partial class World
    {
        #region Create

        /// <summary>
        /// 使用指定组件掩码创建一个实体，并返回实体句柄。
        /// </summary>
        /// <param name="mask">组件掩码，表示实体要包含的组件集合。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity(ComponentMask mask)
        {
            ThrowIfStructuralChangeForbidden();
            if (mask.IsEmpty)
                throw new ArgumentException("组件掩码不能为空；无组件实体请使用 CreateEntity()。", nameof(mask));

            Archetype archetype = AManager.GetOrCreateArchetype(mask);
            return EManager.CreateEntity(archetype);
        }

        /// <summary>
        /// 使用本世界中仅包含组件的原型创建实体。关系需要另行指定存活的目标。
        /// </summary>
        /// <param name="archetype">目标 Archetype。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity(Archetype archetype)
        {
            ThrowIfStructuralChangeForbidden();
            ArgumentNullException.ThrowIfNull(archetype, nameof(archetype));
            ObjectDisposedException.ThrowIf(archetype.IsDisposed, archetype);

            if (!archetype.BelongsTo(this))
                throw new ArgumentException("原型不属于当前世界。", nameof(archetype));
            if (!archetype.RelationTypes.IsEmpty)
                throw new ArgumentException("含关系的原型缺少目标。请使用 CreateEntityWithRelation 或创建实体后调用 AddRelation。", nameof(archetype));
            return CreateEntityPrivate(archetype);
        }

        /// <summary>
        /// 内部实体创建入口：在已解析到目标 Archetype 后创建实体。
        /// </summary>
        /// <param name="archetype">目标 Archetype。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Entity CreateEntityPrivate(Archetype archetype)
        {
            return EManager.CreateEntity(archetype);
        }

        /// <summary>
        /// 创建一个不带组件的空实体，并返回其句柄。
        /// </summary>
        /// <returns>新创建的空实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity()
        {
            ThrowIfStructuralChangeForbidden();
            return EManager.CreateEntity();
        }

        /// <summary>
        /// 批量创建实体并写入到指定跨度。
        /// </summary>
        /// <param name="entities">用于接收创建结果的实体跨度。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CreateEntity(Span<Entity> entities)
        {
            ThrowIfStructuralChangeForbidden();
            if (entities.IsEmpty)
                return;
            EManager.CreateEntity(entities);
        }

        /// <summary>
        /// 批量创建实体并写入指定数组。该重载避免 Entity[] 直接传参时命中泛型单组件重载被当作组件使用。
        /// </summary>
        /// <param name="entities">用于接收创建结果的实体数组。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CreateEntity(Entity[] entities)
        {
            ThrowIfStructuralChangeForbidden();
            CreateEntity(entities.AsSpan());
        }

        /// <summary>
        /// 创建一个仅包含单个组件的实体，并写入该组件初始值。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="component">组件初始值。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T>(T component)
        {
            ThrowIfStructuralChangeForbidden();

            Archetype archetype = AManager.GetOrCreateArchetype(ComponentType.Create<T>());
            var entity = CreateEntityPrivate(archetype);
            SetComponent(entity, component);
            return entity;
        }

        /// <summary>
        /// 创建一个包含两个组件的实体，并写入组件初始值。
        /// </summary>
        /// <typeparam name="T1">组件类型 1。</typeparam>
        /// <typeparam name="T2">组件类型 2。</typeparam>
        /// <param name="component1">组件 1 初始值。</param>
        /// <param name="component2">组件 2 初始值。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T1, T2>(T1 component1, T2 component2)
        {
            ThrowIfStructuralChangeForbidden();
            ComponentMask mask = new()
            {
                ComponentType.Create<T1>(),
                ComponentType.Create<T2>()
            };

            Archetype archetype = AManager.GetOrCreateArchetype(mask);
            var entity = CreateEntityPrivate(archetype);
            SetComponent(entity, component1)
                .SetComponent(component2);
            return entity;
        }

        /// <summary>
        /// 创建一个包含三个组件的实体，并写入组件初始值。
        /// </summary>
        /// <typeparam name="T1">组件类型 1。</typeparam>
        /// <typeparam name="T2">组件类型 2。</typeparam>
        /// <typeparam name="T3">组件类型 3。</typeparam>
        /// <param name="component1">组件 1 初始值。</param>
        /// <param name="component2">组件 2 初始值。</param>
        /// <param name="component3">组件 3 初始值。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T1, T2, T3>(T1 component1, T2 component2, T3 component3)
        {
            ThrowIfStructuralChangeForbidden();
            ComponentMask mask = new()
            {
                ComponentType.Create<T1>(),
                ComponentType.Create<T2>(),
                ComponentType.Create<T3>(),
            };

            Archetype archetype = AManager.GetOrCreateArchetype(mask);
            var entity = CreateEntityPrivate(archetype);
            SetComponent(entity, component1)
                .SetComponent(component2)
                .SetComponent(component3);
            return entity;
        }

        /// <summary>
        /// 创建一个包含四个组件的实体，并写入组件初始值。
        /// </summary>
        /// <typeparam name="T1">组件类型 1。</typeparam>
        /// <typeparam name="T2">组件类型 2。</typeparam>
        /// <typeparam name="T3">组件类型 3。</typeparam>
        /// <typeparam name="T4">组件类型 4。</typeparam>
        /// <param name="component1">组件 1 初始值。</param>
        /// <param name="component2">组件 2 初始值。</param>
        /// <param name="component3">组件 3 初始值。</param>
        /// <param name="component4">组件 4 初始值。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T1, T2, T3, T4>(T1 component1, T2 component2, T3 component3, T4 component4)
        {
            ThrowIfStructuralChangeForbidden();
            ComponentMask mask = new()
            {
                ComponentType.Create<T1>(),
                ComponentType.Create<T2>(),
                ComponentType.Create<T3>(),
                ComponentType.Create<T4>(),
            };

            Archetype archetype = AManager.GetOrCreateArchetype(mask);
            var entity = CreateEntityPrivate(archetype);
            SetComponent(entity, component1)
                .SetComponent(component2)
                .SetComponent(component3)
                .SetComponent(component4);
            return entity;
        }

        /// <summary>
        /// 创建一个包含五个组件的实体，并写入组件初始值。
        /// </summary>
        /// <typeparam name="T1">组件类型 1。</typeparam>
        /// <typeparam name="T2">组件类型 2。</typeparam>
        /// <typeparam name="T3">组件类型 3。</typeparam>
        /// <typeparam name="T4">组件类型 4。</typeparam>
        /// <typeparam name="T5">组件类型 5。</typeparam>
        /// <param name="component1">组件 1 初始值。</param>
        /// <param name="component2">组件 2 初始值。</param>
        /// <param name="component3">组件 3 初始值。</param>
        /// <param name="component4">组件 4 初始值。</param>
        /// <param name="component5">组件 5 初始值。</param>
        /// <returns>新创建的实体句柄。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T1, T2, T3, T4, T5>(T1 component1, T2 component2, T3 component3, T4 component4, T5 component5)
        {
            ThrowIfStructuralChangeForbidden();
            ComponentMask mask = new()
            {
                ComponentType.Create<T1>(),
                ComponentType.Create<T2>(),
                ComponentType.Create<T3>(),
                ComponentType.Create<T4>(),
                ComponentType.Create<T5>(),
            };

            Archetype archetype = AManager.GetOrCreateArchetype(mask);
            var entity = CreateEntityPrivate(archetype);
            SetComponent(entity, component1)
                .SetComponent(component2)
                .SetComponent(component3)
                .SetComponent(component4)
                .SetComponent(component5);
            return entity;
        }

        #endregion Create

        #region Destroy

        /// <summary>
        /// 判断实体句柄在当前世界中是否仍然有效。
        /// </summary>
        public bool IsAlive(Entity entity) => !IsDisposed && EManager.IsAlive(entity);

        /// <summary>
        /// 按关系策略销毁实体。未配置策略的关系默认解除。
        /// </summary>
        public void DestroyEntity(Entity entity) => DestroyEntity(entity, false);

        /// <summary>
        /// 按关系策略销毁实体。cascade 为 true 时，未配置策略的关系也级联销毁。
        /// </summary>
        public void DestroyEntity(Entity entity, bool cascade)
            => EManager.Destroy(this, new ReadOnlySpan<Entity>(in entity), cascade);

        /// <summary>
        /// 按关系策略批量销毁实体。
        /// </summary>
        public void DestroyEntity(ReadOnlySpan<Entity> entities) => DestroyEntity(entities, false);

        /// <summary>
        /// 按关系策略批量销毁实体。显式注册的策略优先于 cascade。
        /// </summary>
        public void DestroyEntity(ReadOnlySpan<Entity> entities, bool cascade)
            => EManager.Destroy(this, entities, cascade);

        #endregion Destroy

        #region Count

        /// <summary>
        /// 获取当前世界内存活的实体总数。
        /// </summary>
        /// <returns>当前存活实体总数。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetEntityCount() => EManager.GetAliveEntityCount();

        #endregion Count

        #region ComponentLookup

        /// <summary>
        /// 获取指定实体的组件访问器，用于直接访问和修改实体的组件数据。 该方法会执行安全检查，确保实体有效且未销毁。
        /// </summary>
        /// <param name="entity">指定实体句柄。</param>
        /// <returns>返回实体的组件访问器。</returns>
        /// <exception cref="Exception">当实体无效或已销毁时抛出异常。</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentLookup GetEntityComponentLookup(Entity entity)
        {
            if (EManager.TryGetArchetype(entity, out var archetype, out int archetypeIndex) &&
               (archetype?.TryGetComponentHandle(archetypeIndex, out var handle) ?? false))
            {
                return new(handle, OwnerThreadId);
            }

            throw new Exception("未找到实体的组件句柄，可能实体无效或已销毁。");
        }

        #endregion ComponentLookup
    }
}