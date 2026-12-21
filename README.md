# ExtenderApp.ECS

面向 .NET 的 ECS（Entity-Component-System）库：以 `World` 管理实体与原型，通过 `SystemUpdateContext` 构建查询、驱动系统，并支持并行作业与命令缓冲回放。

**作者：** GGGcyp  
**许可证：** [MIT](LICENSE.txt)

---

## 特性概览

- **World**：实体创建/销毁、组件读写、世界组件、命令缓冲与系统组调度。
- **查询**支持 `Query<T1,...,T8>()`、`EntityQueryBuilder` 条件筛选、`Count`、`Any()` 和 `EntityQueryRow` 行遍历。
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
  <ProjectReference Include="src/ExtenderApp.ECS.csproj" />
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

- `Query<T>()` 等价于 `QueryBuilder().Build<T>()`。`Build<T>()` 要求实体拥有 `T` 并返回该组件列。`WithAll<T>().Build()` 使用相同的筛选条件，只返回实体句柄。
- 同一世界内，筛选条件相同的查询共享原型匹配结果。返回列由泛型参数指定，转为非泛型 `EntityQuery` 后仍保留原筛选条件和版本快照，委托接收单个 `Entity`。
- `Without<T>()` 等价于追加 `WithNone<T>()`。两者都能排除空标签，排除必需组件会抛出 `ArgumentException`。空标签只能用于筛选。
- `IsValid` 表示查询已初始化且所属世界仍可用。`IsEmpty` 仅判断查询是否尚未初始化。世界释放后读取结果会抛出 `ObjectDisposedException`。
- **按行访问**：`foreach` 得到 `EntityQueryRow<...>`；`Deconstruct(out RefRW<T>...)` 取可写引用做原地修改，隐式转换取 `RefRO<T>` 只读引用或组件值。注意隐式转 `(T1, ...)` 元组/单组件值会产生整列值拷贝，性能敏感路径请用 `Deconstruct`。

---

## 实体数量统计

```csharp
int count = world.GetEntityCount();   // 当前存活实体总数
var query = world.QueryBuilder().WithAll<Position>().Build();
int matched = query.Count;            // 当前查询可遍历的实体数
bool exists = query.Any();            // 找到第一行即停止
```

`GetEntityCount()` 返回当前世界内存活的实体总数，创建（含批量）与销毁时实时更新，可在任意时刻调用（主线程 API）。

泛型与非泛型查询都支持 `Count` 和 `Any()`。普通查询按匹配的原型累加数量，启用 `SkipUnchanged()` 后按可见实体段统计。无条件查询只遍历已进入原型的实体，直接用 `CreateEntity()` 创建且尚未进入原型的空实体仅计入世界总数。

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
  - 回调内可以销毁其他实体。再次销毁正在处理的实体会被忽略。
  - 监听器抛出异常时，其他监听器仍会执行。实体和关系清理完成后，框架用 `AggregateException` 汇总报告。

---

## 并行系统（简介）

实现 `IParallelSystem<T1,...>`，在 `OnUpdate(JobEntityQuery<...> queryResult, ref SystemUpdateContext updateContext)` 中遍历 `queryResult`。在主线程系统的 `OnUpdate` 里通过 `updateContext.AddParallelSystem<TSystem, T1, ...>()` 注册作业。

结构性变更应写入 `SystemUpdateContext.CommandBuffer`，由框架在回放阶段应用。详细约定见接口 XML 注释与 `test/ECSTest` 中的示例（如 `WorldSystemBarrierTests` 中的并行作业与屏障用法）。

---

## 性能基准

使用 Release 直接运行 Bench。默认用 10,000 个实体，不交互、不预热，每个用例只测一次：

~~~powershell
dotnet run --project bench/Bench.csproj -c Release
~~~

可在 -- 后用 --entities 指定实体数、用 --filter 筛选用例（两者可独立使用）：

~~~powershell
dotnet run --project bench/Bench.csproj -c Release -- --entities 25000 --filter "*RelationOperationBenchmarks*"
~~~

基准覆盖实体创建与销毁、组件访问和查询、结构迁移、关系操作、命令回放与系统更新。原始报告写入 BenchmarkDotNet.Artifacts/results/；上一轮实测见 [基准记录](bench/RESULTS.md)。单次冷启动适合快速检查，不宜用来判断小幅性能差异。

---

## 作业屏障（并行系统前置依赖）

并行作业提交即执行；若某个主线程系统需要读取先前提交作业的结果，可用「屏障」声明前置依赖：框架在该系统运行前等待指定屏障上的作业全部完成。

