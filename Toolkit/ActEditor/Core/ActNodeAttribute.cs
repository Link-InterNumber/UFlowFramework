using System;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 声明一个可在 Act 编辑器节点库中发现的节点类型。
    /// Marks a concrete <see cref="ActNode"/> subtype for discovery by the Act editor's node library.
    /// </summary>
    /// <remarks>
    /// 只有非抽象、非开放泛型、可序列化且具有公共无参构造函数的 <see cref="ActNode"/> 子类会进入节点库。
    /// 分类与显示名必须非空；描述与关键词可选，参与节点库搜索与提示。
    /// </remarks>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class ActNodeAttribute : Attribute
    {
        /// <summary>节点库分类页签名称；非空。Category tab name; must be non-empty.</summary>
        public string Category { get; }

        /// <summary>节点在节点库、时间轴与属性面板中的显示名；非空。Display name; must be non-empty.</summary>
        public string DisplayName { get; }

        /// <summary>可选的说明文字，参与节点库搜索并显示在提示中。Optional description used by search and tooltips.</summary>
        public string Description { get; set; }

        /// <summary>可选的关键词（空格或逗号分隔的短语均可），参与节点库搜索。Optional search keywords.</summary>
        public string Keywords { get; set; }

        /// <summary>
        /// 为 true 时节点只在 Play 模式执行；EditMode 下仍参与校验并可出现在节点库与属性面板中。
        /// When true the node executes only in Play mode; it is still validated and listed in the editor.
        /// </summary>
        public bool PlayModeOnly { get; set; }

        /// <summary>创建节点元数据；前后空白会被去除。Creates metadata; surrounding whitespace is trimmed.</summary>
        public ActNodeAttribute(string category, string displayName)
        {
            Category = category?.Trim();
            DisplayName = displayName?.Trim();
        }
    }
}
