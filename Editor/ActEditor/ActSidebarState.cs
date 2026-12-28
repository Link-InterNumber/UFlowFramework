using System;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 列表滚动位置的纯 C# 值（水平 X、垂直 Y），避免状态模型引用引擎或 UI 库的类型。
    /// 两个页签各存一份；零表示列表顶部。窗口接入层负责在真实滚动控件与它之间转换。
    /// Pure C# scroll offset (horizontal X, vertical Y) so the state model does not depend on
    /// engine or UI library types. Each tab owns one; zero means the top of the list.
    /// </summary>
    public readonly struct ActSidebarScrollOffset : IEquatable<ActSidebarScrollOffset>
    {
        /// <summary>零偏移（列表顶部）。Zero offset (top of the list).</summary>
        public static readonly ActSidebarScrollOffset Zero = new ActSidebarScrollOffset(0f, 0f);

        /// <summary>水平偏移。Horizontal offset.</summary>
        public float X { get; }

        /// <summary>垂直偏移。Vertical offset.</summary>
        public float Y { get; }

        /// <summary>创建滚动位置值。Creates a scroll offset value.</summary>
        public ActSidebarScrollOffset(float x, float y)
        {
            X = x;
            Y = y;
        }

        public bool Equals(ActSidebarScrollOffset other)
        {
            return X == other.X && Y == other.Y;
        }

        public override bool Equals(object obj)
        {
            return obj is ActSidebarScrollOffset other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                return (X.GetHashCode() * 397) ^ Y.GetHashCode();
            }
        }

        public static bool operator ==(ActSidebarScrollOffset left, ActSidebarScrollOffset right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(ActSidebarScrollOffset left, ActSidebarScrollOffset right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return "(" + X + ", " + Y + ")";
        }
    }

    /// <summary>
    /// 「ACT 文件」页签的窗口局部状态不可变快照：搜索词、根目录输入草稿与列表滚动位置。
    /// 只活在当前窗口实例里；关闭重开窗口或脚本域重载后由新窗口重新给出初始值，
    /// 不写入会话存储、编辑器偏好或设置资产。
    /// Immutable window-local state for the Act file tab. Never persisted.
    /// </summary>
    public sealed class ActFileTabState
    {
        /// <summary>当前搜索词；初始为空串。Current search text; initially empty.</summary>
        public string SearchText { get; }

        /// <summary>
        /// 根目录输入框尚未提交的草稿；初始为构造模型时传入的初始草稿（通常是当前有效扫描根目录）。
        /// Uncommitted draft of the root directory input; initially the value supplied to the model.
        /// </summary>
        public string RootDirectoryDraft { get; }

        /// <summary>文件列表滚动位置；初始为零。File list scroll offset; initially zero.</summary>
        public ActSidebarScrollOffset Scroll { get; }

        /// <summary>创建不可变快照；null 文本按空串处理。Creates an immutable snapshot; null text becomes empty.</summary>
        public ActFileTabState(string searchText, string rootDirectoryDraft, ActSidebarScrollOffset scroll)
        {
            SearchText = searchText ?? string.Empty;
            RootDirectoryDraft = rootDirectoryDraft ?? string.Empty;
            Scroll = scroll;
        }
    }

    /// <summary>
    /// 「节点库」页签的窗口局部状态不可变快照：搜索词、分类与列表滚动位置。
    /// 只活在当前窗口实例里，不写入会话存储、编辑器偏好或设置资产。
    /// Immutable window-local state for the node library tab. Never persisted.
    /// </summary>
    public sealed class ActNodeLibraryTabState
    {
        /// <summary>当前搜索词；初始为空串。Current search text; initially empty.</summary>
        public string SearchText { get; }

        /// <summary>当前分类；null 或空串表示「全部」，初始为 null。Current category; null or empty means all.</summary>
        public string Category { get; }

        /// <summary>节点列表滚动位置；初始为零。Node list scroll offset; initially zero.</summary>
        public ActSidebarScrollOffset Scroll { get; }

        /// <summary>当前是否处于「全部」分类。Whether the all-categories filter is active.</summary>
        public bool IsAllCategories => string.IsNullOrEmpty(Category);

        /// <summary>
        /// 创建不可变快照；null 文本按空串处理，null 或空分类规范化为 null（全部）。
        /// Creates an immutable snapshot; empty category is normalized to null (all).
        /// </summary>
        public ActNodeLibraryTabState(string searchText, string category, ActSidebarScrollOffset scroll)
        {
            SearchText = searchText ?? string.Empty;
            Category = string.IsNullOrEmpty(category) ? null : category;
            Scroll = scroll;
        }
    }

    /// <summary>
    /// 某一时刻整个左栏页签状态的不可变视图。窗口只读它来渲染页签显隐、选中态，
    /// 以及恢复两个页签的输入框与滚动位置；取出快照后再编辑或切换页签，不会改动这份快照。
    /// Immutable view of the whole left sidebar state at one moment.
    /// </summary>
    public sealed class ActSidebarSnapshot
    {
        /// <summary>当前活动页签。The active tab.</summary>
        public ActSidebarTab ActiveTab { get; }

        /// <summary>当前活动页签的固定文案。Fixed label of the active tab.</summary>
        public string ActiveTabLabel => ActSidebarTabs.GetLabel(ActiveTab);

        /// <summary>「ACT 文件」页签的窗口局部状态。Window-local state of the Act file tab.</summary>
        public ActFileTabState FileTab { get; }

        /// <summary>「节点库」页签的窗口局部状态。Window-local state of the node library tab.</summary>
        public ActNodeLibraryTabState NodeLibraryTab { get; }

        /// <summary>创建不可变快照。Creates an immutable snapshot.</summary>
        public ActSidebarSnapshot(ActSidebarTab activeTab, ActFileTabState fileTab, ActNodeLibraryTabState nodeLibraryTab)
        {
            ActiveTab = activeTab;
            FileTab = fileTab ?? throw new ArgumentNullException(nameof(fileTab));
            NodeLibraryTab = nodeLibraryTab ?? throw new ArgumentNullException(nameof(nodeLibraryTab));
        }

        /// <summary>指定页签当前是否可见（同一时刻只有一个页签可见）。Whether the given tab is visible.</summary>
        public bool IsVisible(ActSidebarTab tab)
        {
            return ActiveTab == tab;
        }
    }

    /// <summary>
    /// 一次活动页签选择请求的结果：是否真的发生切换、选择前后的页签，以及选择后的完整新状态。
    /// <see cref="Changed"/> 为 false 表示重复选择当前页签的幂等无操作结果。
    /// Result of a tab selection request: whether the active tab actually changed, the previous
    /// and new tab, and the immutable state after the request.
    /// </summary>
    public readonly struct ActSidebarTabChange
    {
        /// <summary>活动页签是否真的改变。Whether the active tab actually changed.</summary>
        public bool Changed { get; }

        /// <summary>选择前的活动页签。Active tab before the selection request.</summary>
        public ActSidebarTab PreviousTab { get; }

        /// <summary>选择后的活动页签。Active tab after the selection request.</summary>
        public ActSidebarTab ActiveTab { get; }

        /// <summary>选择后的完整状态快照；重复选择当前页签时与操作前一致。State snapshot after the request.</summary>
        public ActSidebarSnapshot Snapshot { get; }

        /// <summary>创建切换结果。Creates a tab selection result.</summary>
        public ActSidebarTabChange(bool changed, ActSidebarTab previousTab, ActSidebarTab activeTab, ActSidebarSnapshot snapshot)
        {
            Changed = changed;
            PreviousTab = previousTab;
            ActiveTab = activeTab;
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        }
    }
}