```csharp
public struct PhysicsBarrier { }   // 屏障标记（空结构体，仅作编译期标识）

// 在生产系统中提交作业
updateContext.AddParallelSystem<MoveJob, PhysicsBarrier>();

// 等待侧：注册系统时声明依赖；运行前框架等待该屏障上的作业完成
world.AddDefaultFrameSystem<ReadPhysicsSystem, PhysicsBarrier>();
```

- 系统可使用 `AddParallelSystem<TSystem, TBarrier>()` 或 `AddParallelSystem<TSystem>(typeof(TBarrier))` 提交。生产系统注册时通过 `SystemConfig.ProducesBarriers` 声明屏障，调度器会将它排在等待该屏障的系统之前。
- **等待 API**：`AddDefaultFrameSystem` / `AddRenderingFrameSystem` / `AddFixedUpdateSystem` 的 `<TSystem, TBarrier>`、`<TSystem, TBarrier1, TBarrier2>`、`<TSystem, TBarrier1, TBarrier2, TBarrier3>` 泛型重载，以及 `params Type[]` 重载（任意数量屏障）。
- 默认的 `SafeSynchronous` 会在每次提交返回前等待完成。`ManualBarriers` 和 `Pipelined` 允许异步提交，组结束时会等待剩余作业。并行作业内部禁止再次提交作业。
- `DirectStructuralChanges` 只在依赖已满足的系统间优先调度。该系统运行前会等待全部作业，仍有作业运行时禁止直接改动结构。
- 等待超时由 `WorldOptions.JobTimeoutMs` 控制，默认 60 秒，0 表示不限时。超时会暂停世界并推迟命令回放。`ResetAfterFault()` 等待在途作业结束并回放待处理命令后恢复更新。


---

## 关系（Relation）

每个源实体在同一种关系下最多指向一个目标。多个源实体可以共享目标。关系类型参与原型匹配，目标保存在实体行中。替换同类型的目标会原地更新并同步反向索引。

下面的例子让物品离开已销毁的背包，并保留等级组件。

```csharp
using var world = new World();
world.RegisterRelation<ContainedBy>(RelationTargetDestroyPolicy.RemoveRelation);
world.RegisterRelation<ChildOf>(RelationTargetDestroyPolicy.CascadeDestroy);

var bag = world.CreateEntity();
var item = world.CreateEntity(new ItemLevel(5));
world.AddRelation<ContainedBy>(item, bag);
foreach (var member in world.GetEntitiesWithRelation<ContainedBy>(bag))
    Console.WriteLine(member);

world.DestroyEntity(bag);
Console.WriteLine(world.IsAlive(item));                         // True
Console.WriteLine(world.GetComponent<ItemLevel>(item).Value);  // 5
Console.WriteLine(world.TryGetRelationTarget<ContainedBy>(item, out _)); // False

public struct ContainedBy { }
public struct ChildOf { }
public readonly record struct ItemLevel(int Value);
```

### 目标销毁策略

每个 World 独立配置关系类型，直接删除、批量删除、按查询删除和命令回放使用相同规则。

| 策略 | 目标销毁后 |
| --- | --- |
| `RemoveRelation` | 解除关系并保留源实体。普通销毁默认使用此策略。 |
| `CascadeDestroy` | 继续销毁源实体。循环关系中的每个实体只销毁一次。 |
| `KeepDangling` | 保留原目标句柄与反向索引。使用 `world.IsAlive(target)` 判断目标是否仍存活。 |

- 旧项目若依赖默认保留悬挂关系，请在销毁前注册 `KeepDangling`。已销毁的目标不能用于建立新关系。
- `CreateEntity(archetype)` 只接受本世界中不含关系的原型。创建时需要关系可用 `CreateEntityWithRelation<T>(target)`，也可以先创建带组件的实体，再调用 `AddRelation<T>(entity, target)`。
- `Entity` 句柄仅在创建它的 World 内有效。句柄只保存编号和版本，跨世界可能出现相同的值，不能用 `IsAlive` 区分句柄来自哪个世界。
- `cascade: true` 使未配置的关系也参与级联。显式注册的策略优先。同一来源存在多条指向该目标的关系时，任一条要求级联就会销毁来源。
- `GetChildren(target)` 返回所有关系的来源并去重。`GetEntitiesWithRelation<T>(target)` 按类型筛选。两种查询只遍历指向该目标的来源，顺序不保证，遍历时请避免结构修改。
- 关系类型最多 63 种。物品等级等持久属性放在源实体上。

### 已知事项

