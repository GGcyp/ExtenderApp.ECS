# ExtenderApp.ECS 总体设计

[技术设计总目录](技术设计总目录.md) · [模块关系图](模块关系图.md)

ExtenderApp.ECS 是进程内的 .NET 实体组件系统类库。宿主管理世界的生命周期和时间推进。库管理实体身份、组件和关系存储、查询、系统调度及延迟修改。数据随世界释放，当前接口未提供磁盘持久化、数据库事务或跨进程同步。

本库依据项目文件 src/ExtenderApp.ECS.csproj、源码与已确认的设计整理。目标页区分已确认行为和待讨论事项，实现页分别标明实现和验证状态。生产项目已采用 JobHandle 显式依赖调度。已实现表示存在对应代码，示例和验收条件均未运行验证。

## 引用与最小运行示例

项目目标为 `net10.0`。例如宿主项目位于仓库根目录的 Host 子目录时，在其项目文件中加入以下引用。使用已构建 DLL 时引用对应的 ExtenderApp.ECS.dll 即可。宿主示例无需开启不安全代码。

```xml
<ItemGroup>
  <ProjectReference Include="../src/ExtenderApp.ECS.csproj" />
</ItemGroup>
```

下面是控制台项目的 Program.cs。创建实体后执行一次逻辑帧，输出 11。只做数据读写时可以省去系统注册和更新。

```csharp
using System;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;

using var world = new World();
var entity = world.CreateEntity(10);
world.AddDefaultFrameSystem<Increment>(SystemConfig.Default);
world.InitializeSystems();
world.StartSystems();
world.Update(1f / 60f);
Console.WriteLine(world.GetComponent<int>(entity));
world.StopSystems();
world.DestroySystems();

public struct Increment : ISystem
{
    public void OnCreate(ref SystemCreateContext context) { }
    public void OnStart() { }
    public void OnUpdate(ref SystemUpdateContext context)
    {
        foreach (var row in context.Query<int>())
        {
            row.Deconstruct(out RefRW<int> value);
            value.Value++;
        }
    }
    public void OnStop() { }
    public void OnDestroy() { }
}

public struct Active { }
public struct Hidden { }
public struct Owner { }
```

## 阅读实现层示例

各页示例彼此独立。保留上面的 using、类型声明和新建 world 的语句，用单页片段替换其余顶层语句。世界管理示例自行创建世界。并行示例按页内说明替换系统方法体。额外类型放在所有顶层语句之后。整数和浮点数分别充当不同组件，Active 和 Hidden 是标签，Owner 是关系标记。

- 做数据接入时，从实体管理进入，再看组件管理与实体查询。
- 驱动模拟时，先确定更新阶段，再选择并行策略和回放时机。
- 维护库时，从编写规范进入。源码中的自动生成区由 tools/gen-arity.ps1 维护。
