using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 枚举指向指定目标的匹配关系；单类型查询可在其他关系变动后继续。
    /// </summary>
    public struct RelationTargetEntityEnumerator
    {
        private readonly ulong _filter;
        private EntityManager.IncomingEnumerator _enumerator;

        /// <summary>
        /// 选择目标下具有指定关系的源实体。
        /// </summary>
        internal RelationTargetEntityEnumerator(EntityManager.IncomingEnumerator sources, ushort type)
            : this(sources, 1UL << type)
        {
        }

        /// <summary>
        /// 保存组合掩码，由遍历过程过滤来源。
        /// </summary>
        internal RelationTargetEntityEnumerator(EntityManager.IncomingEnumerator sources, ulong filter)
        {
            _filter = filter;
            _enumerator = sources;
        }

        /// <summary>
        /// 当前匹配的源实体。
        /// </summary>
        public Entity Current => _enumerator.Current.Source;

        /// <summary>
        /// 返回当前枚举器。
        /// </summary>
        public RelationTargetEntityEnumerator GetEnumerator() => this;

        /// <summary>
        /// 移动到下一个具有指定关系的源实体。
        /// </summary>
        public bool MoveNext()
        {
            if (_filter == 0)
                return false;
            while (_enumerator.MoveNext())
            {
                ulong matched = _enumerator.Current.Types & _filter;
                if (matched == _filter)
                    return true;
            }
            return false;
        }
    }
}