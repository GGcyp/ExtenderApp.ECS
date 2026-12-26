using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Components;
using ExtenderApp.ECS.Worlds;

namespace ExtenderApp.ECS.Archetypes
{
    /// <summary>
    /// 管理某一 <see cref="Archetype" /> 下各组件列对应的块存储、实体在列中的分配与回收，以及全局行号到块内局部索引的映射。
    /// </summary>
    internal sealed class ArchetypeChunkManager
    {
        /// <summary>
        /// 新建列块列表时的初始容量；具体数值由 <see cref="Settings.DefaultArchetypeChunkListSize" /> 决定（默认 2048）。
        /// </summary>
        private const int DefaultListSize = Settings.DefaultArchetypeChunkListSize;

        /// <summary>
        /// 每个组件列对应的块提供器数组。
        /// </summary>
        private readonly ArchetypeChunkProvider[] _archetypeChunkProviders;

        /// <summary>
        /// 各列的块列表；与组件列索引一一对应，空组件列可为 null。
        /// </summary>
        private readonly ArchetypeChunkList?[] _columns;

        /// <summary>
        /// 共享的组件句柄池，用于租用/归还句柄；在实体移除发生尾部交换时仍会用到。句柄的 <see cref="ComponentHandle.Manager" /> 指向本 <see cref="ArchetypeChunkManager" />。
        /// </summary>
        private readonly ComponentHandlePool handlePool = ComponentHandlePool.Share;

        /// <summary>
        /// 所属世界的版本管理器：实体槽位分配与回收（结构变化）时递增其全局版本，并把递增后的版本号盖到所涉及的块上。
        /// </summary>
        private readonly StructureVersionManager _svManager;

        /// <summary>
        /// 实体段信息列表，用于将实体全局行号映射到段内局部索引与块下标。
        /// </summary>
        internal readonly ArchetypeEntitySegmentInfoList Entities;

        /// <summary>
        /// 初始化 <see cref="ArchetypeChunkManager" /> 的新实例。
        /// </summary>
        /// <param name="providers">与各组件列对齐的块提供器数组。</param>
        /// <param name="structureVersionManager">所属世界的版本管理器（结构变化时递增版本）。</param>
        public ArchetypeChunkManager(ArchetypeChunkProvider[] providers, StructureVersionManager structureVersionManager)
        {
            _svManager = structureVersionManager;
            _archetypeChunkProviders = providers;
            _columns = new ArchetypeChunkList?[providers.Length];
            for (int i = 0; i < providers.Length; i++)
            {
                var provider = providers[i];
                if (provider.IsEmptyComponent)
                    continue;

                _columns[i] = provider.CreateChunkList(DefaultListSize);
            }

            Entities = new(DefaultListSize);
        }

        /// <summary>
        /// 获取组件列数（与块列表头数量一致）。
        /// </summary>
        public int ChunkHeadCount => _columns.Length;

        /// <summary>
        /// 获取指定列的首个块（若该列无块则返回 null）。
        /// </summary>
        /// <param name="columnIndex">列索引（从 0 开始）。</param>
        /// <returns>存在头块时返回该块，否则返回 null。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ArchetypeChunk? GetHead(int columnIndex) => _columns[columnIndex]?.Count > 0 ? _columns[columnIndex]?[0] : null;

        #region 追加

        /// <summary>
        /// 追加一个无句柄实体，并在各组件列的同一段内分配槽位。
        /// </summary>
        /// <param name="entity">要登记的实体。</param>
        /// <param name="globalIndex">分配到的全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntity(Entity entity, out int globalIndex)
            => AddEntity(entity, null, out globalIndex);

        /// <summary>
        /// 追加一个实体及其可选句柄，并按实体段号同步各组件列。
        /// </summary>
        /// <param name="entity">要登记的实体。</param>
        /// <param name="handle">可选的组件句柄。</param>
        /// <param name="globalIndex">分配到的全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntity(Entity entity, ComponentHandle? handle, out int globalIndex)
        {
            if (handle != null)
                handle.Manager = this;

            _svManager.IncrementStructureVersion();
            Entities.StampVersion = _svManager.StructureVersion;
            int segmentIndex = Entities.AddToSegment(entity, handle, out globalIndex, out int localIndex);
            AddToColumns(segmentIndex, localIndex, 1);
        }

