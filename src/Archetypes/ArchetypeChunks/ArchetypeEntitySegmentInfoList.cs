using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using ExtenderApp.ECS.Components;

namespace ExtenderApp.ECS.Archetypes
{
    /// <summary>
    /// 实体段信息列表，提供按 Span 的高效 ref 访问。
    /// </summary>
    internal class ArchetypeEntitySegmentInfoList : List<ArchetypeEntitySegmentInfo>
    {
        /// <summary>
        /// 段盖戳版本：由块管理器在结构变更后写入，段被触碰时盖到对应段上。
        /// </summary>
        internal ulong StampVersion;

        /// <summary>
        /// 首个可能有空位的段下标，之前的段均已满。
        /// </summary>
        private int _firstAvailableLowerBound;

        /// <summary>
        /// 初始化 <see cref="ArchetypeEntitySegmentInfoList" /> 的新实例。
        /// </summary>
        /// <param name="capacity"> 初始容量。 </param>
        public ArchetypeEntitySegmentInfoList(int capacity) : base(capacity)
        {
        }

        /// <summary>
        /// 获取当前列表对应的连续 Span 视图。
        /// </summary>
        public Span<ArchetypeEntitySegmentInfo> Span => CollectionsMarshal.AsSpan(this);

        #region 追加

        /// <summary>
        /// 获取首个非满段的下标，所有段已满时在末尾创建新段。
        /// </summary>
        /// <returns>本次写入的实体段下标。</returns>
        private int GetOrCreateAvailableSegmentIndex()
        {
            if (TryGetFirstAvailableSegmentIndex(out int segmentIndex))
                return segmentIndex;

            CreateSegment();
            return Count - 1;
        }

        /// <summary>
        /// 追加一个实体并返回各组件列应使用的段和行。
        /// </summary>
        /// <param name="entity">待写入的实体。</param>
        /// <param name="handle">可选的组件句柄。</param>
        /// <param name="globalIndex">实体在原型中的全局行号。</param>
        /// <param name="localIndex">实体在段内的行号。</param>
        /// <returns>写入的实体段下标。</returns>
        public int AddToSegment(Entity entity, ComponentHandle? handle, out int globalIndex, out int localIndex)
        {
            int segmentIndex = GetOrCreateAvailableSegmentIndex();
            ref var segment = ref Span[segmentIndex];
            segment.TryAdd(entity, handle, out localIndex);
            segment.Version = StampVersion;
            globalIndex = segment.StartIndex + localIndex;
            return segmentIndex;
        }

        /// <summary>
        /// 将一批实体中能连续写入首个非满段的部分追加到该段。
        /// </summary>
        /// <param name="entities">尚未写入的实体。</param>
        /// <param name="globalIndexSpan">接收各实体的全局行号。</param>
        /// <param name="handles">对应的组件句柄，无句柄时为空。</param>
        /// <param name="localIndex">本次写入的段内起始行号。</param>
        /// <param name="addCount">本次写入的实体数量。</param>
        /// <returns>写入的实体段下标。</returns>
        public int AddToSegmentRange(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles,
            out int localIndex, out int addCount)
        {
            int segmentIndex = GetOrCreateAvailableSegmentIndex();
            ref var segment = ref Span[segmentIndex];
            localIndex = segment.Count;
            if (handles.IsEmpty)
                segment.TryAdds(entities, globalIndexSpan, out addCount);
            else
                segment.TryAdds(entities, globalIndexSpan, handles, out addCount);

            segment.Version = StampVersion;
            return segmentIndex;
        }

        #endregion

