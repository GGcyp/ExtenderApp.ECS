# ExtenderApp.ECS

面向 .NET 的 ECS（Entity-Component-System）库：以 `World` 管理实体与原型，通过 `SystemUpdateContext` 构建查询、驱动系统，并支持并行作业与命令缓冲回放。

**作者：** GGGcyp  
**许可证：** [MIT](LICENSE.txt)

---

## 特性概览

- **World**：实体创建/销毁、组件读写、世界组件、命令缓冲与系统组调度。
- **查询**：`Query<T1,...,T8>()`、`EntityQueryBuilder` / `With<...>()`、`EntityQueryRow` 行遍历（`Deconstruct` 引用解构 / 元组隐式转换）。
- **系统**：`ISystem` 生命周期（`OnCreate` / `OnStart` / `OnUpdate` / `OnStop` / `OnDestroy`），`IParallelSystem<...>` + `AddParallelSystem` 并行遍历。
- **作业屏障**：并行作业可挂到类型标记屏障，主线程系统注册时声明前置依赖，运行前等待对应作业完成。
- **线程**：`World` 与 `SystemUpdateContext` 相关 API 需在**创建该 World 的线程**上使用（内部会做检测，不再依赖全局主线程记录）。

---

## 组件类型：值类型与托管堆上的类

本框架**允许将组件声明为引用类型（`class`）**，即数据可存放在**托管堆**上；也支持常见的 **`struct` 组件**。

| 方式 | 说明 |
|------|------|
| **`struct` 组件** | 更利于连续内存与缓存友好遍历，适合高频模拟与大量实体。 |
| **`class` 组件** | 可用，但会引入**堆分配、GC 压力与间接访问**；是否可接受由**使用方根据场景自行评估**。 |

并行路径中若组件为引用类型，同样需注意**多线程下的可见性与竞态**（与任何共享可变引用类型相同），请自行设计同步或不可变策略。

**类型上限**：组件类型最多 511 种、关系类型最多 63 种、世界组件类型最多 256 种（掩码位宽决定）；超限注册会抛出异常，而不是静默写坏内存。

---

## 安装

在解决方案中引用库项目：

```xml
<ItemGroup>
  <ProjectReference Include="src/ExtenderApp.ECS/ExtenderApp.ECS.csproj" />
</ItemGroup>
```

解决方案入口：`ExtenderApp.ECS.slnx`（含库 `src/ExtenderApp.ECS`、测试库 `test/ECSTest`、控制台入口 `test/ECSTest.App`）。

---

## 快速开始

### 1. 定义组件（`struct` 示例）

```csharp
public struct Position
{
    public float X;
    public float Y;
}
```

引用类型组件示例（性能与线程安全由使用方评估）：

```csharp
public class InventoryData
{
    public List<int> ItemIds { get; } = new();
}
```

### 2. 实现系统

系统需实现 `ISystem`，通常实现为 **`struct`**（满足 `new()` 约束，无额外堆分配）：

```csharp
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Systems;

public struct MoveSystem : ISystem
{
    public void OnCreate(ref SystemCreateContext createContext) { }
    public void OnStart() { }

    public void OnUpdate(ref SystemUpdateContext updateContext)
    {
        var query = updateContext.Query<Position>();
        foreach (var row in query)
        {
            row.DeconstructRefs(out RefRW<Position> pos);
            pos.Value.X += 1f * updateContext.DeltaTime;
        }
    }

    public void OnStop() { }
    public void OnDestroy() { }
}
```

### 3. 创建 World、注册系统并驱动循环

```csharp
using ExtenderApp.ECS;

var world = new World();

// 向默认每帧组注册系统（还可选用 AddRenderingFrameSystem、AddFixedUpdateSystem 等）
world.AddDefaultFrameSystem<MoveSystem>();

world.InitializeSystems();
world.StartSystems();

// 创建实体（多组件重载见 World.CreateEntity<T1,...>）
world.CreateEntity(new Position { X = 0, Y = 0 });

var sw = System.Diagnostics.Stopwatch.StartNew();
double last = 0;

for (int i = 0; i < 60; i++)
{
    double t = sw.Elapsed.TotalSeconds;
    float dt = (float)(t - last);
    last = t;

    world.Update(dt);
}

world.StopSystems();
world.DestroySystems();
```