        /// <summary>
        /// 按实体段批量追加无句柄实体，并同步各组件列的槽位。
        /// </summary>
        /// <param name="entities">待追加的实体。</param>
        /// <param name="globalIndexSpan">接收各实体的全局行号。</param>
        public void AddEntityRange(Span<Entity> entities, Span<int> globalIndexSpan)
            => AddEntityRangeCore(entities, globalIndexSpan, default);

        /// <summary>
        /// 批量登记实体及其句柄，并在各组件列分配对应槽位。
        /// </summary>
        /// <param name="entities">待追加的实体。</param>
        /// <param name="globalIndexSpan">接收各实体的全局行号。</param>
        /// <param name="handles">与实体逐行对应的组件句柄。</param>
        public void AddEntityRange(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles)
        {
            if (entities.IsEmpty)
                return;

            foreach (var handle in handles)
                if (handle != null)
                    handle.Manager = this;

            AddEntityRangeCore(entities, globalIndexSpan, handles[..entities.Length]);
        }

        /// <summary>
        /// 整批更新一次结构版本。空原型先写完实体段再按列分配，已有实体时逐段同步回填。
        /// </summary>
        /// <param name="entities">待追加的实体。</param>
        /// <param name="globalIndexSpan">接收各实体的全局行号。</param>
        /// <param name="handles">与实体对应的组件句柄，无句柄时为空。</param>
        private void AddEntityRangeCore(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles)
        {
            if (entities.IsEmpty)
                return;

            _svManager.IncrementStructureVersion(entities.Length);
            Entities.StampVersion = _svManager.StructureVersion;
            bool wasEmpty = Entities.Count == 0;
            while (!entities.IsEmpty)
            {
                int segmentIndex = Entities.AddToSegmentRange(entities, globalIndexSpan, handles,
                    out int localIndex, out int addCount);
                if (!wasEmpty)
                    AddToColumns(segmentIndex, localIndex, addCount);
                entities = entities[addCount..];
                globalIndexSpan = globalIndexSpan[addCount..];
                if (!handles.IsEmpty)
                    handles = handles[addCount..];
            }

            if (wasEmpty)
                PopulateEmptyColumns();
        }

        /// <summary>
        /// 空原型的实体段全部写入后，按列依次分配各段实际占用的槽位。
        /// </summary>
        private void PopulateEmptyColumns()
        {
            var segments = Entities.Span;
            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
            {
                var chunks = _columns[columnIndex];
                if (chunks == null)
                    continue;

                for (int segmentIndex = 0; segmentIndex < segments.Length; segmentIndex++)
                {
                    var chunk = segmentIndex < chunks.Count
                        ? chunks[segmentIndex]
                        : RentColumnChunk(columnIndex, chunks, segmentIndex);

                    int count = segments[segmentIndex].Count;
                    if (chunk.Count != 0 || !chunk.TryAdds(count, out int added) || added != count)
                        throw new InvalidOperationException($"组件列 {columnIndex} 的块与实体段 {segmentIndex} 的追加范围不一致。");

                    chunk.Version = Entities.StampVersion;
                }
            }
        }

        /// <summary>
        /// 按实体段号直接定位各列的块，追加相同行区间并更新块版本。
        /// </summary>
        /// <param name="segmentIndex">实体段及对应列块的下标。</param>
        /// <param name="localIndex">本次追加的段内起始行号。</param>
        /// <param name="count">本次在该段追加的行数。</param>
        private void AddToColumns(int segmentIndex, int localIndex, int count)
        {
            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
            {
                var chunks = _columns[columnIndex];
                if (chunks == null)
                    continue;

                var chunk = segmentIndex < chunks.Count
                    ? chunks[segmentIndex]
                    : RentColumnChunk(columnIndex, chunks, segmentIndex);

                bool appended = chunk.Count == localIndex && (count == 1
                    ? chunk.TryAdd()
                    : chunk.TryAdds(count, out int added) && added == count);
                if (!appended)
                    throw new InvalidOperationException($"组件列 {columnIndex} 的块与实体段 {segmentIndex} 的追加范围不一致。");

                chunk.Version = Entities.StampVersion;
            }
        }

