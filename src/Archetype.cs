using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Components;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Worlds;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// 表示具有相同组件签名的一组实体集合（原型）。 一个 <see cref="Archetype" /> 通过 <see cref="ArchetypeChunkManager" /> 管理各组件列对应的块数据。
    /// </summary>
    [DebuggerDisplay("{ToString()}")]
    public sealed class Archetype : DisposableObject, IEquatable<Archetype>
    {
        /// <summary>
        /// 当前 Archetype 所属世界的版本管理器。
        /// </summary>
        private readonly StructureVersionManager _svManager;

        /// <summary>
        /// 当前 Archetype 的组件掩码。
        /// </summary>
        private readonly ComponentMask componentMask;

        /// <summary>
        /// 组件列块管理器。
        /// </summary>
        private readonly ArchetypeChunkManager _chunkManager;

        /// <summary>
        /// 获取当前 Archetype 中的实体分段信息列表。每个分段信息包含一个实体数组和对应的全局索引范围，用于快速定位和访问 Archetype 中的实体数据。
        /// </summary>
        internal ArchetypeEntitySegmentInfoList Entities => _chunkManager.Entities;

        /// <summary>
        /// 当前 Archetype 的关系掩码。
        /// </summary>
        private RelationMask relationMask;

        /// <summary>
        /// 关系目标列在块管理器中的起始列索引。 关系目标以行内列存储（每关系类型一列，元素类型为 <see cref="Entity" />），位于组件列之后。
        /// </summary>
        private readonly int _relationColumnStart;

        /// <summary>
        /// 获取当前 Archetype 的组件掩码只读引用。
        /// </summary>
        public ref readonly ComponentMask ComponentMask => ref componentMask;

        /// <summary>
        /// 当前 Archetype 的关系掩码只读引用。
        /// </summary>
        public ref readonly RelationMask RelationTypes => ref relationMask;

        /// <summary>
        /// 当前 Archetype 的实体数量。
        /// </summary>
        public int EntityCount { get; private set; }

        /// <summary>
        /// 当前 Archetype 的组件列数量。
        /// </summary>
        public int ComponentCount => _chunkManager.ChunkHeadCount;

        /// <summary>
        /// 当前原型的分段数量。每个分段对应一个实体数组和全局索引范围，用于快速定位和访问 Archetype 中的实体数据。
        /// </summary>
        public int ChunkCount => Entities.Count;

        /// <summary>
        /// 初始化 <see cref="Archetype" /> 的新实例。
        /// </summary>
        /// <param name="providers">按列排列的块提供器数组（组件列在前，关系目标列在后）。</param>
        /// <param name="componentTypes">当前 Archetype 对应的组件掩码。</param>
        /// <param name="relationTypes">当前 Archetype 对应的关系掩码。</param>
        /// <param name="structureVersionManager">结构版本管理器。</param>
        internal Archetype(ArchetypeChunkProvider[] providers, ComponentMask componentTypes, RelationMask relationTypes, StructureVersionManager structureVersionManager)
        {
            _svManager = structureVersionManager;
            _chunkManager = new(providers, structureVersionManager);
            componentMask = componentTypes;
            relationMask = relationTypes;
            _relationColumnStart = componentTypes.ComponentCount;
        }

        /// <summary>
        /// 判断原型是否属于指定世界。
        /// </summary>
        internal bool BelongsTo(World world) => ReferenceEquals(_svManager, world.SVManager);

        #region Relation

        /// <summary>
        /// 读取指定实体行上某关系类型的目标实体。 目标值以行内列存储，同表内不同实体的目标互不影响。
        /// </summary>
        /// <param name="relationType">关系类型。</param>
        /// <param name="globalIndex">实体在 Archetype 内的全局索引。</param>
        /// <param name="target">输出目标实体。</param>
        /// <returns>关系类型存在且读取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetRelationTarget(RelationType relationType, int globalIndex, out Entity target)
        {
            target = default;
            if (!relationMask.On(relationType))
                return false;

            int columnIndex = _relationColumnStart + GetRelationColumnOffset(relationType);
            if (!_chunkManager.TryFindChunkForGlobalIndex(columnIndex, globalIndex, out var chunk, out int localIndex) ||
                chunk is not ArchetypeChunk<Entity> typedChunk)
                return false;

            target = typedChunk.GetComponent(localIndex);
            return true;
        }

        /// <summary>
        /// 写入指定实体行上某关系类型的目标实体（原地改写，零迁移）。
        /// </summary>
        /// <param name="relationType">关系类型。</param>
        /// <param name="globalIndex">实体在 Archetype 内的全局索引。</param>
        /// <param name="target">目标实体。</param>
        /// <returns>关系类型存在且写入成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TrySetRelationTarget(RelationType relationType, int globalIndex, Entity target)
        {
            if (!relationMask.On(relationType))
                return false;

            int columnIndex = _relationColumnStart + GetRelationColumnOffset(relationType);
            if (!_chunkManager.TryFindChunkForGlobalIndex(columnIndex, globalIndex, out var chunk, out int localIndex) ||
                chunk is not ArchetypeChunk<Entity> typedChunk)
                return false;

            typedChunk.SetComponent(localIndex, target);
            typedChunk.Version = _svManager.StructureVersion;
            return true;
        }

        /// <summary>
        /// 计算关系类型在关系列区中的列偏移（掩码中低于该位的已设置位数）。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int GetRelationColumnOffset(RelationType relationType)
            => BitOperations.PopCount(relationMask.RawValue & ((1UL << relationType.TypeIndex) - 1));

        /// <summary>
        /// 按全局索引获取行上的实体句柄。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetEntityAt(int globalIndex, out Entity entity)
        {
            entity = default;
            if (!_chunkManager.Entities.TryFindLocalIndexForGlobalIndex(globalIndex, out int localIndex, out int chunkIndex))
                return false;

            entity = _chunkManager.Entities.Span[chunkIndex].Entities[localIndex];
            return true;
        }

        /// <summary>
        /// 判断本原型所有非空组件列的块列表是否与实体段列表一一对齐（数量一致）。SkipUnchanged 的按段过滤仅在对齐原型上启用，否则列与实体行会错位。
        /// </summary>
        internal bool AreColumnsAlignedWithEntities()
        {
            var mask = ComponentMask;
            var entities = Entities;
            foreach (var componentType in mask)
            {
                if (componentType.IsEmptyComponent)
                    continue;

                if (!mask.TryGetEncodedPosition(componentType, out int column) ||
                    !TryGetChunkList(column, out var chunkList) ||
                    chunkList == null ||
                    chunkList.Count != entities.Count)
                    return false;
            }

            return true;
        }

        #endregion Relation

        #region AddEntity

        /// <summary>
        /// 向当前 Archetype 添加实体，并返回分配到的全局索引。
        /// </summary>
        /// <param name="entity">要添加的实体。</param>
        /// <returns>返回添加后的在当前原型内的全局索引。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int AddEntity(Entity entity)
        {
            _chunkManager.AddEntity(entity, out var globalIndex);
            EntityCount++;
            return globalIndex;
        }

        /// <summary>
        /// 批量向当前 Archetype 添加实体。
        /// </summary>
        /// <param name="entities">要添加的实体集合。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void AddEntityRange(Span<Entity> entities, Span<int> globalIndexSpan)
        {
            _chunkManager.AddEntityRange(entities, globalIndexSpan);
            EntityCount += entities.Length;
        }

        #endregion AddEntity

        #region RemoveEntity

        /// <summary>
        /// 尝试移除指定全局索引处的实体。
        /// </summary>
        /// <param name="globalIndex">要移除的实体全局索引。</param>
        /// <param name="changedEntity">若触发尾部交换，返回被移动的实体；否则为 <see cref="Entity.Empty" />。</param>
        /// <returns>移除成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryRemoveEntity(int globalIndex, out Entity changedEntity)
        {
            if (!_chunkManager.TryRemove(globalIndex, out var removedHandle, out changedEntity))
                return false;

            removedHandle?.Return();
            EntityCount--;

            if (Settings.TryCanRemoveEmptySegmentsSize(_chunkManager.ChunkHeadCount, EntityCount))
                _chunkManager.CompactTrailingStorageAfterRemovals();
            return true;
        }

        /// <summary>
        /// 批量尝试移除指定全局索引集合中的实体。
        /// </summary>
        /// <param name="globalIndices">要移除的实体全局索引集合。</param>
        /// <param name="removedHandles">输出被移除实体的组件句柄集合。</param>
        /// <param name="changedEntities">若发生尾部交换，输出被移动实体集合。</param>
        /// <param name="changedHandles">若发生尾部交换，输出被移动实体的组件句柄集合。</param>
        /// <returns>全部移除成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryRemoveEntityRange(Span<int> globalIndices, Span<ComponentHandle?> removedHandles, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            if (_chunkManager.TryRemoveRange(globalIndices, removedHandles, changedEntities, changedHandles))
            {
                EntityCount -= globalIndices.Length;
                if (Settings.TryCanRemoveEmptySegmentsSize(_chunkManager.ChunkHeadCount, EntityCount))
                    _chunkManager.CompactTrailingStorageAfterRemovals();

                return true;
            }
            return false;
        }

        /// <summary>
        /// 批量尝试移除指定全局索引集合中的实体。
        /// </summary>
        /// <param name="globalIndices">要移除的实体全局索引集合。</param>
        /// <param name="changedEntities">若发生尾部交换，输出被移动实体集合。</param>
        /// <param name="changedHandles">若发生尾部交换，输出被移动实体的组件句柄集合。</param>
        /// <returns>全部移除成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryRemoveEntityRange(Span<int> globalIndices, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            if (_chunkManager.TryRemoveRange(globalIndices, changedEntities, changedHandles))
            {
                EntityCount -= globalIndices.Length;
                if (Settings.TryCanRemoveEmptySegmentsSize(_chunkManager.ChunkHeadCount, EntityCount))
                    _chunkManager.CompactTrailingStorageAfterRemovals();

                return true;
            }
            return false;
        }

        #endregion RemoveEntity

        #region Chunk

        /// <summary>
        /// 尝试获取指定组件类型和实体全局索引对应的块和局部索引。
        /// </summary>
        /// <param name="type">指定组件类型。</param>
        /// <param name="globalIndex">指定全局索引。</param>
        /// <param name="chunk">指定块。</param>
        /// <param name="localIndex">指定本地索引。</param>
        /// <returns>如果成功返回true，否则返回false</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetChunk(ComponentType type, int globalIndex, [NotNullWhen(true)] out ArchetypeChunk chunk, out int localIndex)
        {
            chunk = default!;
            localIndex = -1;
            if (!ComponentMask.TryGetEncodedPosition(type, out int pos))
                return false;

            return TryGetChunk(pos, globalIndex, out chunk, out localIndex);
        }

        /// <summary>
        /// 尝试获取指定组件列索引和实体全局索引对应的块和局部索引。
        /// </summary>
        /// <param name="cloumn">指定列索引。</param>
        /// <param name="globalIndex">指定全局索引。</param>
        /// <param name="chunk">指定块。</param>
        /// <param name="localIndex">指定本地索引。</param>
        /// <returns>如果成功返回true，否则返回false</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetChunk(int cloumn, int globalIndex, [NotNullWhen(true)] out ArchetypeChunk chunk, out int localIndex)
            => _chunkManager.TryFindChunkForGlobalIndex(cloumn, globalIndex, out chunk, out localIndex);

        /// <summary>
        /// 尝试按列索引获取指定组件列的块列表。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="cloumn">组件列索引。</param>
        /// <param name="chunks">输出对应类型的块列表。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetChunkList<T>(int cloumn, [NotNullWhen(true)] out ArchetypeChunkList<T> chunks)
        {
            chunks = default!;
            if (_chunkManager.TryGetChunkListForColumn(cloumn, out var chunkList))
            {
                return (chunks = (chunkList as ArchetypeChunkList<T>)!) != null;
            }
            return false;
        }

        /// <summary>
        /// 尝试按列索引获取指定组件列的块列表（非泛型版本）。
        /// </summary>
        /// <param name="cloumn">组件列索引。</param>
        /// <param name="chunks">输出块列表。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetChunkList(int cloumn, [NotNullWhen(true)] out ArchetypeChunkList chunks)
        {
            chunks = default!;
            return _chunkManager.TryGetChunkListForColumn(cloumn, out chunks);
        }

        /// <summary>
        /// 尝试按列索引获取头块（强类型版本）。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="index">组件列索引。</param>
        /// <param name="component">输出头块。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetHeadChunk<T>(int index, [NotNullWhen(true)] out ArchetypeChunk<T> component)
        {
            component = default!;
            if (TryGetHeadChunk(index, out ArchetypeChunk chunk) && chunk is ArchetypeChunk<T> typedChunk)
            {
                component = typedChunk;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 尝试按列索引获取头块。
        /// </summary>
        /// <param name="index">组件列索引。</param>
        /// <param name="component">输出头块。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetHeadChunk(int index, [NotNullWhen(true)] out ArchetypeChunk component)
        {
            component = default!;
            if (index < 0 || index >= _chunkManager.ChunkHeadCount)
                return false;

            component = _chunkManager.GetHead(index)!;
            return component != null;
        }

        /// <summary>
        /// 尝试按组件类型获取头块。
        /// </summary>
        /// <param name="componentType">组件类型描述。</param>
        /// <param name="component">输出头块。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetHeadChunk(ComponentType componentType, [NotNullWhen(true)] out ArchetypeChunk component)
        {
            component = default!;
            if (!componentMask.TryGetEncodedPosition(componentType, out int index))
                return false;

            if (index < 0 || index >= _chunkManager.ChunkHeadCount)
                return false;

            component = _chunkManager.GetHead(index)!;
            return component != null;
        }

        /// <summary>
        /// 尝试按组件类型获取头块（强类型版本）。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="componentType">组件类型描述。</param>
        /// <param name="component">输出头块。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetHeadChunk<T>(ComponentType componentType, [NotNullWhen(true)] out ArchetypeChunk<T> component)
        {
            return TryGetHeadChunk(componentType, out ArchetypeChunk chunk) && chunk is ArchetypeChunk<T> typedChunk ? (component = typedChunk) != null : (component = default!) != null;
        }

        /// <summary>
        /// 尝试按泛型组件类型获取头块。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="component">输出头块。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetHeadChunk<T>([NotNullWhen(true)] out ArchetypeChunk<T> component)
        {
            return TryGetHeadChunk(ComponentType.Create<T>(), out component);
        }

        #endregion Chunk

        #region SetComponent

        /// <summary>
        /// 设置指定实体索引处的组件值；若失败则抛出异常。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="globalIndex">实体全局索引。</param>
        /// <param name="component">组件值。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetComponent<T>(int globalIndex, T component)
        {
            if (!TrySetComponent(globalIndex, component))
                throw new InvalidOperationException($"未找到指定类型的块更新 {globalIndex} : {typeof(T)}");
        }

        /// <summary>
        /// 尝试设置指定实体索引处的组件值。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="globalIndex">实体全局索引。</param>
        /// <param name="component">组件值。</param>
        /// <returns>设置成功返回 true；否则返回 false。</returns>
        internal bool TrySetComponent<T>(int globalIndex, T component)
        {
            if (!componentMask.TryGetEncodedPosition(ComponentType.Create<T>(), out int columnIndex) ||
                !_chunkManager.TryFindChunkForGlobalIndex(columnIndex, globalIndex, out var chuck, out int localIndex) ||
                chuck is not ArchetypeChunk<T> c)
                return false;

            c.Version = _svManager.StructureVersion;
            c.SetComponent(localIndex, component);
            return true;
        }

        #endregion SetComponent

        #region GetComponent

        /// <summary>
        /// 获取指定实体索引处的组件值；若失败则抛出异常。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="globalIndex">实体全局索引。</param>
        /// <returns>组件值。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal T GetComponent<T>(int globalIndex)
        {
            if (TryGetComponent(globalIndex, out T component))
                return component;

            throw new InvalidOperationException($"未找到指定实例ID组件块更新 {globalIndex} : {typeof(T)}");
        }

        /// <summary>
        /// 尝试读取指定实体索引处的组件值。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="globalIndex">实体全局索引。</param>
        /// <param name="component">输出组件值。</param>
        /// <returns>读取成功返回 true；否则返回 false。</returns>
        internal bool TryGetComponent<T>(int globalIndex, out T component)
        {
            component = default!;
            if (!componentMask.TryGetEncodedPosition(ComponentType.Create<T>(), out int columnIndex) ||
                !_chunkManager.TryFindChunkForGlobalIndex(columnIndex, globalIndex, out var chuck, out int localIndex) ||
                chuck is not ArchetypeChunk<T> c)
                return false;

            component = c.GetComponent(localIndex);
            return true;
        }

        #endregion GetComponent

        #region Copy

        /// <summary>
        /// 将指定实体从当前 Archetype 复制到目标 Archetype 后，再从当前 Archetype 移除。
        /// </summary>
        /// <param name="globalIndex">当前 Archetype 中的实体全局索引。</param>
        /// <param name="newArchetype">目标 Archetype。</param>
        /// <param name="newGlobalIndex">目标 Archetype 中的实体全局索引。</param>
        /// <param name="changedEntity">
        /// 尾部交换时被挪到原迁移行（ <paramref name="globalIndex" />）的实体；无交换则为 <see cref="Entity.Empty" />。含「仅实体表段 swap」与 <see cref="TryRemoveEntity" /> 两种来源。
        /// </param>
        /// <returns>共有列复制完成且旧行移除成功时返回 true，否则返回 false。</returns>
        internal bool TryCopyToAndRemove(int globalIndex, Archetype newArchetype, int newGlobalIndex, out Entity changedEntity)
        {
            const int CopyThreshold = 512;
            changedEntity = Entity.Empty;

            if (newArchetype == null)
                return false;

            // 组件交集 + 关系交集（关系目标列随实体迁移，交集为零时无需列拷贝）
            ulong commonRelations = relationMask.RawValue & newArchetype.relationMask.RawValue;
            int relationIntersectCount = BitOperations.PopCount(commonRelations);
            var sameTypeCount = ComponentMask.GetSameTypeCount(newArchetype.ComponentMask) + relationIntersectCount;
            if (sameTypeCount == 0)
            {
                // 没有共同列也需要从旧 Archetype 移除，否则会残留
                return TryRemoveEntity(globalIndex, out changedEntity);
            }

            if (sameTypeCount <= CopyThreshold)
            {
                Span<int> newIndexSpant = stackalloc int[sameTypeCount];
                Span<int> oldIndexSpant = stackalloc int[sameTypeCount];
                return TryCopyToAndRemove(globalIndex, newArchetype, newGlobalIndex, oldIndexSpant, newIndexSpant, commonRelations, out changedEntity);
            }

            var newIndexArray = ArrayPool<int>.Shared.Rent(sameTypeCount);
            var oldIndexArray = ArrayPool<int>.Shared.Rent(sameTypeCount);

            Span<int> newIndexSpan = newIndexArray.AsSpan(0, sameTypeCount);
            Span<int> oldIndexSpan = oldIndexArray.AsSpan(0, sameTypeCount);

            try
            {
                return TryCopyToAndRemove(globalIndex, newArchetype, newGlobalIndex, oldIndexSpan, newIndexSpan, commonRelations, out changedEntity);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(newIndexArray);
                ArrayPool<int>.Shared.Return(oldIndexArray);
            }
        }

        /// <summary>
        /// 映射共有组件列和共有关系目标列，复制数据并移除旧行。
        /// </summary>
        /// <param name="globalIndex">当前 Archetype 中的实体全局索引。</param>
        /// <param name="newArchetype">目标 Archetype。</param>
        /// <param name="newGlobalIndex">目标 Archetype 中的实体全局索引。</param>
        /// <param name="oldIndexSpan">当前 Archetype 的列索引缓存。</param>
        /// <param name="newIndexSpan">目标 Archetype 的列索引缓存。</param>
        /// <param name="commonRelations">当前原型与目标原型的共有关系位图。</param>
        /// <param name="changedEntity">实体表段移除时因 swap 被移动的实体；无则为 Empty。</param>
        /// <returns>复制成功返回 true；否则返回 false。</returns>
        private bool TryCopyToAndRemove(int globalIndex, Archetype newArchetype, int newGlobalIndex, scoped Span<int> oldIndexSpan, scoped Span<int> newIndexSpan, ulong commonRelations, out Entity changedEntity)
        {
            changedEntity = Entity.Empty;
            int copiedCount = 0;
            var sourceWords = componentMask.GetMaskSpan();
            var targetWords = newArchetype.componentMask.GetMaskSpan();
            int sourceBase = 0, targetBase = 0;
            for (int i = 0; i < sourceWords.Length; i++)
            {
                ulong sourceWord = sourceWords[i], targetWord = targetWords[i];
                ulong common = sourceWord & targetWord;
                while (common != 0)
                {
                    ulong remaining = common & (common - 1);
                    ulong lowerBits = (common ^ remaining) - 1;
                    int sourceColumn = sourceBase + BitOperations.PopCount(sourceWord & lowerBits);
                    // 空标签占用列号，但没有列块。两侧偏移都要包含各自独有的组件和标签。
                    if (_chunkManager.TryGetChunkListForColumn(sourceColumn, out _))
                    {
                        oldIndexSpan[copiedCount] = sourceColumn;
                        newIndexSpan[copiedCount] = targetBase + BitOperations.PopCount(targetWord & lowerBits);
                        copiedCount++;
                    }
                    common = remaining;
                }

                sourceBase += BitOperations.PopCount(sourceWord);
                targetBase += BitOperations.PopCount(targetWord);
                if (sourceBase == _relationColumnStart || targetBase == newArchetype._relationColumnStart)
                    break;
            }

            while (commonRelations != 0)
            {
                // 清除最低置位，用其下方的全部位分别计算该关系在源表和目标表中的列偏移。
                ulong remaining = commonRelations & (commonRelations - 1);
                ulong lowerBits = (commonRelations ^ remaining) - 1;
                oldIndexSpan[copiedCount] = _relationColumnStart + BitOperations.PopCount(relationMask.RawValue & lowerBits);
                newIndexSpan[copiedCount] = newArchetype._relationColumnStart + BitOperations.PopCount(newArchetype.relationMask.RawValue & lowerBits);
                copiedCount++;
                commonRelations = remaining;
            }

            if (_chunkManager.TryCopyToAndRemove(
                globalIndex,
                newArchetype._chunkManager,
                newGlobalIndex,
                oldIndexSpan[..copiedCount],
                newIndexSpan[..copiedCount],
                newArchetype.ComponentMask,
                out changedEntity))
            {
                EntityCount--;
                if (Settings.TryCanRemoveEmptySegmentsSize(_chunkManager.ChunkHeadCount, EntityCount))
                    _chunkManager.CompactTrailingStorageAfterRemovals();

                return true;
            }

            return false;
        }

        #endregion Copy

        #region Handle

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetComponentHandle(int globalIndex, out ComponentHandle handle)
        {
            if (_chunkManager.TryGetComponentHandle(globalIndex, out handle))
            {
                handle.ComponentTypes = ComponentMask;
                return true;
            }
            return false;
        }

        #endregion Handle

        /// <summary>
        /// 释放原型时先使剩余实体的组件句柄失效并归还实体段数组，再释放各组件列。
        /// </summary>
        protected override void DisposeManagedResources()
        {
            base.DisposeManagedResources();
            Entities.ReturnAllSegments();
            EntityCount = 0;
            for (int i = 0; i < _chunkManager.ChunkHeadCount; i++)
            {
                var head = _chunkManager.GetHead(i);
                head?.Dispose();
            }
        }

        #region Object Overrides & Equality

        /// <summary>
        /// 判断两个原型是否包含相同的组件类型和关系类型。
        /// </summary>
        /// <param name="other">要比较的 Archetype。</param>
        /// <returns>等价返回 true；否则返回 false。</returns>
        public bool Equals(Archetype? other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other is null) return false;
            return componentMask.Equals(other.componentMask) && relationMask.Equals(other.relationMask);
        }

        /// <summary>
        /// 判断当前对象是否与指定对象相等。
        /// </summary>
        /// <param name="obj">要比较的对象。</param>
        /// <returns>相等返回 true；否则返回 false。</returns>
        public override bool Equals(object? obj) => Equals(obj as Archetype);

        /// <summary>
        /// 获取当前 Archetype 的哈希码。
        /// </summary>
        /// <returns>哈希码值。</returns>
        public override int GetHashCode() => HashCode.Combine(componentMask, relationMask);

        /// <summary>
        /// 返回当前 Archetype 的可读字符串。
        /// </summary>
        /// <returns>字符串表示。</returns>
        public override string ToString() => $"Archetype(EntityCount = {EntityCount}, RelationMask = {relationMask}, ComponentMask = {componentMask})";

        /// <summary>
        /// 比较两个 Archetype 是否相等。
        /// </summary>
        public static bool operator ==(Archetype? lhs, Archetype? rhs) => Equals(lhs, rhs);

        /// <summary>
        /// 比较两个 Archetype 是否不相等。
        /// </summary>
        public static bool operator !=(Archetype? lhs, Archetype? rhs) => !Equals(lhs, rhs);

        /// <summary>
        /// 将 Archetype 隐式转换为其组件掩码。
        /// </summary>
        /// <param name="archetype">源 Archetype。</param>
        public static implicit operator ComponentMask(Archetype archetype) => archetype.componentMask;

        #endregion Object Overrides & Equality
    }
}