`Update(float deltaTime)` 依次驱动逻辑组和呈现组，并在每组结束后回放命令缓冲，因此逻辑组通过命令创建或迁移的实体可被同一轮呈现组查询到。需要多次模拟、单次呈现时，可分别调用 `UpdateSimulation` 和 `UpdatePresentation`。固定步长逻辑可使用 `FixedUpdate`，并读取独立递增的 `SystemUpdateContext.FixedTime` / `FixedTick`；`Time` / `FrameIndex` 仍表示每帧仿真时钟。

---

## 查询与写入

- **快捷查询**：`updateContext.Query<T>()` 等价于 `With<T>().Build()`。
- **复杂条件**：使用 `updateContext.QueryBuilder()` 或 `With<T1,...>()` 链式配置后 `Build()`。
- **链式剔除**：类型化查询支持 `query.Without<TX>()`（等价于追加 `WithNone<TX>()`）；`WithNone`/`Without` 与查询组件重叠时抛异常，不会静默产生永远为空的查询。
- **按行访问**：`foreach` 得到 `EntityQueryRow<...>`；`Deconstruct(out RefRW<T>...)` 取可写引用做原地修改，隐式转换取 `RefRO<T>` 只读引用或组件值。注意隐式转 `(T1, ...)` 元组/单组件值会产生整列值拷贝，性能敏感路径请用 `Deconstruct`。

---

## 实体数量统计

```csharp
int count = world.GetEntityCount();   // 当前存活实体总数
```

`GetEntityCount()` 返回当前世界内存活的实体总数，创建（含批量）与销毁时实时更新，可在任意时刻调用（主线程 API）。

---

## 实体销毁监听（Destroy Listener）

实体销毁时，按组件类型通知监听器：若被销毁实体包含已登记的组件类型，监听器会收到**该组件销毁前的快照值**（回调只携带组件自身，不携带实体句柄与其它组件）。

```csharp
using ExtenderApp.ECS;
using ExtenderApp.ECS.Entities;

// 监听器：实现按组件类型参数化的接口，无任何泛型约束（class 组件同样支持）
public sealed class PositionDestroyListener : IEntityDestroyListener<Position>
{
    public void OnEntityDestroyed(Position component)
    {
        Console.WriteLine($"销毁时坐标快照: {component.X}, {component.Y}");
    }
}

var listener = new PositionDestroyListener();
world.RegisterDestroyListener<Position, PositionDestroyListener>(listener);   // 登记
world.UnregisterDestroyListener<Position, PositionDestroyListener>(listener); // 注销
```

- **调用写法**：两个类型参数均须显式写出（组件类型在前、监听器类型在后）；C# 类型推断不参与约束反推，不能只写一个或省略。
- **匹配语义**：单组件匹配——实体包含哪个已登记组件类型就触发哪个；同一实体匹配多个类型时各类型独立触发，每次回调只带那一个组件。
- **登记与注销**：同一组件类型至多登记一个监听器——重复登记同一实例为 no-op，登记不同实例**覆盖**旧监听器；注销按组件类型删除该类型当前登记的唯一监听器，未登记类型为 no-op。
- **覆盖路径**：直接销毁、批量销毁、级联删除、按查询销毁、命令缓冲回放销毁，全部触发监听。
- **语义约定**：
  - 主线程同步回调，发生在实体行移除之前；读取组件当前值后立即回调，框架不缓存快照。
  - 同一实体的多个监听器会先在回调前统一捕获各自组件值，再依次回调（嵌套销毁时按 LIFO 取值，保证每个监听器都拿到本实体的销毁前值）。
  - 重复销毁、版本不匹配的失效句柄不触发。
  - 组件读取失败（理论不应发生）静默跳过，不抛异常。
  - 回调内允许销毁其它实体（嵌套派发各读各的行）；回调内销毁同一实体会导致递归回调，属未定义行为，禁止。
  - 回调抛异常直接上抛，本次事件剩余监听器不再调用。

---

## 并行系统（简介）

实现 `IParallelSystem<T1,...>`，在 `OnUpdate(JobEntityQuery<...> queryResult, ref SystemUpdateContext updateContext)` 中遍历 `queryResult`。在主线程系统的 `OnUpdate` 里通过 `updateContext.AddParallelSystem<TSystem, T1, ...>()` 注册作业。

