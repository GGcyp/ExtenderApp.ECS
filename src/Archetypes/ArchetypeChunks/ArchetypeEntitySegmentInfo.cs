using System.Buffers;
using ExtenderApp.ECS.Components;

namespace ExtenderApp.ECS.Archetypes
{
    /// <summary>
    /// 单个实体段的信息结构。
    /// </summary>
    internal struct ArchetypeEntitySegmentInfo
    {
        /// <summary>
        /// 段内组件句柄数组。首次写入有效句柄前为 null，随空段回收。
        /// </summary>
        public ComponentHandle?[]? ComponentHandles;

        /// <summary>
        /// 段内当前实体数量。
        /// </summary>
        public int Count;

        /// <summary>
        /// 段内实体数组。
        /// </summary>
        public Entity[] Entities;

        /// <summary>
        /// 段起始全局索引。
        /// </summary>
        public int StartIndex;

        /// <summary>
        /// 段上次被结构变更触碰时的世界结构版本（供 SkipUnchanged 按段跳过未变化数据）。
        /// </summary>
        public ulong Version;

        /// <summary>
        /// 判断当前实体段是否在查询快照之后发生过结构变更。
        /// </summary>
        /// <param name="version">查询快照版本，零表示关闭版本过滤。</param>
        /// <returns>关闭过滤或段版本严格大于快照版本时返回真。</returns>
        internal readonly bool MatchesVersion(ulong version) => version == 0 || Version > version;

        /// <summary>
        /// 初始化 <see cref="ArchetypeEntitySegmentInfo" /> 的新实例。
        /// </summary>
        /// <param name="entities">实体数组。</param>
        /// <param name="startIndex">段起始全局索引。</param>
        public ArchetypeEntitySegmentInfo(Entity[] entities, int startIndex)
        {
            Entities = entities;
            StartIndex = startIndex;
            Count = 0;
            ComponentHandles = null;
        }

        /// <summary>
        /// 获取段内句柄数组，首次使用时清空租入的数组再发布。
        /// </summary>
        /// <returns>当前实体段持有的唯一句柄数组。</returns>
        public ComponentHandle?[] GetOrCreateComponentHandles()
            => Volatile.Read(ref ComponentHandles) ?? RentComponentHandles();

        /// <summary>
        /// 首次租用并发布句柄数组，若其他调用已完成发布则归还本次租用的数组。
        /// </summary>
        /// <returns>发布到当前段的句柄数组。</returns>
        private ComponentHandle?[] RentComponentHandles()
        {
            var rented = ArrayPool<ComponentHandle?>.Shared.Rent(Entities.Length);
            Array.Clear(rented);
            var handles = Interlocked.CompareExchange(ref ComponentHandles, rented, null);
            if (handles == null)
                return rented;

            ArrayPool<ComponentHandle?>.Shared.Return(rented);
            return handles;
        }

        /// <summary>
        /// 获取一个值，指示当前段是否仍有可用空间。
        /// </summary>
        public bool HasFree => Count < Entities.Length;

        /// <summary>
        /// 按段内索引移除实体，采用尾部交换策略。
        /// </summary>
        /// <param name="index">待删除的段内行号。</param>
        /// <param name="removedHandle">被移除实体的句柄。</param>
        /// <param name="changedEntity">从段尾补位的实体。</param>
        /// <param name="changedHandle">补位实体的句柄。</param>
        public void Remove(int index, out ComponentHandle? removedHandle, out Entity changedEntity, out ComponentHandle? changedHandle)
        {
            changedEntity = Entity.Empty;
            changedHandle = default!;
            removedHandle = default!;

            if (index < 0 || index >= Count)
                return;

            int last = Count - 1;
            var tail = Entities[last];
            Entities[last] = Entity.Empty;
            if (index != last)
                Entities[index] = changedEntity = tail;

            if (ComponentHandles is { } handles)
            {
                removedHandle = handles[index];
                if (index != last)
                {
                    handles[index] = changedHandle = handles[last];
                    if (changedHandle != null)
                        changedHandle.GlobalIndex = StartIndex + index;
                }
                // 迁出或补位后，尾槽不再持有句柄，防止空段回收时重复归还。
                handles[last] = null;
            }
            Count--;
        }

