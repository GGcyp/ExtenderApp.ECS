namespace ExtenderApp.ECS.Accessors
{
    /// <summary>
    /// 对 <see cref="ChunkEntityAccessorEnumerator" /> 的包装，提供了一个扁平化的实体枚举器，允许直接枚举所有实体，而不需要关心它们所在的Chunk。
    /// </summary>
    internal struct ChunkEntityEnumerator
    {
        private ChunkEntityAccessorEnumerator cEnumerator;
        private ComponentEntityEnumerator enumerator;

        public Entity Current => enumerator.Current;

#if DEBUG
        /// <summary>
        /// 检查当前实体段在委托执行期间是否发生结构变更。
        /// </summary>
        internal void ValidateCurrentSegment() => cEnumerator.ValidateCurrentSegment();
#endif

        public ChunkEntityEnumerator(ChunkEntityAccessorEnumerator cEnumerator)
        {
            this.cEnumerator = cEnumerator;
            enumerator = default;
        }

        /// <summary>
        /// 推进到分区中的下一个实体，调试时检查当前实体段是否仍然有效。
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

                return false;
            }
        }
    }
}
