using System;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Systems.Parallels
{
    /// <summary>
    /// 并行系统扩展工具类，用于将实体查询核心展开为并行作业。
    /// </summary>
    internal static class ParallelSystemsExpansion
    {
        /// <summary>
        /// 将 <paramref name="totalSegments"/> 个段按 worker 数均分为若干份并逐份回调。
        /// 每份段数 = max(<see cref="Settings.ParallelJobMinSegmentSpan"/>, 总段数 / (worker 数 × 2))，
        /// 目标份数取 worker 数的两倍以兼顾负载均衡与调度开销。
        /// </summary>
        /// <param name="totalSegments">要切分的总段数（大于 0）。</param>
        /// <param name="workerCount">后台 worker 数量。</param>
        /// <param name="addSlice">逐份回调：起始段索引与段数。</param>
        private static void ForEachSegment(int totalSegments, int workerCount, Action<int, int> addSlice)
        {
            int targetSlices = Math.Max(1, Math.Max(1, workerCount) * 2);
            int span = Math.Max(Settings.ParallelJobMinSegmentSpan, (totalSegments + targetSlices - 1) / targetSlices);
            for (int start = 0; start < totalSegments; start += span)
            {
                int length = Math.Min(span, totalSegments - start);
                addSlice(start, length);
            }
        }

        /// <summary>
        /// 将查询匹配的原型展开为并行作业：所有组件列与实体段对齐时按段切片分发，任一列错位时整原型退化为单作业全量遍历。
        /// 作业内组件访问由系统委托签名在运行时解析。
        /// </summary>
        public static void AddWorkItem<TSystem>(this ParallelJobManager manager, EntityQueryCore queryCore, SystemUpdateContext systemUpdateContext, TSystem system = default, Type? barrier = null)
            where TSystem : struct, IParallelSystem
        {
            var head = queryCore.GetArchetypeSegmentHead();
            if (head == null)
                return;

            var provider = ParallelSystemProvider.Get<TSystem>();

            foreach (var archetypeSegment in head)
            {
                var archetype = archetypeSegment.Archetype;
                int total = archetype.Entities.Count;
                if (total == 0 || !AreAllColumnsAligned(archetype))
                {
                    manager.AddWorkItem(provider.Rent(new JobEntityQuery(archetype), systemUpdateContext, system), barrier);
                    continue;
                }

                ForEachSegment(total, manager.WorkerCount, (start, span) =>
                {
                    manager.AddWorkItem(provider.Rent(new JobEntityQuery(archetype, start, span), systemUpdateContext, system), barrier);
                });
            }

            // 安全模式把每次 AddParallelSystem 视为独立并行批次：批次内的分片并行，返回前全部完成。
            if (manager.WaitForEachSubmission)
                manager.WaitUntilJobsCompleted();
        }

        /// <summary>
        /// 检查原型所有组件列的块段是否与实体段一一对齐。 空组件（tag）列没有块列表，视为恒对齐。
        /// </summary>
        internal static bool AreAllColumnsAligned(Archetype archetype)
        {
            var mask = archetype.ComponentMask;
            var entities = archetype.Entities;
            foreach (var componentType in mask)
            {
                if (componentType.IsEmptyComponent)
                    continue;

                if (!mask.TryGetEncodedPosition(componentType, out int column) ||
                    !archetype.TryGetChunkList(column, out var chunkList) ||
                    chunkList == null ||
                    chunkList.Count != entities.Count)
                    return false;
            }

            return true;
        }
    }
}