        /// <summary>
        /// 按索引集合批量移除实体。
        /// </summary>
        public void RemoveRange(Span<int> indexs, Span<ComponentHandle?> removedHandles, Span<Entity> changedEntities, Span<ComponentHandle?> changedHandles)
        {
            for (int outIdx = 0; outIdx < indexs.Length; outIdx++)
            {
                int index = indexs[outIdx];
                Remove(index, out var removedHandle, out var changedEntity, out var changedHandle);
                removedHandles[outIdx] = removedHandle;
                changedEntities[outIdx] = changedEntity;
                changedHandles[outIdx] = changedHandle;
            }
        }

        /// <summary>
        /// 尝试添加实体到当前段。
        /// </summary>
        /// <param name="entity">待追加的实体。</param>
        /// <param name="handle">随实体传入的可选句柄。</param>
        /// <param name="index">追加的段内行号，段满时为负一。</param>
        /// <returns>是否成功追加。</returns>
        public bool TryAdd(Entity entity, ComponentHandle? handle, out int index)
        {
            index = -1;
            // 修复：应使用 '<'，避免当 EntityCount == EManager.Length 时写入越界
            if (Count < Entities.Length)
            {
                if (handle != null)
                    GetOrCreateComponentHandles()[Count] = handle;
                index = Count++;
                Entities[index] = entity;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 批量向当前段写入实体。
        /// </summary>
        public bool TryAdds(Span<Entity> entities, Span<int> globalIndexSpan, out int addCount)
        {
            var available = Entities.Length - Count;
            addCount = Math.Min(available, entities.Length);

            if (addCount > 0)
            {
                entities.Slice(0, addCount).CopyTo(Entities.AsSpan(Count, addCount));
                for (int i = 0; i < addCount; i++)
                    globalIndexSpan[i] = StartIndex + Count + i;

                Count += addCount;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 批量写入实体及其对应的可选句柄。
        /// </summary>
        /// <param name="entities">待追加的实体。</param>
        /// <param name="globalIndexSpan">接收全局行号的缓冲区。</param>
        /// <param name="handles">与实体逐行对应的句柄。</param>
        /// <param name="addCount">实际追加的行数。</param>
        /// <returns>是否至少追加了一行。</returns>
        public bool TryAdds(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles, out int addCount)
        {
            var available = Entities.Length - Count;
            addCount = Math.Min(available, entities.Length);

            if (addCount > 0)
            {
                var source = handles[..addCount];
                var target = ComponentHandles;
                if (target == null)
                {
                    foreach (var handle in source)
                    {
                        if (handle == null)
                            continue;
                        target = GetOrCreateComponentHandles();
                        break;
                    }
                }
                if (target != null)
                    source.CopyTo(target.AsSpan(Count, addCount));
                entities.Slice(0, addCount).CopyTo(Entities.AsSpan(Count, addCount));

                for (int i = 0; i < addCount; i++)
                    globalIndexSpan[i] = StartIndex + Count + i;

                Count += addCount;
                return true;
            }
            return false;
        }

        /// <summary>
        /// 判断指定全局索引是否位于当前段，并返回局部索引。
        /// </summary>
        public bool TryWithinSegment(int globalIndex, out int localIndex)
        {
            localIndex = globalIndex - StartIndex;
            return globalIndex >= StartIndex && globalIndex < StartIndex + Count;
        }

        public override string ToString() => $"SegmentInfo (StartIndex: {StartIndex}, EntityCount: {Count}, Capacity: {Entities.Length})";
    }
}
