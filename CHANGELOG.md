# 更新日志

本项目遵循 [语义化版本](https://semver.org/lang/zh-CN/) 约定（当前处于 0.x 阶段，破坏性变更建议升次版本号）。

## [0.1.0] - 2026-12-13

### 破坏性变更

- `CommandBuffer.AddComponent/SetComponent(Entity, T)` 带数据重载的约束由 `struct` 收紧为 `unmanaged`：含引用字段的结构体与 `class` 组件不再支持带数据载荷的命令（可用无载荷的 `AddComponent<T>(Entity)`）。
- `World.CreateEntity(ComponentMask)` 传空掩码改抛 `ArgumentException`（原为 `ArgumentNullException`）。
- `SystemUpdateContext.TryGetLookup` / `SystemCreateContext.TryGetLookup` 由「无效时抛异常」改为返回 `false`。
- 线程校验模型：由全局静态主线程记录改为「创建该 World 的线程」（多个 World 可各自绑定线程，后台线程创建的 World 不再锁死全局校验）。
- `GetChildren(Entity.Empty)` 不再返回「关系列未写入目标」的行，仅返回显式 `AddRelation` 建立的子实体。

### 修复：内存安全与数据正确性

- 组件类型注册表超过 511 种时无守卫，导致 `ComponentMask` 越界写内存；现超限抛异常。关系（63）与共享组件（256）注册同样补全守卫；三类注册表的首次触达注册加锁，消除并发静态初始化竞态。
- 实体销毁/迁移后持有的陈旧 `EntityComponentOperation` 与 `EntityComponentLookup` 会读写其它实体的行；现校验行归属与句柄代数，句柄对象被其它行复用后旧 lookup 立即失效。
- 命令缓冲回放组件增删改（Add/Remove/Set/Modify）迁移时静默丢弃实体既有关系类型；现迁移时保留关系掩码，与主线程 API 语义一致。
- `CommandBuffer.ModifyComponent` 写入越界必抛且回放端缺失解析分支；现已可正常往返。
- `SkipUnchanged` 传当前结构版本导致遍历几乎为空；现改为调用点捕获快照，实体行与组件列按版本同步跳过。
- Archetype 移除后仓库切片索引错误（可负数越界）且查询缓存悬挂已释放的原型；现改为仓库结构版本号 + 查询匹配集整体重建。
- 首代存活实体（Version=0）被存活枚举器误判为空槽；回收槽位现清零 Id。
- `ArchetypeChunkManager.AddToColumns` 批量列填充在单块容纳全部请求时死循环（含首块容量负索引越界）。
- `ComponentMask.TryGetEncodedPosition(mask, positions)` 多类型重载跨段编码位置计算错误。
- 销毁监听多监听器重入时取值互相污染；现两阶段捕获（先取全部组件值、后统一回调，LIFO 栈支持嵌套销毁）。

### 性能

- 单实体销毁每次全量扫描实体段表（O(段数)）；现只从尾部回收连续空段，摊销 O(1)。
- 实体创建增加段扫描提示（环绕），避免每次都从首段线性查找。
- 存活实体枚举器跨段推进不再每次 `ToArray()` 分配。
- `GetChildren` / `GetEntitiesWithRelation` 由全表线性扫描改为关系目标索引，复杂度 O(子实体数)；级联删除不再随实体数平方增长。
- 查询缓存失效由「原型数量比较」改为「结构版本比较」，移除原型时查询结果不再失效悬挂。

### 修复：查询与语义

- `EntityQueryDesc.IsEmpty` 现检查 Query/All/Any/None/Relation 全部掩码，纯关系查询不再被误判为空。
- `CommandBuffer` 组件数据命令增加 64KB 单命令上限守卫，超限抛异常而非静默截断。

### 工程与卫生

- 6 个 GBK 编码源文件统一转换为 UTF-8（无 BOM）。
- 文件名与类名拼写纠正：`Entiy.cs` → `Entity.cs`、`Wrold.Query.cs` → `World.Query.cs`、`*ArchetTypeChunk` → `*ArchetypeChunk`。
- 移除全局静态 `MainThreadDetector`；线程校验改为 per-World 创建线程。
- `SystemSchedulerGroup` 在已创建/已启动后追加系统时，生命周期回调顺序与组状态对齐。
- 更新 README：类型上限、SkipUnchanged 快照语义、关系目标索引、共享组件语义、命令缓冲 unmanaged 约束、ModifyComponent 说明。

### 测试

- 新增 `FixRegressionTests`（8 个用例）：ModifyComponent 往返、命令缓冲关系保留、SkipUnchanged 快照、陈旧 lookup 失效、销毁监听嵌套销毁、存活枚举、跨线程调用拒绝、关系索引覆盖迁移。
- 既有 `WorldEntityTests.CreateEntity_EmptyMask_Throws` 随异常类型变更同步更新。
- 全套测试 120/120 通过。

## [0.0.5] 及更早

（本文件自 0.0.6 起维护，历史版本未回溯记录。）
