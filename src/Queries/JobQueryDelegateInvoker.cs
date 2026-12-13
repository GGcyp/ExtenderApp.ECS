using System.Linq.Expressions;
using System.Reflection;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Components;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 并行作业查询的委托执行器。 根据委托参数类型，在运行时解析原型中的各组件列并生成一次性执行逻辑后缓存，
    /// 使并行系统无需再按组件个数声明泛型接口与查询类型。
    /// </summary>
    internal static class JobQueryDelegateInvoker
    {
        /// <summary>
        /// 执行并行作业查询对应的委托。
        /// </summary>
        public static void ForEach<TDelegate>(JobEntityQuery query, TDelegate @delegate)
            where TDelegate : Delegate
            => Cache<TDelegate>.Invoker(query, @delegate);

        private static class Cache<TDelegate>
            where TDelegate : Delegate
        {
            internal static readonly Action<JobEntityQuery, TDelegate> Invoker = Build();

            private static Action<JobEntityQuery, TDelegate> Build()
            {
                var invokeMethod = typeof(TDelegate).GetMethod(nameof(Action.Invoke), BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new NotSupportedException($"无法找到委托 {typeof(TDelegate)} 的 Invoke 方法。");
                if (invokeMethod.ReturnType != typeof(void))
                    throw new NotSupportedException($"委托 {typeof(TDelegate)} 必须返回 void。");

                var parameters = invokeMethod.GetParameters();
                if (parameters.Length == 0)
                    throw new NotSupportedException($"委托 {typeof(TDelegate)} 至少需要一个参数。");

                var componentTypes = new List<Type>();
                var descriptors = new List<EntityQueryDelegateInvoker.ParameterDescriptor>();
                var componentPositions = new List<int>();
                var entityPositions = new List<int>();

                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    if (parameter.ParameterType.IsByRef)
                    {
                        if (parameter.ParameterType.GetElementType() == typeof(Entity))
                            throw new NotSupportedException($"委托 {typeof(TDelegate)} 中的 Entity 参数不支持 ref/in/out。");
                    }
                    else if (parameter.ParameterType == typeof(Entity))
                    {
                        entityPositions.Add(i);
                        continue;
                    }

                    var descriptor = EntityQueryDelegateInvoker.ParameterDescriptor.Create(parameter)
                        with { QueryIndex = componentTypes.Count };
                    if (componentTypes.Contains(descriptor.ComponentType))
                        throw new NotSupportedException($"委托 {typeof(TDelegate)} 的参数中重复出现组件类型 {descriptor.ComponentType}。");
                    componentTypes.Add(descriptor.ComponentType);
                    descriptors.Add(descriptor);
                    componentPositions.Add(i);
                }

                var queryParam = Expression.Parameter(typeof(JobEntityQuery), "query");
                var actionParam = Expression.Parameter(typeof(TDelegate), "action");

                Expression body = componentTypes.Count == 0
                    ? BuildEntityOnlyLoop(queryParam, actionParam, invokeMethod)
                    : BuildComponentRowLoop(queryParam, actionParam, invokeMethod,
                        componentTypes.ToArray(), descriptors.ToArray(), componentPositions.ToArray(), entityPositions.ToArray());

                return Expression.Lambda<Action<JobEntityQuery, TDelegate>>(body, queryParam, actionParam).Compile();
            }

            /// <summary>
            /// 仅实体参数的循环：直接推进实体枚举器并逐实体调用委托。
            /// </summary>
            private static Expression BuildEntityOnlyLoop(
                ParameterExpression queryParam,
                ParameterExpression actionParam,
                MethodInfo invokeMethod)
            {
                var chunkEntityEnumCtor = GetChunkEntityEnumeratorCtor();
                var chunkEntityAccessorEnumCtor = GetChunkEntityAccessorEnumeratorSliceCtor();

                var entityEnumVar = Expression.Variable(typeof(ChunkEntityEnumerator), "entityEnum");
                var assignEnum = Expression.Assign(
                    entityEnumVar,
                    Expression.New(chunkEntityEnumCtor,
                        Expression.New(chunkEntityAccessorEnumCtor,
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.Entities)),
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.StartSegmentIndex)),
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.SegmentSpan)))));

                var moveNext = typeof(ChunkEntityEnumerator).GetMethod(nameof(ChunkEntityEnumerator.MoveNext), BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new InvalidOperationException("未找到 ChunkEntityEnumerator.MoveNext 方法。");
                var current = typeof(ChunkEntityEnumerator).GetProperty(nameof(ChunkEntityEnumerator.Current), BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new InvalidOperationException("未找到 ChunkEntityEnumerator.Current 属性。");

                var breakLabel = Expression.Label("break_loop");
                var loop = Expression.Loop(
                    Expression.IfThenElse(
                        Expression.Call(entityEnumVar, moveNext),
                        Expression.Call(actionParam, invokeMethod, Expression.Property(entityEnumVar, current)),
                        Expression.Break(breakLabel)),
                    breakLabel);

                return Expression.Block(new[] { entityEnumVar }, assignEnum, loop);
            }

            /// <summary>
            /// 组件行循环：逐列解析块列表后构造行枚举器，行内按参数签名取列并调用委托；委托组件不在当前原型中时跳过该原型。
            /// </summary>
            private static Expression BuildComponentRowLoop(
                ParameterExpression queryParam,
                ParameterExpression actionParam,
                MethodInfo invokeMethod,
                Type[] componentTypes,
                EntityQueryDelegateInvoker.ParameterDescriptor[] descriptors,
                int[] componentPositions,
                int[] entityPositions)
            {
                int n = componentTypes.Length;
                Type rowType = ArityTypes.GetEntityQueryRow(n).MakeGenericType(componentTypes);
                Type rowEnumType = ArityTypes.GetChunkRowEnumerator(n).MakeGenericType(componentTypes);

                var variables = new List<ParameterExpression>();
                var setup = new List<Expression>();

                var archetypeProp = typeof(JobEntityQuery).GetProperty(nameof(JobEntityQuery.Archetype), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
                var archetypeExpr = Expression.Property(queryParam, archetypeProp);

                // ComponentMask 属性为 ref readonly 返回，表达式树无法在 byref 实例上调用方法；改用 Archetype 的隐式转换获取掩码副本。
                var toMaskMethod = typeof(Archetype)
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Single(m => m.Name == "op_Implicit" && m.ReturnType == typeof(ComponentMask));
                var maskExpr = Expression.Call(toMaskMethod, archetypeExpr);

                var tryGetEncodedPositionMethod = typeof(ComponentMask)
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .Single(m => m.Name == nameof(ComponentMask.TryGetEncodedPosition) && m.IsGenericMethodDefinition);
                var tryGetChunkListMethod = typeof(Archetype)
                    .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(m => m.Name == nameof(Archetype.TryGetChunkList) && m.IsGenericMethodDefinition);

                var chunkEnumVars = new ParameterExpression[n];
                Expression allResolved = Expression.Constant(true);
                for (int j = 0; j < n; j++)
                {
                    Type componentType = componentTypes[j];
                    Type listType = typeof(ArchetypeChunkList<>).MakeGenericType(componentType);
                    Type chunkAccessorEnumType = typeof(ChunkAccessorEnumerator<>).MakeGenericType(componentType);
                    Type chunkEnumType = typeof(ChunkEnumerator<>).MakeGenericType(componentType);

                    var colVar = Expression.Variable(typeof(int), $"col{j + 1}");
                    var listVar = Expression.Variable(listType, $"list{j + 1}");
                    variables.Add(colVar);
                    variables.Add(listVar);

                    var colCall = Expression.Call(maskExpr, tryGetEncodedPositionMethod.MakeGenericMethod(componentType), colVar);
                    var listCall = Expression.Call(archetypeExpr, tryGetChunkListMethod.MakeGenericMethod(componentType), colVar, listVar);
                    allResolved = Expression.AndAlso(allResolved, Expression.AndAlso(colCall, listCall));

                    var chunkAccessorEnumCtor = chunkAccessorEnumType.GetConstructor(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                        new[] { listType, typeof(ulong), typeof(int), typeof(int) }, null)
                        ?? throw new InvalidOperationException($"未找到 {chunkAccessorEnumType} 的切片构造函数。");
                    var chunkEnumCtor = chunkEnumType.GetConstructor(
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                        new[] { chunkAccessorEnumType }, null)
                        ?? throw new InvalidOperationException($"未找到 {chunkEnumType} 的构造函数。");

                    var chunkEnumVar = Expression.Variable(chunkEnumType, $"chunkEnum{j + 1}");
                    variables.Add(chunkEnumVar);
                    chunkEnumVars[j] = chunkEnumVar;
                    setup.Add(Expression.Assign(
                        chunkEnumVar,
                        Expression.New(chunkEnumCtor,
                            Expression.New(chunkAccessorEnumCtor,
                                listVar,
                                Expression.Constant(0UL),
                                GetJobQueryProperty(queryParam, nameof(JobEntityQuery.StartSegmentIndex)),
                                GetJobQueryProperty(queryParam, nameof(JobEntityQuery.SegmentSpan))))));
                }

                var entityEnumVar = Expression.Variable(typeof(ChunkEntityEnumerator), "entityEnum");
                variables.Add(entityEnumVar);
                setup.Add(Expression.Assign(
                    entityEnumVar,
                    Expression.New(GetChunkEntityEnumeratorCtor(),
                        Expression.New(GetChunkEntityAccessorEnumeratorSliceCtor(),
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.Entities)),
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.StartSegmentIndex)),
                            GetJobQueryProperty(queryParam, nameof(JobEntityQuery.SegmentSpan))))));

                var rowEnumCtorParamTypes = new Type[n + 1];
                for (int j = 0; j < n; j++)
                    rowEnumCtorParamTypes[j] = chunkEnumVars[j].Type;
                rowEnumCtorParamTypes[n] = typeof(ChunkEntityEnumerator);
                var rowEnumCtor = rowEnumType.GetConstructor(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                    rowEnumCtorParamTypes, null)
                    ?? throw new InvalidOperationException($"未找到 {rowEnumType} 的构造函数。");

                var rowEnumVar = Expression.Variable(rowEnumType, "rowEnum");
                variables.Add(rowEnumVar);

                var rowEnumArgs = new Expression[n + 1];
                for (int j = 0; j < n; j++)
                    rowEnumArgs[j] = chunkEnumVars[j];
                rowEnumArgs[n] = entityEnumVar;
                setup.Add(Expression.Assign(rowEnumVar, Expression.New(rowEnumCtor, rowEnumArgs)));

                var moveNextMethod = rowEnumType.GetMethod(nameof(ChunkRowEnumerator.MoveNext), BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new InvalidOperationException($"未找到 {rowEnumType}.MoveNext 方法。");
                var currentProp = rowEnumType.GetProperty(nameof(ChunkRowEnumerator.Current), BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new InvalidOperationException($"未找到 {rowEnumType}.Current 属性。");

                var loop = EntityQueryDelegateInvoker.BuildRowLoop(
                    actionParam, invokeMethod, rowEnumVar, moveNextMethod, currentProp,
                    descriptors, componentTypes, variables, componentPositions, entityPositions);

                var skipTarget = Expression.Label("skip_archetype");
                return Expression.Block(
                    variables,
                    Expression.IfThen(Expression.Not(allResolved), Expression.Return(skipTarget)),
                    Expression.Block(setup),
                    loop,
                    Expression.Label(skipTarget));
            }

            private static Expression GetJobQueryProperty(ParameterExpression queryParam, string propertyName)
                => Expression.Property(queryParam, typeof(JobEntityQuery).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!);

            private static ConstructorInfo GetChunkEntityEnumeratorCtor()
                => typeof(ChunkEntityEnumerator).GetConstructor(
                       BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                       new[] { typeof(ChunkEntityAccessorEnumerator) }, null)
                   ?? throw new InvalidOperationException("未找到 ChunkEntityEnumerator 的构造函数。");

            private static ConstructorInfo GetChunkEntityAccessorEnumeratorSliceCtor()
                => typeof(ChunkEntityAccessorEnumerator).GetConstructor(
                       BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                       new[] { typeof(ArchetypeEntitySegmentInfoList), typeof(int), typeof(int) }, null)
                   ?? throw new InvalidOperationException("未找到 ChunkEntityAccessorEnumerator 的切片构造函数。");
        }

    }
}
