using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using ExtenderApp.ECS.Accessors;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// EntityQuery 的委托执行器。 用于根据委托参数类型，将当前查询中的组件列自动映射到值枚举、 <see cref="RefRO{T}" /> 或 <see cref="RefRW{T}" /> 访问器， 并通过表达式树生成一次性执行逻辑后缓存，避免重复反射开销。
    /// 行组件类型由委托签名决定，行枚举器按组件个数在运行时构造，无需按组件个数展开泛型。
    /// </summary>
    internal static class EntityQueryDelegateInvoker
    {
        private static readonly MethodInfo ReadRefROValueMethod = typeof(EntityQueryDelegateInvoker)
            .GetMethod(nameof(ReadRefROValue), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static readonly MethodInfo ReadRefRWValueMethod = typeof(EntityQueryDelegateInvoker)
            .GetMethod(nameof(ReadRefRWValue), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static readonly MethodInfo WriteRefRWValueMethod = typeof(EntityQueryDelegateInvoker)
            .GetMethod(nameof(WriteRefRWValue), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static T ReadRefROValue<T>(RefRO<T> value) where T : struct => value.Value;

        private static T ReadRefRWValue<T>(RefRW<T> value) where T : struct => value.Value;

        private static void WriteRefRWValue<T>(RefRW<T> value, T component) where T : struct => value.Value = component;

        /// <summary>
        /// 执行实体查询对应的委托。
        /// </summary>
        public static void Invoke<TDelegate>(EntityQuery query, TDelegate @delegate)
            where TDelegate : Delegate
            => Cache<TDelegate>.Invoker(query, @delegate);

        /// <summary>
        /// 非泛型 EntityQuery 的调用器缓存入口。 延迟根据实际查询的组件类型构建并缓存执行器，避免在类型初始化时期就触发编译。
        /// </summary>
        private static class Cache<TDelegate>
            where TDelegate : Delegate
        {
            internal static readonly Action<EntityQuery, TDelegate> Invoker = (query, del) =>
            {
                var inv = CacheInvoker.GetOrAddInvoker(query.QueryDesc.Query);
                inv(query, del);
            };

            private static class CacheInvoker
            {
                private static readonly ConcurrentDictionary<string, Action<EntityQuery, TDelegate>> _map = new();

                public static Action<EntityQuery, TDelegate> GetOrAddInvoker(ComponentMask mask)
                {
                    string key = mask.IsEmpty
                        ? "<empty>"
                        : $"{typeof(TDelegate).AssemblyQualifiedName}\0{BuildCanonicalMaskKey(mask)}";

                    return _map.GetOrAdd(key, _ =>
                    {
                        if (mask.IsEmpty)
                            return BuildEntityOnlyInvoker<EntityQuery, TDelegate>();

                        Type[] types = ResolveEntityQueryRowComponentOrder(mask);
                        return BuildRowInvoker<TDelegate>(types);
                    });
                }

                /// <summary>
                /// 将 Query 掩码中的组件类型排序后拼接，供缓存键区分不同查询（与委托类型组合使用）。
                /// </summary>
                private static string BuildCanonicalMaskKey(ComponentMask mask)
                {
                    var names = new List<string>();
                    foreach (var ct in mask)
                    {
                        var t = ct.TypeInstance ?? throw new InvalidOperationException("组件掩码中存在无运行时类型的项。");
                        names.Add(t.AssemblyQualifiedName ?? t.FullName ?? t.Name);
                    }
                    names.Sort(StringComparer.Ordinal);
                    return string.Join(",", names);
                }

                /// <summary>
                /// 按 <typeparamref name="TDelegate"/> 的 Invoke 参数顺序解析组件 CLR 类型，并与 Query 掩码做多重集校验；该顺序即行枚举器的列顺序。
                /// </summary>
                private static Type[] ResolveEntityQueryRowComponentOrder(ComponentMask mask)
                {
                    var invoke = typeof(TDelegate).GetMethod(nameof(Action.Invoke), BindingFlags.Instance | BindingFlags.Public)
                        ?? throw new NotSupportedException($"无法找到委托 {typeof(TDelegate)} 的 Invoke 方法。");
                    if (invoke.ReturnType != typeof(void))
                        throw new NotSupportedException($"委托 {typeof(TDelegate)} 必须返回 void。");
                    ParameterInfo[] parameters = invoke.GetParameters();
                    if (parameters.Length != mask.ComponentCount)
                        throw new NotSupportedException(
                            $"非泛型 EntityQuery.Query：委托参数数量 ({parameters.Length}) 须等于 Query 掩码组件数 ({mask.ComponentCount})。");
                    var types = new Type[parameters.Length];
                    for (int i = 0; i < parameters.Length; i++)
                        types[i] = ExtractComponentTypeFromQueryDelegateParameter(parameters[i]);
                    if (!MaskHasSameComponentTypesAsOrderedList(mask, types))
                        throw new NotSupportedException(
                            "委托参数中的组件类型集合与当前查询的 Query 掩码不一致。");
                    return types;
                }

                private static Type ExtractComponentTypeFromQueryDelegateParameter(ParameterInfo parameter)
                {
                    var parameterType = parameter.ParameterType;
                    if (parameterType.IsByRef)
                    {
                        if (parameter.IsOut)
                            throw new NotSupportedException($"参数 {parameter.Name} 不支持 out。");
                        var elementType = parameterType.GetElementType()
                            ?? throw new NotSupportedException($"无法解析参数 {parameter.Name} 的 ByRef 元素类型。");
                        if (elementType.IsGenericType)
                        {
                            var def = elementType.GetGenericTypeDefinition();
                            if (def == typeof(RefRO<>))
                                return elementType.GenericTypeArguments[0];
                            if (def == typeof(RefRW<>))
                                return elementType.GenericTypeArguments[0];
                        }
                        if (!elementType.IsValueType)
                            throw new NotSupportedException($"组件类型 {elementType} 必须是 struct。");
                        return elementType;
                    }
                    if (parameterType.IsGenericType)
                    {
                        var def = parameterType.GetGenericTypeDefinition();
                        if (def == typeof(RefRO<>))
                            return parameterType.GenericTypeArguments[0];
                        if (def == typeof(RefRW<>))
                            return parameterType.GenericTypeArguments[0];
                    }
                    if (!parameterType.IsValueType)
                        throw new NotSupportedException($"组件类型 {parameterType} 必须是 struct。");
                    return parameterType;
                }

                private static bool MaskHasSameComponentTypesAsOrderedList(ComponentMask mask, Type[] ordered)
                {
                    var counts = new Dictionary<Type, int>();
                    foreach (var ct in mask)
                    {
                        var t = ct.TypeInstance ?? throw new InvalidOperationException("组件掩码中存在无运行时类型的项。");
                        counts.TryGetValue(t, out var n);
                        counts[t] = n + 1;
                    }
                    var temp = new Dictionary<Type, int>(counts);
                    foreach (var t in ordered)
                    {
                        if (!temp.TryGetValue(t, out var n) || n == 0)
                            return false;
                        temp[t] = n - 1;
                    }
                    foreach (var (_, n) in temp)
                    {
                        if (n != 0)
                            return false;
                    }
                    return true;
                }
            }
        }

        /// <summary>
        /// 在行类型上查找唯一匹配的 <c>op_Implicit</c>（返回 <paramref name="returnType"/>）。
        /// </summary>
        private static MethodInfo FindUniqueRowImplicitOrThrow(Type rowType, Type returnType)
        {
            MethodInfo? found = null;
            foreach (var m in rowType.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "op_Implicit" || m.ReturnType != returnType || m.GetParameters().Length != 1 || m.GetParameters()[0].ParameterType != rowType)
                    continue;
                if (found != null)
                    throw new NotSupportedException($"行类型 {rowType} 上存在多个指向 {returnType} 的 op_Implicit，无法消歧。");
                found = m;
            }

            return found ?? throw new NotSupportedException($"未找到 {rowType} -> {returnType} 的 op_Implicit。");
        }

        /// <summary>
        /// 构建仅实体查询的执行器：委托必须形如 <c>void (Entity e)</c>，循环推进行枚举器逐实体调用。
        /// </summary>
        private static Action<TQuery, TDelegate> BuildEntityOnlyInvoker<TQuery, TDelegate>()
            where TDelegate : Delegate
        {
            var invokeMethod = typeof(TDelegate).GetMethod(nameof(Action.Invoke))
                ?? throw new NotSupportedException($"无法找到委托 {typeof(TDelegate)} 的 Invoke 方法。");
            if (invokeMethod.ReturnType != typeof(void))
                throw new NotSupportedException($"委托 {typeof(TDelegate)} 必须返回 void。");
            var parameters = invokeMethod.GetParameters();
            if (parameters.Length != 1 || parameters[0].ParameterType != typeof(Entity))
                throw new NotSupportedException($"对于只查询实体的 Query，委托必须形如: void (Entity e)。");

            var qp = Expression.Parameter(typeof(TQuery), "query");
            var ap = Expression.Parameter(typeof(TDelegate), "action");

            var getEnumMethod = typeof(TQuery).GetMethod("GetEnumerator", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new NotSupportedException($"未找到方法 {typeof(TQuery)}.GetEnumerator()。");

            var enumeratorVar = Expression.Variable(getEnumMethod.ReturnType, "_list");
            var assignEnum = Expression.Assign(enumeratorVar, Expression.Call(qp, getEnumMethod));

            var moveNextMethod = getEnumMethod.ReturnType.GetMethod(nameof(GlobalRowEnumerator.MoveNext));
            var currentProp = getEnumMethod.ReturnType.GetProperty(nameof(GlobalRowEnumerator.Current));
            if (moveNextMethod == null || currentProp == null)
                throw new NotSupportedException("枚举器缺少 MoveNext/Current 方法或属性。");

            var breakLabel = Expression.Label("break_loop");

            var loopBody = Expression.Block(
                Expression.Call(ap, invokeMethod, Expression.Property(enumeratorVar, currentProp)),
                Expression.Empty()
            );

            var loop = Expression.Loop(
                Expression.IfThenElse(
                    Expression.Call(enumeratorVar, moveNextMethod),
                    loopBody,
                    Expression.Break(breakLabel)
                ),
                breakLabel
            );

            var body = Expression.Block(new[] { enumeratorVar }, assignEnum, loop);

            return Expression.Lambda<Action<TQuery, TDelegate>>(body, qp, ap).Compile();
        }

        /// <summary>
        /// 构建组件行执行器：按 <paramref name="types"/> 顺序在运行时构造 <see cref="GlobalRowEnumerator{T1}" /> 行枚举器，行内按委托参数签名取列并调用委托。
        /// </summary>
        private static Action<EntityQuery, TDelegate> BuildRowInvoker<TDelegate>(Type[] types)
            where TDelegate : Delegate
        {
            var invokeMethod = typeof(TDelegate).GetMethod(nameof(Action.Invoke))
                ?? throw new NotSupportedException($"无法找到委托 {typeof(TDelegate)} 的 Invoke 方法。");
            if (invokeMethod.ReturnType != typeof(void))
                throw new NotSupportedException($"委托 {typeof(TDelegate)} 必须返回 void。");

            int n = types.Length;
            Type rowType = ArityTypes.GetEntityQueryRow(n).MakeGenericType(types);
            Type rowEnumType = ArityTypes.GetGlobalRowEnumerator(n).MakeGenericType(types);

            var qp = Expression.Parameter(typeof(EntityQuery), "query");
            var ap = Expression.Parameter(typeof(TDelegate), "action");

            var coreProp = typeof(EntityQuery).GetProperty("Core", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("未找到 EntityQuery.Core 属性。");
            var coreExpr = Expression.Property(qp, coreProp);
            var skipVersionProp = typeof(EntityQuery).GetProperty(nameof(EntityQuery.SkipUnchangedVersion), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("未找到 EntityQuery.SkipUnchangedVersion 属性。");

            var getArchetypeEnumeratorMethod = typeof(EntityQueryCore)
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == "GetArchetypeEnumerator" && m.IsGenericMethodDefinition);
            var getArchetypeEntityEnumeratorMethod = typeof(EntityQueryCore)
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == "GetArchetypeEntityEnumerator" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(ulong));

            var variables = new List<ParameterExpression>();
            var setup = new List<Expression>();

            var gqeVars = new ParameterExpression[n];
            for (int j = 0; j < n; j++)
            {
                var gqeType = typeof(GlobalQueryEnumerator<>).MakeGenericType(types[j]);
                var gqeVar = Expression.Variable(gqeType, $"gqe{j + 1}");
                variables.Add(gqeVar);
                gqeVars[j] = gqeVar;
                setup.Add(Expression.Assign(
                    gqeVar,
                    Expression.Call(coreExpr, getArchetypeEnumeratorMethod.MakeGenericMethod(types[j]), Expression.Property(qp, skipVersionProp))));
            }

            var entityEnumVar = Expression.Variable(typeof(GlobalQueryEntityEnumerator), "entityEnum");
            variables.Add(entityEnumVar);
            setup.Add(Expression.Assign(
                entityEnumVar,
                Expression.Call(coreExpr, getArchetypeEntityEnumeratorMethod, Expression.Property(qp, skipVersionProp))));

            var rowEnumCtorParamTypes = new Type[n + 1];
            for (int j = 0; j < n; j++)
                rowEnumCtorParamTypes[j] = gqeVars[j].Type;
            rowEnumCtorParamTypes[n] = typeof(GlobalQueryEntityEnumerator);
            var rowEnumCtor = rowEnumType.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                rowEnumCtorParamTypes, null)
                ?? throw new InvalidOperationException($"未找到 {rowEnumType} 的构造函数。");

            var rowEnumVar = Expression.Variable(rowEnumType, "rowEnum");
            variables.Add(rowEnumVar);

            var rowEnumArgs = new Expression[n + 1];
            for (int j = 0; j < n; j++)
                rowEnumArgs[j] = gqeVars[j];
            rowEnumArgs[n] = entityEnumVar;
            setup.Add(Expression.Assign(rowEnumVar, Expression.New(rowEnumCtor, rowEnumArgs)));

            var moveNextMethod = rowEnumType.GetMethod(nameof(GlobalRowEnumerator.MoveNext))
                ?? throw new InvalidOperationException($"未找到 {rowEnumType}.MoveNext 方法。");
            var currentProp = rowEnumType.GetProperty(nameof(GlobalRowEnumerator.Current))
                ?? throw new InvalidOperationException($"未找到 {rowEnumType}.Current 属性。");

            // 委托参数顺序与 types 一致（ResolveEntityQueryRowComponentOrder 已校验）
            var parameters = invokeMethod.GetParameters();
            var descriptors = new ParameterDescriptor[parameters.Length];
            var componentPositions = new int[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                descriptors[i] = ParameterDescriptor.Create(parameters[i]) with { QueryIndex = i };
                componentPositions[i] = i;
            }

            var loop = BuildRowLoop(
                ap, invokeMethod, rowEnumVar, moveNextMethod, currentProp,
                descriptors, types, variables, componentPositions, Array.Empty<int>());

            var body = Expression.Block(variables, Expression.Block(setup), loop);

            return Expression.Lambda<Action<EntityQuery, TDelegate>>(body, qp, ap).Compile();
        }

        /// <summary>
        /// 构建「推进行枚举器 → 按行取列 → 调用委托」的循环表达式，供主线程查询与并行作业执行器共用。
        /// 组件参数按 <paramref name="componentParamPositions" /> 与 <paramref name="descriptors" /> 的对应顺序写入实参；<paramref name="entityParamPositions" /> 中的位置以行到 <see cref="Entity" /> 的隐式转换填充。
        /// </summary>
        internal static Expression BuildRowLoop(
            ParameterExpression actionParameter,
            MethodInfo invokeMethod,
            ParameterExpression enumeratorVar,
            MethodInfo moveNextMethod,
            PropertyInfo currentProperty,
            ParameterDescriptor[] descriptors,
            Type[] queryComponentTypes,
            List<ParameterExpression> variables,
            int[] componentParamPositions,
            int[] entityParamPositions)
        {
            var prepareExpressions = new List<Expression>();
            var writeBackExpressions = new List<Expression>();
            var invokeArguments = new Expression[componentParamPositions.Length + entityParamPositions.Length];

            // 当前行（EntityQueryRow<...>）表达式
            var rowExpr = Expression.Property(enumeratorVar, currentProperty);
            var rowType = currentProperty.PropertyType;

            for (int i = 0; i < descriptors.Length; i++)
            {
                var desc = descriptors[i];
                var slotType = queryComponentTypes[desc.QueryIndex];
                if (slotType != desc.ComponentType)
                    throw new NotSupportedException($"内部错误：查询第 {desc.QueryIndex} 列类型为 {slotType}，与委托参数组件类型 {desc.ComponentType} 不一致。");

                var refRwSlotType = typeof(RefRW<>).MakeGenericType(slotType);
                var toRefRwFromRow = FindUniqueRowImplicitOrThrow(rowType, refRwSlotType);
                Expression refRwExpr = Expression.Call(toRefRwFromRow, rowExpr);

                Expression ComponentExprForInvoke()
                {
                    switch (desc.PassKind, desc.AccessorKind)
                    {
                        case (PassKind.ByValue, AccessorKind.Value):
                            return Expression.Call(ReadRefRWValueMethod.MakeGenericMethod(desc.ComponentType), refRwExpr);
                        case (PassKind.ByValue, AccessorKind.RefRO):
                            {
                                var refRoType = typeof(RefRO<>).MakeGenericType(desc.ComponentType);
                                var toRefRo = FindUniqueRowImplicitOrThrow(rowType, refRoType);
                                return Expression.Call(toRefRo, rowExpr);
                            }
                        case (PassKind.ByValue, AccessorKind.RefRW):
                            return refRwExpr;
                        case (PassKind.In, _):
                            return Expression.Call(ReadRefRWValueMethod.MakeGenericMethod(desc.ComponentType), refRwExpr);
                        case (PassKind.Ref, _):
                            return Expression.Call(ReadRefRWValueMethod.MakeGenericMethod(desc.ComponentType), refRwExpr);
                        default:
                            throw new ArgumentOutOfRangeException();
                    }
                }

                Expression componentAccessExpr = ComponentExprForInvoke();
                int paramPosition = componentParamPositions[i];

                switch (desc.PassKind)
                {
                    case PassKind.ByValue:
                        invokeArguments[paramPosition] = componentAccessExpr;
                        break;

                    case PassKind.In:
                        {
                            var tempVar = Expression.Variable(desc.ComponentType, $"arg{paramPosition + 1}");
                            variables.Add(tempVar);
                            prepareExpressions.Add(Expression.Assign(tempVar, componentAccessExpr));
                            invokeArguments[paramPosition] = tempVar;
                            break;
                        }

                    case PassKind.Ref:
                        {
                            var tempVar = Expression.Variable(desc.ComponentType, $"arg{paramPosition + 1}");
                            variables.Add(tempVar);
                            prepareExpressions.Add(Expression.Assign(tempVar, componentAccessExpr));
                            invokeArguments[paramPosition] = tempVar;
                            writeBackExpressions.Add(Expression.Call(
                                WriteRefRWValueMethod.MakeGenericMethod(desc.ComponentType),
                                refRwExpr,
                                tempVar));
                            break;
                        }

                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            // 实体参数：行到 Entity 的隐式转换
            if (entityParamPositions.Length > 0)
            {
                var rowToEntity = FindUniqueRowImplicitOrThrow(rowType, typeof(Entity));
                foreach (int position in entityParamPositions)
                    invokeArguments[position] = Expression.Call(rowToEntity, rowExpr);
            }

            // 组装循环体
            var breakLabel3 = Expression.Label("break_loop");
            var loopBodyExpressions = new List<Expression>();
            loopBodyExpressions.AddRange(prepareExpressions);
            loopBodyExpressions.Add(Expression.Call(actionParameter, invokeMethod, invokeArguments));
            loopBodyExpressions.AddRange(writeBackExpressions);

            return Expression.Loop(
                Expression.IfThenElse(
                    Expression.Call(enumeratorVar, moveNextMethod),
                    Expression.Block(loopBodyExpressions),
                    Expression.Break(breakLabel3)
                ),
                breakLabel3);
        }

        /// <summary>
        /// 委托参数描述。 记录组件类型、访问方式以及其在查询中的列索引。
        /// </summary>
        internal readonly record struct ParameterDescriptor(Type ComponentType, AccessorKind AccessorKind, PassKind PassKind, int QueryIndex)
        {
            internal static ParameterDescriptor Create(ParameterInfo parameter)
            {
                var parameterType = parameter.ParameterType;
                if (parameterType.IsByRef)
                {
                    if (parameter.IsOut)
                        throw new NotSupportedException($"参数 {parameter.Name} 不支持 out。"
                        );

                    var componentType = parameterType.GetElementType()
                        ?? throw new NotSupportedException($"无法解析参数 {parameter.Name} 的 ByRef 元素类型。");

                    return Create(componentType, parameter.IsIn ? AccessorKind.RefRO : AccessorKind.RefRW, parameter.IsIn ? PassKind.In : PassKind.Ref);
                }

                if (parameterType.IsGenericType)
                {
                    var genericTypeDefinition = parameterType.GetGenericTypeDefinition();
                    if (genericTypeDefinition == typeof(RefRO<>))
                        return Create(parameterType.GenericTypeArguments[0], AccessorKind.RefRO, PassKind.ByValue);

                    if (genericTypeDefinition == typeof(RefRW<>))
                        return Create(parameterType.GenericTypeArguments[0], AccessorKind.RefRW, PassKind.ByValue);
                }

                return Create(parameterType, AccessorKind.Value, PassKind.ByValue);
            }

            private static ParameterDescriptor Create(Type componentType, AccessorKind accessorKind, PassKind passKind)
            {
                if (!componentType.IsValueType)
                    throw new NotSupportedException($"组件类型 {componentType} 必须是 struct。");

                return new ParameterDescriptor(componentType, accessorKind, passKind, -1);
            }
        }

        /// <summary>
        /// 访问器种类。
        /// </summary>
        internal enum AccessorKind : byte
        {
            Value,
            RefRO,
            RefRW,
        }

        /// <summary>
        /// 跳过、按值传递或按引用传递。
        /// </summary>
        internal enum PassKind : byte
        {
            ByValue,
            In,
            Ref,
        }
    }
}
