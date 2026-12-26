# ExtenderApp.ECS

面向 .NET 10 的实体组件系统类库。解决方案入口为 ExtenderApp.ECS.slnx，库项目为 src/ExtenderApp.ECS.csproj。

作者 GGGcyp · [MIT 许可证](LICENSE.txt)

## 技术设计库

[项目引用与最小示例](ECS库设计文档/ECS总体设计.md) · [技术设计总目录](ECS库设计文档/技术设计总目录.md) · [模块关系图](ECS库设计文档/模块关系图.md)

- [目标层](ECS库设计文档/01-目标层/目标目录.md)列出功能边界、行为规则和验收条件。
- [实现层](ECS库设计文档/02-实现层/实现目录.md)提供模块实现、接口契约、使用示例与待确认方案。
- 维护前阅读[项目策划规则](AGENTS.md)和[设计文档编写规范](ECS库设计文档/技术设计编写规范.md)。

<a id="世界组件与实体组件的存储设计"></a>
[世界组件与实体组件的存储设计](ECS库设计文档/02-实现层/02-实体与组件/世界组件.md#世界组件与实体组件的存储设计)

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

如有问题或改进建议，欢迎通过 Issue / PR 交流。
