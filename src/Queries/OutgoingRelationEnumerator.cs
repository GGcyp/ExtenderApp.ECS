using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 枚举来源实体持有的关系类型及其目标；遍历期间不得修改结构。
    /// </summary>
    public struct OutgoingRelationEnumerator
    {
        /// <summary>
        /// 来源实体所属原型。
        /// </summary>
        private readonly Archetype? _archetype;

        /// <summary>
        /// 来源实体在原型中的行索引。
        /// </summary>
        private readonly int _index;

        /// <summary>
        /// 来源实体的关系类型枚举器。
        /// </summary>
        private RelationMask.Enumerator _relations;

        /// <summary>
        /// 绑定来源实体对应的原型及行索引。
        /// </summary>
        /// <param name="archetype">来源实体所属原型。</param>
        /// <param name="index">来源实体在原型中的行索引。</param>
        internal OutgoingRelationEnumerator(Archetype archetype, int index)
        {
            _archetype = archetype;
            _index = index;
            _relations = archetype.RelationTypes.GetEnumerator();
            Current = default;
        }

        /// <summary>
        /// 当前关系类型及完整目标实体。
        /// </summary>
        public (RelationType RelationType, Entity Target) Current { get; private set; }

        /// <summary>
        /// 获取自身枚举器以支持 foreach。
        /// </summary>
        /// <returns>当前结构体枚举器。</returns>
        public OutgoingRelationEnumerator GetEnumerator() => this;

        /// <summary>
        /// 移动到来源实体的下一条关系。
        /// </summary>
        /// <returns>存在下一条关系时返回 true，否则返回 false。</returns>
        public bool MoveNext()
        {
            if (_archetype is null)
                return false;

            while (_relations.MoveNext())
            {
                var relationType = _relations.Current;
                if (_archetype.TryGetRelationTarget(relationType, _index, out var target))
                {
                    Current = (relationType, target);
                    return true;
                }
            }

            return false;
        }
    }
}
