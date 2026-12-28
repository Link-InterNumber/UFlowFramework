using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>数值字段的类型分类：只有 float、int、double 三种标量可被数值属性节点写入。</summary>
    internal enum ActNumericFieldKind
    {
        Float = 0,
        Int = 1,
        Double = 2
    }

    /// <summary>
    /// 编译后的强类型字段访问器：一次编译得到 <see cref="Func{Component,Double}"/> 与
    /// <see cref="Action{Component,Double}"/>，热路径不做反射、不装箱；int 写入时按中点远离零四舍五入。
    /// Compiled strongly typed accessor (no per-frame reflection/boxing). Cached per canonical field identity.
    /// </summary>
    internal sealed class ActNumericFieldAccessor
    {
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<FieldKey, ActNumericFieldAccessor> Cache =
            new Dictionary<FieldKey, ActNumericFieldAccessor>();

        private readonly struct FieldKey : IEquatable<FieldKey>
        {
            private readonly Type _declaringType;
            private readonly string _name;

            public FieldKey(FieldInfo field)
            {
                _declaringType = field.DeclaringType;
                _name = field.Name;
            }

            public bool Equals(FieldKey other)
            {
                return _declaringType == other._declaringType && string.Equals(_name, other._name, StringComparison.Ordinal);
            }

            public override bool Equals(object obj) => obj is FieldKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((_declaringType != null ? _declaringType.GetHashCode() : 0) * 397) ^
                           (_name != null ? StringComparer.Ordinal.GetHashCode(_name) : 0);
                }
            }
        }

        private static readonly MethodInfo RoundToIntMethod =
            typeof(ActNumericFieldAccessor).GetMethod(nameof(RoundToInt), BindingFlags.Static | BindingFlags.NonPublic);

        /// <summary>字段声明类型与名字（规范字段身份）。Canonical field identity.</summary>
        public FieldInfo Field { get; }

        /// <summary>字段名。Field name.</summary>
        public string Name => Field.Name;

        /// <summary>字段声明类型。Declaring type of the field.</summary>
        public Type DeclaringType => Field.DeclaringType;

        /// <summary>标量类型分类。Scalar kind.</summary>
        public ActNumericFieldKind Kind { get; }

        /// <summary>强类型读取：Component → double（不反射、不装箱）。</summary>
        public Func<Component, double> Getter { get; }

        /// <summary>强类型写入：Component + double → 目标字段（int 按中点远离零四舍五入）。</summary>
        public Action<Component, double> Setter { get; }

        private ActNumericFieldAccessor(FieldInfo field, ActNumericFieldKind kind)
        {
            Field = field;
            Kind = kind;
            var componentParameter = Expression.Parameter(typeof(Component), "component");
            var typedComponent = Expression.Convert(componentParameter, field.DeclaringType);
            var fieldAccess = Expression.Field(typedComponent, field);
            Getter = Expression.Lambda<Func<Component, double>>(Expression.Convert(fieldAccess, typeof(double)),
                componentParameter).Compile();

            var valueParameter = Expression.Parameter(typeof(double), "value");
            Expression writeValue;
            switch (kind)
            {
                case ActNumericFieldKind.Int:
                    writeValue = Expression.Call(RoundToIntMethod, valueParameter);
                    break;
                case ActNumericFieldKind.Float:
                    writeValue = Expression.Convert(valueParameter, typeof(float));
                    break;
                default:
                    writeValue = valueParameter;
                    break;
            }

            Setter = Expression.Lambda<Action<Component, double>>(Expression.Assign(fieldAccess, writeValue),
                componentParameter, valueParameter).Compile();
        }

        /// <summary>按规范字段身份取得（或首次编译）访问器；只在编译/校验阶段调用，不在热路径调用。</summary>
        public static ActNumericFieldAccessor GetOrCreate(FieldInfo field, ActNumericFieldKind kind)
        {
            if (field == null)
            {
                throw new ArgumentNullException(nameof(field));
            }

            var key = new FieldKey(field);
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out var cached))
                {
                    return cached;
                }

                var accessor = new ActNumericFieldAccessor(field, kind);
                Cache.Add(key, accessor);
                return accessor;
            }
        }

        /// <summary>int 通道最终写入：double 计算后四舍五入，中点远离零；超界钳制到 int 范围。</summary>
        internal static int RoundToInt(double value)
        {
            if (double.IsNaN(value))
            {
                return 0;
            }

            if (value >= int.MaxValue)
            {
                return int.MaxValue;
            }

            if (value <= int.MinValue)
            {
                return int.MinValue;
            }

            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>
    /// 数值属性的编译期绑定解析：组件类型（跨程序集可恢复）、实例字段（含继承、public 或 [SerializeField] private，
    /// 排除 static / 只读 / const / 非数值 / 未序列化 private）。解析结果按输入字符串缓存，只供校验与编译使用。
    /// </summary>
    internal static class ActNumericFieldResolver
    {
        private const BindingFlags DeclaredFields =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);
        private static readonly Dictionary<FieldLookupKey, FieldLookupResult> FieldCache =
            new Dictionary<FieldLookupKey, FieldLookupResult>();

        private readonly struct FieldLookupKey : IEquatable<FieldLookupKey>
        {
            private readonly Type _componentType;
            private readonly string _fieldName;
            private readonly string _declaringTypeName;

            public FieldLookupKey(Type componentType, string fieldName, string declaringTypeName)
            {
                _componentType = componentType;
                _fieldName = fieldName ?? string.Empty;
                _declaringTypeName = declaringTypeName ?? string.Empty;
            }

            public bool Equals(FieldLookupKey other)
            {
                return _componentType == other._componentType &&
                       string.Equals(_fieldName, other._fieldName, StringComparison.Ordinal) &&
                       string.Equals(_declaringTypeName, other._declaringTypeName, StringComparison.Ordinal);
            }

            public override bool Equals(object obj) => obj is FieldLookupKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    var hash = _componentType != null ? _componentType.GetHashCode() : 0;
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(_fieldName);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(_declaringTypeName);
                    return hash;
                }
            }
        }

        private readonly struct FieldLookupResult
        {
            public readonly FieldInfo Field;
            public readonly ActNumericFieldKind Kind;
            public readonly string Error;

            public FieldLookupResult(FieldInfo field, ActNumericFieldKind kind, string error)
            {
                Field = field;
                Kind = kind;
                Error = error;
            }
        }

        /// <summary>
        /// 解析组件类型名：优先 <see cref="Type.GetType(string, bool)"/>（支持程序集限定名），
        /// 其次在已加载程序集里按全名查找。错误写入 <paramref name="error"/>。
        /// </summary>
        public static bool TryResolveComponentType(string typeName, out Type componentType, out string error)
        {
            componentType = null;
            error = null;
            var trimmed = typeName == null ? string.Empty : typeName.Trim();
            if (trimmed.Length == 0)
            {
                error = "未选择组件类型";
                return false;
            }

            if (!TryResolveRawType(trimmed, out componentType, out _))
            {
                error = "组件类型不存在或无法解析：" + trimmed;
                return false;
            }

            if (componentType.ContainsGenericParameters)
            {
                error = "组件类型不能是开放泛型：" + trimmed;
                componentType = null;
                return false;
            }

            if (!typeof(Component).IsAssignableFrom(componentType))
            {
                error = "组件类型无效（不是 Component 子类）：" + trimmed;
                componentType = null;
                return false;
            }

            if (componentType.IsAbstract || componentType.IsInterface)
            {
                error = "组件类型不能是抽象类型：" + trimmed;
                componentType = null;
                return false;
            }

            return true;
        }

        private static bool TryResolveRawType(string typeName, out Type type, out string error)
        {
            error = null;
            type = null;
            lock (CacheLock)
            {
                if (TypeCache.TryGetValue(typeName, out type) && type != null)
                {
                    return true;
                }
            }

            try
            {
                type = Type.GetType(typeName, false);
            }
            catch (Exception)
            {
                type = null;
            }

            if (type == null)
            {
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (var i = 0; i < assemblies.Length; i++)
                {
                    Type candidate;
                    try
                    {
                        candidate = assemblies[i].GetType(typeName, false);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (candidate != null)
                    {
                        type = candidate;
                        break;
                    }
                }
            }

            if (type == null)
            {
                error = "类型不存在或无法解析：" + typeName;
                return false;
            }

            lock (CacheLock)
            {
                TypeCache[typeName] = type;
            }

            return true;
        }

        /// <summary>
        /// 解析数值字段：当 <paramref name="declaringTypeName"/> 非空时只在该声明类型上找（精确定位继承/隐藏字段），
        /// 否则从组件类型沿基类链找最派生的声明。检查 static / 只读 / const / 可序列化 / float-int-double。
        /// </summary>
        public static bool TryResolveField(Type componentType, string fieldName, string declaringTypeName,
            out FieldInfo field, out ActNumericFieldKind kind, out string error)
        {
            field = null;
            kind = ActNumericFieldKind.Float;
            error = null;
            if (componentType == null)
            {
                error = "未选择组件类型";
                return false;
            }

            var name = fieldName == null ? string.Empty : fieldName.Trim();
            var declaring = declaringTypeName == null ? string.Empty : declaringTypeName.Trim();
            if (name.Length == 0)
            {
                error = "未填写数值字段名";
                return false;
            }

            var key = new FieldLookupKey(componentType, name, declaring);
            lock (CacheLock)
            {
                if (FieldCache.TryGetValue(key, out var cached))
                {
                    field = cached.Field;
                    kind = cached.Kind;
                    error = cached.Error;
                    return error == null;
                }
            }

            var result = ResolveFieldUncached(componentType, name, declaring);
            lock (CacheLock)
            {
                FieldCache[key] = result;
            }

            field = result.Field;
            kind = result.Kind;
            error = result.Error;
            return error == null;
        }

        private static FieldLookupResult ResolveFieldUncached(Type componentType, string fieldName, string declaringTypeName)
        {
            if (declaringTypeName.Length > 0)
            {
                if (!TryResolveRawType(declaringTypeName, out var declaring, out _))
                {
                    return new FieldLookupResult(null, ActNumericFieldKind.Float,
                        "字段声明类型不存在或无法解析：" + declaringTypeName);
                }

                if (!declaring.IsAssignableFrom(componentType))
                {
                    return new FieldLookupResult(null, ActNumericFieldKind.Float,
                        "字段声明类型 " + declaring.FullName + " 不是组件类型 " + componentType.FullName + " 的基类或自身：" + fieldName);
                }

                var declaredField = declaring.GetField(fieldName, DeclaredFields);
                if (declaredField == null)
                {
                    return new FieldLookupResult(null, ActNumericFieldKind.Float,
                        "数值字段不存在：" + fieldName + "（声明类型 " + declaring.FullName + " 未声明该字段）");
                }

                return CheckField(declaredField, fieldName);
            }

            for (var type = componentType; type != null && type != typeof(Component) && type != typeof(object); type = type.BaseType)
            {
                var candidate = type.GetField(fieldName, DeclaredFields);
                if (candidate != null)
                {
                    return CheckField(candidate, fieldName);
                }
            }

            return new FieldLookupResult(null, ActNumericFieldKind.Float,
                "数值字段不存在：" + fieldName + "（" + componentType.FullName + " 不含该实例字段；属性/方法不受支持）");
        }

        private static FieldLookupResult CheckField(FieldInfo candidate, string fieldName)
        {
            if (candidate.IsLiteral || candidate.IsInitOnly)
            {
                return new FieldLookupResult(null, ActNumericFieldKind.Float, "不支持只读/常量字段：" + fieldName);
            }

            if (candidate.IsStatic)
            {
                return new FieldLookupResult(null, ActNumericFieldKind.Float, "不支持静态字段：" + fieldName);
            }

            if (!candidate.IsPublic && candidate.GetCustomAttribute<SerializeField>() == null)
            {
                return new FieldLookupResult(null, ActNumericFieldKind.Float,
                    "字段既不是 public 也未标记 [SerializeField]（不可序列化）：" + fieldName);
            }

            if (!TryGetKind(candidate.FieldType, out var kind))
            {
                return new FieldLookupResult(null, ActNumericFieldKind.Float,
                    "字段不是 float / int / double 数值类型：" + fieldName + "（" + candidate.FieldType.Name + "）");
            }

            return new FieldLookupResult(candidate, kind, null);
        }

        /// <summary>float / int / double（以及它们自身）才视为数值字段类型。</summary>
        public static bool TryGetKind(Type type, out ActNumericFieldKind kind)
        {
            if (type == typeof(float))
            {
                kind = ActNumericFieldKind.Float;
                return true;
            }

            if (type == typeof(int))
            {
                kind = ActNumericFieldKind.Int;
                return true;
            }

            if (type == typeof(double))
            {
                kind = ActNumericFieldKind.Double;
                return true;
            }

            kind = ActNumericFieldKind.Float;
            return false;
        }

        /// <summary>清空解析缓存（仅测试隔离/域重载前使用）。</summary>
        internal static void ClearCaches()
        {
            lock (CacheLock)
            {
                TypeCache.Clear();
                FieldCache.Clear();
            }
        }
    }
}
