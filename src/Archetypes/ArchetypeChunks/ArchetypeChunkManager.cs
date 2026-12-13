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
        /// 按当前已有块数量计算下一次扩容或新块应使用的容量。
        /// </summary>
        /// <param name="currentCount">当前块数量。</param>
        /// <returns>下一档容量。</returns>
        private static int GetNextSize(int currentCount) => Settings.GetNextArchetypeChunkSize(currentCount);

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

        #region Add

        /// <summary>
        /// 在实体表中追加一行，并在每一组件列中分配对应槽位（无句柄）。 分配成功后递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="entity">要登记的实体。</param>
        /// <param name="globalIndex">输出分配到的实体全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntity(Entity entity, out int globalIndex)
        {
            _svManager.IncrementStructureVersion();
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.AddToSegment(entity, null, out globalIndex);

            int capacity = GetNextSize(Entities.Count - 1);

            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                AddToColumn(columnIndex, capacity);
        }

        /// <summary>
        /// 在实体表中追加一行，并在每一组件列中分配槽位，同时可携带组件句柄。 分配成功后递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="entity">要登记的实体。</param>
        /// <param name="handle">可选的组件句柄。</param>
        /// <param name="globalIndex">输出分配到的实体全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntity(Entity entity, ComponentHandle? handle, out int globalIndex)
        {
            if (handle != null)
                handle.Manager = this;

            _svManager.IncrementStructureVersion();
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.AddToSegment(entity, handle, out globalIndex);

            int capacity = GetNextSize(Entities.Count - 1);
            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                AddToColumn(columnIndex, capacity);
        }

        /// <summary>
        /// 批量在实体表中追加多行，并在各列中分配槽位（无句柄）。 分配成功后按数量递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="entities">待追加的实体集合。</param>
        /// <param name="globalIndexSpan">输出各行分配到的全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntityRange(Span<Entity> entities, Span<int> globalIndexSpan)
        {
            int count = entities.Length;
            if (count == 0)
                return;

            _svManager.IncrementStructureVersion(count);
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.AddToSegmentRange(entities, globalIndexSpan, count, out _);

            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                AddToColumns(columnIndex, count);
        }

        /// <summary>
        /// 批量在实体表中追加多行，并在各列中分配槽位，同时写入句柄数组。 分配成功后按数量递增世界结构版本，并把新版本号盖到所涉及的块上。
        /// </summary>
        /// <param name="entities">待追加的实体集合。</param>
        /// <param name="globalIndexSpan">输出各行分配到的全局行号。</param>
        /// <param name="handles">与各实体对齐的句柄数组。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddEntityRange(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles)
        {
            int count = entities.Length;
            if (count == 0)
                return;

            foreach (var handle in handles)
                if (handle != null)
                    handle.Manager = this;

            _svManager.IncrementStructureVersion(count);
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.AddToSegmentRange(entities, globalIndexSpan, handles, count, out _);

            for (int columnIndex = 0; columnIndex < _columns.Length; columnIndex++)
                AddToColumns(columnIndex, count);
        }

        /// <summary>
        /// 在指定列追加一个空槽位；若当前列无块则从提供器租新块并挂入列表。 槽位分配后把当前结构版本号盖到该块上。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="capacity">新建块时使用的容量。</param>
        private void AddToColumn(int columnIndex, int capacity)
        {
            if (!TryGetChunkListForColumn(columnIndex, out var chunkList))
                return;

            ArchetypeChunk? chunk;
            // 若该列尚无块，从提供器租一块新块并加入列表
            if (chunkList.Count == 0)
            {
                var provider = _archetypeChunkProviders[columnIndex];
                chunk = provider.Rent();
                chunk.Initialize(capacity);
                chunkList.Add(chunk);
            }
            else
                chunk = chunkList[0];

            while (chunk != null)
            {
                if (chunk.TryAdd())
                {
                    chunk.Version = _svManager.StructureVersion;
                    return;
                }

                if (chunk.Next == null)
                {
                    chunk = chunk.RentAndSetNext(capacity);
                    chunkList.Add(chunk);
                }
                else
                    chunk = chunk.Next;
            }
        }

        /// <summary>
        /// 在指定列连续追加多个空槽位。
        /// </summary>
        /// <param name="columnIndex">列索引。</param>
        /// <param name="count">要追加的槽位数。</param>
        /// <remarks>新块容量仍由 <see cref="GetNextSize" /> 与设置项决定（默认基准 2048）。</remarks>
        private void AddToColumns(int columnIndex, int count)
        {
            if (!TryGetChunkListForColumn(columnIndex, out var chunkList))
                return;

            ArchetypeChunk? chunk;
            int capacity = GetNextSize(Math.Max(0, chunkList.Count - 1));
            if (chunkList.Count == 0)
            {
                var provider = _archetypeChunkProviders[columnIndex];
                chunk = provider.Rent();
                chunk.Initialize(capacity);
                chunkList.Add(chunk);
            }
            else
                chunk = chunkList[0];

            while (chunk != null && count > 0)
            {
                chunk.TryAdds(count, out int addCount);
                if (addCount <= 0)
                {
                    // 块已满：推进到下一块，无下一块则新建
                    chunk = chunk.Next ?? RentNextColumnChunk(chunkList, ref capacity, ref chunk);
                    continue;
                }

                chunk.Version = _svManager.StructureVersion;
                count -= addCount;

                if (count > 0)
                {
                    // 本块只能容纳部分请求：推进到下一块继续
                    chunk = chunk.Next ?? RentNextColumnChunk(chunkList, ref capacity, ref chunk);
                }
            }
        }

        /// <summary>
        /// 在指定列的块列表尾部租用并链接一个新块（供批量列填充使用）。
        /// </summary>
        private ArchetypeChunk RentNextColumnChunk(ArchetypeChunkList chunkList, ref int capacity, ref ArchetypeChunk? previous)
        {
            capacity = GetNextSize(chunkList.Count);
            ArchetypeChunk chunk = previous!.RentAndSetNext(capacity);
            chunkList.Add(chunk);
            previous = chunk;
            return chunk;
        }

        #endregion Add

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
        /// 根据全局行号获取该位置上的组件访问句柄；若尚无句柄则租用并写入，同时建立映射。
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
                var segment = Entities.Span[chunkIndex];
                var existingHandle = segment.ComponentHandles[localIndex];
                if (existingHandle == null)
                {
                    existingHandle = handlePool.Rent();
                    segment.ComponentHandles[localIndex] = existingHandle;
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

            ref var info = ref Entities.Span[chunkIndex];
            var entity = info.Entities[localIndex];
            var handle = info.ComponentHandles[localIndex];
            //info.Remove(localIndex, out _, out entityRowSwapEntity, out _);
            //应该先从 Entities 移除行，避免 TryCopyTo 中的 TryFindLocalIndexForGlobalIndex 找到已被移除但尚未 swap-remove 的行导致数据不一致；但 Remove 后 info 就不能访问了，所以直接在 RemoveAt 里输出 entityRowSwapEntity（即被 swap-remove 挪到 oldGlobalIndex 行的实体），并在这里把 info.Remove 的输出参数改为 out _。
            Entities.StampVersion = _svManager.StructureVersion;
            Entities.TryRemoveFromSegment(oldGlobalIndex, out _, out _, out _, out entityRowSwapEntity, out _);

            ref var newInfo = ref newManager.Entities.Span[newChunkIndex];
            newInfo.Entities[newLocalIndex] = entity;

            // 覆盖目标槽位前归还残留的旧句柄，避免泄漏（该旧句柄可能由先前移除/搬移的实体遗留）
            var oldHandle = newInfo.ComponentHandles[newLocalIndex];
            if (oldHandle != null && !ReferenceEquals(oldHandle, handle))
                oldHandle.Return();

            newInfo.ComponentHandles[newLocalIndex] = handle;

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
