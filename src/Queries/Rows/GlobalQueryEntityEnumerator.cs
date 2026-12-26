using ExtenderApp.ECS.Accessors;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 全局查询实体枚举器，用于在所有选中原型查询中枚举实体。
    /// </summary>
    internal struct GlobalQueryEntityEnumerator
    {
        private ArchetypeEntityAccessorEnumerator aEnumerator;
        private ChunkEntityAccessorEnumerator cEnumerator;
        private ComponentEntityEnumerator enumerator;

        public Entity Current => enumerator.Current;

#if DEBUG
        /// <summary>
        /// 检查当前实体段在委托执行期间是否发生结构变更。
        /// </summary>
        internal void ValidateCurrentSegment() => cEnumerator.ValidateCurrentSegment();
#endif

        public GlobalQueryEntityEnumerator(ArchetypeEntityAccessorEnumerator aEnumerator)
        {
            this.aEnumerator = aEnumerator;
            this.cEnumerator = default;
            this.enumerator = default;
        }

        /// <summary>
        /// 推进到查询中的下一个实体，调试时检查当前实体段是否仍然有效。
        /// </summary>
        /// <returns>找到下一个实体时返回 true，否则返回 false。</returns>
        public bool MoveNext()
        {
#if DEBUG
            cEnumerator.ValidateCurrentSegment();
#endif
            while (true)
            {
                if (enumerator.MoveNext())
                    return true;

                if (cEnumerator.MoveNext())
                {
                    enumerator = cEnumerator.Current.GetEnumerator();
                    continue;
                }

                if (aEnumerator.MoveNext())
                {
                    cEnumerator = aEnumerator.Current.GetEnumerator();
                    continue;
                }

                return false;
            }
        }
    }
}
