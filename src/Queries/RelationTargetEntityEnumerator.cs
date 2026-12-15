namespace ExtenderApp.ECS.Queries
{
    /// <summary>枚举以指定关系指向目标的实体。枚举期间禁止结构修改。</summary>
    public struct RelationTargetEntityEnumerator
    {
        private readonly ulong _filter;
        private Dictionary<Entity, ulong>.Enumerator _enumerator;

        /// <summary>选择目标下具有指定关系的源实体。</summary>
        internal RelationTargetEntityEnumerator(Dictionary<Entity, ulong>? sources, ushort type)
        {
            _filter = sources is null ? 0UL : 1UL << type;
            _enumerator = sources?.GetEnumerator() ?? default;
        }

        /// <summary>当前匹配的源实体。</summary>
        public Entity Current => _enumerator.Current.Key;

        /// <summary>返回当前枚举器。</summary>
        public RelationTargetEntityEnumerator GetEnumerator() => this;

        /// <summary>移动到下一个具有指定关系的源实体。</summary>
        public bool MoveNext()
        {
            if (_filter == 0)
                return false;
            while (_enumerator.MoveNext())
                if ((_enumerator.Current.Value & _filter) != 0)
                    return true;
            return false;
        }
    }
}