        /// <summary>
        /// 按目标段的容量创建列首块或链接新尾块，并登记到列块列表。
        /// </summary>
        /// <param name="columnIndex">组件列下标。</param>
        /// <param name="chunks">该列已有的块列表。</param>
        /// <param name="segmentIndex">待创建的块对应的实体段下标。</param>
        /// <returns>与新实体段对应的列块。</returns>
        private ArchetypeChunk RentColumnChunk(int columnIndex, ArchetypeChunkList chunks, int segmentIndex)
        {
            if (segmentIndex != chunks.Count)
                throw new InvalidOperationException($"组件列 {columnIndex} 在实体段 {segmentIndex} 之前缺少列块。");

            int capacity = Settings.GetNextArchetypeChunkSize(segmentIndex);
            ArchetypeChunk chunk;
            if (segmentIndex == 0)
            {
                chunk = _archetypeChunkProviders[columnIndex].Rent();
                chunk.Initialize(capacity);
            }
            else
                chunk = chunks[segmentIndex - 1].RentAndSetNext(capacity);

            chunks.Add(chunk);
            return chunk;
        }

        #endregion

        #region Remove

        /// <summary>
        /// 按全局行号移除实体，并同步从各组件列的对应块中移除槽位。 移除成功后递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="globalIndex">实体全局行号。</param>
        /// <param name="removedHandle">被移除行上的组件句柄（若有）。</param>
        /// <param name="changedEntity">若发生尾部交换，则为被挪到当前位置的实体；否则为 <see cref="Entity.Empty" />。</param>
        /// <returns>移除成功返回 true；否则返回 false。</returns>
        public bool TryRemove(int globalIndex, out ComponentHandle? removedHandle, out Entity changedEntity)
        {
            _svManager.IncrementStructureVersion();
            Entities.StampVersion = _svManager.StructureVersion;
            if (!Entities.TryRemoveFromSegment(globalIndex, out int localIndex, out var chunkIndex, out removedHandle, out changedEntity, out _))
                return false;

            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                RemoveFromColumn(columnIndex, chunkIndex, localIndex);

            return true;
        }

        /// <summary>
        /// 批量按全局行号移除实体，并同步从各列移除槽位（输出被移除句柄）。 移除成功后按数量递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="globalIndexs">待移除的全局行号集合。</param>
        /// <param name="removedHandles">各被移除行上的句柄输出。</param>
        /// <param name="changedEntities">因交换被移动到目标位置的实体输出。</param>
        /// <param name="changedHandles">随实体一起移动的句柄输出。</param>
        /// <returns>全部移除成功返回 true；否则返回 false。</returns>
        public bool TryRemoveRange(Span<int> globalIndexs, Span<ComponentHandle?> removedHandles, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            int count = globalIndexs.Length;

            var chunkIndexBytes = ArrayPool<int>.Shared.Rent(count);
            var localIndexBytes = ArrayPool<int>.Shared.Rent(count);

            var chunkIndexSpan = chunkIndexBytes.AsSpan(0, count);
            var localIndexSpan = localIndexBytes.AsSpan(0, count);

            try
            {
                _svManager.IncrementStructureVersion(count);
                Entities.StampVersion = _svManager.StructureVersion;
                if (!Entities.TryRemoveFromSegmentRange(globalIndexs, localIndexSpan, chunkIndexSpan, removedHandles, changedEntities, changedHandles))
                    return false;

                for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                    RemoveFromColumns(columnIndex, chunkIndexSpan, localIndexSpan);
                return true;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(chunkIndexBytes);
                ArrayPool<int>.Shared.Return(localIndexBytes);
            }
        }

