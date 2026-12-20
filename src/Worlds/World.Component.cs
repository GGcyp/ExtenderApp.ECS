using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// CurrentWorld 的组件相关 API 的局部实现。 提供对实体组件的便捷操作接口（获取/设置/添加/移除），这些方法均在主线程执行并内联转发到低层 EntityComponentOperation。
    /// </summary>
    public partial class World
    {
        #region EntityComponentOperation

        /// <summary>
        /// 在指定实体上设置或覆盖某个组件的值并返回一个可用于链式操作的 EntityComponentOperation。 若实体或组件列不存在会抛出异常。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <param name="component">要写入的组件值。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation SetComponent<T>(Entity entity, T component)
            => GetEntityComponentOperation(entity).SetComponent(component);

        /// <summary>
        /// 获取指定实体的组件值。 若对应组件不存在则抛出异常。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <returns>指定组件的值。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetComponent<T>(Entity entity)
            => GetEntityComponentOperation(entity).GetComponent<T>();

        /// <summary>
        /// 获取指定实体的组件值（带存在性检查）。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <param name="value">输出参数，用于返回组件值。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation GetComponent<T>(Entity entity, out T value)
            => GetEntityComponentOperation(entity).GetComponent<T>(out value);

        /// <summary>
        /// 向指定实体添加一个组件（若已存在则覆盖）。 可能会触发实体从一个 Archetype 迁移到另一个 Archetype。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <param name="component">要添加的组件值。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation AddComponent<T>(Entity entity, T component)
            => GetEntityComponentOperation(entity).AddComponent(component);

        /// <summary>
        /// 添加缺失组件或更新已有组件的值。
        /// </summary>
        /// <typeparam name="T">要添加或更新的组件类型。</typeparam>
        /// <param name="entity">要操作的实体。</param>
        /// <param name="component">要写入的组件数据。</param>
        /// <returns>用于继续操作同一实体组件的结构体。</returns>
        public EntityComponentOperation AddOrSetComponent<T>(Entity entity, T component)
            => GetEntityComponentOperation(entity).AddOrSetComponent(component);

        /// <summary>
        /// 向指定实体添加一个组件。 可能会触发实体从一个 Archetype 迁移到另一个 Archetype。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation AddComponent<T>(Entity entity)
            => GetEntityComponentOperation(entity).AddComponent<T>();

        /// <summary>
        /// 从指定实体移除某个组件（若存在）。 可能会触发实体从一个 Archetype 迁移到另一个 Archetype。
        /// </summary>
        /// <typeparam name="T">要移除的组件类型。</typeparam>
        /// <param name="entity">目标实体句柄。</param>
        /// <returns>用于链式调用的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation RemoveComponent<T>(Entity entity)
            => GetEntityComponentOperation(entity).RemoveComponent<T>();

        /// <summary>
        /// 创建一个指向指定实体的轻量 EntityComponentOperation 实例（内部使用）。
        /// </summary>
        /// <param name="entity">目标实体句柄。</param>
        /// <returns>初始化的 <see cref="EntityComponentOperation" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityComponentOperation GetEntityComponentOperation(Entity entity)
            => new EntityComponentOperation(this, entity);

        #endregion EntityComponentOperation

        #region ArchetypeChunBuilder

        /// <summary>
        /// 获取一个新的 ArchetypeBuilder 实例，用于构建 ArchetypeChunk。 该 Builder 内部持有对当前 CurrentWorld 的 AManager 的引用，允许用户通过链式调用添加或移除组件和关系来定义 ArchetypeChunk 的结构。
        /// 生成的 ArchetypeChunk 可用于批量创建实体或迁移实体到新结构。 该方法在主线程执行并内联以最大化性能。
        /// </summary>
        /// <returns>返回一个 <see cref="ArchetypeBuilder" /> 实例</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ArchetypeBuilder CreateArchetypeChunkBuilder()
            => new(AManager);

        #endregion ArchetypeChunBuilder

        #region WorldComponent

        /// <summary>
        /// 将指定类型的世界组件写入世界（创建或覆盖）。每种类型一个世界级单例值，跨系统共享全局状态。 写入操作仅允许在主线程执行。
        /// </summary>
        /// <typeparam name="T">世界组件的值类型（struct）。</typeparam>
        /// <param name="value">要写入的世界组件值（按 in 传递以避免不必要拷贝）。</param>
        /// <remarks>建议在主线程的确定性同步点（例如每帧开始、系统组边界或帧末）进行更新， 以便并行系统在整个阶段内读取到一致的快照数据。</remarks>
        public void SetWorldComponent<T>(in T value)
        {
            ThrowIfStructuralChangeForbidden();
            WCManager.Set(value);
        }

        /// <summary>
        /// 尝试读取指定类型的世界组件值。
        /// </summary>
        /// <typeparam name="T">世界组件的值类型（struct）。</typeparam>
        /// <param name="value">当返回 true 时输出对应的世界组件值；若返回 false 则为默认值。</param>
        /// <returns>若存在则返回 true；否则返回 false。</returns>
        /// <remarks>读取为线程安全的只读操作，可在任意线程调用（前提是写入仅在主线程）。</remarks>
        public bool TryGetWorldComponent<T>(out T value)
        => WCManager.TryGet(out value);

        /// <summary>
        /// 获取指定类型的世界组件值（若不存在则抛出异常）。
        /// </summary>
        /// <typeparam name="T">世界组件的值类型（struct）。</typeparam>
        /// <returns>存在的世界组件值。</returns>
        /// <exception cref="KeyNotFoundException">当指定类型的世界组件不存在时抛出。</exception>
        public T GetWorldComponent<T>()
            => WCManager.Get<T>();

        /// <summary>
        /// 判断世界中是否存在指定类型的世界组件。
        /// </summary>
        /// <typeparam name="T">世界组件的值类型（struct）。</typeparam>
        /// <returns>存在则返回 true；否则返回 false。</returns>
        public bool HasWorldComponent<T>()
            => WCManager.Has<T>();

        /// <summary>
        /// 从世界中移除指定类型的世界组件（仅主线程允许）。
        /// </summary>
        /// <typeparam name="T">世界组件的值类型（struct）。</typeparam>
        /// <returns>若世界组件存在并成功移除则返回 true；否则返回 false。</returns>
        /// <remarks>移除操作会回收底层存储，应在主线程的同步点执行。</remarks>
        public bool RemoveWorldComponent<T>()
        {
            ThrowIfStructuralChangeForbidden();
            return WCManager.Remove<T>();
        }

        /// <summary>
        /// 尝试新增一个世界组件（若已存在则返回 false）。
        /// </summary>
        /// <param name="value">要添加的世界组件值（按 in 传递以避免不必要拷贝）。</param>
        public bool TryAddWorldComponent<T>(in T value)
        {
            ThrowIfStructuralChangeForbidden();
            return WCManager.TryAddComponent(value);
        }

        /// <summary>
        /// 新增一个世界组件；若已存在则抛出异常。
        /// </summary>
        /// <param name="value">要添加的世界组件值（按 in 传递以避免不必要拷贝）。</param>
        public void AddWorldComponent<T>(in T value)
        {
            ThrowIfStructuralChangeForbidden();
            if (!WCManager.TryAddComponent(value))
                throw new InvalidOperationException($"World component of type {typeof(T)} already exists.");
        }

        /// <summary>
        /// 尝试更新已存在的世界组件（若不存在则返回 false）。
        /// </summary>
        /// <param name="value">要更新的世界组件值（按 in 传递以避免不必要拷贝）。</param>
        public bool TryUpdateWorldComponent<T>(in T value)
        {
            ThrowIfStructuralChangeForbidden();
            return WCManager.TrySetComponent(value);
        }

        /// <summary>
        /// 更新已存在的世界组件；若不存在则抛出异常。
        /// </summary>
        /// <param name="value">要更新的世界组件值（按 in 传递以避免不必要拷贝）。</param>
        public void UpdateWorldComponent<T>(in T value)
        {
            ThrowIfStructuralChangeForbidden();
            if (!WCManager.TrySetComponent(value))
                throw new KeyNotFoundException($"World component of type {typeof(T)} does not exist.");
        }

        /// <summary>
        /// 已废弃：请使用 <see cref="SetWorldComponent{T}(in T)" />。旧名 SharedComponent 与主流 ECS 中按值分组的 SharedComponent 语义冲突。
        /// </summary>
        [Obsolete("请改用 SetWorldComponent。")]
        public void SetSharedComponent<T>(in T value) => SetWorldComponent(value);

        /// <summary>
        /// 已废弃：请使用 <see cref="TryGetWorldComponent{T}(out T)" />。
        /// </summary>
        [Obsolete("请改用 TryGetWorldComponent。")]
        public bool TryGetSharedComponent<T>(out T value) => TryGetWorldComponent(out value);

        /// <summary>
        /// 已废弃：请使用 <see cref="GetWorldComponent{T}" />。
        /// </summary>
        [Obsolete("请改用 GetWorldComponent。")]
        public T GetSharedComponent<T>() => GetWorldComponent<T>();

        /// <summary>
        /// 已废弃：请使用 <see cref="HasWorldComponent{T}" />。
        /// </summary>
        [Obsolete("请改用 HasWorldComponent。")]
        public bool HasSharedComponent<T>() => HasWorldComponent<T>();

        /// <summary>
        /// 已废弃：请使用 <see cref="RemoveWorldComponent{T}" />。
        /// </summary>
        [Obsolete("请改用 RemoveWorldComponent。")]
        public bool RemoveSharedComponent<T>() => RemoveWorldComponent<T>();

        /// <summary>
        /// 已废弃：请使用 <see cref="TryAddWorldComponent{T}(in T)" />。
        /// </summary>
        [Obsolete("请改用 TryAddWorldComponent。")]
        public bool TryAddSharedComponent<T>(in T value) => TryAddWorldComponent(value);

        /// <summary>
        /// 已废弃：请使用 <see cref="AddWorldComponent{T}(in T)" />。
        /// </summary>
        [Obsolete("请改用 AddWorldComponent。")]
        public void AddSharedComponent<T>(in T value) => AddWorldComponent(value);

        /// <summary>
        /// 已废弃：请使用 <see cref="TryUpdateWorldComponent{T}(in T)" />。
        /// </summary>
        [Obsolete("请改用 TryUpdateWorldComponent。")]
        public bool TryUpdateSharedComponent<T>(in T value) => TryUpdateWorldComponent(value);

        /// <summary>
        /// 已废弃：请使用 <see cref="UpdateWorldComponent{T}(in T)" />。
        /// </summary>
        [Obsolete("请改用 UpdateWorldComponent。")]
        public void UpdateSharedComponent<T>(in T value) => UpdateWorldComponent(value);

        #endregion WorldComponent
    }
}