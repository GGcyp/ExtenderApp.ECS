namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 按实体读取组件或提交主线程结构修改，支持链式操作。
    /// </summary>
    public readonly struct EntityComponentOperation
    {
        private readonly World _world;
        private readonly Entity _entity;

        /// <summary>
        /// 绑定实体和所属世界。
        /// </summary>
        internal EntityComponentOperation(World world, Entity entity)
        {
            _world = world;
            _entity = entity;
        }

        /// <summary>
        /// 判断实体是否挂有指定组件，空标签也能检查。
        /// </summary>
        /// <typeparam name="T">要判断的组件类型。</typeparam>
        /// <returns>实体有效且挂有该组件时返回 true。</returns>
        public bool HasComponent<T>()
        {
            _world.ThrowIfNotMainThread();
            return _world.EManager.TryGetArchetype(_entity, out var archetype, out _) &&
                   archetype is not null && archetype.ComponentMask.On(ComponentType.Create<T>());
        }

        /// <summary>
        /// 尝试读取当前实体的组件值。
        /// </summary>
        /// <typeparam name="T">要读取的组件类型。</typeparam>
        /// <param name="component">读取成功时为组件值，否则为默认值。</param>
        /// <returns>读到组件值时返回 true，否则返回 false。</returns>
        public bool TryGetComponent<T>(out T component)
        {
            _world.ThrowIfNotMainThread();
            component = default!;
            return _world.EManager.TryGetArchetype(_entity, out var archetype, out int index) &&
                   archetype is not null && archetype.TryGetComponent(index, out component);
        }

        /// <summary>
        /// 在 World 所属线程原地更新已有组件。
        /// </summary>
        /// <typeparam name="T">要写入的组件类型。</typeparam>
        /// <param name="component">要写入的组件值。</param>
        /// <returns>写入成功时返回 true，否则返回 false。</returns>
        /// <remarks>不自动等待并行作业；写入前须保证没有并行访问同一数据。</remarks>
        public bool TrySetComponent<T>(T component)
        {
            _world.ThrowIfNotMainThread();
            return _world.EManager.TryGetArchetype(_entity, out var archetype, out int index) &&
                   archetype is not null && archetype.TrySetComponent(index, component);
        }

        /// <summary>
        /// 更新已有组件，实体或组件不存在时抛出异常。
        /// </summary>
        public EntityComponentOperation SetComponent<T>(T component)
        {
            _world.ThrowIfStructuralChangeForbidden();
            var archetype = _world.EManager.GetLocation(_entity, out int index);
            if (archetype is null)
                throw new InvalidOperationException("实体没有指定的组件。");
            archetype.SetComponent(index, component);
            return this;
        }

        /// <summary>
        /// 读取已有组件，实体或组件不存在时抛出异常。
        /// </summary>
        public T GetComponent<T>()
        {
            _world.ThrowIfNotMainThread();
            var archetype = _world.EManager.GetLocation(_entity, out int index);
            if (archetype is null)
                throw new InvalidOperationException("实体没有指定的组件。");
            return archetype.GetComponent<T>(index);
        }

        /// <summary>
        /// 读取组件并继续操作当前实体。
        /// </summary>
        public EntityComponentOperation GetComponent<T>(out T value)
        {
            value = GetComponent<T>();
            return this;
        }

        /// <summary>
        /// 添加组件，已存在时覆盖其值。
        /// </summary>
        public EntityComponentOperation AddComponent<T>(T component) => AddOrSetComponent(component);

        /// <summary>
        /// 写入组件，缺少该组件时添加。
        /// </summary>
        public EntityComponentOperation AddOrSetComponent<T>(T component)
        {
            var type = ComponentType.Create<T>();
            var archetype = _world.EManager.AddComponents(_world, _entity, new ComponentMask(type), out int index);
            if (!type.IsEmptyComponent)
                archetype.SetComponent(index, component);
            return this;
        }

        /// <summary>
        /// 补齐缺失的组件，保留已有组件值。
        /// </summary>
        public EntityComponentOperation AddComponent<T1>()
        {
            _world.EManager.AddComponents(_world, _entity, new ComponentMask { ComponentType.Create<T1>() }, out _);
            return this;
        }

        /// <summary>
        /// 补齐缺失的组件，保留已有组件值。
        /// </summary>
        public EntityComponentOperation AddComponent<T1, T2>()
        {
            _world.EManager.AddComponents(_world, _entity, new ComponentMask { ComponentType.Create<T1>(), ComponentType.Create<T2>() }, out _);
            return this;
        }

        /// <summary>
        /// 补齐缺失的组件，保留已有组件值。
        /// </summary>
        public EntityComponentOperation AddComponent<T1, T2, T3>()
        {
            _world.EManager.AddComponents(_world, _entity, new ComponentMask { ComponentType.Create<T1>(), ComponentType.Create<T2>(), ComponentType.Create<T3>() }, out _);
            return this;
        }

        /// <summary>
        /// 补齐缺失的组件，保留已有组件值。
        /// </summary>
        public EntityComponentOperation AddComponent<T1, T2, T3, T4>()
        {
            _world.EManager.AddComponents(_world, _entity, new ComponentMask { ComponentType.Create<T1>(), ComponentType.Create<T2>(), ComponentType.Create<T3>(), ComponentType.Create<T4>() }, out _);
            return this;
        }

        /// <summary>
        /// 补齐缺失的组件，保留已有组件值。
        /// </summary>
        public EntityComponentOperation AddComponent<T1, T2, T3, T4, T5>()
        {
            _world.EManager.AddComponents(_world, _entity, new ComponentMask { ComponentType.Create<T1>(), ComponentType.Create<T2>(), ComponentType.Create<T3>(), ComponentType.Create<T4>(), ComponentType.Create<T5>() }, out _);
            return this;
        }

        /// <summary>
        /// 切换实体的组件集合，保留关系和共有组件值。
        /// </summary>
        public EntityComponentOperation ChangedMask(in ComponentMask newMask)
        {
            _world.EManager.ChangeMask(_world, _entity, newMask);
            return this;
        }

        /// <summary>
        /// 移除指定组件，组件不存在时忽略。
        /// </summary>
        public EntityComponentOperation RemoveComponent<T>()
        {
            _world.EManager.RemoveComponent(_world, _entity, ComponentType.Create<T>());
            return this;
        }

        /// <summary>
        /// 建立或替换指向存活目标的关系。
        /// </summary>
        public EntityComponentOperation AddRelation(RelationType relationType, Entity target)
        {
            _world.EManager.SetRelation(_world, _entity, relationType, target);
            return this;
        }

        /// <summary>
        /// 解除指定类型的关系。
        /// </summary>
        public EntityComponentOperation RemoveRelation(RelationType relationType)
        {
            _world.EManager.RemoveRelation(_world, _entity, relationType);
            return this;
        }
    }
}