        /// <summary>
        /// 批量按全局行号移除实体，并同步从各列移除槽位（不输出被移除句柄的重载）。 移除成功后按数量递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="globalIndexs">待移除的全局行号集合。</param>
        /// <param name="changedEntities">因交换被移动到目标位置的实体输出。</param>
        /// <param name="changedHandles">随实体一起移动的句柄输出。</param>
        /// <returns>全部移除成功返回 true；否则返回 false。</returns>
        public bool TryRemoveRange(Span<int> globalIndexs, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            int count = globalIndexs.Length;

            var chunkIndexBytes = ArrayPool<int>.Shared.Rent(count);
            var localIndexBytes = ArrayPool<int>.Shared.Rent(count);

            var chunkIndexSpan = chunkIndexBytes.AsSpan(0, count);
            var localIndexSpan = localIndexBytes.AsSpan(0, count);

            try
            {
                _svManager.IncrementStructureVersion(count);
                Entities.StampVersion = _svManager.StructureVersion;
                if (!Entities.TryRemoveFromSegmentRange(globalIndexs, localIndexSpan, chunkIndexSpan, changedEntities, changedHandles))
                    return false;

                for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                    RemoveFromColumns(columnIndex, chunkIndexSpan, localIndexSpan);
                return true;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(chunkIndexBytes);
                ArrayPool<int>.Shared.Return(localIndexBytes);
            }
        }

        /// <summary>
        /// 从列尾回收连续空块并归还提供器；由 <see cref="CompactTrailingStorageAfterRemovals" /> 在实体段尾扫之后统一调用。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        private void RemoveEmptyChunksAtColumnTail(int columnIndex)
        {
            if (!TryGetChunkListForColumn(columnIndex, out var chunkList))
                return;

            int count = chunkList.Count;
            int lastIndex = count - 1;
            for (int i = lastIndex; i >= 0; i--)
            {
                var chunk = chunkList[i];
                if (chunk.Count > 0)
                    break;

                chunkList.RemoveAt(i);
                chunk.Return();
                lastIndex--;
            }

            if (chunkList.Count == 0)
                return;

            chunkList[lastIndex].Next = null;
        }

        /// <summary>
        /// 在单次或批量移除、复制迁移移除等写路径末尾调用：先压缩实体段列表尾部空段，再对各组件列做尾块回收，保证段下标与列块列表对齐。
        /// </summary>
        internal void CompactTrailingStorageAfterRemovals()
        {
            Entities.RemoveEmptySegments();
            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                RemoveEmptyChunksAtColumnTail(columnIndex);
        }

        /// <summary>
        /// 在指定列的指定块中按局部索引移除槽位。 槽位移除后把当前结构版本号盖到该块上。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="chunkIndex">块在列列表中的下标。</param>
        /// <param name="localIndex">块内局部索引。</param>
        private void RemoveFromColumn(int columnIndex, int chunkIndex, int localIndex)
        {
            if (!TryGetChunkListForColumn(columnIndex, out var chunkList))
                return;

            var chunk = chunkList[chunkIndex];
            chunk.RemoveAt(localIndex);
            chunk.Version = _svManager.StructureVersion;
        }

        /// <summary>
        /// 在指定列上按多组（块下标、块内索引）批量移除槽位。 槽位移除后把当前结构版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="chunkIndexSpan">各行的块下标。</param>
        /// <param name="localIndexSpan">各行的块内局部索引。</param>
        private void RemoveFromColumns(int columnIndex, Span<int> chunkIndexSpan, Span<int> localIndexSpan)
        {
            if (!TryGetChunkListForColumn(columnIndex, out var chunkList))
                return;

            int count = chunkIndexSpan.Length;

            for (int i = 0; i < count; i++)
            {
                var chunkIndex = chunkIndexSpan[i];
                var localIndex = localIndexSpan[i];

                var chunk = chunkList[chunkIndex];
                chunk.RemoveAt(localIndex);
                chunk.Version = _svManager.StructureVersion;
            }
        }

        #endregion Remove

        #region Find

