using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 关系目标实体枚举器。 基于关系目标索引维护的子实体集合枚举，复杂度 O(子实体数)。
    /// 注意：遍历期间不可执行结构变更。
    /// </summary>
    public struct RelationTargetEntityEnumerator
    {
        private readonly HashSet<Entity>? _children;
        private HashSet<Entity>.Enumerator _enumerator;

        internal RelationTargetEntityEnumerator(HashSet<Entity>? children)
        {
            _children = children;
            _enumerator = children?.GetEnumerator() ?? default;
        }

        /// <summary>
        /// 当前枚举到的实体。
        /// </summary>
        public Entity Current => _enumerator.Current;

        /// <summary>
        /// 获取自身枚举器以支持 foreach。
        /// </summary>
        public RelationTargetEntityEnumerator GetEnumerator() => this;

        /// <summary>
        /// 移动到下一个关系目标匹配的实体。
        /// </summary>
        /// <returns> 存在下一项返回 true；否则返回 false。 </returns>
        public bool MoveNext()
        {
            if (_children == null)
                return false;

            return _enumerator.MoveNext();
        }
    }
}
