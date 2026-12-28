using System;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 左栏页签的身份。只有“活动页签”这一项属于本次编辑器会话；各页签的搜索词、
    /// 分类和滚动位置不属于页签身份，也不随它持久化。
    /// Identity of a left sidebar tab. Only the active tab choice is session-persisted;
    /// per-tab search, category and scroll state stay window-local.
    /// </summary>
    public enum ActSidebarTab
    {
        /// <summary>「ACT 文件」页签。The Act file tab.</summary>
        ActFiles = 0,

        /// <summary>「节点库」页签。The node library tab.</summary>
        NodeLibrary = 1
    }

    /// <summary>
    /// 页签的固定文案、会话持久化编码与参数校验。
    /// 会话里只写稳定的英文 token，不写展示文案，避免以后改文案时读不回旧记录；
    /// 解析是严格区分大小写的，缺失或任何非规范值都由调用方回退到「ACT 文件」。
    /// Fixed labels, persisted tokens and argument validation for sidebar tabs.
    /// Persisted values are stable tokens rather than display labels.
    /// </summary>
    public static class ActSidebarTabs
    {
        /// <summary>「ACT 文件」页签的固定文案。Fixed label of the Act file tab.</summary>
        public const string ActFilesLabel = "ACT 文件";

        /// <summary>「节点库」页签的固定文案。Fixed label of the node library tab.</summary>
        public const string NodeLibraryLabel = "节点库";

        /// <summary>「ACT 文件」页签写入会话存储的 token。Persisted token for the Act file tab.</summary>
        public const string ActFilesToken = "ActFiles";

        /// <summary>「节点库」页签写入会话存储的 token。Persisted token for the node library tab.</summary>
        public const string NodeLibraryToken = "NodeLibrary";

        /// <summary>取得页签的固定展示文案。Gets the fixed display label for a tab.</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="tab"/> 不是已定义的页签。</exception>
        public static string GetLabel(ActSidebarTab tab)
        {
            switch (tab)
            {
                case ActSidebarTab.ActFiles:
                    return ActFilesLabel;
                case ActSidebarTab.NodeLibrary:
                    return NodeLibraryLabel;
                default:
                    throw new ArgumentOutOfRangeException(nameof(tab), tab, "Unknown sidebar tab.");
            }
        }

        /// <summary>取得页签写入会话存储的 token。Gets the persisted token for a tab.</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="tab"/> 不是已定义的页签。</exception>
        public static string ToToken(ActSidebarTab tab)
        {
            switch (tab)
            {
                case ActSidebarTab.ActFiles:
                    return ActFilesToken;
                case ActSidebarTab.NodeLibrary:
                    return NodeLibraryToken;
                default:
                    throw new ArgumentOutOfRangeException(nameof(tab), tab, "Unknown sidebar tab.");
            }
        }

        /// <summary>
        /// 严格解析会话存储里的 token（区分大小写，不裁剪空白）。缺失或任何非规范值都返回 false，
        /// 并把 <paramref name="tab"/> 置为默认的「ACT 文件」，便于调用方直接回退。
        /// Strictly parses a persisted token. Missing or non-canonical values return false and
        /// fall back to the Act files tab.
        /// </summary>
        public static bool TryParseToken(string token, out ActSidebarTab tab)
        {
            if (string.Equals(token, ActFilesToken, StringComparison.Ordinal))
            {
                tab = ActSidebarTab.ActFiles;
                return true;
            }

            if (string.Equals(token, NodeLibraryToken, StringComparison.Ordinal))
            {
                tab = ActSidebarTab.NodeLibrary;
                return true;
            }

            tab = ActSidebarTab.ActFiles;
            return false;
        }

        /// <summary>解析持久化 token；缺失或非法时回退到「ACT 文件」。Parses a token, defaulting to the Act files tab.</summary>
        public static ActSidebarTab ParseTokenOrDefault(string token)
        {
            return TryParseToken(token, out var tab) ? tab : ActSidebarTab.ActFiles;
        }

        /// <summary>拒绝未定义的枚举值，避免把非法页签写进会话存储。Rejects undefined enum values.</summary>
        internal static void Validate(ActSidebarTab tab)
        {
            switch (tab)
            {
                case ActSidebarTab.ActFiles:
                case ActSidebarTab.NodeLibrary:
                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(tab), tab, "Unknown sidebar tab.");
            }
        }
    }

    /// <summary>
    /// 调用方注入的会话级读写接口，只承载「活动页签」这一项持久值。
    /// 编辑器窗口用现有的会话键值存储适配它；状态模型自身不接触任何引擎或编辑器 API，
    /// 也不读写任何窗口局部状态。
    /// Caller-supplied session store for the active tab token only. The editor window adapts it
    /// to its existing session key/value storage; the state model touches no engine API.
    /// </summary>
    public interface IActSidebarSessionStore
    {
        /// <summary>读取活动页签 token；本次会话没有记录时返回 null 或空串。Reads the persisted token.</summary>
        string ReadActiveTabToken();

        /// <summary>写入活动页签 token；值始终是 <see cref="ActSidebarTabs"/> 的常量之一。Writes the persisted token.</summary>
        void WriteActiveTabToken(string token);
    }
}
