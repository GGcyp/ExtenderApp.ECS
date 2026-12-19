using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>枚举指向同一目标的来源和关系；不读取其他组件。</summary>
    public struct IncomingRelationEnumerator
    {
        private EntityManager.IncomingEnumerator _entries;

        internal IncomingRelationEnumerator(EntityManager.IncomingEnumerator entries)
            => _entries = entries;

        /// <summary>当前来源实体及它指向查询目标的全部关系。</summary>
        public (Entity Source, RelationMask Relations) Current
        {
            get
            {
                var (source, types) = _entries.Current;
                return (source, new RelationMask(types));
            }
        }

        /// <summary>返回支持 foreach 的枚举器。</summary>
        public IncomingRelationEnumerator GetEnumerator() => this;

        /// <summary>移动到下一个来源实体。</summary>
        public bool MoveNext() => _entries.MoveNext();
    }
}