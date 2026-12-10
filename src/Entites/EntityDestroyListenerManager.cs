namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 实体销毁监听管理器。 按组件类型登记 <see cref="IEntityDestroyListener{TComponent}" />，
    /// 同一组件类型至多登记一个监听器（后登记覆盖先登记）。 实体销毁时单次遍历全部条目：
    /// 实体掩码命中条目组件类型即读取该组件当前值并立即回调，不保存任何快照。 仅主线程访问。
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
        }

        /// <summary>
        /// 派发销毁通知：实体行移除之前调用，单次遍历条目，掩码命中的条目读取组件当前值并立即回调。 不保存快照；回调发生在移除之前，因此回调内销毁其它实体安全（嵌套派发读各自的行）， 但回调内销毁同一实体会导致递归回调，属未定义行为。 回调抛异常直接上抛，本次事件剩余监听器不再调用。
        /// </summary>
        /// <param name="archetype">实体销毁前所属的原型。</param>
        /// <param name="archetypeIndex">实体在原型的行索引。</param>
        public void NotifyDestroyed(Archetype archetype, int archetypeIndex)
        {
            if (_listenedMask.IsEmpty || archetype.ComponentMask.None(_listenedMask))
                return;

            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (archetype.ComponentMask.On(entry.ComponentType))
                    entry.Invoke(archetype, archetypeIndex);
            }
        }

        /// <summary>
        /// 清空全部登记（World 销毁时调用，解除对监听器的引用）。
        /// </summary>
        public void Clear()
        {
            _entries.Clear();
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
            /// 读取实体当前组件值并立即回调监听器。 读取失败（理论不应发生）静默跳过、不抛异常。
            /// </summary>
            /// <param name="archetype">实体销毁前所属的原型。</param>
            /// <param name="archetypeIndex">实体在原型的行索引。</param>
            public abstract void Invoke(Archetype archetype, int archetypeIndex);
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
            /// 使用指定监听器实例初始化条目。
            /// </summary>
            /// <param name="listener">要持有的监听器实例。</param>
            public ListenerEntry(TListener listener) => _listener = listener;

            /// <inheritdoc cref="ListenerEntry.ComponentType" />
            public override ComponentType ComponentType => s_componentType;

            /// <inheritdoc cref="ListenerEntry.Invoke" />
            public override void Invoke(Archetype archetype, int archetypeIndex)
            {
                // 登记时掩码已确认含该组件类型；读取失败属框架内部不一致，静默跳过、不抛异常
                if (archetype.TryGetComponent<TComponent>(archetypeIndex, out var component))
                    _listener.OnEntityDestroyed(component);
            }
        }
    }
}