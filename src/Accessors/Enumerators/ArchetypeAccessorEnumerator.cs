using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Accessors
{
    /// <summary>
    /// 在查询匹配的 Archetype 链表上逐个定位包含目标组件列的 Archetype，并为每个 Archetype 提供对应的块级访问器（ChunkAccessor&lt;T1&gt;）。
    /// </summary>
    internal struct ArchetypeAccessorEnumerator<T>
    {
        private readonly ulong _version;
        private readonly ComponentType _componentType;
        private ArchetypeSegment? nextSegment;

        /// <summary>
        /// 当前定位到的块级访问器（在 MoveNext 返回 true 后可用）。
        /// </summary>
        public ChunkAccessor<T> Current { get; private set; }

        /// <summary>
        /// 使用给定的 Archetype 链表头和版本号初始化定位器实例。
        /// </summary>
        internal ArchetypeAccessorEnumerator(ArchetypeSegment? nextSegment, ulong version = 0)
        {
            _componentType = ComponentType.Create<T>();
            _version = version;
            this.nextSegment = nextSegment;
        }

        /// <summary>
        /// 定位下一个包含目标组件列的 Archetype，并设置 <see cref="Current" />；找到则返回 true，否则返回 false。
        /// </summary>
        public bool MoveNext()
        {
            while (nextSegment != null)
            {
                var archetype = nextSegment.Archetype;

                if (!archetype.ComponentMask.TryGetEncodedPosition(_componentType, out var columnIndex) ||
                    !archetype.TryGetChunkList<T>(columnIndex, out var list))
                {
                    nextSegment = nextSegment.Next;
                    continue;
                }

                // 列与实体段对齐的原型按段版本过滤（与实体枚举器同一阈值），不对齐的原型该列全遍历。
                Current = _version != 0 && archetype.AreColumnsAlignedWithEntities()
                    ? new(list, archetype.Entities, _version)
                    : new(list);
                nextSegment = nextSegment.Next;
                return true;
            }
            return false;
        }
    }
}
