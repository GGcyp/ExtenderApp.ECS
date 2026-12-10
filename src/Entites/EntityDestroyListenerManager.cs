namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 实体销毁监听管理器。 按组件类型登记 <see cref="IEntityDestroyListener{TComponent}" />，
    /// 销毁实体时先捕获匹配组件的销毁前快照，行移除后再按登记顺序派发回调。
    /// 两阶段（捕获 → 移除 → 派发）保证：
    /// 回调内再次销毁同一实体会被版本校验拦截，不会重复回调；
    /// 回调内销毁其它实体时嵌套事件按 LIFO 各持快照，互不串扰；
    /// 回调抛异常时本次事件未派发部分被丢弃，异常继续上抛且不污染后续事件。
    /// 仅主线程访问。
    /// </summary>
    internal sealed class EntityDestroyListenerManager
    {
        /// <summary>
        /// 组件类型索引上限（与 <see cref="ComponentMask" /> 的 512 位容量对齐）。 TypeIndex 从 1 开始分配，数组多留 1 位。
        /// </summary>
        private const int ListenerTypeCapacity = 512;

        /// <summary>
        /// 按组件类型索引存放的监听器条目列表。 登记/注销采用写时复制替换列表引用，进行中的派发遍历不受影响。
        /// </summary>
        private readonly List<ListenerEntry>?[] _entriesByType = new List<ListenerEntry>?[ListenerTypeCapacity + 1];

        /// <summary>
        /// 已登记组件类型的联合掩码，用于 O(1) 判定被销毁实体是否与任何监听相关。
        /// </summary>
        private ComponentMask _listenedMask;

        /// <summary>
        /// 待派发条目栈。 捕获阶段按派发顺序压入条目，null 元素为一次销毁事件的边界标记；
        /// 嵌套销毁事件按 LIFO 压栈/弹栈，保证回调重入时各事件快照互不串扰。
        /// </summary>
        private readonly List<ListenerEntry?> _pendingEntries = new();

        /// <summary>
        /// 登记指定组件类型的销毁监听器。 重复登记同一监听器实例为 no-op。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型（无结构体约束，类组件同样支持）。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        /// <param name="listener">要登记的监听器实例。</param>
        public void Register<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            var componentType = ComponentType.Create<TComponent>();
            int typeIndex = componentType.TypeIndex;

            var current = _entriesByType[typeIndex];
            List<ListenerEntry> next;
            if (current == null)
            {
                next = new List<ListenerEntry>();
            }
            else
            {
                foreach (var entry in current)
                {
                    if (entry is ListenerEntry<TComponent, TListener> typed &&
                        EqualityComparer<TListener>.Default.Equals(typed.Listener, listener))
                        return; // 幂等：同一监听器实例不重复登记
                }

                next = new List<ListenerEntry>(current); // 写时复制
            }

            next.Add(new ListenerEntry<TComponent, TListener>(listener));
            _entriesByType[typeIndex] = next;
            _listenedMask.Add(componentType);
        }

        /// <summary>
        /// 注销指定组件类型的销毁监听器。 未登记过的实例为 no-op；注销不保证中止已开始的派发。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        /// <param name="listener">要注销的监听器实例。</param>
        public void Unregister<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            var componentType = ComponentType.Create<TComponent>();
            int typeIndex = componentType.TypeIndex;

            var current = _entriesByType[typeIndex];
            if (current == null)
                return;

            List<ListenerEntry>? next = null;
            for (int i = current.Count - 1; i >= 0; i--)
            {
                if (current[i] is ListenerEntry<TComponent, TListener> typed &&
                    EqualityComparer<TListener>.Default.Equals(typed.Listener, listener))
                {
                    next ??= new List<ListenerEntry>(current); // 写时复制
                    next.RemoveAt(i);
                }
            }

            if (next == null)
                return; // 未找到，no-op

            if (next.Count == 0)
            {
                _entriesByType[typeIndex] = null;
                _listenedMask.Remove(componentType);
            }
            else
            {
                _entriesByType[typeIndex] = next;
            }
        }

        /// <summary>
        /// 捕获阶段：读取被销毁实体上所有已监听组件类型的销毁前快照并压入待派发栈。
        /// 必须在 Archetype 行移除之前调用；捕获期间不执行任何用户代码。
        /// </summary>
        /// <param name="archetype">实体销毁前所属的原型。</param>
        /// <param name="archetypeIndex">实体在原型的行索引。</param>
        /// <returns>压入了事件边界标记（即存在待派发内容）返回 true；实体与任何监听无关返回 false。</returns>
        public bool CaptureDestroyed(Archetype archetype, int archetypeIndex)
        {
            if (_listenedMask.IsEmpty || archetype.ComponentMask.None(_listenedMask))
                return false;

            _pendingEntries.Add(null); // 事件边界标记

            foreach (var componentType in _listenedMask)
            {
                if (!archetype.ComponentMask.On(componentType))
                    continue;

                var entries = _entriesByType[componentType.TypeIndex];
                if (entries == null)
                    continue;

                for (int i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.Capture(archetype, archetypeIndex))
                        _pendingEntries.Add(entry);
                }
            }

            return true;
        }

        /// <summary>
        /// 派发阶段：在 Archetype 行移除之后调用，按捕获顺序（组件类型顺序、同类型登记顺序）依次回调监听器。
        /// 捕获与派发之间无用户代码，栈顶的 null 标记必属本次事件，因此嵌套事件各自弹到自己的边界标记。
        /// </summary>
        public void DispatchCaptured()
        {
            if (_pendingEntries.Count == 0)
                return;

            // 定位本次事件的边界标记（栈顶方向最近的 null 标记）
            int marker = _pendingEntries.Count - 1;
            while (marker >= 0 && _pendingEntries[marker] != null)
                marker--;

            // 派发游标：只有游标之后的条目才属于「本次事件尚未派发」的范围。
            // 抛异常的条目已在自己内部弹出了快照，视为已消费，不参与丢弃；
            // 嵌套事件发生在游标指向条目的回调内，其标记与条目压在栈顶并自清，不影响本游标。
            int current = marker + 1;
            try
            {
                while (current < _pendingEntries.Count)
                {
                    _pendingEntries[current]!.Dispatch();
                    current++;
                }
            }
            finally
            {
                // 无论正常结束还是回调抛异常，丢弃本次事件中未派发条目的捕获快照，
                // 避免残留值被下一次事件误用（外层事件压在快照栈底的值不受影响）。
                for (int i = _pendingEntries.Count - 1; i > current; i--)
                    _pendingEntries[i]?.DiscardPending();

                _pendingEntries.RemoveRange(marker, _pendingEntries.Count - marker);
            }
        }

        /// <summary>
        /// 清空全部登记与待派发状态（World 销毁时调用，解除对监听器与捕获快照的引用）。
        /// </summary>
        public void Clear()
        {
            Array.Clear(_entriesByType);
            _listenedMask = default;
            _pendingEntries.Clear();
        }

        /// <summary>
        /// 监听器条目的非泛型抽象基类：供管理器以统一类型存储不同组件类型的条目。
        /// </summary>
        private abstract class ListenerEntry
        {
            /// <summary>
            /// 捕获实体销毁前的组件快照。 读取成功返回 true；读取失败（理论不应发生）返回 false 且不产生回调。
            /// </summary>
            /// <param name="archetype">实体销毁前所属的原型。</param>
            /// <param name="archetypeIndex">实体在原型的行索引。</param>
            public abstract bool Capture(Archetype archetype, int archetypeIndex);

            /// <summary>
            /// 用最近一次捕获的快照回调监听器（按栈顶取值，与嵌套销毁事件的 LIFO 顺序对应）。
            /// </summary>
            public abstract void Dispatch();

            /// <summary>
            /// 丢弃最近一次未派发的捕获快照（事件派发中断时清理用）。
            /// </summary>
            public abstract void DiscardPending();
        }

        /// <summary>
        /// 泛型监听器条目：同时参数化组件类型与监听器类型，按值内联持有监听器实例（结构体监听器零装箱）。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型（无结构体约束，类组件同样支持）。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        private sealed class ListenerEntry<TComponent, TListener> : ListenerEntry
            where TListener : IEntityDestroyListener<TComponent>
        {
            private readonly TListener _listener;

            /// <summary>
            /// 待派发的组件快照栈：捕获压栈、派发弹栈，LIFO 对应嵌套销毁事件的调用栈顺序。
            /// </summary>
            private readonly List<TComponent> _pendingValues = new();

            /// <summary>
            /// 使用指定监听器实例初始化条目。
            /// </summary>
            /// <param name="listener">要持有的监听器实例。</param>
            public ListenerEntry(TListener listener) => _listener = listener;

            /// <summary>
            /// 当前条目持有的监听器实例（供登记幂等与注销匹配使用）。
            /// </summary>
            public TListener Listener => _listener;

            /// <inheritdoc cref="ListenerEntry.Capture" />
            public override bool Capture(Archetype archetype, int archetypeIndex)
            {
                // 登记时掩码已确认含该组件类型；读取失败属框架内部不一致，静默跳过、不抛异常
                if (!archetype.TryGetComponent<TComponent>(archetypeIndex, out var component))
                    return false;

                _pendingValues.Add(component);
                return true;
            }

            /// <inheritdoc cref="ListenerEntry.Dispatch" />
            public override void Dispatch()
            {
                int last = _pendingValues.Count - 1;
                var component = _pendingValues[last];
                _pendingValues.RemoveAt(last);
                _listener.OnEntityDestroyed(component);
            }

            /// <inheritdoc cref="ListenerEntry.DiscardPending" />
            public override void DiscardPending()
            {
                if (_pendingValues.Count > 0)
                    _pendingValues.RemoveAt(_pendingValues.Count - 1);
            }
        }
    }
}
