using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Components;

namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 实体组件查找器。 基于 <see cref="ComponentHandle" /> 提供快速组件读取与写入能力。
    /// </summary>
    public readonly struct EntityComponentLookup
    {
        /// <summary>
        /// 底层组件句柄。
        /// </summary>
        private readonly ComponentHandle _handle;

        /// <summary>
        /// 创建 lookup 时的句柄代数快照：句柄对象归还对象池后代会递增，据此识别跨行复用。
        /// </summary>
        private readonly long _generation;

        /// <summary>
        /// 所属 World 的创建线程 Id，写入操作须在该线程执行。
        /// </summary>
        private readonly int _ownerThreadId;

        /// <summary>
        /// 获取一个值，指示当前 <see cref="EntityComponentLookup" /> 是否为空（未初始化或无效）。
        /// </summary>
        public bool IsEmpty => _handle == null;

        /// <summary>
        /// 当前 lookup 是否仍有效：句柄对象未被回收复用且归属 World 未释放。
        /// </summary>
        private bool IsValid => _handle != null && _handle.Generation == _generation && _handle.Manager != null;

        /// <summary>
        /// 初始化 <see cref="EntityComponentLookup" /> 的新实例。
        /// </summary>
        /// <param name="handle">组件句柄。</param>
        internal EntityComponentLookup(ComponentHandle handle, int ownerThreadId)
        {
            _handle = handle;
            _generation = handle.Generation;
            _ownerThreadId = ownerThreadId;
        }

        /// <summary>
        /// 获取指定类型组件。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <returns>组件值。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetComponent<T>()
        {
            if (!IsValid)
                throw new InvalidOperationException("组件句柄已失效（实体已销毁或句柄已被回收复用）。");

            return _handle.GetComponent<T>();
        }

        /// <summary>
        /// 设置指定类型组件。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="component">组件值。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetComponent<T>(T component)
        {
            ThrowIfInvalidOrWrongThread();
            _handle.SetComponent(component);
        }

        /// <summary>
        /// 尝试获取指定类型组件。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="component">输出组件值。</param>
        /// <returns>获取成功返回 true；否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetComponent<T>(out T component)
        {
            component = default!;
            if (!IsValid)
                return false;

            try
            {
                component = _handle.GetComponent<T>();
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 校验当前线程为主线程，否则抛出异常。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ThrowIfInvalidOrWrongThread()
        {
            if (!IsValid)
                throw new InvalidOperationException("组件句柄已失效（实体已销毁或句柄已被回收复用）。");

            if (Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("只能在创建 World 的线程调用该方法。");
        }
    }
}