        /// <summary>
        /// 根据实体全局行号查找该列对应的块及块内局部索引。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="globalIndex">实体全局行号。</param>
        /// <param name="foundChunk">找到的块。</param>
        /// <param name="localIndex">块内局部索引。</param>
        /// <returns>找到返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryFindChunkForGlobalIndex(int columnIndex, int globalIndex, out ArchetypeChunk foundChunk, out int localIndex)
        {
            return TryFindChunkForGlobalIndex(columnIndex, globalIndex, out foundChunk, out localIndex, out _);
        }

        /// <summary>
        /// 根据实体全局行号查找该列对应的块、块内局部索引及块在列列表中的下标。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="globalIndex">实体全局行号。</param>
        /// <param name="foundChunk">找到的块。</param>
        /// <param name="localIndex">块内局部索引。</param>
        /// <param name="chunkIndex">块在列列表中的下标。</param>
        /// <returns>找到返回 true；否则返回 false。</returns>
        public bool TryFindChunkForGlobalIndex(int columnIndex, int globalIndex, out ArchetypeChunk foundChunk, out int localIndex, out int chunkIndex)
        {
            foundChunk = null!;
            if (Entities.TryFindLocalIndexForGlobalIndex(globalIndex, out localIndex, out chunkIndex) &&
                TryGetChunkListForColumn(columnIndex, out var chunkList))
            {
                foundChunk = chunkList[chunkIndex];
                return true;
            }
            return false;
        }

        /// <summary>
        /// 尝试获取指定列的块列表引用。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="chunkList">输出的块列表。</param>
        /// <returns>该列存在非空列表时返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetChunkListForColumn(int columnIndex, [NotNullWhen(true)] out ArchetypeChunkList chunkList)
        {
            chunkList = _columns[columnIndex]!;
            return chunkList != null;
        }

        #endregion Find

        #region ComponentHandle

        /// <summary>
        /// 根据全局行号获取组件句柄，首次访问时在原段上建立句柄数组与行映射。
        /// </summary>
        /// <param name="globalIndex">实体全局行号。</param>
        /// <param name="handle">输出的组件句柄。</param>
        /// <returns>解析成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetComponentHandle(int globalIndex, out ComponentHandle handle)
        {
            handle = default!;
            if (Entities.TryFindLocalIndexForGlobalIndex(globalIndex, out int localIndex, out int chunkIndex))
            {
                ref var segment = ref Entities.Span[chunkIndex];
                var handles = segment.GetOrCreateComponentHandles();
                var existingHandle = handles[localIndex];
                if (existingHandle == null)
                {
                    existingHandle = handlePool.Rent();
                    handles[localIndex] = existingHandle;
                }

                handle = existingHandle;

                // 槽位复用时同样刷新归属与行号，防止句柄对象携带过期 GlobalIndex 导致读错行
                handle.Manager = this;
                handle.GlobalIndex = globalIndex;
                handle.Entity = segment.Entities[localIndex];
                return true;
            }
            return false;
        }

        #endregion ComponentHandle

        #region Copy

