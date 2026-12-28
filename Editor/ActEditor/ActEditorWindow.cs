using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// Act 编辑器新窗口（UI Toolkit）。四区布局：左侧「ACT 文件」「节点库」两个页签（同一时刻只显示一个功能栏），
    /// 中间列为时间轴 + 底部默认折叠的预览事件日志，右栏只留节点属性面板；顶部工具条显示当前 Act、脏标记/保存与校验摘要。
    /// New UI Toolkit Act editor window: tabbed Act file library / node library on the left, timeline in
    /// the center with a collapsible event log below it, node inspector on the right, and a toolbar with dirty/save/validation summary.
    /// </summary>
    public sealed partial class ActEditorWindow : EditorWindow
    {
        private const float SidebarWidth = 320f;
        private const float InspectorWidth = 320f;
        // 可见功能栏的最小可用内容高度：低于该高度时左栏内容区内部纵向滚动，而不是 flex 压扁标题/输入框/按钮。
        // 内容高度取“视口高度 vs 该最小值”的较大者（见 FitSidebarContentToViewport）。
        private const float SidebarMinimumContentHeight = 480f;
        private const string SessionAssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SessionSelectionKey = "UFlow.ActEditor.Selection";
        // session state keys let reopened/reloaded windows continue from the same Act and node.

        private static readonly Color TitleColor = new Color(0.9f, 0.93f, 0.98f, 1f);
        private static readonly Color MutedColor = new Color(0.62f, 0.67f, 0.74f, 1f);
        private static readonly Color AccentColor = new Color(0.36f, 0.68f, 1f, 1f);
        private static readonly Color DangerColor = new Color(1f, 0.46f, 0.42f, 1f);
        private static readonly Color WarningColor = new Color(1f, 0.76f, 0.36f, 1f);
        private static readonly Color SuccessColor = new Color(0.55f, 0.85f, 0.62f, 1f);
        private static readonly Color PanelColor = new Color(0.16f, 0.17f, 0.2f, 0.96f);
        private static readonly Color ListColor = new Color(0.11f, 0.12f, 0.145f, 1f);
        private static readonly Color RowColor = new Color(0.18f, 0.2f, 0.24f, 1f);
        private static readonly Color RowHoverColor = new Color(0.23f, 0.27f, 0.33f, 1f);
        private static readonly Color RowSelectedColor = new Color(0.16f, 0.33f, 0.52f, 1f);
        private static readonly Color SeparatorColor = new Color(0.3f, 0.33f, 0.38f, 0.8f);

        private ActEditorSession _session;
        private ActAsset _boundAsset;
        private ToolbarSearchField _searchField;
        private TextField _rootField;
        private Label _rootError;
        private Label _countLabel;
        private ScrollView _listScroll;
        private Button _duplicateButton;
        private Button _renameButton;
        private Button _deleteButton;
        private Button _pingButton;
        private VisualElement _renameRow;
        private TextField _renameField;
        private Label _feedbackLabel;

        private Label _toolbarActName;
        private Label _toolbarDirtyLabel;
        private Button _saveButton;
        private Button _undoButton;
        private Button _redoButton;
        private Button _validationButton;
        private ScrollView _validationDetails;
        private bool _validationDetailsOpen = true;
        private List<ActProblem> _problems = new List<ActProblem>();

        // 选择模型：_selection 保存全部选中节点；_selectedTrack/_selectedNode 始终指向主选节点（最后点击/属性面板对象）。
        private readonly List<ActNodeRef> _selection = new List<ActNodeRef>();
        // 与 _selection 并行的节点 id 快照：撤销/重做导致下标指向别的节点时据此清理失效选择。
        private readonly List<string> _selectedIds = new List<string>();
        private ActNodeRef _selectionAnchor = ActNodeRef.None;
        private int _selectedTrack = -1;
        private int _selectedNode = -1;
        private float _playheadTime;
        private VisualElement _overlay;
        private VisualElement _keyTarget;

        /// <summary>打开 Act 编辑器窗口（Tools/UFlow/Act/Act Editor）。</summary>
        public static void Open()
        {
            var window = GetWindow<ActEditorWindow>("Act Editor");
            window.minSize = new Vector2(1080f, 620f);
            window.Show();
            window.Focus();
        }

        private void OnEnable()
        {
            EnsureSession();
            RestoreTimelineViewState();
            RestoreWindowState();
            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            RegisterDedicatedSceneEvents();
            // 只使用直接预览控制器（EditMode/Play 域同一套轮次模型）；不建临时预览场景，也不启动临时 Play 宿主。
            EnsurePreviewController();
            AttachPreviewClock();
            // Play 域重载后的新窗口按 Play 域接管（GID 解析保留同一目标，不自动播放）；回到 EditMode 的新窗口按 return handoff 恢复。
            InitializePreviewAfterEnable();

            // 同一窗口实例被禁用再启用时 UI 仍存在：按新模型（会话恢复活动页签、局部状态初值）重新对齐页签。
            if (_sidebarModel != null && _sidebarTabBar != null && _sidebarTabBar.panel != null)
            {
                ApplySidebarTab(_sidebarModel.Snapshot, true);
            }
        }

        private void OnDisable()
        {
            UnregisterDedicatedSceneEvents();
            CleanupPreviewOnDisable();
            EditorApplication.projectChanged -= OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            SaveTimelineViewState();
            CancelTimelineGesture();
            UnregisterTimelineCallbacks();
            CancelDrag();
            DisposeInspectorSerializedObject();
            ReleaseSession();
        }

        private void OnDestroy()
        {
            OnPreviewDestroy();
            ReleaseSidebarModel();
        }

        private void EnsureSession()
        {
            if (_session != null)
            {
                return;
            }

            _session = new ActEditorSession(ActEditorSettings.Load());
            _session.CurrentAssetChanged += OnCurrentAssetChanged;
            _session.CatalogChanged += OnCatalogChanged;
            EnsureSidebarModel();
        }

        private void ReleaseSession()
        {
            if (_session == null)
            {
                return;
            }

            _session.CurrentAssetChanged -= OnCurrentAssetChanged;
            _session.CatalogChanged -= OnCatalogChanged;
            _session.Dispose();
            _session = null;
            ReleaseSidebarModel();
        }

        private void CreateGUI()
        {
            EnsureSession();
            RestoreWindowState();
            BuildUi();
            RefreshAll();
            if (_sidebarModel != null)
            {
                ApplySidebarTab(_sidebarModel.Snapshot, true);
            }

            _preview?.SyncDedicatedSceneState();
            RefreshPreviewControls();
            RefreshPreviewLog();
            RefreshDedicatedSceneBar();
            InitializePreviewAfterEnable();
        }

        /// <summary>
        /// 域重载或关闭重开后，从 SessionState 恢复当前 Act 与选中节点，让编辑器可继续工作。
        /// SessionState 只在本次编辑器会话内有效；资产已不存在时静默丢弃。
        /// </summary>
        private void RestoreWindowState()
        {
            if (_session == null)
            {
                return;
            }

            // Read the persisted selection before opening the Act: opening raises
            // CurrentAssetChanged, which intentionally clears the saved selection for a new Act.
            var selection = SessionState.GetString(SessionSelectionKey, string.Empty);
            if (_session.CurrentAsset == null)
            {
                var assetPath = SessionState.GetString(SessionAssetKey, string.Empty);
                if (!string.IsNullOrEmpty(assetPath) && _session.Open(assetPath))
                {
                    _boundAsset = _session.CurrentAsset;
                }
                else if (!string.IsNullOrEmpty(assetPath))
                {
                    SessionState.SetString(SessionAssetKey, string.Empty);
                }
            }

            if (_session.CurrentAsset == null)
            {
                return;
            }

            RestoreSelectionFromSession(selection);
        }

        private void RestoreSelectionFromSession(string raw)
        {
            ResetSelectionState();
            if (_session == null || _session.CurrentAsset == null || string.IsNullOrEmpty(raw))
            {
                return;
            }

            var parts = raw.Split(',');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], out var trackIndex) &&
                int.TryParse(parts[1], out var nodeIndex))
            {
                var single = new ActNodeRef(trackIndex, nodeIndex);
                if (ActSelectionEdits.IsValid(_session.CurrentAsset, single))
                {
                    _selection.Add(single);
                    _selectionAnchor = single;
                }
            }
            else if (raw.StartsWith("multi:", StringComparison.Ordinal))
            {
                // multi:t:n;t:n|primary|anchor
                var body = raw.Substring("multi:".Length);
                var sections = body.Split('|');
                var refs = sections[0].Split(';');
                for (var i = 0; i < refs.Length; i++)
                {
                    var pair = refs[i].Split(':');
                    if (pair.Length != 2 || !int.TryParse(pair[0], out var t) || !int.TryParse(pair[1], out var n))
                    {
                        continue;
                    }

                    var reference = new ActNodeRef(t, n);
                    if (ActSelectionEdits.IsValid(_session.CurrentAsset, reference) && !ActSelectionEdits.Contains(_selection, reference))
                    {
                        _selection.Add(reference);
                    }
                }

                if (_selection.Count > 0)
                {
                    _selectionAnchor = ParseRefPair(sections.Length > 2 ? sections[2] : null);
                    if (!ActSelectionEdits.Contains(_selection, _selectionAnchor))
                    {
                        _selectionAnchor = _selection[0];
                    }

                    var primary = ParseRefPair(sections.Length > 1 ? sections[1] : null);
                    if (ActSelectionEdits.Contains(_selection, primary))
                    {
                        _selectedTrack = primary.TrackIndex;
                        _selectedNode = primary.NodeIndex;
                    }
                }
            }

            if (_selection.Count > 0 && _selectedTrack < 0)
            {
                _selectedTrack = _selection[0].TrackIndex;
                _selectedNode = _selection[0].NodeIndex;
            }

            EnsureSelectionValid();
            CaptureSelectedIds();
        }

        private static ActNodeRef ParseRefPair(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return ActNodeRef.None;
            }

            var pair = text.Split(':');
            if (pair.Length == 2 && int.TryParse(pair[0], out var t) && int.TryParse(pair[1], out var n))
            {
                return new ActNodeRef(t, n);
            }

            return ActNodeRef.None;
        }

        private void OnCurrentAssetChanged()
        {
            SessionState.SetString(SessionAssetKey, _session == null ? string.Empty : _session.CurrentAssetPath ?? string.Empty);
            SessionState.SetString(SessionSelectionKey, string.Empty);
            SyncPreviewAsset();
            if (_session == null || _overlay == null)
            {
                return;
            }

            CancelTimelineGesture();
            ResetSelectionState();
            _playheadTime = 0f;
            CancelDrag();
            HideTrackDeletePrompt();
            ResetTimelineScroll();
            RefreshAll();
        }

        private void OnCatalogChanged()
        {
            if (_session == null || _overlay == null)
            {
                return;
            }

            RefreshAll();
        }

        private void OnProjectChanged()
        {
            // Fallback path: also covers changes observed by the Project window without a direct import callback.
            ActCatalog.NotifyAssetDatabaseChanged();
            if (_previewSceneStateLabel != null)
            {
                RefreshDedicatedSceneBar();
            }
        }

        private void OnRootKeyDown(KeyDownEvent evt)
        {
            if (_session == null)
            {
                return;
            }

            var ctrl = evt.ctrlKey || evt.commandKey;
            var shift = evt.shiftKey;
            var alt = evt.altKey;
            var textInput = IsTextInputTarget(evt);

            if (evt.keyCode == KeyCode.Escape)
            {
                if (CancelTimelineGesture())
                {
                    ShowTimelineFeedback("已取消当前拖动（Esc），未修改资产、未登记撤销。", false);
                    evt.StopPropagation();
                    return;
                }

                if (_dragCandidate || _dragActive)
                {
                    CancelDrag();
                    ShowLibraryFeedback("已取消拖动（Esc），未修改资产。", false);
                    evt.StopPropagation();
                    return;
                }

                if (_pendingDeleteTrack >= 0)
                {
                    HideTrackDeletePrompt();
                    evt.StopPropagation();
                    return;
                }

                if (!textInput && _selection.Count > 0)
                {
                    ClearSelection();
                    ShowTimelineFeedback("已清空选择（Esc）。", false);
                    evt.StopPropagation();
                }

                return;
            }

            // Ctrl/Cmd+S 在文本输入控件内也生效（不与该控件的编辑快捷键冲突），保证随时可保存当前 Act。
            if (evt.keyCode == KeyCode.S && ctrl && !alt)
            {
                SaveCurrentAsset();
                evt.StopPropagation();
                return;
            }

            if (textInput)
            {
                // 文本输入控件内保留其自身的 Ctrl+C/V/A/Z 与方向键/Delete 编辑行为。
                return;
            }

            if (ctrl && !alt)
            {
                switch (evt.keyCode)
                {
                    case KeyCode.Z when shift:
                        PerformRedo();
                        evt.StopPropagation();
                        return;
                    case KeyCode.Z:
                        PerformUndo();
                        evt.StopPropagation();
                        return;
                    case KeyCode.Y:
                        PerformRedo();
                        evt.StopPropagation();
                        return;
                    case KeyCode.C:
                        CopySelectedNodes();
                        evt.StopPropagation();
                        return;
                    case KeyCode.V:
                        PasteClipboardAtPlayhead();
                        evt.StopPropagation();
                        return;
                    case KeyCode.D:
                        DuplicateSelectedNodes();
                        evt.StopPropagation();
                        return;
                    case KeyCode.A:
                        SelectAllNodes();
                        evt.StopPropagation();
                        return;
                }
            }

            if (evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace)
            {
                if (_selection.Count > 0)
                {
                    DeleteSelectedNodes();
                    evt.StopPropagation();
                }

                return;
            }

            if (evt.keyCode == KeyCode.LeftArrow || evt.keyCode == KeyCode.RightArrow)
            {
                if (_selection.Count > 0)
                {
                    var direction = evt.keyCode == KeyCode.RightArrow ? 1 : -1;
                    NudgeSelectedNodes(direction, shift);
                    evt.StopPropagation();
                }
            }
        }

        private void PerformUndo()
        {
            if (_session == null || _session.CurrentAsset == null)
            {
                return;
            }

            Undo.PerformUndo();
            RefreshToolbar();
        }

        private void PerformRedo()
        {
            if (_session == null || _session.CurrentAsset == null)
            {
                return;
            }

            Undo.PerformRedo();
            RefreshToolbar();
        }

        private ActAsset CurrentAsset => _session == null ? null : _session.CurrentAsset;

        private void CopySelectedNodes()
        {
            var asset = CurrentAsset;
            if (asset == null || _selection.Count == 0)
            {
                ShowTimelineFeedback("没有选中的节点可复制（先单击或框选节点）。", true);
                return;
            }

            if (ActNodeClipboard.TryCopyToClipboard(asset, _selection, out var error))
            {
                ShowTimelineFeedback("已复制 " + _selection.Count + " 个节点到 Act 剪贴板（Ctrl+V 粘贴，跨 Act 可用；新 id）。", false);
            }
            else
            {
                ShowTimelineFeedback("复制失败：" + error, true);
            }
        }

        /// <summary>
        /// 粘贴落点：主选节点所在轨道（无选择时轨道 0）与播放头时间；与现有节点重叠时由粘贴逻辑整组后移，
        /// 轨道越界钳制到最后一条轨道，保证落点合法。粘贴后选中新节点。
        /// </summary>
        private void PasteClipboardAtPlayhead()
        {
            var asset = CurrentAsset;
            if (asset == null)
            {
                return;
            }

            if (!ActNodeClipboard.TryLoad(out var payload))
            {
                ShowTimelineFeedback("剪贴板为空：先用 Ctrl+C 复制选中的节点。", true);
                return;
            }

            var focusTrack = _selection.Count > 0 ? _selectedTrack : 0;
            if (focusTrack < 0)
            {
                focusTrack = 0;
            }

            if (!ActNodeClipboard.TryPaste(asset, payload, focusTrack, _playheadTime, out var created, out var error))
            {
                ShowTimelineFeedback("粘贴失败：" + error, true);
                return;
            }

            SelectCreatedNodes(created);
            _inspectorTimeErrorText = null;
            RefreshEditor(false, true);
            var primary = created.Count > 0 ? created[0] : ActNodeRef.None;
            ShowTimelineFeedback("已粘贴 " + created.Count + " 个节点（新 id）到轨道 " + (primary.TrackIndex + 1) + " · " +
                                 (primary.TrackIndex >= 0 && primary.TrackIndex < asset.tracks.Count && primary.NodeIndex >= 0 &&
                                  primary.NodeIndex < asset.tracks[primary.TrackIndex].nodes.Count
                                     ? asset.tracks[primary.TrackIndex].nodes[primary.NodeIndex].start.ToString("0.00", CultureInfo.InvariantCulture) + " s"
                                     : "合法位置") + "；重叠已自动后移，可 Ctrl+Z 撤销。", false);
        }

        private void DuplicateSelectedNodes()
        {
            var asset = CurrentAsset;
            if (asset == null || _selection.Count == 0)
            {
                ShowTimelineFeedback("没有选中的节点可创建副本。", true);
                return;
            }

            if (!ActNodeClipboard.TryDuplicate(asset, _selection, out var created, out var error))
            {
                ShowTimelineFeedback("创建副本失败：" + error, true);
                return;
            }

            SelectCreatedNodes(created);
            _inspectorTimeErrorText = null;
            RefreshEditor(false, true);
            ShowTimelineFeedback("已创建 " + created.Count + " 个副本（新 id，排在原选区之后；重叠已自动后移），可 Ctrl+Z 撤销。", false);
        }

        private void DeleteSelectedNodes()
        {
            var asset = CurrentAsset;
            if (asset == null || _selection.Count == 0)
            {
                return;
            }

            var count = _selection.Count;
            var removed = ActNodeClipboard.DeleteNodes(asset, _selection, out var error);
            if (removed <= 0)
            {
                ShowTimelineFeedback("删除失败：" + (error ?? "没有可删除的节点"), true);
                return;
            }

            ResetSelectionState();
            _inspectorTimeErrorText = null;
            RefreshEditor(true, true);
            ShowTimelineFeedback("已删除 " + removed + " 个节点（可 Ctrl+Z 撤销）。", false);
        }

        private void SelectAllNodes()
        {
            var asset = CurrentAsset;
            if (asset == null)
            {
                return;
            }

            var all = ActSelectionEdits.OrderedNodeRefs(asset);
            if (all.Count == 0)
            {
                ShowTimelineFeedback("当前 Act 没有节点可选。", false);
                return;
            }

            SetSelection(all, all[0], all[0]);
            ShowTimelineFeedback("已全选 " + all.Count + " 个节点。", false);
        }

        private void NudgeSelectedNodes(int direction, bool shift)
        {
            var asset = CurrentAsset;
            if (asset == null || _selection.Count == 0)
            {
                return;
            }

            var delta = ActSnapEngine.NudgeDelta(_snapStep, shift, direction);
            var primary = new ActNodeRef(_selectedTrack, _selectedNode);
            if (!ActSelectionEdits.IsValid(asset, primary))
            {
                primary = _selection[0];
            }

            if (ActDragEvaluator.TryNudge(asset, _selection, primary, delta, out var error, out var feedback))
            {
                _inspectorTimeErrorText = null;
                RefreshEditor(false, true);
                var message = "微移 " + (delta > 0f ? "+" : string.Empty) + FormatStep(delta) + " s（步长 " + FormatStep(_snapStep) + " s" +
                              (shift ? "，Shift ×5" : string.Empty) + "）· 一次撤销";
                if (!string.IsNullOrEmpty(feedback))
                {
                    ShowTimelineWarningFeedback(message + " · " + feedback);
                }
                else
                {
                    ShowTimelineFeedback(message, false);
                }
            }
            else
            {
                ShowTimelineWarningFeedback("未能微移：" + (feedback ?? error ?? "已到合法边界") + "（未修改资产、未登记撤销）");
            }
        }

        private void SelectCreatedNodes(List<ActNodeRef> created)
        {
            if (created == null || created.Count == 0)
            {
                ResetSelectionState();
                return;
            }

            SetSelectionInternal(created, created[0], created[0]);
        }

        private static bool IsTextInputTarget(EventBase evt)
        {
            var element = evt.target as VisualElement;
            while (element != null)
            {
                if (element.ClassListContains("unity-text-input") ||
                    element.ClassListContains("unity-text-field") ||
                    element.ClassListContains("unity-base-text-field"))
                {
                    return true;
                }

                element = element.parent;
            }

            return false;
        }

        private void OnUndoRedoPerformed()
        {
            if (_session == null || _overlay == null)
            {
                return;
            }

            CancelTimelineGesture();
            if (!ReferenceEquals(_boundAsset, _session.CurrentAsset))
            {
                _boundAsset = _session.CurrentAsset;
                ResetSelectionState();
            }

            HideTrackDeletePrompt();
            CancelDrag();
            EnsureSelectionValid();
            RefreshEditor(true, true);
            RefreshFileList();
            RefreshActionStates();
            ShowTimelineFeedback("已撤销/重做；选择与校验已刷新。", false);
        }

        private void OnPreviewClicked()
        {
            // 工具条上的入口统一为真正的播放入口（保留 Error 门禁语义）；完整预览控制条在 BuildPreviewBar。
            OnPreviewPlayClicked();
        }

        private void BuildUi()
        {
            rootVisualElement.Clear();
            EditorUIStyle.ApplyRoot(rootVisualElement);
            rootVisualElement.style.minWidth = 0f;
            rootVisualElement.style.minHeight = 0f;
            rootVisualElement.style.position = Position.Relative;
            rootVisualElement.RegisterCallback<GeometryChangedEvent>(OnRootGeometryChanged);
            FitRootToHost();
            BindRootHost();

            rootVisualElement.Add(BuildToolbar());
            _validationDetails = BuildValidationDetails();
            rootVisualElement.Add(_validationDetails);
            rootVisualElement.Add(BuildPreviewBar());

            var body = new VisualElement();
            body.name = "ActEditorBody";
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1f;
            body.style.flexShrink = 1f;
            body.style.minHeight = 0f;
            rootVisualElement.Add(body);

            // 左栏 = 顶部页签条（固定不滚动）+ 下方唯一的可见功能栏（ACT 文件 / 节点库二选一）。
            // 两个功能栏不再上下叠放：隐藏栏 display:none 不占高度，可见栏占满页签下方剩余高度。
            // 内容区套一层纵向 ScrollView：空间不足（最小窗口 / 校验详情展开）时在页签下方内部滚动，
            // 而不是压扁标题、输入框和操作按钮；页签条始终留在顶部不被裁掉。
            var leftColumn = new VisualElement();
            leftColumn.name = "ActLeftColumn";
            leftColumn.style.flexDirection = FlexDirection.Column;
            leftColumn.style.width = SidebarWidth;
            leftColumn.style.minWidth = 280f;
            leftColumn.style.flexShrink = 0f;
            leftColumn.style.minHeight = 0f;
            leftColumn.Add(BuildSidebarTabBar());

            var sidebarScroll = new ScrollView(ScrollViewMode.Vertical);
            sidebarScroll.name = "ActSidebarScroll";
            sidebarScroll.style.flexGrow = 1f;
            sidebarScroll.style.flexShrink = 1f;
            sidebarScroll.style.minHeight = 0f;
            sidebarScroll.style.width = Length.Percent(100f);
            sidebarScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            sidebarScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            ResetScrollViewChrome(sidebarScroll);
            sidebarScroll.RegisterCallback<GeometryChangedEvent>(OnSidebarScrollGeometryChanged);

            var sidebarContent = new VisualElement();
            sidebarContent.name = "ActSidebarContent";
            sidebarContent.style.flexDirection = FlexDirection.Column;
            sidebarContent.style.flexGrow = 1f;
            sidebarContent.style.flexShrink = 0f;
            sidebarContent.style.minHeight = 0f;
            sidebarContent.Add(BuildSidebar());
            sidebarContent.Add(BuildNodeLibrary());
            sidebarScroll.Add(sidebarContent);
            leftColumn.Add(sidebarScroll);
            _sidebarScroll = sidebarScroll;
            _sidebarContent = sidebarContent;
            body.Add(leftColumn);

            body.Add(BuildMiddleColumn());
            var rightColumn = new VisualElement();
            rightColumn.name = "ActRightColumn";
            rightColumn.style.width = InspectorWidth;
            rightColumn.style.minWidth = 270f;
            rightColumn.style.flexShrink = 0f;
            rightColumn.style.flexDirection = FlexDirection.Column;
            rightColumn.style.minHeight = 0f;
            rightColumn.Add(BuildInspector());
            body.Add(rightColumn);

            _overlay = new VisualElement();
            _overlay.name = "ActEditorOverlay";
            _overlay.pickingMode = PickingMode.Ignore;
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = 0f;
            _overlay.style.top = 0f;
            _overlay.style.right = 0f;
            _overlay.style.bottom = 0f;
            rootVisualElement.Add(_overlay);

            rootVisualElement.RegisterCallback<PointerMoveEvent>(OnRootPointerMove);
            rootVisualElement.RegisterCallback<PointerUpEvent>(OnRootPointerUp);
            rootVisualElement.RegisterCallback<PointerLeaveEvent>(OnRootPointerLeave);
            rootVisualElement.RegisterCallback<AttachToPanelEvent>(OnRootAttachedToPanel);
            rootVisualElement.RegisterCallback<DetachFromPanelEvent>(OnRootDetachedFromPanel);
            if (rootVisualElement.panel != null)
            {
                HookPanelKeys(rootVisualElement.panel);
            }

            RegisterTimelineCallbacks();
            RefreshNodeLibrary();
        }

        /// <summary>
        /// 中间列：时间轴占满上部，底部是默认折叠的预览事件日志。日志折叠时只占标题行高度，
        /// 其余高度全部留给时间轴；展开时在中间列内部让出固定高度并自行滚动，不挤压左右栏。
        /// </summary>
        private VisualElement BuildMiddleColumn()
        {
            var column = new VisualElement();
            column.name = "ActMiddleColumn";
            column.style.flexDirection = FlexDirection.Column;
            column.style.flexGrow = 1f;
            column.style.flexShrink = 1f;
            column.style.minWidth = 260f;
            column.style.minHeight = 0f;
            column.RegisterCallback<GeometryChangedEvent>(OnMiddleColumnGeometryChanged);
            column.Add(BuildTimeline());
            column.Add(BuildPreviewLogPanel());
            return column;
        }

        /// <summary>
        /// 把根容器高度贴合宿主面板的可用高度：UI Toolkit 的根容器默认为内容撑高，轨道很多时时间轴
        /// ScrollView 会把窗口撑出可视区，导致纵向滚动与底部工具栏被裁掉。因此按父容器高度减去顶部偏移
        /// （停靠标签栏）重设根高度，保证内容只在 ScrollView 内滚动。
        /// 纯纵向缩放窗口时根容器的矩形不变（高度是上面写死的），它自己的 GeometryChangedEvent 不会触发；
        /// 所以必须监听宿主面板的几何变化，由 <see cref="OnRootHostGeometryChanged"/> 重新贴合。
        /// </summary>
        private void FitRootToHost()
        {
            var root = rootVisualElement;
            var parent = root == null ? null : root.parent;
            if (parent == null)
            {
                return;
            }

            var hostHeight = parent.layout.height;
            if (!(hostHeight > 0f))
            {
                return;
            }

            var target = hostHeight - root.layout.y;
            if (target < 200f)
            {
                target = hostHeight;
            }

            if (Mathf.Abs(root.style.height.value.value - target) > 0.5f || root.style.height.keyword == StyleKeyword.Null)
            {
                root.style.height = target;
            }
        }

        private void OnRootGeometryChanged(GeometryChangedEvent evt)
        {
            FitRootToHost();
        }

        private void OnRootHostGeometryChanged(GeometryChangedEvent evt)
        {
            FitRootToHost();
        }

        private void OnSidebarScrollGeometryChanged(GeometryChangedEvent evt)
        {
            FitSidebarContentToViewport();
        }

        /// <summary>
        /// 左栏内容区高度 = max(滚动视口高度, 最小可用内容高度)：空间充足时可见功能栏恰好铺满页签下方的
        /// 全部高度（不出现多余滚动）；空间不足（最小窗口 / 校验详情展开）时保持可用最小高度，由
        /// <see cref="ActEditorWindow"/> 左栏内部的 ScrollView 纵向滚动，不压缩标题、输入框和操作按钮。
        /// </summary>
        private void FitSidebarContentToViewport()
        {
            if (_sidebarScroll == null || _sidebarContent == null)
            {
                return;
            }

            var viewport = _sidebarScroll.contentViewport;
            var viewportHeight = viewport != null ? viewport.layout.height : _sidebarScroll.layout.height;
            if (!(viewportHeight > 0f))
            {
                return;
            }

            var targetHeight = Mathf.Max(viewportHeight, SidebarMinimumContentHeight);
            if (_sidebarContent.style.height.keyword == StyleKeyword.Null ||
                Mathf.Abs(_sidebarContent.style.height.value.value - targetHeight) > 0.5f)
            {
                _sidebarContent.style.height = targetHeight;
            }
        }

        /// <summary>
        /// 订阅根容器的宿主面板（rootVisualElement.parent）的 GeometryChangedEvent：窗口拖动缩放、停靠/浮动切换
        /// 改变的都是宿主面板尺寸，根容器自身的高度固定后不会再变。重复调用先解绑旧宿主。
        /// </summary>
        private void BindRootHost()
        {
            var host = rootVisualElement == null ? null : rootVisualElement.parent;
            if (ReferenceEquals(host, _rootHost))
            {
                return;
            }

            UnbindRootHost();
            _rootHost = host;
            if (_rootHost != null)
            {
                _rootHost.RegisterCallback<GeometryChangedEvent>(OnRootHostGeometryChanged);
            }
        }

        private void UnbindRootHost()
        {
            if (_rootHost != null)
            {
                _rootHost.UnregisterCallback<GeometryChangedEvent>(OnRootHostGeometryChanged);
                _rootHost = null;
            }
        }

        private void OnRootAttachedToPanel(AttachToPanelEvent evt)
        {
            HookPanelKeys(evt.destinationPanel);
            BindRootHost();
        }

        private void OnRootDetachedFromPanel(DetachFromPanelEvent evt)
        {
            UnbindRootHost();
            UnhookPanelKeys();
        }

        /// <summary>
        /// 面板级冒泡/涓滴键盘钩子：窗口没有聚焦任何控件时，键事件的目标是面板根而不是窗口根，
        /// 因此把 Esc / Ctrl+S 钩在面板 visualTree 的涓滴阶段，确保任何焦点状态下都能收到。
        /// </summary>
        private void HookPanelKeys(IPanel panel)
        {
            var target = panel == null ? null : panel.visualTree;
            if (target == null || ReferenceEquals(target, _keyTarget))
            {
                return;
            }

            UnhookPanelKeys();
            _keyTarget = target;
            _keyTarget.RegisterCallback<KeyDownEvent>(OnRootKeyDown, TrickleDown.TrickleDown);
        }

        private void UnhookPanelKeys()
        {
            if (_keyTarget != null)
            {
                _keyTarget.UnregisterCallback<KeyDownEvent>(OnRootKeyDown, TrickleDown.TrickleDown);
                _keyTarget = null;
            }
        }

        private VisualElement BuildToolbar()
        {
            var toolbar = new VisualElement();
            toolbar.name = "ActToolbar";
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.flexShrink = 0f;
            toolbar.style.minHeight = 34f;
            toolbar.style.paddingLeft = 10f;
            toolbar.style.paddingRight = 10f;
            toolbar.style.paddingTop = 4f;
            toolbar.style.paddingBottom = 4f;
            toolbar.style.marginBottom = 6f;
            toolbar.style.backgroundColor = PanelColor;
            toolbar.style.borderTopLeftRadius = 4f;
            toolbar.style.borderTopRightRadius = 4f;
            toolbar.style.borderBottomLeftRadius = 4f;
            toolbar.style.borderBottomRightRadius = 4f;
            AddBorder(toolbar, SeparatorColor);

            var title = new Label("Act Editor");
            title.style.fontSize = 16f;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.color = TitleColor;
            toolbar.Add(title);

            var badge = new Label("UI TOOLKIT");
            badge.style.fontSize = 9f;
            badge.style.letterSpacing = 1f;
            badge.style.color = AccentColor;
            badge.style.marginLeft = 8f;
            toolbar.Add(badge);

            _toolbarActName = new Label("未打开 Act");
            _toolbarActName.name = "ActToolbarName";
            _toolbarActName.style.fontSize = 13f;
            _toolbarActName.style.unityFontStyleAndWeight = FontStyle.Bold;
            _toolbarActName.style.color = TitleColor;
            _toolbarActName.style.marginLeft = 18f;
            _toolbarActName.style.overflow = Overflow.Hidden;
            _toolbarActName.style.textOverflow = TextOverflow.Ellipsis;
            _toolbarActName.style.maxWidth = 300f;
            toolbar.Add(_toolbarActName);

            _toolbarDirtyLabel = new Label();
            _toolbarDirtyLabel.name = "ActDirtyLabel";
            _toolbarDirtyLabel.style.fontSize = 10f;
            _toolbarDirtyLabel.style.marginLeft = 8f;
            toolbar.Add(_toolbarDirtyLabel);

            _saveButton = new Button(SaveCurrentAsset)
            {
                text = "保存", name = "ActSaveButton",
                tooltip = "只保存当前 Act 资产（Ctrl+S 也可保存），不保存专用 ACT 场景；场景请使用 Unity 自己的保存场景入口（文件 > 保存场景）。"
            };
            StyleSmallButton(_saveButton);
            _saveButton.style.marginLeft = 10f;
            toolbar.Add(_saveButton);

            _undoButton = new Button(() => { Undo.PerformUndo(); RefreshToolbar(); })
            {
                text = "撤销", name = "ActUndoButton", tooltip = "撤销上一次 Unity 编辑（Ctrl+Z；手动场景/Inspector 编辑照常进入 Undo，预览自动写入不产生 Undo 条目）"
            };
            StyleSmallButton(_undoButton);
            toolbar.Add(_undoButton);

            _redoButton = new Button(() => { Undo.PerformRedo(); RefreshToolbar(); })
            {
                text = "重做", name = "ActRedoButton", tooltip = "重做上一次撤销（Ctrl+Y / Ctrl+Shift+Z）"
            };
            StyleSmallButton(_redoButton);
            toolbar.Add(_redoButton);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            toolbar.Add(spacer);

            _validationButton = new Button(ToggleValidationDetails) { name = "ActValidationSummary" };
            _validationButton.style.fontSize = 11f;
            _validationButton.style.marginLeft = 0f;
            _validationButton.style.marginRight = 0f;
            _validationButton.style.marginTop = 0f;
            _validationButton.style.marginBottom = 0f;
            _validationButton.style.paddingLeft = 10f;
            _validationButton.style.paddingRight = 10f;
            _validationButton.style.paddingTop = 3f;
            _validationButton.style.paddingBottom = 3f;
            _validationButton.tooltip = "校验摘要：点击展开或收起 Error / Warning 详情";
            toolbar.Add(_validationButton);

            return toolbar;
        }

        private ScrollView BuildValidationDetails()
        {
            var details = new ScrollView(ScrollViewMode.Vertical);
            details.name = "ActValidationDetails";
            details.style.flexShrink = 0f;
            details.style.maxHeight = 92f;
            details.style.marginBottom = 6f;
            details.style.paddingLeft = 8f;
            details.style.paddingRight = 8f;
            details.style.paddingTop = 4f;
            details.style.paddingBottom = 4f;
            details.style.backgroundColor = new Color(0.11f, 0.12f, 0.145f, 1f);
            AddBorder(details, SeparatorColor);
            details.style.display = DisplayStyle.None;
            return details;
        }

        private VisualElement BuildSidebar()
        {
            var panel = new VisualElement();
            panel.name = "ActFilePanel";
            panel.style.flexGrow = 1f;
            panel.style.flexShrink = 1f;
            panel.style.minHeight = 0f;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.paddingLeft = 10f;
            panel.style.paddingRight = 10f;
            panel.style.paddingTop = 8f;
            panel.style.paddingBottom = 8f;
            panel.style.backgroundColor = PanelColor;
            panel.style.borderTopLeftRadius = 4f;
            panel.style.borderTopRightRadius = 4f;
            panel.style.borderBottomLeftRadius = 4f;
            panel.style.borderBottomRightRadius = 4f;
            AddBorder(panel, SeparatorColor);
            _filePanel = panel;

            var heading = new VisualElement();
            heading.style.flexDirection = FlexDirection.Row;
            heading.style.alignItems = Align.Center;
            heading.style.marginBottom = 6f;
            heading.style.flexShrink = 0f;
            var headingLabel = new Label("ACT 文件");
            headingLabel.style.fontSize = 11f;
            headingLabel.style.letterSpacing = 1f;
            headingLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            headingLabel.style.color = MutedColor;
            heading.Add(headingLabel);
            var headingSpacer = new VisualElement();
            headingSpacer.style.flexGrow = 1f;
            heading.Add(headingSpacer);
            _countLabel = new Label();
            _countLabel.name = "ActCountLabel";
            _countLabel.style.fontSize = 10f;
            _countLabel.style.color = MutedColor;
            heading.Add(_countLabel);
            panel.Add(heading);

            var rootCaption = new Label("扫描根目录");
            rootCaption.style.fontSize = 10f;
            rootCaption.style.color = MutedColor;
            rootCaption.style.marginBottom = 3f;
            rootCaption.style.flexShrink = 0f;
            panel.Add(rootCaption);

            var rootRow = new VisualElement();
            rootRow.style.flexDirection = FlexDirection.Row;
            rootRow.style.alignItems = Align.Center;
            rootRow.style.flexShrink = 0f;
            panel.Add(rootRow);

            _rootField = new TextField();
            _rootField.name = "ActRootField";
            _rootField.SetValueWithoutNotify(_session.RootDirectory);
            _rootField.tooltip = "Act 资产扫描根目录：必须在 Assets/ 内；切换根目录只重新扫描，不移动既有资产。";
            _rootField.style.flexGrow = 1f;
            _rootField.style.marginRight = 4f;
            _rootField.style.marginTop = 0f;
            _rootField.style.marginBottom = 0f;
            _rootField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    ApplyRootDirectory();
                    evt.StopPropagation();
                }
            });
            _rootField.RegisterValueChangedCallback(evt =>
            {
                // 根目录输入草稿只留在当前窗口模型里，不提交设置；切页签/重绘时从模型回填。
                _sidebarModel?.SetFileRootDirectoryDraft(evt.newValue);
            });
            rootRow.Add(_rootField);

            var applyButton = new Button(ApplyRootDirectory) { text = "应用", name = "ActApplyRootButton" };
            applyButton.style.width = 46f;
            applyButton.style.marginLeft = 0f;
            applyButton.style.marginRight = 0f;
            applyButton.style.marginTop = 0f;
            applyButton.style.marginBottom = 0f;
            applyButton.style.fontSize = 11f;
            applyButton.tooltip = "校验并立即保存根目录设置";
            rootRow.Add(applyButton);

            _rootError = new Label();
            _rootError.name = "ActRootError";
            _rootError.style.fontSize = 10f;
            _rootError.style.color = DangerColor;
            _rootError.style.whiteSpace = WhiteSpace.Normal;
            _rootError.style.marginTop = 3f;
            _rootError.style.marginBottom = 3f;
            _rootError.style.flexShrink = 0f;
            _rootError.style.display = DisplayStyle.None;
            panel.Add(_rootError);

            var searchCaptionRow = new VisualElement();
            searchCaptionRow.style.flexDirection = FlexDirection.Row;
            searchCaptionRow.style.alignItems = Align.Center;
            searchCaptionRow.style.marginTop = 4f;
            searchCaptionRow.style.marginBottom = 3f;
            searchCaptionRow.style.flexShrink = 0f;
            var searchCaption = new Label("搜索");
            searchCaption.style.fontSize = 10f;
            searchCaption.style.color = MutedColor;
            searchCaptionRow.Add(searchCaption);
            var searchSpacer = new VisualElement();
            searchSpacer.style.flexGrow = 1f;
            searchCaptionRow.Add(searchSpacer);
            var searchHint = new Label("按名称 · 忽略大小写");
            searchHint.style.fontSize = 9f;
            searchHint.style.color = new Color(0.5f, 0.55f, 0.62f, 1f);
            searchCaptionRow.Add(searchHint);
            panel.Add(searchCaptionRow);

            _searchField = new ToolbarSearchField();
            _searchField.name = "ActSearchField";
            _searchField.tooltip = "输入时立即按 Act 名称做不区分大小写的子串过滤（只过滤缓存，不扫描磁盘）";
            _searchField.style.flexGrow = 0f;
            _searchField.style.alignSelf = Align.Stretch;
            _searchField.style.marginLeft = 0f;
            _searchField.style.marginRight = 0f;
            _searchField.style.marginTop = 0f;
            _searchField.style.marginBottom = 4f;
            _searchField.style.flexShrink = 0f;
            _searchField.RegisterValueChangedCallback(OnSearchValueChanged);
            panel.Add(_searchField);

            _listScroll = new ScrollView(ScrollViewMode.Vertical);
            _listScroll.name = "ActFileList";
            _listScroll.style.flexGrow = 1f;
            _listScroll.style.minHeight = 64f;
            _listScroll.style.backgroundColor = ListColor;
            _listScroll.style.borderTopLeftRadius = 3f;
            _listScroll.style.borderTopRightRadius = 3f;
            _listScroll.style.borderBottomLeftRadius = 3f;
            _listScroll.style.borderBottomRightRadius = 3f;
            AddBorder(_listScroll, new Color(0.27f, 0.3f, 0.35f, 0.7f));
            _listScroll.style.paddingLeft = 4f;
            _listScroll.style.paddingRight = 4f;
            _listScroll.style.paddingTop = 4f;
            _listScroll.style.paddingBottom = 4f;
            _listScroll.RegisterCallback<GeometryChangedEvent>(OnFileListGeometryChanged);
            _listScroll.contentContainer.RegisterCallback<GeometryChangedEvent>(OnFileListGeometryChanged);
            panel.Add(_listScroll);

            var actions = new VisualElement();
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.flexWrap = Wrap.Wrap;
            actions.style.marginTop = 6f;
            actions.style.flexShrink = 0f;
            panel.Add(actions);

            var createButton = MakeActionButton("新建", "ActCreateButton", OnCreateClicked);
            createButton.tooltip = "在配置根目录内新建 Act（自动取唯一名称，新建根目录不存在时自动创建）";
            actions.Add(createButton);
            _duplicateButton = MakeActionButton("复制", "ActDuplicateButton", OnDuplicateClicked);
            _duplicateButton.tooltip = "复制当前 Act 为独立资产，所有节点获得新的 id";
            actions.Add(_duplicateButton);
            _renameButton = MakeActionButton("重命名", "ActRenameButton", OnRenameClicked);
            _renameButton.tooltip = "重命名当前 Act 资产文件（不改变节点 id）";
            actions.Add(_renameButton);
            _deleteButton = MakeActionButton("删除", "ActDeleteButton", OnDeleteClicked);
            _deleteButton.tooltip = "确认后删除当前 Act 资产";
            actions.Add(_deleteButton);
            _pingButton = MakeActionButton("定位", "ActPingButton", OnPingClicked);
            _pingButton.tooltip = "在 Project 窗口定位当前 Act 资产";
            actions.Add(_pingButton);

            _renameRow = new VisualElement();
            _renameRow.name = "ActRenameRow";
            _renameRow.style.flexDirection = FlexDirection.Row;
            _renameRow.style.alignItems = Align.Center;
            _renameRow.style.marginTop = 6f;
            _renameRow.style.flexShrink = 0f;
            _renameRow.style.display = DisplayStyle.None;
            panel.Add(_renameRow);

            _renameField = new TextField();
            _renameField.name = "ActRenameField";
            _renameField.style.flexGrow = 1f;
            _renameField.style.marginTop = 0f;
            _renameField.style.marginBottom = 0f;
            _renameField.style.marginRight = 4f;
            _renameField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    ConfirmRename();
                    evt.StopPropagation();
                }
                else if (evt.keyCode == KeyCode.Escape)
                {
                    CancelRename();
                    evt.StopPropagation();
                }
            });
            _renameRow.Add(_renameField);
            var confirmRenameButton = new Button(ConfirmRename) { text = "确认", name = "ActConfirmRenameButton" };
            StyleSmallButton(confirmRenameButton);
            confirmRenameButton.style.width = 42f;
            _renameRow.Add(confirmRenameButton);
            var cancelRenameButton = new Button(CancelRename) { text = "取消", name = "ActCancelRenameButton" };
            StyleSmallButton(cancelRenameButton);
            cancelRenameButton.style.marginLeft = 2f;
            cancelRenameButton.style.width = 42f;
            _renameRow.Add(cancelRenameButton);

            _feedbackLabel = new Label();
            _feedbackLabel.name = "ActFeedbackLabel";
            _feedbackLabel.style.fontSize = 10f;
            _feedbackLabel.style.color = MutedColor;
            _feedbackLabel.style.whiteSpace = WhiteSpace.Normal;
            _feedbackLabel.style.marginTop = 6f;
            _feedbackLabel.style.flexShrink = 0f;
            panel.Add(_feedbackLabel);

            return panel;
        }

        private static Button MakeActionButton(string text, string name, Action action)
        {
            var button = new Button(action) { text = text, name = name };
            StyleSmallButton(button);
            return button;
        }

        private static void StyleSmallButton(Button button)
        {
            button.style.fontSize = 11f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 3f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 3f;
            button.style.paddingLeft = 8f;
            button.style.paddingRight = 8f;
            button.style.paddingTop = 3f;
            button.style.paddingBottom = 3f;
        }

        private static void AddBorder(VisualElement element, Color color)
        {
            element.style.borderTopWidth = 1f;
            element.style.borderBottomWidth = 1f;
            element.style.borderLeftWidth = 1f;
            element.style.borderRightWidth = 1f;
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
        }

        private void OnSearchValueChanged(ChangeEvent<string> evt)
        {
            if (_session == null)
            {
                return;
            }

            var searchText = evt.newValue ?? string.Empty;
            _sidebarModel?.SetFileSearch(searchText);
            _session.SearchText = _sidebarModel == null ? searchText : _sidebarModel.FileTab.SearchText;
            RefreshFileList();
        }

        private void ApplyRootDirectory()
        {
            if (_session == null)
            {
                return;
            }

            var input = _rootField.value;
            if (_session.TrySetRootDirectory(input, out var error))
            {
                _sidebarModel?.SetFileRootDirectoryDraft(_session.RootDirectory);
                _rootField.SetValueWithoutNotify(_session.RootDirectory);
                _rootError.style.display = DisplayStyle.None;
                _rootError.text = string.Empty;
                HideRename();
                ShowFeedback("扫描根目录已更新并保存：" + _session.RootDirectory, false);
                RefreshAll();
            }
            else
            {
                _rootError.text = error;
                _rootError.style.display = DisplayStyle.Flex;
                ShowFeedback("根目录未修改，仍使用：" + _session.RootDirectory, true);
            }
        }

        private void OnCreateClicked()
        {
            if (_session == null)
            {
                return;
            }

            HideRename();
            if (_session.TryCreateNew(out var error))
            {
                ShowFeedback("已新建并打开：" + _session.CurrentAssetPath, false);
                RefreshAll();
            }
            else
            {
                ShowFeedback(error, true);
            }
        }

        private void OnDuplicateClicked()
        {
            if (_session == null)
            {
                return;
            }

            HideRename();
            if (_session.TryDuplicateCurrent(out var error))
            {
                ShowFeedback("已复制并打开：" + _session.CurrentAssetPath, false);
                RefreshAll();
            }
            else
            {
                ShowFeedback(error, true);
            }
        }

        private void OnRenameClicked()
        {
            if (_session == null || _session.CurrentAsset == null)
            {
                return;
            }

            _renameRow.style.display = DisplayStyle.Flex;
            var currentName = Path.GetFileNameWithoutExtension(_session.CurrentAssetPath);
            _renameField.SetValueWithoutNotify(currentName);
            _renameField.Focus();
        }

        private void ConfirmRename()
        {
            if (_session == null)
            {
                return;
            }

            if (_session.TryRenameCurrent(_renameField.value, out var error))
            {
                HideRename();
                _renameField.SetValueWithoutNotify(string.Empty);
                ShowFeedback("已重命名为：" + _session.CurrentAssetPath, false);
                RefreshAll();
            }
            else
            {
                _renameRow.style.display = DisplayStyle.Flex;
                ShowFeedback(error, true);
            }
        }

        private void CancelRename()
        {
            HideRename();
            _renameField.SetValueWithoutNotify(string.Empty);
            ShowFeedback(string.Empty, false);
        }

        private void HideRename()
        {
            if (_renameRow != null)
            {
                _renameRow.style.display = DisplayStyle.None;
            }
        }

        private void OnDeleteClicked()
        {
            if (_session == null || _session.CurrentAsset == null)
            {
                return;
            }

            var path = _session.CurrentAssetPath;
            var name = Path.GetFileNameWithoutExtension(path);
            var confirmed = EditorUtility.DisplayDialog("删除 Act",
                "确定要删除 Act「" + name + "」吗？\n将删除资产文件：" + path + "\n此操作不能撤销。",
                "删除", "取消");
            if (!confirmed)
            {
                ShowFeedback("已取消删除。", false);
                return;
            }

            HideRename();
            if (_session.TryDeleteCurrent(out var error))
            {
                ShowFeedback("已删除：" + path, false);
                RefreshAll();
            }
            else
            {
                ShowFeedback(error, true);
            }
        }

        private void OnPingClicked()
        {
            if (_session == null || _session.CurrentAsset == null)
            {
                return;
            }

            if (_session.PingCurrent())
            {
                ShowFeedback("已在 Project 窗口定位：" + _session.CurrentAssetPath, false);
            }
            else
            {
                ShowFeedback("在当前扫描目录中找不到此 Act 资产。", true);
            }
        }

        private void ShowFeedback(string message, bool isError)
        {
            if (_feedbackLabel == null)
            {
                return;
            }

            _feedbackLabel.text = message ?? string.Empty;
            _feedbackLabel.style.color = isError ? DangerColor : MutedColor;
        }

        private void RefreshAll()
        {
            if (_session == null || _listScroll == null)
            {
                return;
            }

            RefreshFileList();
            RefreshActionStates();

            var asset = _session.CurrentAsset;
            if (!ReferenceEquals(_boundAsset, asset))
            {
                _boundAsset = asset;
                CancelTimelineGesture();
                ResetSelectionState();
                _pendingDeleteTrack = -1;
                _playheadTime = 0f;
                HideTrackDeletePrompt();
                CancelDrag();
                ResetTimelineScroll();
            }

            RefreshEditor(true, true);
            RefreshNodeLibraryFeedback();
        }

        /// <summary>
        /// 统一刷新入口：清理失效选择、重算校验、更新工具条/时间轴（可重建轨道头）并在需要时重建属性面板。
        /// 字段编辑等不需要重建属性面板的路径传 <c>rebuildInspector=false</c>，避免打断输入焦点。
        /// </summary>
        private void RefreshEditor(bool rebuildHeaders, bool rebuildInspector)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            _boundAsset = asset;
            EnsureSelectionValid();
            // 先校验再更新工具条，保证预览门禁与摘要使用当前问题的 Error/Warning 数量。
            RefreshValidation();
            SyncPreviewAsset();
            RefreshToolbar();
            RefreshTimeline(rebuildHeaders);
            if (rebuildInspector)
            {
                RefreshInspector();
            }

            RefreshTimelineFooter();
        }

        private void RefreshFileList()
        {
            var searchText = _sidebarModel == null ? _session.SearchText : _sidebarModel.FileTab.SearchText;
            _session.SearchText = searchText ?? string.Empty;
            var entries = _session.VisibleEntries;
            var allCount = _session.AllEntries.Count;
            var query = (searchText ?? string.Empty).Trim();
            _countLabel.text = query.Length == 0 ? allCount + " 个" : entries.Count + " / " + allCount + " 个";

            var content = _listScroll.contentContainer;
            content.Clear();

            if (entries.Count == 0)
            {
                var empty = new Label(BuildEmptyListMessage(query, allCount));
                empty.name = "ActListEmptyState";
                empty.style.fontSize = 11f;
                empty.style.color = MutedColor;
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.unityTextAlign = TextAnchor.MiddleCenter;
                empty.style.marginTop = 20f;
                empty.style.marginBottom = 20f;
                empty.style.marginLeft = 10f;
                empty.style.marginRight = 10f;
                content.Add(empty);
            }
            else
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    content.Add(BuildFileRow(entries[i]));
                }
            }

            if (_searchField != null && _searchField.value != (searchText ?? string.Empty))
            {
                _searchField.SetValueWithoutNotify(searchText ?? string.Empty);
            }
        }

        private string BuildEmptyListMessage(string query, int allCount)
        {
            if (query.Length > 0)
            {
                return "没有名称匹配“" + query + "”的 Act。\n试试清空搜索，或检查扫描根目录是否正确。";
            }

            if (allCount > 0)
            {
                return "当前搜索下没有可显示的 Act。";
            }

            return "此目录下还没有 Act。\n点击下方「新建」创建第一个 Act（会自动创建缺失的根目录）。";
        }

        private VisualElement BuildFileRow(ActCatalogEntry entry)
        {
            var row = new VisualElement();
            row.name = "ActFileRow_" + entry.Name;
            row.tooltip = entry.AssetPath;
            row.style.paddingLeft = 8f;
            row.style.paddingRight = 8f;
            row.style.paddingTop = 4f;
            row.style.paddingBottom = 4f;
            row.style.marginBottom = 2f;
            row.style.flexDirection = FlexDirection.Column;
            row.style.borderTopLeftRadius = 3f;
            row.style.borderTopRightRadius = 3f;
            row.style.borderBottomLeftRadius = 3f;
            row.style.borderBottomRightRadius = 3f;

            var selected = string.Equals(entry.AssetPath, _session.CurrentAssetPath, StringComparison.Ordinal);
            row.style.backgroundColor = selected ? RowSelectedColor : RowColor;
            if (selected)
            {
                row.style.borderLeftWidth = 2f;
                row.style.borderLeftColor = AccentColor;
            }

            var name = new Label(entry.Name);
            name.style.fontSize = 12f;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.color = selected ? Color.white : TitleColor;
            name.style.overflow = Overflow.Hidden;
            name.style.textOverflow = TextOverflow.Ellipsis;
            row.Add(name);

            var pathLabel = new Label(entry.RelativePath);
            pathLabel.style.fontSize = 9f;
            pathLabel.style.color = selected ? new Color(0.85f, 0.92f, 1f, 0.95f) : MutedColor;
            pathLabel.style.overflow = Overflow.Hidden;
            pathLabel.style.textOverflow = TextOverflow.Ellipsis;
            row.Add(pathLabel);

            row.RegisterCallback<MouseEnterEvent>(_ =>
            {
                if (!string.Equals(entry.AssetPath, _session?.CurrentAssetPath, StringComparison.Ordinal))
                {
                    row.style.backgroundColor = RowHoverColor;
                }
            });
            row.RegisterCallback<MouseLeaveEvent>(_ =>
            {
                var isSelected = string.Equals(entry.AssetPath, _session?.CurrentAssetPath, StringComparison.Ordinal);
                row.style.backgroundColor = isSelected ? RowSelectedColor : RowColor;
            });
            row.AddManipulator(new Clickable(() =>
            {
                if (_session == null)
                {
                    return;
                }

                if (_session.Open(entry))
                {
                    HideRename();
                    ShowFeedback("已打开：" + entry.AssetPath, false);
                    RefreshAll();
                }
            }));

            return row;
        }

        private void RefreshActionStates()
        {
            var hasCurrent = _session != null && _session.CurrentAsset != null;
            _duplicateButton.SetEnabled(hasCurrent);
            _renameButton.SetEnabled(hasCurrent);
            _deleteButton.SetEnabled(hasCurrent);
            _pingButton.SetEnabled(hasCurrent);
            if (!hasCurrent)
            {
                HideRename();
            }
        }

        private void RefreshToolbar()
        {
            if (_toolbarActName == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                _toolbarActName.text = "未打开 Act";
                _toolbarActName.tooltip = string.Empty;
                _toolbarDirtyLabel.text = string.Empty;
            }
            else
            {
                _toolbarActName.text = asset.name;
                _toolbarActName.tooltip = _session.CurrentAssetPath;
                var dirty = EditorUtility.IsDirty(asset);
                _toolbarDirtyLabel.text = dirty ? "● 未保存" : "已保存";
                _toolbarDirtyLabel.style.color = dirty ? WarningColor : SuccessColor;
            }

            _saveButton.SetEnabled(asset != null);
            _undoButton.SetEnabled(asset != null);
            _redoButton.SetEnabled(asset != null);
            RefreshPreviewGate();
        }

        private void SaveCurrentAsset()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                return;
            }

            AssetDatabase.SaveAssetIfDirty(asset);
            ShowFeedback("已保存 Act 资产：" + _session.CurrentAssetPath, false);
            ShowTimelineFeedback("已保存 Act 资产（只保存 Act，不保存专用 ACT 场景；场景请用 Unity 自己的保存场景入口）。", false);
            RefreshToolbar();
            RefreshTimelineFooter();
        }

        private void ToggleValidationDetails()
        {
            _validationDetailsOpen = !_validationDetailsOpen;
            RefreshValidationSummary();
            RefreshValidationDetails();
        }

        private void RefreshValidation()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            _problems = ActValidator.Validate(asset, null);
            MergePreviewProblems(asset);
            if (_timelineCanvas != null)
            {
                _timelineCanvas.SetErrorNodes(_problems);
            }

            RefreshValidationSummary();
            RefreshValidationDetails();
            RefreshPreviewGate();
            RefreshInspectorMessages();
            RefreshInspectorTimeProblem();
            RefreshTimelineFooter();
        }

        /// <summary>
        /// 合并预览会话发现的问题（带目标对象的校验 Error、异步资源加载失败、运行期被禁用的节点 Error）：
        /// 这些只存在于 <see cref="ActPreviewController.Problems"/>，静态校验看不到；合并后再用于时间轴红标、
        /// 校验摘要与属性面板，使「坏节点被跳过」的节点也能被定位。
        /// </summary>
        private void MergePreviewProblems(ActAsset asset)
        {
            if (_preview == null || asset == null || !ReferenceEquals(_preview.Asset, asset))
            {
                return;
            }

            var previewProblems = _preview.Problems;
            for (var i = 0; i < previewProblems.Count; i++)
            {
                var candidate = previewProblems[i];
                var duplicate = false;
                for (var j = 0; j < _problems.Count; j++)
                {
                    var existing = _problems[j];
                    if (existing.TrackIndex == candidate.TrackIndex && existing.NodeIndex == candidate.NodeIndex &&
                        existing.Scope == candidate.Scope && existing.Severity == candidate.Severity &&
                        string.Equals(existing.Message, candidate.Message, StringComparison.Ordinal))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    _problems.Add(candidate);
                }
            }
        }

        private void RefreshValidationSummary()
        {
            if (_validationButton == null)
            {
                return;
            }

            if (_session == null || _session.CurrentAsset == null)
            {
                _validationButton.text = "校验：未打开 Act";
                _validationButton.style.color = MutedColor;
                return;
            }

            var summary = ActEditorValidation.Summarize(_problems);
            var errors = summary.ErrorCount;
            var warnings = summary.WarningCount;
            if (errors == 0 && warnings == 0)
            {
                _validationButton.text = "✓ 校验通过 · 0 Error · 0 Warning";
                _validationButton.style.color = SuccessColor;
            }
            else if (summary.HasBlockingErrors)
            {
                var arrow = _validationDetailsOpen ? "  ▴" : "  ▾";
                _validationButton.text = "✗ " + summary.BlockingErrorCount + " 个结构 Error（阻止预览）" +
                                         (summary.NodeErrorCount > 0 ? " · " + summary.NodeErrorCount + " 个节点错误（将跳过）" : string.Empty) +
                                         " · " + warnings + " Warning" + arrow;
                _validationButton.style.color = DangerColor;
            }
            else if (summary.NodeErrorCount > 0)
            {
                var arrow = _validationDetailsOpen ? "  ▴" : "  ▾";
                _validationButton.text = "⚠ " + summary.NodeErrorCount + " 个节点错误将被跳过（其余可预览）" +
                                         " · " + warnings + " Warning" + arrow;
                _validationButton.style.color = WarningColor;
            }
            else
            {
                var arrow = _validationDetailsOpen ? "  ▴" : "  ▾";
                _validationButton.text = "⚠ 0 Error · " + warnings + " Warning" + arrow;
                _validationButton.style.color = WarningColor;
            }
        }

        private void RefreshValidationDetails()
        {
            if (_validationDetails == null)
            {
                return;
            }

            var content = _validationDetails.contentContainer;
            content.Clear();
            var show = _session != null && _session.CurrentAsset != null && _problems.Count > 0 && _validationDetailsOpen;
            _validationDetails.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show)
            {
                return;
            }

            for (var i = 0; i < _problems.Count; i++)
            {
                var problem = _problems[i];
                var row = new VisualElement();
                row.name = "ActValidationRow_" + i;
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingTop = 2f;
                row.style.paddingBottom = 2f;
                row.style.paddingLeft = 4f;
                row.style.paddingRight = 4f;

                var label = new Label(ActEditorValidation.FormatLine(problem));
                label.style.fontSize = 11f;
                label.style.color = problem.IsError ? DangerColor : WarningColor;
                label.style.whiteSpace = WhiteSpace.Normal;
                row.Add(label);

                if (problem.TrackIndex >= 0 && problem.NodeIndex >= 0)
                {
                    row.tooltip = "点击定位到该节点（选中并滚动可见）";
                    var reference = new ActNodeRef(problem.TrackIndex, problem.NodeIndex);
                    row.AddManipulator(new Clickable(() => RevealNode(reference)));
                }
                else if (problem.TrackIndex >= 0)
                {
                    row.tooltip = "点击滚动到该轨道";
                    var trackIndex = problem.TrackIndex;
                    row.AddManipulator(new Clickable(() => EnsureTrackVisible(trackIndex)));
                }

                content.Add(row);
            }
        }

        // ------------------------------------------------------------------ selection model

        /// <summary>当前选择中是否包含该节点。Whether the node is part of the multi-selection.</summary>
        private bool IsSelected(ActNodeRef reference)
        {
            return ActSelectionEdits.Contains(_selection, reference);
        }

        /// <summary>清理失效/重复引用，并同步主选节点（_selectedTrack/_selectedNode）与锚点。</summary>
        private void EnsureSelectionValid()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                ResetSelectionState();
                return;
            }

            for (var i = _selection.Count - 1; i >= 0; i--)
            {
                var reference = _selection[i];
                var sameNode = ActSelectionEdits.TryGetNode(asset, reference, out var node) && node != null;
                if (sameNode && i < _selectedIds.Count && !string.IsNullOrEmpty(_selectedIds[i]) &&
                    !string.Equals(node.id, _selectedIds[i], StringComparison.Ordinal))
                {
                    sameNode = false; // 撤销/重做后该下标已是另一个节点 → 视为失效选择并清理。
                }

                if (!sameNode)
                {
                    _selection.RemoveAt(i);
                    if (i < _selectedIds.Count)
                    {
                        _selectedIds.RemoveAt(i);
                    }

                    continue;
                }

                for (var j = 0; j < i; j++)
                {
                    if (_selection[j] == reference)
                    {
                        _selection.RemoveAt(i);
                        if (i < _selectedIds.Count)
                        {
                            _selectedIds.RemoveAt(i);
                        }

                        break;
                    }
                }
            }

            CaptureSelectedIds();
            var primary = new ActNodeRef(_selectedTrack, _selectedNode);
            if (!ActSelectionEdits.IsValid(asset, primary))
            {
                if (_selection.Count > 0)
                {
                    primary = _selection[0];
                }
                else if (_selectedNode < 0 && _selectedTrack >= 0 && _selectedTrack < asset.tracks.Count &&
                         asset.tracks[_selectedTrack] != null)
                {
                    // 仅选中轨道（点击轨道头 / 添加轨道后）：保留 _selectedTrack、_selectedNode = -1。
                    _selectionAnchor = ActNodeRef.None;
                    SaveSelectionToSession();
                    return;
                }
                else
                {
                    primary = ActNodeRef.None;
                }
            }

            _selectedTrack = primary.TrackIndex;
            _selectedNode = primary.NodeIndex;
            if (_selection.Count > 0 && !ActSelectionEdits.Contains(_selection, primary))
            {
                _selection.Add(primary);
                CaptureSelectedIds();
            }

            if (!ActSelectionEdits.IsValid(asset, _selectionAnchor))
            {
                _selectionAnchor = _selection.Count > 0 ? _selection[0] : ActNodeRef.None;
            }

            SaveSelectionToSession();
        }

        private void ResetSelectionState()
        {
            _selection.Clear();
            _selectedIds.Clear();
            _selectionAnchor = ActNodeRef.None;
            _selectedTrack = -1;
            _selectedNode = -1;
            SaveSelectionToSession();
        }

        /// <summary>重建与 _selection 并行的节点 id 快照（仅记录非空 id）。</summary>
        private void CaptureSelectedIds()
        {
            _selectedIds.Clear();
            var asset = _session == null ? null : _session.CurrentAsset;
            for (var i = 0; i < _selection.Count; i++)
            {
                _selectedIds.Add(asset != null && ActSelectionEdits.TryGetNode(asset, _selection[i], out var node) && node != null
                    ? node.id ?? string.Empty
                    : string.Empty);
            }
        }

        private void SaveSelectionToSession()
        {
            if (_selection.Count == 0 || _selectedTrack < 0 || _selectedNode < 0)
            {
                SessionState.SetString(SessionSelectionKey, string.Empty);
                return;
            }

            if (_selection.Count == 1 && _selection[0] == new ActNodeRef(_selectedTrack, _selectedNode))
            {
                SessionState.SetString(SessionSelectionKey, _selectedTrack + "," + _selectedNode);
                return;
            }

            var builder = new System.Text.StringBuilder("multi:");
            for (var i = 0; i < _selection.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(';');
                }

                builder.Append(_selection[i].TrackIndex).Append(':').Append(_selection[i].NodeIndex);
            }

            builder.Append('|').Append(_selectedTrack).Append(':').Append(_selectedNode);
            if (_selectionAnchor.IsValid)
            {
                builder.Append('|').Append(_selectionAnchor.TrackIndex).Append(':').Append(_selectionAnchor.NodeIndex);
            }

            SessionState.SetString(SessionSelectionKey, builder.ToString());
        }

        /// <summary>单选一个节点（null/无效时清空选择）。Single-selects a node, or clears when invalid.</summary>
        private void SelectSingle(ActNodeRef reference)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset != null && ActSelectionEdits.IsValid(asset, reference))
            {
                SetSelectionInternal(new[] { reference }, reference, reference);
            }
            else
            {
                ClearSelection();
            }
        }

        /// <summary>兼容旧入口：按轨道/节点下标单选。</summary>
        private void SelectNode(int trackIndex, int nodeIndex)
        {
            SelectSingle(new ActNodeRef(trackIndex, nodeIndex));
            RevealNode(new ActNodeRef(trackIndex, nodeIndex));
        }

        private void ClearSelection()
        {
            if (_selection.Count == 0 && _selectedTrack < 0 && _selectedNode < 0)
            {
                RefreshTimelineCanvasState();
                return;
            }

            ResetSelectionState();
            _inspectorTimeErrorText = null;
            RefreshTimelineCanvasState();
            RefreshInspector();
        }

        private void AddToSelection(ActNodeRef reference)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || !ActSelectionEdits.IsValid(asset, reference))
            {
                return;
            }

            if (!ActSelectionEdits.Contains(_selection, reference))
            {
                _selection.Add(reference);
            }

            _selectionAnchor = reference;
            _selectedTrack = reference.TrackIndex;
            _selectedNode = reference.NodeIndex;
            CaptureSelectedIds();
            _inspectorTimeErrorText = null;
            SaveSelectionToSession();
            RefreshTimelineCanvasState();
            RefreshInspector();
            ShowTimelineFeedback("已多选 " + _selection.Count + " 个节点（Ctrl/Cmd 点击切换；拖动任一选中块整体移动）。", false);
        }

        private void RemoveFromSelection(ActNodeRef reference)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                return;
            }

            _selection.Remove(reference);
            if (_selectionAnchor == reference)
            {
                _selectionAnchor = _selection.Count > 0 ? _selection[_selection.Count - 1] : ActNodeRef.None;
            }

            // 主选节点不能继续指向刚被取消的节点，否则 EnsureSelectionValid 会把它当作主选重新加回选区。
            if (_selectedTrack == reference.TrackIndex && _selectedNode == reference.NodeIndex)
            {
                _selectedTrack = _selectionAnchor.IsValid ? _selectionAnchor.TrackIndex : (_selection.Count > 0 ? _selection[0].TrackIndex : -1);
                _selectedNode = _selectionAnchor.IsValid ? _selectionAnchor.NodeIndex : (_selection.Count > 0 ? _selection[0].NodeIndex : -1);
            }

            EnsureSelectionValid();
            _inspectorTimeErrorText = null;
            SaveSelectionToSession();
            RefreshTimelineCanvasState();
            RefreshInspector();
            ShowTimelineFeedback(_selection.Count > 0 ? "已取消该节点选择，仍选中 " + _selection.Count + " 个。" : "已取消选择。", false);
        }

        private void ApplyShiftRange(ActNodeRef target)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                return;
            }

            var anchor = ActSelectionEdits.IsValid(asset, _selectionAnchor) ? _selectionAnchor : target;
            var range = ActSelectionEdits.InRange(asset, anchor, target);
            if (range.Count == 0)
            {
                return;
            }

            SetSelectionInternal(range, target, anchor);
            ShowTimelineFeedback("范围选择 " + range.Count + " 个节点（从锚点 " + (anchor.TrackIndex + 1) + "·" + (anchor.NodeIndex + 1) +
                                 " 到 " + (target.TrackIndex + 1) + "·" + (target.NodeIndex + 1) + "）。", false);
        }

        private void SetPrimaryReference(ActNodeRef reference)
        {
            _selectedTrack = reference.TrackIndex;
            _selectedNode = reference.NodeIndex;
            SaveSelectionToSession();
            if (_timelineCanvas != null)
            {
                _timelineCanvas.SetSelection(_selection);
            }

            _inspectorTimeErrorText = null;
            RefreshTimelineCanvasState();
            RefreshInspector();
        }

        private void SetSelection(IReadOnlyList<ActNodeRef> selection, ActNodeRef primary, ActNodeRef anchor)
        {
            SetSelectionInternal(selection, primary, anchor);
        }

        private void SetSelectionInternal(IReadOnlyList<ActNodeRef> selection, ActNodeRef primary, ActNodeRef anchor)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            _selection.Clear();
            if (asset != null && selection != null)
            {
                for (var i = 0; i < selection.Count; i++)
                {
                    if (ActSelectionEdits.IsValid(asset, selection[i]) && !ActSelectionEdits.Contains(_selection, selection[i]))
                    {
                        _selection.Add(selection[i]);
                    }
                }
            }

            _selectionAnchor = ActSelectionEdits.Contains(_selection, anchor) ? anchor : (_selection.Count > 0 ? _selection[0] : ActNodeRef.None);
            if (ActSelectionEdits.Contains(_selection, primary))
            {
                _selectedTrack = primary.TrackIndex;
                _selectedNode = primary.NodeIndex;
            }
            else
            {
                _selectedTrack = _selection.Count > 0 ? _selection[0].TrackIndex : -1;
                _selectedNode = _selection.Count > 0 ? _selection[0].NodeIndex : -1;
            }

            _inspectorTimeErrorText = null;
            CaptureSelectedIds();
            SaveSelectionToSession();
            RefreshTimelineCanvasState();
            RefreshInspector();
        }

        /// <summary>选中一个校验定位到的节点并把对应轨道/时间滚动到可见区域。</summary>
        private void RevealNode(ActNodeRef reference)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || !ActSelectionEdits.IsValid(asset, reference))
            {
                return;
            }

            SelectSingle(reference);
            EnsureNodeVisible(reference);
        }

        private void EnsureTrackVisible(int trackIndex)
        {
            if (_timelineScroll == null || _timelineCanvas == null || trackIndex < 0)
            {
                return;
            }

            var top = trackIndex * ActTimelineLayout.RowHeight;
            var rowHeight = ActTimelineLayout.RowHeight;
            var scroll = _timelineScroll.scrollOffset;
            var viewportHeight = _timelineScroll.layout.height;
            var targetY = scroll.y;
            if (top < scroll.y)
            {
                targetY = top;
            }
            else if (top + rowHeight > scroll.y + viewportHeight)
            {
                targetY = top + rowHeight - viewportHeight + ActTimelineLayout.BottomPadding;
            }

            targetY = ActTimelineViewport.ClampScroll(targetY, _timelineCanvas.layout.height, viewportHeight);
            ApplyScrollRaw(new Vector2(scroll.x, targetY));
        }

        private void EnsureNodeVisible(ActNodeRef reference)
        {
            if (_timelineScroll == null || _timelineCanvas == null || _session == null || _session.CurrentAsset == null)
            {
                return;
            }

            if (!ActSelectionEdits.TryGetNode(_session.CurrentAsset, reference, out var node))
            {
                return;
            }

            EnsureTrackVisible(reference.TrackIndex);
            var scroll = _timelineScroll.scrollOffset;
            var left = node.start * _pixelsPerSecond;
            var right = (node.start + node.length) * _pixelsPerSecond;
            var viewportWidth = _timelineScroll.layout.width;
            var targetX = scroll.x;
            if (left < scroll.x)
            {
                targetX = Mathf.Max(0f, left - 24f);
            }
            else if (right > scroll.x + viewportWidth)
            {
                targetX = right - viewportWidth + 24f;
            }

            targetX = ActTimelineViewport.ClampScroll(targetX, _timelineCanvas.layout.width, viewportWidth);
            ApplyScrollRaw(new Vector2(targetX, _timelineScroll.scrollOffset.y));
        }
    }
}
