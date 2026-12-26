namespace ExtenderApp.ECS.Components
{
    /// <summary>
    /// 保存一个世界中指定类型的唯一组件值。
    /// </summary>
    /// <typeparam name="T">世界组件类型。</typeparam>
    internal sealed class WorldComponent<T> : IDisposable
    {
        /// <summary>
        /// 当前世界持有的组件值。
        /// </summary>
        public T Value;

        /// <summary>
        /// 使用给定的组件值初始化容器。
        /// </summary>
        /// <param name="value">初始组件值。</param>
        public WorldComponent(in T value)
        {
            Value = value;
        }

        /// <summary>
        /// 释放当前组件持有的资源并清空组件值。
        /// </summary>
        public void Dispose()
        {
            if (Value is IDisposable disposable)
                disposable.Dispose();

            Value = default!;
        }
    }
}
