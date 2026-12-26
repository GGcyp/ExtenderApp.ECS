using System.Linq.Expressions;
using System.Reflection;
using ExtenderApp.ECS.Accessors;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 按查询的返回列绑定委托参数，并复用与直接遍历一致的行枚举器。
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
        /// 使用查询声明的返回列执行委托。
        /// </summary>
        /// <typeparam name="TQuery">实体查询或组件查询的类型。</typeparam>
        /// <typeparam name="TDelegate">逐行执行的委托类型。</typeparam>
        /// <param name="query">要遍历的查询。</param>
        /// <param name="delegate">要执行的委托。</param>
        internal static void Invoke<TQuery, TDelegate>(TQuery query, TDelegate @delegate) where TDelegate : Delegate
        {
            ArgumentNullException.ThrowIfNull(@delegate);
            Cache<TQuery, TDelegate>.Invoker.Value(query, @delegate);
        }

        /// <summary>
        /// 同一查询类型和委托类型只编译一次调用器，筛选条件与快照由调用方传入。
        /// </summary>
        /// <typeparam name="TQuery">确定返回列的查询类型。</typeparam>
        /// <typeparam name="TDelegate">确定参数访问方式的委托类型。</typeparam>
        private static class Cache<TQuery, TDelegate> where TDelegate : Delegate
        {
            /// <summary>
            /// 延迟编译以便直接报告委托签名错误。
            /// </summary>
            internal static readonly Lazy<Action<TQuery, TDelegate>> Invoker = new(
                static () => typeof(TQuery) == typeof(EntityQuery)
                    ? BuildEntityOnlyInvoker<TQuery, TDelegate>()
                    : BuildRowInvoker<TQuery, TDelegate>());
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
        /// 为仅返回实体句柄的查询构建执行器。
        /// </summary>
        /// <typeparam name="TQuery">实体查询类型。</typeparam>
        /// <typeparam name="TDelegate">接收实体句柄的委托类型。</typeparam>
        /// <returns>逐个实体调用委托的执行器。</returns>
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
        /// 按类型将委托参数绑定到查询返回列，允许参数与返回列顺序不同。
        /// </summary>
        /// <typeparam name="TQuery">声明返回列的查询类型。</typeparam>
        /// <typeparam name="TDelegate">接收组件的委托类型。</typeparam>
        /// <returns>复用查询行枚举器的执行器。</returns>
        private static Action<TQuery, TDelegate> BuildRowInvoker<TQuery, TDelegate>() where TDelegate : Delegate
        {
            var invokeMethod = typeof(TDelegate).GetMethod(nameof(Action.Invoke))
                ?? throw new NotSupportedException($"无法找到委托 {typeof(TDelegate)} 的 Invoke 方法。");
            if (invokeMethod.ReturnType != typeof(void))
                throw new NotSupportedException($"委托 {typeof(TDelegate)} 必须返回 void。");

            var types = typeof(TQuery).GetGenericArguments();
            var parameters = invokeMethod.GetParameters();
            if (parameters.Length != types.Length)
                throw new NotSupportedException("委托参数数量必须与查询返回的组件列数一致。");

            var descriptors = new ParameterDescriptor[parameters.Length];
            var componentPositions = new int[parameters.Length];
            var remaining = new HashSet<Type>(types);
            for (int i = 0; i < parameters.Length; i++)
            {
                var descriptor = ParameterDescriptor.Create(parameters[i]);
                if (!remaining.Remove(descriptor.ComponentType))
                    throw new NotSupportedException("委托参数必须与查询返回的组件类型一一对应。");
                descriptors[i] = descriptor with { QueryIndex = Array.IndexOf(types, descriptor.ComponentType) };
                componentPositions[i] = i;
            }

            var query = Expression.Parameter(typeof(TQuery), "query");
            var action = Expression.Parameter(typeof(TDelegate), "action");
            var getEnumerator = Expression.Call(query, nameof(EntityQuery.GetEnumerator), Type.EmptyTypes);
            var enumerator = Expression.Variable(getEnumerator.Type, "rows");
            var variables = new List<ParameterExpression> { enumerator };
            var loop = BuildRowLoop(
                action, invokeMethod, enumerator,
                enumerator.Type.GetMethod(nameof(GlobalRowEnumerator.MoveNext))!,
                enumerator.Type.GetProperty(nameof(GlobalRowEnumerator.Current))!,
                descriptors, types, variables, componentPositions, Array.Empty<int>());
            var body = Expression.Block(variables, Expression.Assign(enumerator, getEnumerator), loop);
            return Expression.Lambda<Action<TQuery, TDelegate>>(body, query, action).Compile();
        }

        /// <summary>
        /// 构建普通查询和作业查询共用的委托遍历循环，调试时在组件写回前检查当前实体段。
        /// </summary>
        /// <param name="actionParameter">查询委托参数。</param>
        /// <param name="invokeMethod">委托调用方法。</param>
        /// <param name="enumeratorVar">行枚举器变量。</param>
        /// <param name="moveNextMethod">行枚举器的推进方法。</param>
        /// <param name="currentProperty">枚举器的当前行属性。</param>
        /// <param name="descriptors">组件参数的类型和传递方式。</param>
        /// <param name="queryComponentTypes">查询各列的组件类型。</param>
        /// <param name="variables">用于登记循环临时变量的列表。</param>
        /// <param name="componentParamPositions">各组件参数在委托中的位置。</param>
        /// <param name="entityParamPositions">实体参数在委托中的位置。</param>
        /// <returns>逐行调用委托并写回可写组件的循环表达式。</returns>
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
#if DEBUG
            if (writeBackExpressions.Count > 0)
                loopBodyExpressions.Add(Expression.Call(enumeratorVar, nameof(GlobalRowEnumerator<int>.ValidateCurrentSegment), Type.EmptyTypes));
#endif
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
