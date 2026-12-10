using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Entities;

namespace ExtenderApp.ECS
{
    /// <summary>
    /// CurrentWorld 的实体销毁监听相关 API 的局部实现。 提供按组件类型登记与注销实体销毁监听器的公开方法。
    /// </summary>
    public partial class World
    {
        /// <summary>
        /// 登记指定组件类型的实体销毁监听器。 之后每次实体被销毁时，若该实体包含 <typeparamref name="TComponent" /> 组件，
        /// 会在实体行移除之前、主线程上同步调用 <see cref="IEntityDestroyListener{TComponent}.OnEntityDestroyed" />，
        /// 仅传入该组件的销毁前当前值（读取后立即回调，不缓存）。
        /// 同一组件类型至多登记一个监听器：重复登记同一实例为 no-op，登记不同实例覆盖旧监听器。
        /// 回调内允许销毁其它实体；回调内销毁同一实体会导致递归回调，属未定义行为，禁止。
        /// 注：C# 类型推断不参与约束反推，两个类型参数均须显式写出（组件类型在前、监听器类型在后）。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型（无结构体约束，类组件同样支持）。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />。</typeparam>
        /// <param name="listener">要登记的监听器实例。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RegisterDestroyListener<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            ThrowIfNotMainThread();
            DestroyListenerManager.Register<TComponent, TListener>(listener);
        }

        /// <summary>
        /// 注销指定组件类型的实体销毁监听器（按组件类型删除该类型当前登记的唯一监听器）。 未登记过的类型为 no-op。
        /// 注：C# 类型推断不参与约束反推，两个类型参数均须显式写出（组件类型在前、监听器类型在后）。
        /// </summary>
        /// <typeparam name="TComponent">被监听销毁的组件类型。</typeparam>
        /// <typeparam name="TListener">监听器类型，须实现 <see cref="IEntityDestroyListener{TComponent}" />；当前不参与匹配，保留以便与登记签名对称。</typeparam>
        /// <param name="listener">注销的监听器实例；当前不参与匹配。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnregisterDestroyListener<TComponent, TListener>(TListener listener)
            where TListener : IEntityDestroyListener<TComponent>
        {
            ThrowIfNotMainThread();
            DestroyListenerManager.Unregister<TComponent, TListener>(listener);
        }
    }
}