结构性变更应写入 `SystemUpdateContext.CommandBuffer`，由框架在回放阶段应用。详细约定见接口 XML 注释与 `test/ECSTest` 中的示例（如 `WorldSystemBarrierTests` 中的并行作业与屏障用法）。

---

## 性能基准

基准项目位于 `bench/`。使用 BenchmarkDotNet 在 Release 配置运行组件访问、查询、50 组件原型遍历、结构迁移、实体创建、关系操作和系统更新基准：

```powershell
dotnet run --project bench/Bench.csproj -c Release -- --bdn --filter "*Benchmarks*"
```

快速检查指定场景：所选方法的每个参数组合不预热、只实测一遍：

```powershell
dotnet run --project bench/Bench.csproj -c Release -- --bdn --once --filter "*FiftyComponentBenchmarks.QueryOneColumnReadWrite*"
```

结果（均值、误差范围与 GC 分配）写入仓库根目录的 `BenchmarkDotNet.Artifacts/results/`。`--once` 适合快速检查，不适合据此判断性能差异；发布性能结论前，建议在固定硬件、固定 .NET Runtime 下使用默认短基准或更长运行时间，并单独补测并行调度、命令缓冲回放和大规模实体场景。

---

## 作业屏障（并行系统前置依赖）

并行作业提交即执行；若某个主线程系统需要读取先前提交作业的结果，可用「屏障」声明前置依赖：框架在该系统运行前等待指定屏障上的作业全部完成。

```csharp
public struct PhysicsBarrier { }   // 屏障标记（空结构体，仅作编译期标识）

// 提交侧：在主线程系统内把并行作业挂到 PhysicsBarrier（T1～T8 均有泛型屏障重载）
updateContext.AddParallelSystem<MoveJob, Position, PhysicsBarrier>();

// 等待侧：注册系统时声明依赖；运行前框架等待该屏障上的作业完成
world.AddDefaultFrameSystem<ReadPhysicsSystem, PhysicsBarrier>();
```

- **提交 API**：`AddParallelSystem<TSystem, T1, TBarrier>()`（含带系统状态重载）；任意屏障也可用 `Type` 参数形式，如 `AddParallelSystem<TSystem, T1>(typeof(PhysicsBarrier))`。
- **等待 API**：`AddDefaultFrameSystem` / `AddRenderingFrameSystem` / `AddFixedUpdateSystem` 的 `<TSystem, TBarrier>`、`<TSystem, TBarrier1, TBarrier2>`、`<TSystem, TBarrier1, TBarrier2, TBarrier3>` 泛型重载，以及 `params Type[]` 重载（任意数量屏障）。
- **语义**：声明依赖的系统运行前，主线程阻塞等待对应屏障的未完成作业归零（等待期间协助执行作业排空，不会等待其他屏障的作业）；该屏障本帧未提交任何作业时静默跳过；等待超过 60 秒抛出异常。
- 不挂屏障的 `AddParallelSystem` 行为不变：仍在调度组末尾统一等待。


---

## 关系（Relation）

实体间的关系以「**关系类型标记 + 目标实体**」表达：关系类型是空结构体（如 `public struct OwnedBy { }`），目标实体以**行内列**存储——每关系类型一列，同一 Archetype 内不同实体可持有不同目标。

```csharp
public struct OwnedBy { }   // 关系类型标记（空结构体）

world.AddRelation<OwnedBy>(item, player);                       // 建立关系（同类型覆盖目标，原地写行，零迁移）
world.RemoveRelation<OwnedBy>(item);                             // 移除关系类型位
world.TryGetRelationTarget<OwnedBy>(item, out var owner);        // 读目标（悬挂目标需自行校验 IsAlive）
foreach (var item in world.GetEntitiesWithRelation<OwnedBy>(player)) { }  // 按目标查询（类型位筛表 + 行内过滤）
foreach (var child in world.GetChildren(player)) { }             // 零堆子实体枚举（任一关系类型目标指向 player）
world.DestroyEntity(player, cascade: true);                      // 级联删除子实体（默认 false 不级联）
```

### 语义约定

