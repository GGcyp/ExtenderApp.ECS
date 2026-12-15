namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 实体销毁监听管理器。 按组件类型登记 <see cref="IEntityDestroyListener{TComponent}" />，
    /// 每个组件类型最多一个监听器，派发期间的注册变更仅影响后续通知。
    /// </summary>
    internal sealed class EntityDestroyListenerManager
    {
        /// <summary>
        /// 全部已登记条目（单一列表）。 登记/注销为低频操作，线性扫描即可。
        /// </summary>
        private readonly List<ListenerEntry> _entries = new();

        /// <summary>
        /// 已登记组件类型的联合掩码，用于 O(1) 判定被销毁实体是否与任何监听相关。
        /// </summary>
        private ComponentMask _listenedMask;
        private ListenerEntry[]? _snapshot;

        /// <summary>
        /// 登记指定组件类型的销毁监听器。 同一组件类型至多登记一个：重复登记同一实例为 no-op（覆盖自身），登记不同实例覆盖旧监听器。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型（无结构体约束，类组件同样支持）。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        /// <param name="listener">要登记的监听器实例。</param>
        public void Register<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            var componentType = ComponentType.Create<TComponent>();

            // 同类型覆盖：先移除该组件类型的既有条目（若有）
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].ComponentType == componentType)
                    _entries.RemoveAt(i);
            }

            _entries.Add(new ListenerEntry<TComponent, TListener>(listener));
            _listenedMask.Add(componentType);
            _snapshot = null;
        }

        /// <summary>
        /// 注销指定组件类型的销毁监听器（按组件类型删除该类型当前登记的唯一监听器）。 未登记过的类型为 no-op。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />；当前不参与匹配，保留以便与登记签名对称。</typeparam>
        /// <param name="listener">注销的监听器实例；当前不参与匹配。</param>
        public void Unregister<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            var componentType = ComponentType.Create<TComponent>();

            // 同类型至多一个条目，按组件类型删除并直接清除掩码位
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].ComponentType == componentType)
                    _entries.RemoveAt(i);
            }

            _listenedMask.Remove(componentType);
            _snapshot = null;
        }

        /// <summary>通知本次销毁命中的全部监听器，并保留各回调抛出的异常。</summary>
        internal void NotifyDestroyed(Archetype archetype, int archetypeIndex, ref List<Exception>? errors)
        {
            if (_listenedMask.IsEmpty || archetype.ComponentMask.None(_listenedMask))
                return;

            var entries = _snapshot ??= _entries.ToArray();
            ComponentMask captured = default;
            foreach (var entry in entries)
            {
                if (archetype.ComponentMask.On(entry.ComponentType) && entry.TryCapture(archetype, archetypeIndex))
                    captured.Add(entry.ComponentType);
            }
            foreach (var entry in entries)
            {
                if (!captured.On(entry.ComponentType))
                    continue;
                try
                {
                    entry.InvokeIfCaptured();
                }
                catch (Exception ex)
                {
                    (errors ??= new()).Add(ex);
                }
            }
        }

        /// <summary>
        /// 清空全部登记（World 销毁时调用，解除对监听器的引用）。
        /// </summary>
        public void Clear()
        {
            _entries.Clear();
            _snapshot = null;
            _listenedMask = default;
        }

        /// <summary>
        /// 监听器条目的非泛型抽象基类：供管理器以统一类型存储不同组件类型的条目。
        /// </summary>
        private abstract class ListenerEntry
        {
            /// <summary>
            /// 条目对应的组件类型（掩码命中检测用）。
            /// </summary>
            public abstract ComponentType ComponentType { get; }

            /// <summary>
            /// 读取实体当前组件值并压入捕获栈。 读取失败（理论不应发生）静默跳过、不抛异常。
            /// </summary>
            /// <param name="archetype">实体销毁前所属的原型。</param>
            /// <param name="archetypeIndex">实体在原型的行索引。</param>
            public abstract bool TryCapture(Archetype archetype, int archetypeIndex);

            /// <summary>
            /// 若捕获栈非空则弹出最近捕获值并回调监听器。
            /// </summary>
            public abstract void InvokeIfCaptured();
        }

        /// <summary>
        /// 泛型监听器条目：同时参数化组件类型与监听器类型，按值内联持有监听器实例（结构体监听器零装箱）。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型（无结构体约束，类组件同样支持）。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        private sealed class ListenerEntry<TComponent, TListener> : ListenerEntry
            where TListener : IEntityDestroyListener<TComponent>
        {
            /// <summary>
            /// 条目对应的组件类型（按闭合泛型缓存一次）。
            /// </summary>
            private static readonly ComponentType s_componentType = ComponentType.Create<TComponent>();

            private readonly TListener _listener;

            /// <summary>
            /// 捕获值栈：嵌套销毁重入时按 LIFO 保证取值顺序与派发嵌套一致。
            /// </summary>
            private readonly Stack<TComponent> _captured = new();

            /// <summary>
            /// 使用指定监听器实例初始化条目。
            /// </summary>
            /// <param name="listener">要持有的监听器实例。</param>
            public ListenerEntry(TListener listener) => _listener = listener;

            /// <inheritdoc cref="ListenerEntry.ComponentType" />
            public override ComponentType ComponentType => s_componentType;

            /// <inheritdoc cref="ListenerEntry.TryCapture" />
            public override bool TryCapture(Archetype archetype, int archetypeIndex)
            {
                // 登记时掩码已确认含该组件类型；读取失败属框架内部不一致，静默跳过、不抛异常
                if (archetype.TryGetComponent<TComponent>(archetypeIndex, out var component))
                {
                    _captured.Push(component);
                    return true;
                }

                return false;
            }

            /// <inheritdoc cref="ListenerEntry.InvokeIfCaptured" />
            public override void InvokeIfCaptured()
            {
                if (_captured.Count > 0)
                    _listener.OnEntityDestroyed(_captured.Pop());
            }
        }
    }
}
