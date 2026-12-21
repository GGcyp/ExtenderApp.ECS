using ExtenderApp.ECS.Components;

namespace ExtenderApp.ECS.Archetypes
{
    /// <summary>
    /// 单个实体段的信息结构。
    /// </summary>
    internal struct ArchetypeEntitySegmentInfo
    {
        /// <summary>
        /// 段内组件句柄数组。
        /// </summary>
        public ComponentHandle?[] ComponentHandles;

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
        /// <param name="componentHandles">组件句柄数组。</param>
        /// <param name="startIndex">段起始全局索引。</param>
        public ArchetypeEntitySegmentInfo(Entity[] entities, ComponentHandle?[] componentHandles, int startIndex)
        {
            Entities = entities;
            StartIndex = startIndex;
            Count = 0;
            ComponentHandles = componentHandles;
        }

        /// <summary>
        /// 获取一个值，指示当前段是否仍有可用空间。
        /// </summary>
        public bool HasFree => Count < Entities.Length;

        /// <summary>
        /// 按段内索引移除实体，采用尾部交换策略。
        /// </summary>
        public void Remove(int index, out ComponentHandle? removedHandle, out Entity changedEntity, out ComponentHandle? changedHandle)
        {
            changedEntity = Entity.Empty;
            changedHandle = default!;
            removedHandle = default!;

            if (index < 0 || index >= Count)
                return;

            removedHandle = ComponentHandles[index];

            int last = Count - 1;
            var tail = Entities[last];
            Entities[last] = Entity.Empty;
            if (index == last)
            {
                // 清空槽位，避免残留引用让空段兜底回收（RemoveEmptySegments）把已输出/已搬走的句柄二次入池
                ComponentHandles[index] = null;
                Count--;
                return;
            }

            Entities[index] = changedEntity = tail;
            ComponentHandles[index] = changedHandle = ComponentHandles[last];
            // 清空尾部槽位，避免同一句柄对象在两个槽位被引用
            ComponentHandles[last] = null;

            if (changedHandle != null)
                changedHandle.GlobalIndex = StartIndex + index;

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
        public bool TryAdd(Entity entity, ComponentHandle? handle, out int index)
        {
            index = -1;
            // 修复：应使用 '<'，避免当 EntityCount == EManager.Length 时写入越界
            if (Count < Entities.Length)
            {
                index = Count++;
                Entities[index] = entity;
                ComponentHandles[index] = handle;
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
        /// 批量向当前段写入实体。
        /// </summary>
        public bool TryAdds(Span<Entity> entities, Span<int> globalIndexSpan, Span<ComponentHandle?> handles, out int addCount)
        {
            var available = Entities.Length - Count;
            addCount = Math.Min(available, entities.Length);

            if (addCount > 0)
            {
                entities.Slice(0, addCount).CopyTo(Entities.AsSpan(Count, addCount));
                handles.Slice(0, addCount).CopyTo(ComponentHandles.AsSpan(Count, addCount));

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