- **一对一覆盖**：同一关系类型重复 `AddRelation` 覆盖目标值（原地写行，零迁移）；新增/移除关系类型位才触发 Archetype 迁移。
- **悬挂惰性**：目标实体销毁后关系值不清除；读取/查询结果用 `World.EManager.IsAlive` 校验。`DestroyEntity(deadTarget, cascade: true)` 可清理仍指向它的悬挂实体。
- **级联删除**：`cascade: true` 时先删自身再递归删子实体，互指环天然终止（无防环集合）；对已销毁实体调用会清理其悬挂子实体。
- **遍历约定**：枚举器遍历期间不可执行结构变更（实体增删/迁移）。
- **按目标查询**：`GetEntitiesWithRelation` / `GetChildren` 基于关系目标索引，复杂度 O(子实体数)；目标销毁后索引中的悬挂条目保留（与行内值的惰性清理语义一致）。
- **限制**：关系类型上限 63（索引 0 保留给 Empty）；不支持关系携带数据、多目标 1:N（可用组件或中间实体表达）。

### 已知事项

- 关系目标列复用组件块机制，`Entity` 类型会被注册进组件注册表（占一个索引，无功能影响）。
- `World.CreateEntity(Entity[])` 数组直接传参即批量创建（显式数组重载）；`Span` 重载同样可用。
- 并行系统可通过命令缓冲修改关系（`world.CommandBuffer.AddRelation` / `RemoveRelation`，回放时虚拟实体自动解析为真实实体）；主线程场景直接调用 World 方法即可。


## 更多说明

- 世界组件（WorldComponent，旧名 SharedComponent 已废弃）与 ECS 实体组件（Entity Component）的**类型不能相同**：同一个 `T` 不允许同时作为世界组件与实体组件使用。
- 世界组件语义：每种类型一个 world 级单例值（按类型 Set 覆盖与读写），并非 Unity DOTS 中按值分 archetype 的 shared component；跨系统共享全局状态用它，实体分组请用普通组件。
- 并行 worker 模式：`WorldOptions.ParallelJobs` 可选 `Disabled`（不启用并行）、`GlobalSharedWorkers`（默认，全部 World 共享进程级 worker 池，worker 数固定为处理器核数减一）与 `PerWorldWorkers`（显式选择后，每 World 创建独立 worker 组，多 World 场景线程数随 World 数量增长）。
- 并行调度模式：`WorldOptions.ParallelScheduling` 默认是 `SafeSynchronous`，每次 `AddParallelSystem` 调用内部仍按分片并行，但返回前会等待本批次完成；`ManualBarriers` 保留异步提交，由调用方负责使用屏障同步依赖并保证并发访问安全。
- 命令缓冲组件数据命令：`CommandBuffer.AddComponent/SetComponent(Entity, T)` 仅支持 `unmanaged` 结构体（含 `bool` 等基础字段的结构体可用）；含引用字段的结构体与 `class` 组件不支持带数据载荷的命令，可用无载荷的 `AddComponent<T>(Entity)`。
- `CommandBuffer.ModifyComponent`：按掩码整体切换实体组件集合，回放时保留实体既有关系类型。
- `SkipUnchanged`：在调用点捕获结构版本快照，遍历时跳过快照前未再被触碰的块/段；版本粒度按块（同一块内新增的实体会使整块进入遍历）。
- 查询组件个数上限默认 8（`Query<T1,...,T8>`、`Deconstruct`、隐式转换与委托签名同上限）；可用 `tools/gen-arity.ps1 -Arity N` 重新生成（上限 64）。注意 `ValueTuple` 最多 8 个元素：9 元起元组隐式转换不可用，仅 `Deconstruct` 与单列转换。
- 系统 `OnUpdate` 抛异常：调度组记录并继续执行剩余系统，作业排空后以 `AggregateException` 聚合抛出；组结束时仍尝试回放已记录命令，避免命令静默滞留。逻辑组失败时本轮呈现组不会运行。若更新与回放均失败，会聚合两类异常；屏障等待与作业执行异常立即抛出。
- 更新循环禁止重入：系统更新期间再次调用 `Update` / `UpdateSimulation` / `UpdatePresentation` / `FixedUpdate` 抛异常。
- 错误与异常消息在库内倾向使用**简体中文**（便于阅读源码与日志）。
- 若需发布 NuGet，可在 `ExtenderApp.ECS.csproj` 中补充包元数据（`PackageId`、`Authors`、`Description` 等）。

如有问题或改进建议，欢迎通过 Issue / PR 交流。
