using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Systems.Parallels
{
    /// <summary>
    /// 并行系统扩展工具类，用于将实体查询核心展开为并行作业。
    /// </summary>
    internal static class ParallelSystemsExpansion
    {
        /// <summary>
        /// 按原切片规则计算每段范围并直接提交作业，不创建闭包或委托。
        /// </summary>
        private static void SubmitSegments<TSystem>(
            ParallelJobManager manager, ParallelSystemProvider<TSystem> provider,
            Archetype archetype, int total, SystemUpdateContext context, TSystem system, Type? barrier)
            where TSystem : struct, IParallelSystem
        {
            int targetSlices = Math.Max(1, Math.Max(1, manager.WorkerCount) * 2);
            int span = Math.Max(Settings.ParallelJobMinSegmentSpan, (total + targetSlices - 1) / targetSlices);
            for (int start = 0; start < total; start += span)
            {
                int length = Math.Min(span, total - start);
                manager.AddWorkItem(provider.Rent(new JobEntityQuery(archetype, start, length), context, system), barrier);
            }
        }

        /// <summary>
        /// 将查询匹配的原型展开为并行作业：所有组件列与实体段对齐时按段切片分发，任一列错位时整原型退化为单作业全量遍历。 作业内组件访问由系统委托签名在运行时解析。
        /// </summary>
        /// <typeparam name="TSystem">要执行的并行系统类型。</typeparam>
        /// <param name="manager">负责提交和等待作业的调度器。</param>
        /// <param name="queryCore">用于定位匹配原型的查询。</param>
        /// <param name="systemUpdateContext">作业使用的本帧更新上下文。</param>
        /// <param name="system">提交给各个作业的系统值。</param>
        /// <param name="barrier">可选屏障类型；不指定时由全局等待收尾。</param>
        /// <remarks>安全同步模式下，提交后会等待全部作业完成。</remarks>
        public static void AddWorkItem<TSystem>(this ParallelJobManager manager, EntityQueryCore queryCore, SystemUpdateContext systemUpdateContext, TSystem system = default, Type? barrier = null)
            where TSystem : struct, IParallelSystem
        {
            if (!queryCore.BelongsTo(systemUpdateContext.CurrentWorld.ArchetypeRepository))
                throw new ArgumentException("并行查询不属于当前世界。", nameof(queryCore));

            var head = queryCore.GetArchetypeSegmentHead();
            if (head == null)
                return;

            // 先校验并行是否启用，避免租用工作项后再抛异常导致池项泄漏。
            if (!manager.WorkersEnabled)
                throw new InvalidOperationException(
                    "当前 World 未启用并行作业调度。请使用 WorldOptions 配置 WorldParallelJobsMode.PerWorldWorkers 或 GlobalSharedWorkers，或不要调度 IParallelSystem 工作。");

            var provider = ParallelSystemProvider.Get<TSystem>();

            foreach (var archetypeSegment in head)
            {
                var archetype = archetypeSegment.Archetype;
                int total = archetype.Entities.Count;
                if (total == 0)
                    continue;

                if (!AreAllColumnsAligned(archetype))
                {
                    manager.AddWorkItem(provider.Rent(new JobEntityQuery(archetype), systemUpdateContext, system), barrier);
                    continue;
                }

                SubmitSegments(manager, provider, archetype, total, systemUpdateContext, system, barrier);
            }

            // 安全模式把每次 AddParallelSystem 视为独立并行批次：批次内的分片并行，返回前全部完成。
            if (manager.WaitForEachSubmission)
                manager.WaitUntilJobsCompleted();
        }

        /// <summary>
        /// 检查原型所有组件列的块段是否与实体段一一对齐。 空组件（tag）列没有块列表，视为恒对齐。
        /// </summary>
        internal static bool AreAllColumnsAligned(Archetype archetype)
            => archetype.AreColumnsAlignedWithEntities();
    }
}