        /// <summary>
        /// 按原型全局行号计算段号，并检查该行是否仍在段内的有效范围。
        /// </summary>
        /// <param name="globalIndex">从零开始的原型全局行号。</param>
        /// <param name="localIndex">段内行号，失败时为 -1。</param>
        /// <param name="chunkIndex">实体段下标，失败时为 -1。</param>
        /// <returns>行号对应现有实体时返回 true，否则返回 false。</returns>
        public bool TryFindLocalIndexForGlobalIndex(int globalIndex, out int localIndex, out int chunkIndex)
        {
            localIndex = -1;
            chunkIndex = -1;
            if (globalIndex < 0)
                return false;

            int offset = globalIndex - Settings.AllPresetArchetypeChunkSizeLength;
            int segmentIndex;
            if (offset >= 0)
            {
                segmentIndex = Settings.PresetArchetypeChunkSizeLength + offset / Settings.FixedArchetypeChunkSegmentSize;
            }
            else
            {
                // 预设段容量逐段翻倍，行号加上首段容量后，各段起点恰为连续的二次幂。
                uint firstSize = (uint)Settings.PresetArchetypeChunkSizeArray[0];
                segmentIndex = BitOperations.Log2((uint)globalIndex + firstSize) - BitOperations.Log2(firstSize);
            }

            var span = Span;
            if ((uint)segmentIndex >= (uint)span.Length ||
                !span[segmentIndex].TryWithinSegment(globalIndex, out int row))
                return false;

            localIndex = row;
            chunkIndex = segmentIndex;
            return true;
        }

        /// <summary>
        /// 按全局索引移除实体，并将空位搜索下界回退到不晚于该段的位置。
        /// </summary>
        /// <param name="globalIndex"> 实体全局索引。 </param>
        /// <param name="localIndex"> 输出段内局部索引。 </param>
        /// <param name="chunkIndex"> 输出实体段索引。 </param>
        /// <param name="removedHandle"> 输出被移除实体对应句柄。 </param>
        /// <param name="changedEntity"> 输出被移动到目标位置的实体。 </param>
        /// <param name="changedHandle"> 输出被移动到目标位置的句柄。 </param>
        /// <returns> 移除成功返回 true；否则返回 false。 </returns>
        public bool TryRemoveFromSegment(int globalIndex, out int localIndex, out int chunkIndex, out ComponentHandle? removedHandle, out Entity changedEntity, out ComponentHandle? changedHandle)
        {
            changedEntity = Entity.Empty;
            removedHandle = default!;
            changedHandle = default!;
            localIndex = -1;
            chunkIndex = -1;
            var span = Span;
            if (TryFindLocalIndexForGlobalIndex(globalIndex, out localIndex, out chunkIndex))
            {
                ref var segment = ref span[chunkIndex];
                segment.Remove(localIndex, out removedHandle, out changedEntity, out changedHandle);
                _firstAvailableLowerBound = Math.Min(_firstAvailableLowerBound, chunkIndex);
                segment.Version = StampVersion;
                RemoveEmptySegments();
                return true;
            }
            return false;
        }

        /// <summary>
        /// 批量移除实体，每次成功移除后更新空位搜索下界。
        /// </summary>
        /// <param name="globalIndexs"> 全局索引集合。 </param>
        /// <param name="localIndexSpan"> 输出段内局部索引集合。 </param>
        /// <param name="chunkIndexSpan"> 输出段索引集合。 </param>
        /// <param name="removedHandles"> 输出被移除实体句柄集合。 </param>
        /// <param name="changedEntities"> 输出被移动实体集合。 </param>
        /// <param name="changedHandles"> 输出被移动句柄集合。 </param>
        /// <returns> 全部移除成功返回 true；否则返回 false。 </returns>
        public bool TryRemoveFromSegmentRange(Span<int> globalIndexs, Span<int> localIndexSpan, Span<int> chunkIndexSpan, Span<ComponentHandle?> removedHandles, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            var span = Span;
            int i = 0;
            foreach (var globalIndex in globalIndexs)
            {
                if (TryFindLocalIndexForGlobalIndex(globalIndex, out int localIndex, out int chunkIndex))
                {
                    ref var segment = ref span[chunkIndex];
                    localIndexSpan[i] = localIndex;
                    chunkIndexSpan[i] = chunkIndex;

                    segment.Remove(localIndex, out var removedHandle, out var changedEntity, out var changedHandle);
                    _firstAvailableLowerBound = Math.Min(_firstAvailableLowerBound, chunkIndex);
                    segment.Version = StampVersion;
                    removedHandles[i] = removedHandle;
                    changedEntities[i] = changedEntity;
                    changedHandles[i] = changedHandle;
                    i++;
                    continue;
                }
                else
                    return false;
            }
            RemoveEmptySegments();
            return true;
        }

