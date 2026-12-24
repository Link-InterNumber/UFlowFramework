using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.Compilation;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 节点库中的一个不可变条目：类型与 <see cref="ActNodeAttribute"/> 元数据，以及搜索与实例化。
    /// Immutable node-library entry holding a concrete node type and its <see cref="ActNodeAttribute"/>.
    /// </summary>
    public sealed class ActNodeDescriptor
    {
        /// <summary>
        /// 仅 Play 模式执行的节点在时间轴、属性面板与节点库中统一显示的提示语；供绘制器、面板与测试共用同一文案。
        /// Shared marker text shown for Play-mode-only nodes in the timeline, inspector and node library.
        /// </summary>
        public const string PlayModePreviewText = "需 Play 模式预览";

        /// <summary>具体节点类型。Concrete node type.</summary>
        public Type NodeType { get; }

        /// <summary>分类页签名称。Category tab name.</summary>
        public string Category { get; }

        /// <summary>显示名。Display name.</summary>
        public string DisplayName { get; }

        /// <summary>可选描述；未声明时为 null。Optional description, or null.</summary>
        public string Description { get; }

        /// <summary>可选关键词；未声明时为 null。Optional keywords, or null.</summary>
        public string Keywords { get; }

        /// <summary>是否仅在 Play 模式执行（EditMode 只校验并可编辑）。Whether execution requires Play mode.</summary>
        public bool PlayModeOnly { get; }

        /// <summary>时间轴 / 属性面板 / 节点库中针对 Play 模式节点的显著标记文案；可执行节点为 null。Marker text, or null.</summary>
        public string PlayModePreviewMarker => PlayModeOnly ? PlayModePreviewText : null;

        /// <summary>用于 tooltip 与搜索的类型全名。Full type name used by tooltips and search.</summary>
        public string TypeName => NodeType.FullName;

        private readonly string _searchText;

        internal ActNodeDescriptor(Type type, ActNodeAttribute metadata)
        {
            NodeType = type;
            Category = metadata.Category;
            DisplayName = metadata.DisplayName;
            Description = metadata.Description;
            Keywords = metadata.Keywords;
            PlayModeOnly = metadata.PlayModeOnly;
            _searchText = string.Join("\n", Category, DisplayName, Description, Keywords, type.FullName);
        }

        /// <summary>在显示名、分类、描述、关键词与类型全名中做不区分大小写的子串匹配。</summary>
        internal bool Matches(string query)
        {
            return string.IsNullOrEmpty(query) ||
                   _searchText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 为一次拖入/创建手势实例化节点，保留节点类型声明的字段默认值；实例尚未归属任何资产。
        /// Instantiates a fresh node with its declared defaults; it does not belong to an asset yet.
        /// </summary>
        public ActNode CreateNode()
        {
            return (ActNode)Activator.CreateInstance(NodeType);
        }
    }

    /// <summary>
    /// 节点目录：每次编辑器域加载后通过 <see cref="TypeCache.GetTypesDerivedFrom{T}"/> 扫描一次所有带
    /// <see cref="ActNodeAttribute"/> 的具体合法 <see cref="ActNode"/> 子类，生成按分类/显示名排序的描述符。
    /// 节点库、搜索与属性面板只读这个缓存，不逐帧反射扫描程序集；新增节点类并重新编译后自动出现。
    /// Editor-side node catalog built once per domain with TypeCache. Node library, search and inspector
    /// only consume this cache; new node types appear after recompilation without touching editor code.
    /// </summary>
    public static class ActNodeRegistry
    {
        private static readonly Dictionary<Type, ActNodeDescriptor> ByType =
            new Dictionary<Type, ActNodeDescriptor>();

        private static readonly ActNodeDescriptor[] Entries;

        /// <summary>全部已发现节点，按分类、显示名、类型全名稳定排序。All discovered nodes in stable order.</summary>
        public static IReadOnlyList<ActNodeDescriptor> All => Entries;

        /// <summary>去重并按序数排序的分类列表（不含「全部」）。Distinct, ordinal-sorted categories.</summary>
        public static IReadOnlyList<string> Categories { get; }

        static ActNodeRegistry()
        {
            // 节点必须是运行时可用类型；纯 Editor 程序集里的辅助类型不进入节点库。
            // 测试程序集（引用 nunit）用来证明扩展契约，允许其中的测试节点在编辑器中演示。
            var editorOnly = new HashSet<string>(
                CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                    .Where(assembly => (assembly.flags & AssemblyFlags.EditorAssembly) != 0)
                    .Select(assembly => assembly.name), StringComparer.Ordinal);

            var discovered = new List<ActNodeDescriptor>();
            foreach (var type in TypeCache.GetTypesDerivedFrom<ActNode>())
            {
                if (type == null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters ||
                    !type.IsSerializable || type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                var metadata = type.GetCustomAttribute<ActNodeAttribute>(false);
                if (metadata == null || string.IsNullOrWhiteSpace(metadata.Category) ||
                    string.IsNullOrWhiteSpace(metadata.DisplayName))
                {
                    continue;
                }

                var assemblyName = type.Assembly.GetName().Name;
                if (editorOnly.Contains(assemblyName) &&
                    !type.Assembly.GetReferencedAssemblies().Any(reference => reference.Name == "nunit.framework"))
                {
                    continue;
                }

                if (!ByType.ContainsKey(type))
                {
                    var descriptor = new ActNodeDescriptor(type, metadata);
                    ByType.Add(type, descriptor);
                    discovered.Add(descriptor);
                }
            }

            Entries = discovered
                .OrderBy(entry => entry.Category, StringComparer.Ordinal)
                .ThenBy(entry => entry.DisplayName, StringComparer.Ordinal)
                .ThenBy(entry => entry.TypeName, StringComparer.Ordinal)
                .ToArray();
            Categories = Array.AsReadOnly(Entries.Select(entry => entry.Category).Distinct().ToArray());
        }

        /// <summary>按类型查找描述符；未注册或为空时返回 null。Finds a descriptor by node type, or null.</summary>
        public static ActNodeDescriptor Find(Type type)
        {
            return type != null && ByType.TryGetValue(type, out var descriptor) ? descriptor : null;
        }

        /// <summary>按泛型类型查找描述符。Finds a descriptor for a node type.</summary>
        public static ActNodeDescriptor Find<T>() where T : ActNode
        {
            return Find(typeof(T));
        }

        /// <summary>
        /// 在节点库中实时过滤：分类为空/null 表示「全部」，与当前分类为 AND 关系；
        /// 文本忽略大小写并匹配显示名、分类、描述、关键词与类型全名。纯内存遍历缓存。
        /// Filters the cached entries. Empty category means all; text is case-insensitive and matches
        /// display name, category, description, keywords and full type name.
        /// </summary>
        public static IEnumerable<ActNodeDescriptor> Search(string category, string text)
        {
            var query = text == null ? string.Empty : text.Trim();
            for (var i = 0; i < Entries.Length; i++)
            {
                var entry = Entries[i];
                if ((string.IsNullOrEmpty(category) || string.Equals(entry.Category, category, StringComparison.Ordinal)) &&
                    entry.Matches(query))
                {
                    yield return entry;
                }
            }
        }

        /// <summary>
        /// 节点实例是否只能在 Play 模式执行；未注册类型/空引用按可执行处理。时间轴/面板绘制时用同一判定。
        /// Whether the node instance is Play-mode-only; unregistered or null nodes count as executable.
        /// </summary>
        public static bool IsPlayModeOnly(ActNode node)
        {
            var descriptor = node == null ? null : Find(node.GetType());
            return descriptor != null && descriptor.PlayModeOnly;
        }

        /// <summary>
        /// 节点实例在时间轴块 / 属性面板 / tooltip 上应显示的 Play 模式预览标记文案
        /// （<see cref="ActNodeDescriptor.PlayModePreviewText"/>，即「需 Play 模式预览」）；可执行节点返回 null。
        /// Play-mode marker text for a node instance, or null for nodes that execute in EditMode.
        /// </summary>
        public static string GetPlayModePreviewMarker(ActNode node)
        {
            var descriptor = node == null ? null : Find(node.GetType());
            return descriptor == null ? null : descriptor.PlayModePreviewMarker;
        }
    }
}