        /// <summary>
        /// 将源全局行上的实体迁移到目标管理器：先对交集列完成拷贝，再统一从源各列移除槽位，最后在实体表中 swap-remove 源行并把实体写入目标行。 分两阶段可避免拷贝失败时已部分 RemoveAt 导致的数据不一致；移除阶段须对 <c>_columns</c> 从 0 起重新递增列下标，不可复用第一段循环结束时的列下标（否则等于列数，会越界）。
        /// </summary>
        /// <param name="oldGlobalIndex">源原型全局行号。</param>
        /// <param name="newManager">目标块管理器。</param>
        /// <param name="newGlobalIndex">目标原型全局行号。</param>
        /// <param name="oldIndexSpan">源侧参与拷贝的列索引序列。</param>
        /// <param name="newIndexSpan">目标侧与 <paramref name="oldIndexSpan" /> 对齐的列索引序列。</param>
        /// <param name="componentTypes">迁移后目标原型上的组件掩码（用于更新句柄）。</param>
        /// <param name="entityRowSwapEntity">
        /// 实体表 swap-remove 时被挪到原迁移行（ <paramref name="oldGlobalIndex" />）的实体；无交换则为 <see cref="Entity.Empty" />。调用方应视情况同步 <c>EntityManager</c> 映射。
        /// </param>
        /// <returns>整段操作成功返回 true；前置查找失败返回 false；拷贝阶段失败抛出异常（此时目标行可能已被部分写入，静默降级会留下脏行）。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryCopyToAndRemove(int oldGlobalIndex, ArchetypeChunkManager newManager, int newGlobalIndex, scoped Span<int> oldIndexSpan, scoped Span<int> newIndexSpan, ComponentMask componentTypes, out Entity entityRowSwapEntity)
        {
            entityRowSwapEntity = Entity.Empty;

            if (!Entities.TryFindLocalIndexForGlobalIndex(oldGlobalIndex, out int localIndex, out int chunkIndex) ||
                !newManager.Entities.TryFindLocalIndexForGlobalIndex(newGlobalIndex, out int newLocalIndex, out int newChunkIndex))
                return false;

            int columnSpanIndex = 0;
            int copyLength = oldIndexSpan.Length;
            int columnIndex = 0;
            foreach (var oldChunkList in _columns)
            {
                if (oldChunkList == null)
                {
                    columnIndex++;
                    continue;
                }

                var oldChunk = oldChunkList[chunkIndex];

                if (columnSpanIndex < copyLength &&
                    columnIndex == oldIndexSpan[columnSpanIndex])
                {
                    int newColumnIndex = newIndexSpan[columnSpanIndex];
                    if (!newManager.TryGetChunkListForColumn(newColumnIndex, out var newChunkList))
                        throw new InvalidOperationException($"目标原型组件列 {newColumnIndex} 块列表缺失，无法迁移实体。");

                    var newChunk = newChunkList[newChunkIndex];

                    // 正常不变量下列块类型一致且索引有效，失败即内部状态被破坏：目标行可能已被部分写入，不能回退，直接抛出。
                    if (!oldChunk.TryCopyTo(oldGlobalIndex, newChunk, newGlobalIndex))
                        throw new InvalidOperationException($"组件列拷贝失败：源列 {columnIndex} 到目标列 {newColumnIndex}。");

                    columnSpanIndex++;
                }

                columnIndex++;
            }

            ref var info = ref Entities.Span[chunkIndex];
            var entity = info.Entities[localIndex];
            var handle = info.ComponentHandles?[localIndex];
            // 目标段需要接收句柄时，先完成租用，再删除源列与源行。
            ref var newInfo = ref newManager.Entities.Span[newChunkIndex];
            var targetHandles = handle == null ? newInfo.ComponentHandles : newInfo.GetOrCreateComponentHandles();

            columnIndex = 0;
            foreach (var oldChunkList in _columns)
            {
                if (oldChunkList == null)
                {
                    columnIndex++;
                    continue;
                }

                var oldChunk = oldChunkList[chunkIndex];
                oldChunk.RemoveAt(localIndex);
                oldChunk.Version = _svManager.StructureVersion;
                columnIndex++;
            }

            // 版本在目标侧槽位分配（AddEntity）时已递增；这里仅把当前版本盖到源段与目标段，使 SkipUnchanged 可见（源侧不重复计数）。
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.TryRemoveFromSegment(oldGlobalIndex, out _, out _, out _, out entityRowSwapEntity, out _);

            newInfo.Entities[newLocalIndex] = entity;
            newInfo.Version = _svManager.StructureVersion;

            // 覆盖目标槽位前归还残留的旧句柄，避免泄漏（该旧句柄可能由先前移除/搬移的实体遗留）
            if (targetHandles != null)
            {
                var oldHandle = targetHandles[newLocalIndex];
                if (oldHandle != null && !ReferenceEquals(oldHandle, handle))
                    oldHandle.Return();
                targetHandles[newLocalIndex] = handle;
            }

            if (handle != null)
            {
                handle.Manager = newManager;
                handle.ComponentTypes = componentTypes;
                handle.GlobalIndex = newGlobalIndex;
            }

            return true;
        }

        #endregion Copy
    }
}
