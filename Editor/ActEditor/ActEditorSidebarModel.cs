using System;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 左栏页签的状态模型，严格分离两份生命周期：
    /// 1) 活动页签是本次编辑器会话的持久选择，只通过创建时注入的 <see cref="IActSidebarSessionStore"/> 读写；
    /// 2) 两个页签各自的搜索词、节点库分类、列表滚动位置以及文件根目录输入草稿只属于当前窗口实例，
    ///    仅保存在本对象字段里；切换页签原样保留，新建窗口实例时回到初始值。
    /// 模型不访问磁盘、不注册事件、不操作控件，也不持有当前 Act、时间轴选择或预览状态；
    /// 因此切换页签不会触碰这些外部状态，唯一的持久化副作用是向注入的会话存储写活动页签 token。
    /// State model for the left sidebar tabs. The active tab is session-persisted through an
    /// injected store; per-tab search/category/scroll/root-draft state is window-local only.
    /// </summary>
    public sealed class ActEditorSidebarModel
    {
        private readonly IActSidebarSessionStore _sessionStore;
        private ActSidebarTab _activeTab;
        private string _fileSearchText = string.Empty;
        private string _rootDirectoryDraft;
        private ActSidebarScrollOffset _fileScroll = ActSidebarScrollOffset.Zero;
        private string _nodeSearchText = string.Empty;
        private string _nodeCategory;
        private ActSidebarScrollOffset _nodeScroll = ActSidebarScrollOffset.Zero;

        /// <summary>
        /// 为一个新的窗口实例创建模型。构造时只读取一次会话存储里的活动页签 token：
        /// 合法 token 恢复对应页签，缺失或非法回退到「ACT 文件」；构造本身不回写会话存储。
        /// 其余窗口局部状态一律取初始值，不继承同会话中其它窗口或上一次窗口实例的状态。
        /// Creates a model for a new window instance. Reads the persisted active tab once and never
        /// writes during construction; all local state starts at its initial value.
        /// </summary>
        /// <param name="sessionStore">调用方提供的会话级活动页签读写接口，不能为 null。</param>
        /// <param name="initialRootDirectoryDraft">
        /// 文件页签根目录输入框的初始草稿，通常是当前有效的扫描根目录；null 按空串处理。
        /// Initial draft of the root directory input; null becomes an empty string.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="sessionStore"/> 为 null。</exception>
        public ActEditorSidebarModel(IActSidebarSessionStore sessionStore, string initialRootDirectoryDraft = "")
        {
            _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
            _rootDirectoryDraft = initialRootDirectoryDraft ?? string.Empty;
            _activeTab = ActSidebarTabs.ParseTokenOrDefault(_sessionStore.ReadActiveTabToken());
        }

        /// <summary>当前活动页签。The currently active tab.</summary>
        public ActSidebarTab ActiveTab => _activeTab;

        /// <summary>当前「ACT 文件」页签的窗口局部状态快照。Current window-local state of the Act file tab.</summary>
        public ActFileTabState FileTab => new ActFileTabState(_fileSearchText, _rootDirectoryDraft, _fileScroll);

        /// <summary>当前「节点库」页签的窗口局部状态快照。Current window-local state of the node library tab.</summary>
        public ActNodeLibraryTabState NodeLibraryTab => new ActNodeLibraryTabState(_nodeSearchText, _nodeCategory, _nodeScroll);

        /// <summary>当前完整状态的不可变快照。Immutable snapshot of the current state.</summary>
        public ActSidebarSnapshot Snapshot => new ActSidebarSnapshot(_activeTab, FileTab, NodeLibraryTab);

        /// <summary>
        /// 选择活动页签。仅当目标页签不同于当前页签时：先通过注入的会话存储写入新页签 token，
        /// 写入成功后才更新本模型的活动页签，并返回包含完整新快照的切换结果；
        /// 两个页签的窗口局部状态原样保留，不会因切换或重复选择而重置。
        /// 重复选择当前页签是幂等的：不写会话存储，返回 <see cref="ActSidebarTabChange.Changed"/> 为 false 的新快照。
        /// 除向注入的会话存储写活动页签外，不修改任何外部状态（当前 Act、时间轴选择、预览状态均不在本模型内）。
        /// Selects a tab. Writes only the active-tab token to the injected session store, and only when
        /// the tab actually changes; local state is never reset by a selection.
        /// </summary>
        /// <returns>切换结果与切换后的完整状态快照。The selection result and new state snapshot.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="tab"/> 不是已定义页签；不会写入会话存储。</exception>
        public ActSidebarTabChange SelectTab(ActSidebarTab tab)
        {
            ActSidebarTabs.Validate(tab);
            var previousTab = _activeTab;
            if (previousTab == tab)
            {
                return new ActSidebarTabChange(false, previousTab, tab, Snapshot);
            }

            // 先持久化再提交内存态：会话写入抛出异常时保留旧页签与全部局部状态，避免界面与会话不一致。
            _sessionStore.WriteActiveTabToken(ActSidebarTabs.ToToken(tab));
            _activeTab = tab;
            return new ActSidebarTabChange(true, previousTab, tab, Snapshot);
        }

        /// <summary>
        /// 更新「ACT 文件」页签搜索词（仅当前窗口，不写会话存储）；null 按空串处理。
        /// Updates the Act file search text (window-local only); returns the new snapshot.
        /// </summary>
        public ActSidebarSnapshot SetFileSearch(string searchText)
        {
            _fileSearchText = searchText ?? string.Empty;
            return Snapshot;
        }

        /// <summary>
        /// 更新「ACT 文件」页签根目录输入框的未提交草稿（仅当前窗口，不写会话存储、不提交设置）；
        /// null 按空串处理。Updates the uncommitted root directory draft (window-local only).
        /// </summary>
        public ActSidebarSnapshot SetFileRootDirectoryDraft(string draft)
        {
            _rootDirectoryDraft = draft ?? string.Empty;
            return Snapshot;
        }

        /// <summary>更新「ACT 文件」页签列表滚动位置（仅当前窗口）。Updates the Act file scroll offset (window-local only).</summary>
        public ActSidebarSnapshot SetFileScroll(ActSidebarScrollOffset scroll)
        {
            _fileScroll = scroll;
            return Snapshot;
        }

        /// <summary>
        /// 更新「节点库」页签搜索词（仅当前窗口，不写会话存储）；null 按空串处理。
        /// Updates the node library search text (window-local only); returns the new snapshot.
        /// </summary>
        public ActSidebarSnapshot SetNodeLibrarySearch(string searchText)
        {
            _nodeSearchText = searchText ?? string.Empty;
            return Snapshot;
        }

        /// <summary>
        /// 更新「节点库」页签当前分类（仅当前窗口，不写会话存储）；null 或空串表示「全部」。
        /// 分类是否仍存在于节点注册表，由接入层在显示时按当前注册表数据校正，本模型不扫描注册表。
        /// Updates the node library category (window-local only); null or empty means all.
        /// </summary>
        public ActSidebarSnapshot SetNodeLibraryCategory(string category)
        {
            _nodeCategory = string.IsNullOrEmpty(category) ? null : category;
            return Snapshot;
        }

        /// <summary>更新「节点库」页签列表滚动位置（仅当前窗口）。Updates the node library scroll offset (window-local only).</summary>
        public ActSidebarSnapshot SetNodeLibraryScroll(ActSidebarScrollOffset scroll)
        {
            _nodeScroll = scroll;
            return Snapshot;
        }
    }
}
