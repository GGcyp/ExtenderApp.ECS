namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 系统注册时的调度配置：直接结构修改权限、屏障依赖与显式运行顺序。
    /// </summary>
    public struct SystemConfig
    {
        /// <summary>
        /// 默认配置：不允许直接结构修改，无屏障依赖与顺序约束。
        /// </summary>
        public static SystemConfig Default => default;

        /// <summary>
        /// 是否允许在 OnUpdate 中直接对 World 进行结构修改（增删实体、组件或关系）。为 true 时系统默认排在未声明系统之前，且运行前等待全部并行作业完成。
        /// </summary>
        public bool DirectStructuralChanges;

        /// <summary>
        /// 本系统运行前需等待完成的并行作业屏障标记类型。
        /// </summary>
        public Type[]? AfterBarriers;

        /// <summary>
        /// 声明本系统在 OnUpdate 中会提交的并行作业屏障标记类型。调度期据此建立静态依赖边：
        /// 声明提交屏障 X 的系统排在声明等待屏障 X 的系统之前；运行期屏障等待保留为兜底。
        /// </summary>
        public Type[]? ProducesBarriers;

        /// <summary>
        /// 必须在本系统之前运行的系统类型。
        /// </summary>
        public Type[]? RunBeforeSystems;

        /// <summary>
        /// 必须在本系统之后运行的系统类型。
        /// </summary>
        public Type[]? RunAfterSystems;
    }
}