        /// <summary>
        /// 批量移除实体，每次成功移除后更新空位搜索下界。
        /// </summary>
        /// <param name="globalIndexs"> 全局索引集合。 </param>
        /// <param name="localIndexSpan"> 输出段内局部索引集合。 </param>
        /// <param name="chunkIndexSpan"> 输出段索引集合。 </param>
        /// <param name="changedEntities"> 输出被移动实体集合。 </param>
        /// <param name="changedHandles"> 输出被移动句柄集合。 </param>
        /// <returns> 全部移除成功返回 true；否则返回 false。 </returns>
        public bool TryRemoveFromSegmentRange(Span<int> globalIndexs, Span<int> localIndexSpan, Span<int> chunkIndexSpan, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            var span = Span;
            int i = 0;
            foreach (var globalIndex in globalIndexs)
            {
                if (TryFindLocalIndexForGlobalIndex(globalIndex, out int localIndex, out int chunkIndex))
                {
                    ref var segment = ref span[chunkIndex];
                    localIndexSpan[i] = localIndex;
                    chunkIndexSpan[i] = chunkIndex;

                    segment.Remove(localIndex, out var removedHandle, out var changedEntity, out var changedHandle);
                    _firstAvailableLowerBound = Math.Min(_firstAvailableLowerBound, chunkIndex);
                    segment.Version = StampVersion;
                    removedHandle?.Return();
                    changedEntities[i] = changedEntity;
                    changedHandles[i] = changedHandle;
                    i++;
                    continue;
                }
                else
                    return false;
            }
            RemoveEmptySegments();
            return true;
        }

        /// <summary>
        /// 创建实体段时只租用实体数组，句柄数组由段在首次写入时租用。
        /// </summary>
        private void CreateSegment()
        {
            var capacity = Settings.GetNextArchetypeChunkSize(Count);
            var startIndex = Count == 0 ? 0 : Span[Count - 1].StartIndex + Settings.GetPreviousArchetypeChunkSize(Count - 1);
            var array = ArrayPool<Entity>.Shared.Rent(capacity);
            Add(new(array, startIndex));
        }

        #region 实体段回收

        /// <summary>
        /// 只回收末尾连续的空段，保留仍有实体的段及其行号。
        /// </summary>
        internal void RemoveEmptySegments()
        {
            while (Count > 0 && Span[Count - 1].Count == 0)
                ReturnLastSegment();
        }

        /// <summary>
        /// 原型确定性释放时回收全部剩余段，包括仍有实体的段。
        /// </summary>
        internal void ReturnAllSegments()
        {
            while (Count > 0)
                ReturnLastSegment();
        }

        /// <summary>
        /// 先从列表移除尾段，再使其持有的句柄失效并归还实际租用的数组。
        /// </summary>
        private void ReturnLastSegment()
        {
            int index = Count - 1;
            var segment = this[index];
            RemoveAt(index);
            _firstAvailableLowerBound = Math.Min(_firstAvailableLowerBound, index);

            if (segment.ComponentHandles is { } handles)
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    if (handles[i] is not { } handle)
                        continue;

                    handles[i] = null;
                    handle.Return();
                }
                ArrayPool<ComponentHandle?>.Shared.Return(handles);
            }

            ArrayPool<Entity>.Shared.Return(segment.Entities);
        }

        #endregion

        /// <summary>
        /// 从下界起按下标递增查找首个非满段，跳过的满段在释放空位前无需再查。
        /// </summary>
        /// <param name="segmentIndex">首个非满段的下标，所有段已满时为段数。</param>
        /// <returns>找到可用段时返回 true，否则返回 false。</returns>
        private bool TryGetFirstAvailableSegmentIndex(out int segmentIndex)
        {
            var segments = Span;
            int index = _firstAvailableLowerBound;
            while (index < segments.Length && !segments[index].HasFree)
                index++;

            _firstAvailableLowerBound = index;
            segmentIndex = index;
            return segmentIndex < segments.Length;
        }
    }
}