- 关系目标列复用组件块机制，`Entity` 类型会被注册进组件注册表（占一个索引，无功能影响）。
- `World.CreateEntity(Entity[])` 数组直接传参即批量创建（显式数组重载）；`Span` 重载同样可用。
- 并行系统可通过命令缓冲修改关系（`world.CommandBuffer.AddRelation` / `RemoveRelation`，回放时虚拟实体自动解析为真实实体）；主线程场景直接调用 World 方法即可。


## 结构修改与命令回放

- `AddComponent<T>(entity)` 仅补齐缺失组件。`AddOrSetComponent(entity, value)` 和带值的 `AddComponent` 会写入或覆盖值。直接调用 `World.SetComponent` 要求组件已存在，命令缓冲的 `SetComponent` 兼容原有的添加或覆盖语义。
- `CommandBuffer.CreateEntity()` 记录创建命令。虚拟句柄只在该批命令内有效。回放会忽略指向已销毁实体的写入，回调新写入的命令顺延到下一批。
- 如果命令执行失败，本批已经执行的修改保留，尚未执行的命令丢弃。回调写入的下一批命令不受影响。
- 按查询删除只接受本世界的查询。直接调用会立即确定待删实体集合，缓冲命令在回放时确定集合。
- `World.Tick` 每次最多执行 `MaxFixedStepsPerTick` 个固定步，默认 8，超出部分丢弃整步并保留插值余量。呈现组之后会执行自定义系统组。`SetSystemEnabled<T>` 对所有组中该类型的系统生效。

## 更多说明

- 世界组件（WorldComponent，旧名 SharedComponent 已废弃）与 ECS 实体组件（Entity Component）的**类型不能相同**：同一个 `T` 不允许同时作为世界组件与实体组件使用。
- 世界组件语义：每种类型一个 world 级单例值（按类型 Set 覆盖与读写），并非 Unity DOTS 中按值分 archetype 的 shared component；跨系统共享全局状态用它，实体分组请用普通组件。
- 并行 worker 模式：`WorldOptions.ParallelJobs` 可选 `Disabled`（不启用并行）、`GlobalSharedWorkers`（默认，全部 World 共享进程级 worker 池，worker 数为处理器核数减一，最少 1 个，最多 16 个）与 `PerWorldWorkers`（显式选择后，每 World 创建独立 worker 组，多 World 场景线程数随 World 数量增长）。
- 并行调度模式：`WorldOptions.ParallelScheduling` 默认是 `SafeSynchronous`，每次 `AddParallelSystem` 调用内部仍按分片并行，但返回前会等待本批次完成；`ManualBarriers` 保留异步提交，由调用方负责使用屏障同步依赖并保证并发访问安全。
- 命令缓冲组件数据命令：`CommandBuffer.AddComponent/SetComponent(Entity, T)` 仅支持 `unmanaged` 结构体（含 `bool` 等基础字段的结构体可用）；含引用字段的结构体与 `class` 组件不支持带数据载荷的命令，可用无载荷的 `AddComponent<T>(Entity)`。
- `CommandBuffer.ModifyComponent`：按掩码整体切换实体组件集合，回放时保留实体既有关系类型。
- `SkipUnchanged()` 在调用时捕获结构版本，只遍历版本严格大于快照的实体段。向已有段新增实体会使整段进入结果。纯组件值写入不会推进结构版本。组件列与实体段无法对齐时，该原型沿用全量遍历。`SkipUnchanged(false)` 可关闭版本过滤。
- 查询组件个数上限默认 8，可用 `pwsh tools/gen-arity.ps1 -Arity N` 重新生成（上限 64）。从 9 个组件起，生成器仅提供解构与单列转换。
- 启用 `ContinuousIntegrationBuild=true` 的构建需要 PowerShell 7（`pwsh`），会执行 `tools/gen-arity.ps1 -Check` 校验生成代码。若自定义查询上限，请同步调整脚本默认值。
- 默认情况下，系统的 `OnUpdate` 抛异常后，同组其余系统继续运行。`FaultWorld` 策略会停止调度并标记世界故障。调度器等待屏障失败时也会停止调度后续系统。
- 除等待超时或世界已释放外，框架会等在途作业结束，再尝试回放命令。系统或作业异常会汇总为 `AggregateException`，回放也失败时会一并报告。逻辑组失败时本轮呈现组不会运行。
- 更新循环禁止重入：系统更新期间再次调用 `Update` / `UpdateSimulation` / `UpdatePresentation` / `FixedUpdate` 抛异常。
- 错误与异常消息在库内倾向使用**简体中文**（便于阅读源码与日志）。
- 若需发布 NuGet，可在 `ExtenderApp.ECS.csproj` 中补充包元数据（`PackageId`、`Authors`、`Description` 等）。

如有问题或改进建议，欢迎通过 Issue / PR 交流。
