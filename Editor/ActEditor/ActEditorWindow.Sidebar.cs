using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 左栏页签接线：顶部「ACT 文件」「节点库」两个原生 UI Toolkit 按钮、同一时刻只显示一个功能栏，
    /// 以及活动页签（本次编辑器会话，SessionState）与各页签搜索/分类/滚动（仅当前窗口实例内存）的状态边界。
    /// Left sidebar tab wiring: two native tab buttons, a single visible panel at a time, session-scoped
    /// active tab and window-local per-tab search/category/scroll state.
    /// </summary>
    public sealed partial class ActEditorWindow
    {
        private const string SidebarTabSessionKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const string SidebarTabSelectedClass = "act-sidebar-tab--selected";
        private const float SidebarTabHeight = 28f;

        private ActEditorSidebarModel _sidebarModel;
        private VisualElement _sidebarTabBar;
        private Button _actFilesTabButton;
        private Button _nodeLibraryTabButton;
        private VisualElement _sidebarContent;
        private ScrollView _sidebarScroll;
        private VisualElement _filePanel;
        private VisualElement _nodeLibraryPanel;
        private bool _hasPendingFileScrollRestore;
        private ActSidebarScrollOffset _pendingFileScrollRestore;
        private bool _hasPendingNodeScrollRestore;
        private ActSidebarScrollOffset _pendingNodeScrollRestore;
        private int _pendingFileScrollAttempts;
        private int _pendingNodeScrollAttempts;
        private const int MaxSidebarScrollRestoreAttempts = 10;

        /// <summary>节点库当前分类（来自窗口级模型；null 表示「全部」）。Current node category from the window-local model.</summary>
        private string NodeLibraryCategory => _sidebarModel == null ? null : _sidebarModel.NodeLibraryTab.Category;

        /// <summary>节点库当前搜索词（来自窗口级模型）。Current node search text from the window-local model.</summary>
        private string NodeLibrarySearchText => _sidebarModel == null ? string.Empty : _sidebarModel.NodeLibraryTab.SearchText;

        /// <summary>
        /// 把「活动页签」这一项会话值适配到 SessionState（与窗口现有 CurrentAssetPath / Selection 键相邻）。
        /// 该适配器只读写活动页签 token，不承载搜索词、分类、滚动位置或根目录草稿。
        /// Adapts only the active-tab token to SessionState; no window-local state touches this store.
        /// </summary>
        private sealed class EditorSidebarSessionStore : IActSidebarSessionStore
        {
            public string ReadActiveTabToken()
            {
                return SessionState.GetString(SidebarTabSessionKey, string.Empty);
            }

            public void WriteActiveTabToken(string token)
            {
                SessionState.SetString(SidebarTabSessionKey, token);
            }
        }

        /// <summary>为一个窗口实例建立左栏页签模型：活动页签从 SessionState 恢复，其余窗口局部状态取初值。</summary>
        private void EnsureSidebarModel()
        {
            if (_sidebarModel != null || _session == null)
            {
                return;
            }

            _sidebarModel = new ActEditorSidebarModel(new EditorSidebarSessionStore(), _session.RootDirectory);
        }

        /// <summary>窗口禁用/关闭时释放模型（只清内存引用；活动页签已由 SessionState 持久化）。</summary>
        private void ReleaseSidebarModel()
        {
            _sidebarModel = null;
            _hasPendingFileScrollRestore = false;
            _hasPendingNodeScrollRestore = false;
        }

        /// <summary>左栏顶部页签条：两个原生 Button，固定文案「ACT 文件」「节点库」。Two native tab buttons.</summary>
        private VisualElement BuildSidebarTabBar()
        {
            var bar = new VisualElement();
            bar.name = "ActSidebarTabs";
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Stretch;
            bar.style.flexShrink = 0f;
            bar.style.minHeight = SidebarTabHeight;
            bar.style.marginBottom = 6f;

            _actFilesTabButton = MakeSidebarTabButton(ActSidebarTab.ActFiles);
            _nodeLibraryTabButton = MakeSidebarTabButton(ActSidebarTab.NodeLibrary);
            bar.Add(_actFilesTabButton);
            bar.Add(_nodeLibraryTabButton);
            _sidebarTabBar = bar;
            return bar;
        }

        private Button MakeSidebarTabButton(ActSidebarTab tab)
        {
            var button = new Button(() => OnSidebarTabClicked(tab))
            {
                name = "ActSidebarTab_" + tab,
                text = ActSidebarTabs.GetLabel(tab),
                tooltip = tab == ActSidebarTab.ActFiles
                    ? "ACT 文件：搜索、扫描根目录与文件操作；本次编辑器会话记住上次页签"
                    : "节点库：分类、搜索与拖入时间轴；本次编辑器会话记住上次页签"
            };
            button.AddToClassList("act-sidebar-tab");
            button.style.flexGrow = 1f;
            button.style.flexBasis = 0f;
            button.style.height = SidebarTabHeight;
            button.style.marginLeft = 0f;
            button.style.marginRight = tab == ActSidebarTab.ActFiles ? 4f : 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 6f;
            button.style.paddingRight = 6f;
            button.style.paddingTop = 3f;
            button.style.paddingBottom = 3f;
            button.style.fontSize = 12f;
            button.style.borderTopLeftRadius = 4f;
            button.style.borderTopRightRadius = 4f;
            button.style.borderBottomLeftRadius = 4f;
            button.style.borderBottomRightRadius = 4f;
            button.style.borderLeftWidth = 1f;
            button.style.borderRightWidth = 1f;
            button.style.borderTopWidth = 1f;
            button.style.borderBottomWidth = 1f;
            return button;
        }

        /// <summary>
        /// 点击页签：只把活动页签写进会话并经模型切换显隐；不改当前 Act、选中、播放头、预览，也不触发文件/节点操作。
        /// Real pointer clicks reach here through the Button's Clickable manipulator.
        /// </summary>
        private void OnSidebarTabClicked(ActSidebarTab tab)
        {
            if (_sidebarModel == null)
            {
                return;
            }

            var previousTab = _sidebarModel.ActiveTab;
            ActSidebarTabChange change;
            try
            {
                change = _sidebarModel.SelectTab(tab);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActEditor] 页签切换失败：" + exception.Message);
                return;
            }

            if (!change.Changed)
            {
                // 重复点击当前页签是幂等无操作：不重建列表、不重置滚动、不写 SessionState。
                return;
            }

            // 在隐藏旧栏前从真实 ScrollView 读回滚动位置（隐藏后 UI Toolkit 可能把偏移钳为 0）。
            CaptureSidebarScroll(previousTab);
            ApplySidebarTab(_sidebarModel.Snapshot, true);
        }

        /// <summary>
        /// 把模型快照映射到真实控件：页签选中样式、两个功能栏的 display（同一时刻只显示一个），
        /// 并在切到某页签时按当前目录/注册表刷新该页签，再把模型保存的滚动位置回填到真实 ScrollView。
        /// </summary>
        private void ApplySidebarTab(ActSidebarSnapshot snapshot, bool reloadVisibleData)
        {
            if (snapshot == null || _actFilesTabButton == null || _nodeLibraryTabButton == null)
            {
                return;
            }

            var filesVisible = snapshot.IsVisible(ActSidebarTab.ActFiles);
            var nodesVisible = snapshot.IsVisible(ActSidebarTab.NodeLibrary);
            ApplySidebarTabStyle(_actFilesTabButton, filesVisible);
            ApplySidebarTabStyle(_nodeLibraryTabButton, nodesVisible);

            if (_filePanel != null)
            {
                _filePanel.style.display = filesVisible ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_nodeLibraryPanel != null)
            {
                _nodeLibraryPanel.style.display = nodesVisible ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (!reloadVisibleData)
            {
                return;
            }

            if (filesVisible)
            {
                RestoreFileTabControls(snapshot.FileTab);
                RefreshFileList();
                ScheduleFileScrollRestore(snapshot.FileTab.Scroll);
            }
            else if (nodesVisible)
            {
                RestoreNodeTabControls(snapshot.NodeLibraryTab);
                RefreshNodeLibrary();
                ScheduleNodeScrollRestore(snapshot.NodeLibraryTab.Scroll);
            }
        }

        private static void ApplySidebarTabStyle(Button button, bool selected)
        {
            if (button == null)
            {
                return;
            }

            button.EnableInClassList(SidebarTabSelectedClass, selected);
            button.style.backgroundColor = selected ? RowSelectedColor : RowColor;
            button.style.color = selected ? Color.white : MutedColor;
            button.style.unityFontStyleAndWeight = selected ? FontStyle.Bold : FontStyle.Normal;
            var border = selected ? AccentColor : SeparatorColor;
            button.style.borderLeftColor = border;
            button.style.borderRightColor = border;
            button.style.borderTopColor = border;
            button.style.borderBottomColor = border;
        }

        private void RestoreFileTabControls(ActFileTabState state)
        {
            if (state == null)
            {
                return;
            }

            if (_searchField != null && _searchField.value != state.SearchText)
            {
                _searchField.SetValueWithoutNotify(state.SearchText);
            }

            if (_rootField != null && _rootField.value != state.RootDirectoryDraft)
            {
                _rootField.SetValueWithoutNotify(state.RootDirectoryDraft);
            }

            if (_session != null)
            {
                // 文件的可见列表仍由既有 ActEditorSession 过滤；它只做窗口内存过滤，不写会话/偏好/设置。
                _session.SearchText = state.SearchText;
            }
        }

        private void RestoreNodeTabControls(ActNodeLibraryTabState state)
        {
            if (state == null || _nodeSearchField == null)
            {
                return;
            }

            if (_nodeSearchField.value != state.SearchText)
            {
                _nodeSearchField.SetValueWithoutNotify(state.SearchText);
            }
        }

        /// <summary>把当前可见列表的真实 scrollOffset 写回模型（只在切走前调用，隐藏时不会用 0 覆盖）。</summary>
        private void CaptureSidebarScroll(ActSidebarTab tab)
        {
            if (_sidebarModel == null)
            {
                return;
            }

            if (tab == ActSidebarTab.ActFiles && _listScroll != null)
            {
                var offset = _listScroll.scrollOffset;
                _sidebarModel.SetFileScroll(new ActSidebarScrollOffset(offset.x, offset.y));
            }
            else if (tab == ActSidebarTab.NodeLibrary && _nodeListScroll != null)
            {
                var offset = _nodeListScroll.scrollOffset;
                _sidebarModel.SetNodeLibraryScroll(new ActSidebarScrollOffset(offset.x, offset.y));
            }
        }

        private void ScheduleFileScrollRestore(ActSidebarScrollOffset offset)
        {
            _pendingFileScrollRestore = offset;
            _hasPendingFileScrollRestore = true;
            _pendingFileScrollAttempts = 0;
            TryApplyPendingFileScroll();
            if (_hasPendingFileScrollRestore && _listScroll != null)
            {
                // 布局通常在同一帧稍后的 GeometryChangedEvent 就绪；再挂一个下一帧的兜底尝试。
                _listScroll.schedule.Execute(TryApplyPendingFileScroll).ExecuteLater(0);
            }
        }

        private void ScheduleNodeScrollRestore(ActSidebarScrollOffset offset)
        {
            _pendingNodeScrollRestore = offset;
            _hasPendingNodeScrollRestore = true;
            _pendingNodeScrollAttempts = 0;
            TryApplyPendingNodeScroll();
            if (_hasPendingNodeScrollRestore && _nodeListScroll != null)
            {
                _nodeListScroll.schedule.Execute(TryApplyPendingNodeScroll).ExecuteLater(0);
            }
        }

        private void OnFileListGeometryChanged(GeometryChangedEvent evt)
        {
            TryApplyPendingFileScroll();
        }

        private void OnNodeListGeometryChanged(GeometryChangedEvent evt)
        {
            TryApplyPendingNodeScroll();
        }

        private void TryApplyPendingFileScroll()
        {
            if (!_hasPendingFileScrollRestore || _listScroll == null || _sidebarModel == null ||
                _sidebarModel.ActiveTab != ActSidebarTab.ActFiles)
            {
                return;
            }

            var content = _listScroll.contentContainer;
            if (content == null || content.layout.height <= 0f || _listScroll.layout.height <= 0f)
            {
                return;
            }

            if (ApplyPendingSidebarScroll(_listScroll, _pendingFileScrollRestore, ref _pendingFileScrollAttempts))
            {
                _hasPendingFileScrollRestore = false;
            }
        }

        private void TryApplyPendingNodeScroll()
        {
            if (!_hasPendingNodeScrollRestore || _nodeListScroll == null || _sidebarModel == null ||
                _sidebarModel.ActiveTab != ActSidebarTab.NodeLibrary)
            {
                return;
            }

            var content = _nodeListScroll.contentContainer;
            if (content == null || content.layout.height <= 0f || _nodeListScroll.layout.height <= 0f)
            {
                return;
            }

            if (ApplyPendingSidebarScroll(_nodeListScroll, _pendingNodeScrollRestore, ref _pendingNodeScrollAttempts))
            {
                _hasPendingNodeScrollRestore = false;
            }
        }

        /// <summary>
        /// 把模型保存的滚动位置写回真实 ScrollView。隐藏再显示后布局与滚动条可见性会分几帧才稳定
        /// （先按无滚动条布局钳制、滚动条出现后可用范围才变大），所以写回后若实际值仍与目标不同就按帧重试；
        /// 到达目标、达到最大尝试次数或被新滚动范围钳制到底后结束。
        /// Returns true when the pending restore has settled.
        /// </summary>
        private bool ApplyPendingSidebarScroll(ScrollView scrollView,
            ActSidebarScrollOffset offset, ref int attempts)
        {
            var target = new Vector2(Mathf.Max(0f, offset.X), Mathf.Max(0f, offset.Y));
            if ((scrollView.scrollOffset - target).sqrMagnitude > 0.01f)
            {
                scrollView.scrollOffset = target;
            }

            var settled = (scrollView.scrollOffset - target).sqrMagnitude <= 4f;
            if (settled || attempts >= MaxSidebarScrollRestoreAttempts)
            {
                return true;
            }

            attempts++;
            scrollView.schedule.Execute(() => TryApplyScheduledScroll(scrollView)).ExecuteLater(0);
            return false;
        }

        private void TryApplyScheduledScroll(ScrollView scrollView)
        {
            if (ReferenceEquals(scrollView, _listScroll))
            {
                TryApplyPendingFileScroll();
            }
            else if (ReferenceEquals(scrollView, _nodeListScroll))
            {
                TryApplyPendingNodeScroll();
            }
        }
    }
}
