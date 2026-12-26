using System.Runtime.CompilerServices;

namespace ExtenderApp.ECS.Components
{
    /// <summary>
    /// 管理当前世界的组件实例。写入和移除需要外部同步，无写入时允许并发读取。
    /// </summary>
    internal sealed class WorldComponentManager : DisposableObject
    {
        /// <summary>
        /// 按世界组件类型索引存放容器，空槽位表示当前世界没有该组件。
        /// </summary>
        private readonly IDisposable?[] _components = new IDisposable?[WorldComponentRegistry.MaxSharedCount];

        #region 写入

        /// <summary>
        /// 添加世界组件或覆盖已有容器中的值。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <param name="value">要写入的组件值。</param>
        /// <returns>写入成功时返回 true。</returns>
        public bool TryAddComponent<T>(in T value)
        {
            int index = GetArrayIndex(WorldComponentType.Create<T>());
            var component = (WorldComponent<T>?)_components[index];
            if (component == null)
                _components[index] = new WorldComponent<T>(value);
            else
                component.Value = value;

            return true;
        }

        /// <summary>
        /// 更新已有世界组件的值。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <param name="value">要写入的组件值。</param>
        /// <returns>组件存在并已更新时返回 true。</returns>
        public bool TrySetComponent<T>(in T value)
        {
            var component = (WorldComponent<T>?)_components[GetArrayIndex(WorldComponentType.Create<T>())];
            if (component == null)
                return false;

            component.Value = value;
            return true;
        }

        /// <summary>
        /// 设置世界组件的值，组件不存在时创建容器。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <param name="value">要写入的组件值。</param>
        public void Set<T>(in T value) => TryAddComponent(value);

        #endregion

        #region 读取

        /// <summary>
        /// 尝试读取指定类型的世界组件。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <param name="value">读取到的组件值，组件不存在时为默认值。</param>
        /// <returns>组件存在时返回 true。</returns>
        public bool TryGetComponent<T>(out T value)
        {
            var component = (WorldComponent<T>?)_components[GetArrayIndex(WorldComponentType.Create<T>())];
            if (component == null)
            {
                value = default!;
                return false;
            }

            value = component.Value;
            return true;
        }

        /// <summary>
        /// 尝试获取世界组件的值。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <param name="value">获取到的组件值，组件不存在时为默认值。</param>
        /// <returns>组件存在时返回 true。</returns>
        public bool TryGet<T>(out T value) => TryGetComponent(out value);

        /// <summary>
        /// 获取指定类型的世界组件值；若不存在则抛出 <see cref="KeyNotFoundException"/>。
        /// </summary>
        /// <typeparam name="T">世界组件的类型。</typeparam>
        /// <returns>该世界组件的值。</returns>
        /// <exception cref="KeyNotFoundException">当指定类型的世界组件不存在时抛出。</exception>
        public T Get<T>()
        {
            if (TryGetComponent<T>(out var value))
                return value;

            throw new KeyNotFoundException($"世界组件 {typeof(T).Name} 不存在。");
        }

        /// <summary>
        /// 判断是否存在指定类型的世界组件。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <returns>对应槽位已有容器时返回 true。</returns>
        public bool Has<T>() => _components[GetArrayIndex(WorldComponentType.Create<T>())] != null;

        /// <summary>
        /// 将世界组件类型的 TypeIndex 转换为内部数组索引（TypeIndex 从 1 开始，
        /// 因此数组索引为 TypeIndex - 1）。
        /// </summary>
        /// <param name="type">世界组件类型。</param>
        /// <returns>在内部数组中对应的索引。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int GetArrayIndex(WorldComponentType type) => type.TypeIndex - 1;

        #endregion

        #region 移除与释放

        /// <summary>
        /// 移除指定类型的世界组件并释放当前值持有的资源。
        /// </summary>
        /// <typeparam name="T">世界组件类型。</typeparam>
        /// <returns>找到并移除组件时返回 true。</returns>
        public bool Remove<T>()
        {
            int index = GetArrayIndex(WorldComponentType.Create<T>());
            var component = _components[index];
            if (component == null)
                return false;

            _components[index] = null;
            component.Dispose();
            return true;
        }

        /// <summary>
        /// 释放当前世界仍持有的所有组件。
        /// </summary>
        protected override void DisposeManagedResources()
        {
            for (int i = 0; i < _components.Length; i++)
            {
                var component = _components[i];
                _components[i] = null;
                component?.Dispose();
            }

            base.DisposeManagedResources();
        }

        #endregion
    }
}
