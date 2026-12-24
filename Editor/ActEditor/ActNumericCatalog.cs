using System;
using System.Collections.Generic;
using System.Reflection;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 数值属性选择器中的一个可选数值字段：字段名、声明类型与标量类型。只包含校验也会接受的字段
    /// （实例、public 或 [SerializeField]、非 static/只读/const、float/int/double），与运行时解析共用同一套规则。
    /// </summary>
    public sealed class ActNumericFieldDescriptor
    {
        /// <summary>字段名。Field name.</summary>
        public string Name { get; }

        /// <summary>字段的声明类型（继承/隐藏字段的规范身份）。Declaring type.</summary>
        public Type DeclaringType { get; }

        /// <summary>字段声明类型的全名。Declaring type full name.</summary>
        public string DeclaringTypeName => DeclaringType.FullName;

        /// <summary>字段声明类型的短名。Declaring type short name.</summary>
        public string DeclaringTypeShortName => DeclaringType.Name;

        /// <summary>标量类型短名：float / int / double。Scalar type name.</summary>
        public string TypeName { get; }

        /// <summary>列表显示文案：字段名 · 类型 · 声明类型短名。Display label for option rows.</summary>
        public string DisplayLabel => Name + "  ·  " + TypeName + "  ·  " + DeclaringTypeShortName;

        internal ActNumericFieldDescriptor(FieldInfo field)
        {
            Name = field.Name;
            DeclaringType = field.DeclaringType;
            TypeName = field.FieldType.Name;
        }
    }

    /// <summary>
    /// 数值属性属性面板的只读目录：列出所有已加载的 Component 子类（可搜索、排除抽象/开放泛型），
    /// 以及某个组件类型可用的数值字段（含继承字段、排除 static/只读/const/非数值/未序列化 private）。
    /// 只在编辑器选中节点/操作选择器时使用，不参与运行时热路径；结果按类型缓存。
    /// </summary>
    public static class ActNumericTypeCatalog
    {
        private static readonly object CacheLock = new object();
        private static Type[] _componentTypes;
        private static readonly Dictionary<Type, ActNumericFieldDescriptor[]> FieldCache =
            new Dictionary<Type, ActNumericFieldDescriptor[]>();

        /// <summary>所有已加载且可附加的 Component 子类，按类型全名序数排序。Loaded concrete Component subclasses.</summary>
        public static IReadOnlyList<Type> GetComponentTypes()
        {
            if (_componentTypes != null)
            {
                return _componentTypes;
            }

            lock (CacheLock)
            {
                if (_componentTypes != null)
                {
                    return _componentTypes;
                }

                var list = new List<Type>();
                foreach (var type in TypeCache.GetTypesDerivedFrom<Component>())
                {
                    if (type == null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters ||
                        !(type.IsPublic || type.IsNestedPublic) || type == typeof(Component) ||
                        type == typeof(Behaviour) || type == typeof(MonoBehaviour))
                    {
                        continue;
                    }

                    list.Add(type);
                }

                list.Sort((left, right) => string.CompareOrdinal(left.FullName, right.FullName));
                _componentTypes = list.ToArray();
                return _componentTypes;
            }
        }

        /// <summary>
        /// 按查询文本过滤组件类型：忽略大小写，匹配类型全名或短名（空白查询返回全部）。
        /// 纯内存遍历缓存，不扫描程序集。
        /// </summary>
        public static List<Type> SearchComponentTypes(string query)
        {
            var all = GetComponentTypes();
            var text = query == null ? string.Empty : query.Trim();
            var result = new List<Type>();
            for (var i = 0; i < all.Count; i++)
            {
                var type = all[i];
                if (text.Length == 0 || type.FullName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    type.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(type);
                }
            }

            return result;
        }

        /// <summary>描述组件类型（全名 · 程序集短名），用于下拉条目。Display text for a component type option.</summary>
        public static string DescribeComponentType(Type type)
        {
            if (type == null)
            {
                return string.Empty;
            }

            var assembly = type.Assembly != null ? type.Assembly.GetName().Name : string.Empty;
            return type.FullName + (assembly.Length > 0 ? "  ·  " + assembly : string.Empty);
        }

        /// <summary>
        /// 某组件类型可用的数值字段（含继承、public 或 [SerializeField] private；排除 static/只读/const、非数值、
        /// 未序列化 private）。没有对应类型时返回空列表。
        /// </summary>
        public static IReadOnlyList<ActNumericFieldDescriptor> GetNumericFields(Type componentType)
        {
            if (componentType == null)
            {
                return Array.Empty<ActNumericFieldDescriptor>();
            }

            lock (CacheLock)
            {
                if (FieldCache.TryGetValue(componentType, out var cached))
                {
                    return cached;
                }
            }

            var descriptors = new List<ActNumericFieldDescriptor>();
            for (var type = componentType; type != null && type != typeof(Component) && type != typeof(MonoBehaviour) &&
                                          type != typeof(Behaviour) && type != typeof(object); type = type.BaseType)
            {
                var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                            BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                for (var i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    if (field.Name.IndexOf('<') >= 0)
                    {
                        continue;
                    }

                    // Same rules as runtime validation; resolver result must point back at this exact declared field.
                    if (!ActNumericFieldResolver.TryResolveField(componentType, field.Name, field.DeclaringType.FullName,
                            out var resolved, out _, out _) || !ReferenceEquals(resolved, field))
                    {
                        continue;
                    }

                    descriptors.Add(new ActNumericFieldDescriptor(field));
                }
            }

            descriptors.Sort((left, right) =>
            {
                var byName = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                if (byName != 0)
                {
                    return byName;
                }

                var leftDepth = DepthOf(componentType, left.DeclaringType);
                var rightDepth = DepthOf(componentType, right.DeclaringType);
                return leftDepth.CompareTo(rightDepth);
            });

            var array = descriptors.ToArray();
            lock (CacheLock)
            {
                FieldCache[componentType] = array;
            }

            return array;
        }

        private static int DepthOf(Type componentType, Type declaringType)
        {
            var depth = 0;
            for (var type = componentType; type != null && type != typeof(object); type = type.BaseType)
            {
                if (type == declaringType)
                {
                    return depth;
                }

                depth++;
            }

            return depth;
        }

        /// <summary>在某组件类型的可用数值字段中按文本过滤（忽略大小写匹配字段名/类型/声明类型/显示文案）。</summary>
        public static List<ActNumericFieldDescriptor> SearchFields(Type componentType, string query)
        {
            var all = GetNumericFields(componentType);
            var text = query == null ? string.Empty : query.Trim();
            var result = new List<ActNumericFieldDescriptor>();
            for (var i = 0; i < all.Count; i++)
            {
                var entry = all[i];
                if (text.Length == 0 || entry.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.TypeName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.DeclaringTypeName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.DisplayLabel.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(entry);
                }
            }

            return result;
        }

        /// <summary>清空选择器目录缓存（测试隔离/域重载用）。Clears cached component/field lists.</summary>
        public static void ClearCaches()
        {
            lock (CacheLock)
            {
                _componentTypes = null;
                FieldCache.Clear();
            }
        }
    }
}
