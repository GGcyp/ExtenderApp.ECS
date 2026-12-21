using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 按原型筛选条件标识查询核心。返回列的顺序和版本快照由查询包装保留。
    /// </summary>
    internal readonly record struct EntityQueryDesc
    {
        /// <summary>
        /// 必须全部存在的组件，包含查询要返回的组件。
        /// </summary>
        public readonly ComponentMask All;

        /// <summary>
        /// 至少存在一种的组件，空掩码表示不限制。
        /// </summary>
        public readonly ComponentMask Any;

        /// <summary>
        /// 必须全部缺失的组件。
        /// </summary>
        public readonly ComponentMask None;

        /// <summary>
        /// 至少存在一种的关系，空掩码表示不限制。
        /// </summary>
        public readonly RelationMask Relation;

        /// <summary>
        /// 合并返回列与必需组件后，校验必需条件和排除条件是否冲突。
        /// </summary>
        /// <param name="all">必需的组件。</param>
        /// <param name="any">至少存在一种的组件。</param>
        /// <param name="none">排除的组件。</param>
        /// <param name="relation">匹配的关系类型。</param>
        internal EntityQueryDesc(ComponentMask all, ComponentMask any, ComponentMask none, RelationMask relation)
        {
            if (all.Any(none))
                throw new ArgumentException("必需组件和排除组件不能重叠。", nameof(none));

            All = all;
            Any = any;
            None = none;
            Relation = relation;
        }
    }
}
