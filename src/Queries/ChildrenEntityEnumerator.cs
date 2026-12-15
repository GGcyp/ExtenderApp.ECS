namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 子实体枚举器：基于关系目标索引的跨类型合并集合枚举（任一关系类型目标指向 target），零堆分配。
    /// 注意：遍历期间不可执行结构变更（实体增删/迁移），否则迭代行为未定义；对已销毁目标的悬挂指向值同样会被产出。
    /// </summary>
    public struct ChildrenEntityEnumerator
    {
        private readonly bool _hasChildren;
        private Dictionary<Entity, ulong>.Enumerator _enumerator;

        /// <summary>绑定指向目标的源实体集合。</summary>
        internal ChildrenEntityEnumerator(Dictionary<Entity, ulong>? children)
        {
            _hasChildren = children is not null;
            _enumerator = children?.GetEnumerator() ?? default;
        }

        /// <summary>
        /// 当前枚举到的实体。
        /// </summary>
        public Entity Current => _enumerator.Current.Key;

        /// <summary>
        /// 获取自身枚举器以支持 foreach。
        /// </summary>
        public ChildrenEntityEnumerator GetEnumerator() => this;

        /// <summary>
        /// 移动到下一个关系目标匹配的实体。
        /// </summary>
        /// <returns> 存在下一项返回 true；否则返回 false。 </returns>
        public bool MoveNext() => _hasChildren && _enumerator.MoveNext();
    }
}
