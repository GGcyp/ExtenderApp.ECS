# 变更记录

本文档按版本记录 ExtenderApp.ECS 的破坏性变更、新特性与缺陷修复。版本号遵循语义化版本；当前 `src/ExtenderApp.ECS.csproj` 中的 Version 仍为 0.0.5，本条目对应下一版本（拟 0.1.0，尚未在 csproj 中落版）。

## 0.1.0（未发布）

**主题：并行系统去 arity 化 + arity 展开生成化。**

本版本消除了全部手工按组件个数（arity ≤ 5）展开的 API 面：并行系统改为委托驱动（运行时按签名解析列），查询构建与行类型等不可约的 arity 展开改由 `tools/gen-arity.ps1` 生成，并修复了手工展开时代累积的漂移与缺陷。

### 破坏性变更

- `IParallelSystem<T1..T5>` 五个泛型接口删除，仅保留非泛型 `IParallelSystem`：
  `void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)`。
- `JobEntityQuery<T1..T5>` 五个泛型类型删除；非泛型 `JobEntityQuery` 新增 `ForEach` 委托遍历，
  组件类型由委托签名决定，配套委托类型 `JobForEach<T1..T5>`、`JobForEachEntity`。
- `AddParallelSystem` 由 60 个重载减至 6 个：
  - `AddParallelSystem<TSystem>()`
  - `AddParallelSystem<TSystem>(Type? barrier = null)`
  - `AddParallelSystem<TSystem>(in TSystem system, Type? barrier = null)`
  - `AddParallelSystem<TSystem>(EntityQueryBuilder queryBuilder, Type? barrier = null)`
  - `AddParallelSystem<TSystem>(in TSystem system, EntityQueryBuilder queryBuilder, Type? barrier = null)`
  - `AddParallelSystem<TSystem, TBarrier>()` / `AddParallelSystem<TSystem, TBarrier>(in TSystem system)`

  旧的三泛型屏障调用 `AddParallelSystem<Job, Pos, Barrier>()` 须改为 `AddParallelSystem<Job, Barrier>()`。
- `EntityQueryBuilder<TQ1..TQ5>` 五个泛型结构体删除；`World`/`SystemCreateContext`/`SystemUpdateContext`
  上的 `With<T1..T5>` 十五个方法删除。等价写法：
  `world.QueryBuilder().WithAll<T1>().WithAll<T2>().WithNone<T3>().Build<T1, T2>()`。
- 委托签名（组件组合、重复组件、非 void 返回）的校验时机由编译期推迟到首次执行（表达式树构建期，
  立即抛出 `NotSupportedException`，非静默失败）。`JobForEach<T1..T5>` 仍保证组件类型本身编译期正确。
- 类型化查询的 `Query<TDelegate>` 与 `SkipUnchanged()` 组合不再跳过未变更块（静态 foreach 遍历不受影响）。

### 迁移示例

```csharp
// 旧（0.0.5）
struct MoveJob : IParallelSystem<TestPosition, TestVelocity>
{
    public void OnUpdate(JobEntityQuery<TestPosition, TestVelocity> q, ref SystemUpdateContext ctx)
    {
        foreach (var row in q)
        {
            row.Deconstruct(out RefRW<TestPosition> p, out RefRW<TestVelocity> v);
            p.Value.X += v.Value.Dx;
        }
    }
}
updateContext.AddParallelSystem<MoveJob, TestPosition, TestVelocity, PhysicsBarrier>();

// 新（0.1.0）
struct MoveJob : IParallelSystem
{
    public void OnUpdate(JobEntityQuery q, ref SystemUpdateContext ctx)
        => q.ForEach((ref TestPosition p, ref TestVelocity v) => p.X += v.Dx);
}
updateContext.AddParallelSystem<MoveJob, PhysicsBarrier>();
```

### 新特性

- 并行系统注册无需再声明组件泛型；使用无参 `AddParallelSystem<TSystem>()` 时按委托签名过滤原型
  （缺列原型自动跳过），使用 `EntityQueryBuilder` 参数可精确控制查询条件。
- 组件个数上限可配置：`tools/gen-arity.ps1 -Arity N`（默认 5）重新生成全部 arity 展开；
  `-Check` 模式做漂移检测（与模板输出不一致时以非零退出码失败）。
- 运行时执行器（主线程 `Query<TDelegate>` 与并行 `ForEach`）按委托签名动态构造行枚举器并缓存编译结果，
  无 arity 上限（上限仅取决于生成器配置）。

### 缺陷修复

- 修复 tag（空）组件导致并行切片退化：`AreAllColumnsAligned` 原先遍历原型全部组件列，
  空组件列无块列表被判为错位，导致带 tag 的原型永远单作业全量执行；现跳过空组件列（视为恒对齐）。
- 修复手工 arity 展开的漂移（如 `WithAll<T>()` 与 `WithAny<T>()` 的 struct 约束不一致等）；
  此类代码现由生成器单一模板产出，漂移由 `-Check` 兜底。
- 主线程与并行委托执行器统一为共享的行循环构建器（`EntityQueryDelegateInvoker.BuildRowLoop`），
  消除两份同构的表达式树编译逻辑。

### 架构变更

- 删除类型：`IParallelSystem<T1..T5>`、`JobEntityQuery<T1..T5>`、`ParallelSystemProvider<T1..T5>`、
  `ParallelSystemWorkItem<T1..T5>`、`ParallelSystemsExpansion.AddWorkItem<T1..T5>`、
  `ParallelJobQueryBuilders`（整文件）。
- 新增：`JobQueryDelegateInvoker`（并行委托运行时执行器）、`ArityTypes`（开放泛型类型注册表，生成）、
  `tools/gen-arity.ps1`（arity 展开生成器）。
- arity 展开由生成器管理（9 个文件 15 个生成区 + 2 个整文件生成），维护约定：
  改展开模板后运行 `tools/gen-arity.ps1` 并提交产物；CI 或本地以 `-Check` 校验漂移。
- 行数变化（重构前后）：`EntityQueryBuilder.cs` 2236 → 397 行；
  `EntityQueryDelegateInvoker.cs` 694 → 421 行；`AddParallelSystem` 60 → 6 个重载；
  并行侧 arity 结构约 1500 行 → 0 行。

### 已知限制

- `EntityQueryRow<T1..Tn>` 的元组隐式转换受 `ValueTuple` 8 元素上限约束：n ≥ 8 时跳过
  `(T..., Entity)` 形式、n ≥ 9 时跳过全部元组形式；`Deconstruct` 与单列转换不受限。
- 委托执行器依赖表达式树编译（`Expression.Compile`）：NativeAOT/IL2CPP 环境不可用，
  Trim 需以 `DynamicDependency` 保留封闭泛型实例化。若目标平台包含 AOT，需以源生成器
  替换运行时执行器（反射面已收敛至两个文件）。
- `World.CreateEntity<T1..T5>` 与 `EntityComponentOperation.AddComponent<T1..T5>` 仍为手写
  arity-5（实体/组件操作路径，非查询路径），6 组件实体可用 `CreateEntity` 五个组件后
  `AddComponent<T>()` 单参数补齐。

### 测试

- 测试总数 120 → 124，全部通过；bench 项目编译通过。
- 新增：并行双组件 + Entity 参数写回、主线程委托遍历 ×2、tag 对齐回归测试
  （分布于 `WorldParallelForEachTests` 与 `WorldQueryTwoComponentTests`）。
- 迁移：`WorldSystemBarrierTests` 四个作业系统与全部注册调用迁移至新 API。
