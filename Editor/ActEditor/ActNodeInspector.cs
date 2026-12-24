using System;
using System.Collections.Generic;
using System.Reflection;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 自定义节点属性绘制器的只读上下文：当前节点的序列化属性、序列化对象与节点实例。
    /// Context passed to an optional <see cref="IActNodeCustomInspector"/>. Custom inspectors write
    /// through <see cref="SerializedProperty"/> / <see cref="PropertyField"/> so Undo keeps working.
    /// </summary>
    public sealed class ActNodeInspectorContext
    {
        /// <summary>选中节点所在 Act 的序列化对象；由属性面板持有并在面板重建时释放。Owning SerializedObject.</summary>
        public SerializedObject SerializedObject { get; }

        /// <summary>选中节点本身的 SerializedProperty（托管引用）。The selected node property.</summary>
        public SerializedProperty NodeProperty { get; }

        /// <summary>选中节点实例。Deserialized node instance.</summary>
        public ActNode Node { get; }

        /// <summary>节点库描述符；未注册类型时为 null。Registry descriptor, or null for unregistered types.</summary>
        public ActNodeDescriptor Descriptor { get; }

        /// <summary>节点是否只在 Play 模式执行。Whether the node is Play-mode-only.</summary>
        public bool PlayModeOnly => Descriptor != null && Descriptor.PlayModeOnly;

        public ActNodeInspectorContext(SerializedObject serializedObject, SerializedProperty nodeProperty,
            ActNode node, ActNodeDescriptor descriptor)
        {
            SerializedObject = serializedObject ?? throw new ArgumentNullException(nameof(serializedObject));
            NodeProperty = nodeProperty ?? throw new ArgumentNullException(nameof(nodeProperty));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Descriptor = descriptor;
        }

        /// <summary>查找节点上的直接序列化字段；不存在时返回 null。Finds a direct serialized field, or null.</summary>
        public SerializedProperty FindField(string fieldName)
        {
            return string.IsNullOrEmpty(fieldName) ? null : NodeProperty.FindPropertyRelative(fieldName);
        }
    }

    /// <summary>
    /// 可选的节点自定义属性绘制器。在属性面板中替代默认的自动字段列表；Start/Length 等公共区
    /// 仍由面板统一渲染。实现必须用 <see cref="SerializedProperty"/> / <see cref="PropertyField"/>
    /// 写入改动以获得 Undo 支持，且不得修改资产结构。
    /// Optional custom node inspector replacing the auto-generated field list. Shared time fields are
    /// still rendered by the panel. Write through SerializedProperty/PropertyField to keep Undo.
    /// </summary>
    public interface IActNodeCustomInspector
    {
        /// <summary>为选中节点创建属性面板内容。Creates the inspector body for the selected node.</summary>
        VisualElement CreateInspector(ActNodeInspectorContext context);
    }

    /// <summary>
    /// 可选的自定义绘制器“派生信息刷新”通知：当属性面板公共区（start/length）或其它字段经
    /// <see cref="SerializedObject"/> 改动后，窗口会调用该接口刷新只读派生显示（例如动画节点的有效倍率），
    /// 不重建控件、不写入资产。实现方只能读取当前序列化值并更新自己的标签。
    /// Optional hook: the window asks a custom inspector body to refresh read-only derived info after an edit.
    /// </summary>
    public interface IActNodeInspectorRefresh
    {
        /// <summary>从当前序列化值重新计算只读派生信息并更新显示；不得写入资产或触发序列化改动。</summary>
        void RefreshDerived();
    }

    /// <summary>
    /// 标在节点类上，指向实现 <see cref="IActNodeCustomInspector"/> 的自定义绘制器。
    /// 绘制器必须是非抽象、有公共无参构造函数的编辑器类型。节点类位于运行时程序集、无法引用
    /// 本编辑器特性时，可在编辑器程序集用 <see cref="ActNodeInspectorRegistry.Register(Type, IActNodeCustomInspector)"/>
    /// 为它登记绘制器。
    /// Placed on a node class to point at its custom inspector. Runtime-assembly nodes that cannot
    /// reference this editor attribute can instead be paired via <see cref="ActNodeInspectorRegistry"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class ActNodeInspectorAttribute : Attribute
    {
        /// <summary>自定义绘制器类型；须实现 <see cref="IActNodeCustomInspector"/>。Inspector implementation type.</summary>
        public Type InspectorType { get; }

        public ActNodeInspectorAttribute(Type inspectorType)
        {
            if (inspectorType == null)
            {
                throw new ArgumentNullException(nameof(inspectorType));
            }

            InspectorType = inspectorType;
        }
    }

    /// <summary>
    /// 节点类型 → 自定义属性绘制器的解析：先查显式登记表，再查节点类上的 <see cref="ActNodeInspectorAttribute"/>；
    /// 都没有则返回 null，属性面板回退到自动字段。解析只在选中节点时进行，不参与逐帧绘制。
    /// Resolves a node type to its optional custom inspector. Falls back to null (auto fields) when absent.
    /// </summary>
    public static class ActNodeInspectorRegistry
    {
        private static readonly Dictionary<Type, IActNodeCustomInspector> Registered =
            new Dictionary<Type, IActNodeCustomInspector>();

        private static readonly Dictionary<Type, IActNodeCustomInspector> Resolved =
            new Dictionary<Type, IActNodeCustomInspector>();

        /// <summary>
        /// 为节点类型登记自定义绘制器（编辑器程序集扩展运行时程序集节点时使用）。重复登记会覆盖旧值。
        /// Registers a custom inspector for a node type, overriding an attribute or earlier registration.
        /// </summary>
        public static void Register(Type nodeType, IActNodeCustomInspector inspector)
        {
            if (nodeType == null)
            {
                throw new ArgumentNullException(nameof(nodeType));
            }

            if (inspector == null)
            {
                Unregister(nodeType);
                return;
            }

            Registered[nodeType] = inspector;
            Resolved.Remove(nodeType);
        }

        /// <summary>以工厂登记自定义绘制器；工厂在每次重建属性面板时调用。Registers a factory.</summary>
        public static void Register(Type nodeType, Func<ActNodeInspectorContext, VisualElement> factory)
        {
            if (nodeType == null)
            {
                throw new ArgumentNullException(nameof(nodeType));
            }

            if (factory == null)
            {
                Unregister(nodeType);
                return;
            }

            Register(nodeType, new DelegateInspector(factory));
        }

        /// <summary>移除显式登记；之后回退到节点类上的特性或自动字段。Removes an explicit registration.</summary>
        public static bool Unregister(Type nodeType)
        {
            if (nodeType == null)
            {
                return false;
            }

            Resolved.Remove(nodeType);
            return Registered.Remove(nodeType);
        }

        /// <summary>清空显式登记与解析缓存（供测试隔离使用）。Clears registrations and the resolve cache.</summary>
        public static void Clear()
        {
            Registered.Clear();
            Resolved.Clear();
        }

        /// <summary>
        /// 解析节点类型的自定义绘制器；没有配置或声明无效时返回 null，调用方回退到自动字段，
        /// 需要区分“没配置”和“配置无效”时用 <see cref="TryResolve"/>。
        /// Resolves the custom inspector, or returns null (auto fields) when absent or invalid.
        /// </summary>
        public static IActNodeCustomInspector Resolve(Type nodeType)
        {
            TryResolve(nodeType, out var inspector, out _);
            return inspector;
        }

        /// <summary>
        /// 解析节点类型的自定义绘制器并给出诊断信息。节点没有配置时返回 true 且 <paramref name="inspector"/>
        /// 为 null；声明无效（不存在/未实现接口/无公共无参构造/实例化失败）时返回 false 且给出原因，
        /// 不向 Console 写日志，由属性面板在节点字段区展示回退提示。
        /// Resolves the inspector without logging. Returns false with a reason for an invalid declaration.
        /// </summary>
        public static bool TryResolve(Type nodeType, out IActNodeCustomInspector inspector, out string error)
        {
            inspector = null;
            error = null;
            if (nodeType == null)
            {
                return true;
            }

            if (Resolved.TryGetValue(nodeType, out var cached))
            {
                inspector = cached;
                return true;
            }

            if (Registered.TryGetValue(nodeType, out var registered))
            {
                Resolved[nodeType] = registered;
                inspector = registered;
                return true;
            }

            // Built-in editor enhancement for the runtime numeric property node (runtime assembly cannot
            // reference editor attributes). Explicit Register(...) above still overrides it, and Clear()
            // intentionally does not remove this built-in fallback.
            if (nodeType == typeof(ActNumericPropertyNode))
            {
                var builtIn = new ActNumericPropertyInspector();
                Resolved[nodeType] = builtIn;
                inspector = builtIn;
                return true;
            }

            // Built-in editor enhancement for the runtime animation clip node (clip path picker + natural
            // duration / effective rate display). Explicit Register(...) above still overrides it.
            if (nodeType == typeof(ActAnimationNode))
            {
                var animationInspector = new ActAnimationInspector();
                Resolved[nodeType] = animationInspector;
                inspector = animationInspector;
                return true;
            }

            // Built-in editor enhancement for the runtime audio node (AudioClip picker + natural duration display).
            // Explicit Register(...) above still overrides it.
            if (nodeType == typeof(ActAudioNode))
            {
                var audioInspector = new ActAudioInspector();
                Resolved[nodeType] = audioInspector;
                inspector = audioInspector;
                return true;
            }

            // Built-in editor enhancement for the runtime VFX prefab node (prefab picker + natural duration D and
            // effective simulationSpeed display). Explicit Register(...) above still overrides it.
            if (nodeType == typeof(ActVfxPrefabNode))
            {
                var vfxInspector = new ActVfxInspector();
                Resolved[nodeType] = vfxInspector;
                inspector = vfxInspector;
                return true;
            }

            var attribute = nodeType.GetCustomAttribute<ActNodeInspectorAttribute>(false);
            if (attribute == null)
            {
                return true;
            }

            var inspectorType = attribute.InspectorType;
            if (inspectorType == null || !typeof(IActNodeCustomInspector).IsAssignableFrom(inspectorType) ||
                inspectorType.IsAbstract || inspectorType.IsInterface ||
                inspectorType.GetConstructor(Type.EmptyTypes) == null)
            {
                error = "节点 " + nodeType.FullName + " 的 ActNodeInspector 无效：" +
                        (inspectorType == null ? "<null>" : inspectorType.FullName) +
                        " 必须是带公共无参构造函数的 IActNodeCustomInspector 实现。";
                return false;
            }

            try
            {
                var instance = (IActNodeCustomInspector)Activator.CreateInstance(inspectorType);
                Resolved[nodeType] = instance;
                inspector = instance;
                return true;
            }
            catch (Exception exception)
            {
                error = "无法创建节点绘制器 " + inspectorType.FullName + "：" + exception.Message;
                return false;
            }
        }

        private sealed class DelegateInspector : IActNodeCustomInspector
        {
            private readonly Func<ActNodeInspectorContext, VisualElement> _factory;

            public DelegateInspector(Func<ActNodeInspectorContext, VisualElement> factory)
            {
                _factory = factory;
            }

            public VisualElement CreateInspector(ActNodeInspectorContext context)
            {
                return _factory(context);
            }
        }
    }
}
