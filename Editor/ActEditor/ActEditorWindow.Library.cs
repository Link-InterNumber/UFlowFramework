using System;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>节点库（分类页签、搜索、空态）与从节点库拖入时间轴的手势。</summary>
    public sealed partial class ActEditorWindow
    {
        private const float DragThreshold = 4f;

        private ToolbarSearchField _nodeSearchField;
        private VisualElement _nodeTabsContainer;
        private ScrollView _nodeListScroll;
        private Label _nodeCountLabel;
        private Label _nodeLibraryFeedback;
        private VisualElement _libraryDragRow;
        private ActNodeDescriptor _dragDescriptor;
        private ActNode _dragNode;
        private ActDrop? _dropPreview;
        private bool _dragCandidate;
        private bool _dragActive;
        private int _dragPointerId;
        private Vector2 _dragStartPanel;
        private VisualElement _dragGhost;
        private Label _dragGhostTitle;
        private Label _dragGhostTip;

        private VisualElement BuildNodeLibrary()
        {
            var panel = new VisualElement();
            panel.name = "ActNodeLibrary";
            panel.style.flexGrow = 1f;
            panel.style.minHeight = 0f;
            panel.style.flexShrink = 1f;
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
            _nodeLibraryPanel = panel;

            var heading = new VisualElement();
            heading.style.flexDirection = FlexDirection.Row;
            heading.style.alignItems = Align.Center;
            heading.style.marginBottom = 5f;
            heading.style.flexShrink = 0f;
            var headingLabel = new Label("节点库");
            headingLabel.style.fontSize = 11f;
            headingLabel.style.letterSpacing = 1f;
            headingLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            headingLabel.style.color = MutedColor;
            heading.Add(headingLabel);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            heading.Add(spacer);
            var hint = new Label("拖到时间轴轨道行");
            hint.style.fontSize = 9f;
            hint.style.color = new Color(0.5f, 0.55f, 0.62f, 1f);
            heading.Add(hint);
            _nodeCountLabel = new Label();
            _nodeCountLabel.name = "ActNodeCountLabel";
            _nodeCountLabel.style.fontSize = 10f;
            _nodeCountLabel.style.color = MutedColor;
            _nodeCountLabel.style.marginLeft = 8f;
            heading.Add(_nodeCountLabel);
            panel.Add(heading);

            _nodeTabsContainer = new VisualElement();
            _nodeTabsContainer.name = "ActNodeCategoryTabs";
            _nodeTabsContainer.style.flexDirection = FlexDirection.Row;
            _nodeTabsContainer.style.flexWrap = Wrap.Wrap;
            _nodeTabsContainer.style.marginBottom = 4f;
            _nodeTabsContainer.style.flexShrink = 0f;
            panel.Add(_nodeTabsContainer);

            _nodeSearchField = new ToolbarSearchField();
            _nodeSearchField.name = "ActNodeSearchField";
            _nodeSearchField.tooltip = "实时搜索节点：显示名、分类、描述、关键词或类型名（忽略大小写），与当前分类为 AND 过滤";
            _nodeSearchField.style.flexGrow = 0f;
            _nodeSearchField.style.alignSelf = Align.Stretch;
            _nodeSearchField.style.marginLeft = 0f;
            _nodeSearchField.style.marginRight = 0f;
            _nodeSearchField.style.marginTop = 0f;
            _nodeSearchField.style.marginBottom = 4f;
            _nodeSearchField.style.flexShrink = 0f;
            _nodeSearchField.RegisterValueChangedCallback(evt =>
            {
                // 搜索词只写当前窗口模型；刷新结果时也从模型读取，避免两份状态失同步。
                _sidebarModel?.SetNodeLibrarySearch(evt.newValue);
                RefreshNodeResults();
            });
            panel.Add(_nodeSearchField);

            _nodeListScroll = new ScrollView(ScrollViewMode.Vertical);
            _nodeListScroll.name = "ActNodeList";
            _nodeListScroll.style.flexGrow = 1f;
            _nodeListScroll.style.minHeight = 56f;
            _nodeListScroll.style.backgroundColor = ListColor;
            _nodeListScroll.style.borderTopLeftRadius = 3f;
            _nodeListScroll.style.borderTopRightRadius = 3f;
            _nodeListScroll.style.borderBottomLeftRadius = 3f;
            _nodeListScroll.style.borderBottomRightRadius = 3f;
            AddBorder(_nodeListScroll, new Color(0.27f, 0.3f, 0.35f, 0.7f));
            _nodeListScroll.style.paddingLeft = 4f;
            _nodeListScroll.style.paddingRight = 4f;
            _nodeListScroll.style.paddingTop = 4f;
            _nodeListScroll.style.paddingBottom = 4f;
            _nodeListScroll.RegisterCallback<GeometryChangedEvent>(OnNodeListGeometryChanged);
            _nodeListScroll.contentContainer.RegisterCallback<GeometryChangedEvent>(OnNodeListGeometryChanged);
            panel.Add(_nodeListScroll);

            _nodeLibraryFeedback = new Label();
            _nodeLibraryFeedback.name = "ActNodeLibraryFeedback";
            _nodeLibraryFeedback.style.fontSize = 10f;
            _nodeLibraryFeedback.style.color = MutedColor;
            _nodeLibraryFeedback.style.whiteSpace = WhiteSpace.Normal;
            _nodeLibraryFeedback.style.marginTop = 5f;
            _nodeLibraryFeedback.style.marginBottom = 0f;
            _nodeLibraryFeedback.style.flexShrink = 0f;
            panel.Add(_nodeLibraryFeedback);

            return panel;
        }

        private void RefreshNodeLibrary()
        {
            if (_nodeTabsContainer == null)
            {
                return;
            }

            var categories = ActNodeRegistry.Categories;
            var category = NodeLibraryCategory;
            if (!string.IsNullOrEmpty(category) && !ContainsCategory(categories, category))
            {
                // 注册表里已不存在的分类回退「全部」；搜索词与滚动位置保留。
                _sidebarModel?.SetNodeLibraryCategory(null);
            }

            _nodeTabsContainer.Clear();
            _nodeTabsContainer.Add(MakeNodeTab("全部", null));
            for (var i = 0; i < categories.Count; i++)
            {
                _nodeTabsContainer.Add(MakeNodeTab(categories[i], categories[i]));
            }

            RefreshNodeResults();
        }

        private static bool ContainsCategory(System.Collections.Generic.IReadOnlyList<string> categories, string category)
        {
            for (var i = 0; i < categories.Count; i++)
            {
                if (string.Equals(categories[i], category, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private VisualElement MakeNodeTab(string label, string category)
        {
            var currentCategory = NodeLibraryCategory;
            var isSelected = category == null
                ? string.IsNullOrEmpty(currentCategory)
                : string.Equals(currentCategory, category, StringComparison.Ordinal);
            var button = new Button(() =>
            {
                if (string.Equals(NodeLibraryCategory, category, StringComparison.Ordinal))
                {
                    return;
                }

                _sidebarModel?.SetNodeLibraryCategory(category);
                RefreshNodeLibrary();
            })
            {
                text = label,
                name = "ActNodeTab_" + (category ?? "All"),
                tooltip = category == null ? "显示全部已发现节点" : "只看分类「" + category + "」"
            };
            button.style.fontSize = 10f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 3f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 3f;
            button.style.paddingLeft = 7f;
            button.style.paddingRight = 7f;
            button.style.paddingTop = 2f;
            button.style.paddingBottom = 2f;
            button.style.borderTopLeftRadius = 10f;
            button.style.borderTopRightRadius = 10f;
            button.style.borderBottomLeftRadius = 10f;
            button.style.borderBottomRightRadius = 10f;
            button.style.backgroundColor = isSelected ? new Color(0.2f, 0.42f, 0.68f, 1f) : RowColor;
            button.style.color = isSelected ? Color.white : TitleColor;
            return button;
        }

        private void RefreshNodeResults()
        {
            if (_nodeListScroll == null)
            {
                return;
            }

            var content = _nodeListScroll.contentContainer;
            content.Clear();

            var total = ActNodeRegistry.All.Count;
            var shown = 0;
            var category = NodeLibraryCategory;
            var searchText = NodeLibrarySearchText;
            var query = string.IsNullOrWhiteSpace(searchText) ? string.Empty : searchText.Trim();
            foreach (var descriptor in ActNodeRegistry.Search(category, searchText))
            {
                content.Add(BuildNodeRow(descriptor));
                shown++;
            }

            var filterText = string.IsNullOrEmpty(category) ? "全部" : category;
            _nodeCountLabel.text = shown == total ? total + " 个" : shown + " / " + total + " 个";
            _nodeCountLabel.tooltip = "当前分类：" + filterText + (query.Length > 0 ? " · 搜索：" + query : string.Empty);

            if (shown > 0)
            {
                return;
            }

            var empty = new Label();
            empty.name = "ActNodeEmptyState";
            empty.style.fontSize = 11f;
            empty.style.color = MutedColor;
            empty.style.whiteSpace = WhiteSpace.Normal;
            empty.style.unityTextAlign = TextAnchor.MiddleCenter;
            empty.style.marginTop = 18f;
            empty.style.marginBottom = 18f;
            empty.style.marginLeft = 10f;
            empty.style.marginRight = 10f;
            if (total == 0)
            {
                empty.text = "还没有发现任何带 [ActNode] 的节点。\n在运行时程序集中声明 [Serializable] 的 ActNode 子类并标 [ActNode(分类, 显示名)]，重新编译后会自动出现在这里。";
            }
            else if (query.Length > 0)
            {
                empty.text = "没有匹配“" + query + "”的节点" +
                             (string.IsNullOrEmpty(category) ? "。" : "（当前分类：" + category + "）。") +
                             "\n试试清空搜索、换关键词，或切换到「全部」分类。";
            }
            else
            {
                empty.text = "分类「" + category + "」下没有可用节点。";
            }

            content.Add(empty);
        }

        private VisualElement BuildNodeRow(ActNodeDescriptor descriptor)
        {
            var row = new VisualElement();
            row.name = "ActNodeRow_" + descriptor.DisplayName;
            row.tooltip = descriptor.NodeType.FullName +
                          (string.IsNullOrEmpty(descriptor.Description) ? string.Empty : "\n" + descriptor.Description) +
                          (string.IsNullOrEmpty(descriptor.Keywords) ? string.Empty : "\n关键词：" + descriptor.Keywords) +
                          (descriptor.PlayModeOnly
                              ? "\n" + ActNodeDescriptor.PlayModePreviewText + "：仅 Play 模式执行（EditMode 下只校验，不实例化/不播放）"
                              : string.Empty) +
                          "\n按住拖到时间轴轨道行即可放置；Esc 取消。";
            row.style.paddingLeft = 8f;
            row.style.paddingRight = 8f;
            row.style.paddingTop = 4f;
            row.style.paddingBottom = 4f;
            row.style.marginBottom = 2f;
            row.style.flexDirection = FlexDirection.Column;
            row.style.backgroundColor = RowColor;
            row.style.borderTopLeftRadius = 3f;
            row.style.borderTopRightRadius = 3f;
            row.style.borderBottomLeftRadius = 3f;
            row.style.borderBottomRightRadius = 3f;

            var top = new VisualElement();
            top.style.flexDirection = FlexDirection.Row;
            top.style.alignItems = Align.Center;
            row.Add(top);

            var name = new Label(descriptor.DisplayName);
            name.style.fontSize = 12f;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.color = TitleColor;
            name.style.flexShrink = 1f;
            name.style.overflow = Overflow.Hidden;
            name.style.textOverflow = TextOverflow.Ellipsis;
            top.Add(name);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            top.Add(spacer);

            if (descriptor.PlayModeOnly)
            {
                var playBadge = new Label("仅 Play");
                playBadge.name = "ActNodePlayOnlyBadge";
                playBadge.style.fontSize = 9f;
                playBadge.style.color = WarningColor;
                playBadge.style.marginLeft = 6f;
                playBadge.style.paddingLeft = 4f;
                playBadge.style.paddingRight = 4f;
                playBadge.style.paddingTop = 1f;
                playBadge.style.paddingBottom = 1f;
                playBadge.style.borderTopLeftRadius = 3f;
                playBadge.style.borderTopRightRadius = 3f;
                playBadge.style.borderBottomLeftRadius = 3f;
                playBadge.style.borderBottomRightRadius = 3f;
                playBadge.style.borderLeftWidth = 1f;
                playBadge.style.borderRightWidth = 1f;
                playBadge.style.borderTopWidth = 1f;
                playBadge.style.borderBottomWidth = 1f;
                playBadge.style.borderLeftColor = new Color(1f, 0.76f, 0.36f, 0.55f);
                playBadge.style.borderRightColor = new Color(1f, 0.76f, 0.36f, 0.55f);
                playBadge.style.borderTopColor = new Color(1f, 0.76f, 0.36f, 0.55f);
                playBadge.style.borderBottomColor = new Color(1f, 0.76f, 0.36f, 0.55f);
                top.Add(playBadge);
            }

            var subtitle = new VisualElement();
            subtitle.style.flexDirection = FlexDirection.Row;
            subtitle.style.alignItems = Align.Center;
            var category = new Label(descriptor.Category);
            category.style.fontSize = 9.5f;
            category.style.color = AccentColor;
            subtitle.Add(category);
            var typeLabel = new Label(" · " + descriptor.NodeType.Name);
            typeLabel.style.fontSize = 9.5f;
            typeLabel.style.color = MutedColor;
            typeLabel.style.overflow = Overflow.Hidden;
            typeLabel.style.textOverflow = TextOverflow.Ellipsis;
            subtitle.Add(typeLabel);
            row.Add(subtitle);

            row.RegisterCallback<MouseEnterEvent>(_ => row.style.backgroundColor = RowHoverColor);
            row.RegisterCallback<MouseLeaveEvent>(_ => row.style.backgroundColor = RowColor);
            row.RegisterCallback<PointerDownEvent>(evt => OnNodeRowPointerDown(descriptor, row, evt));

            return row;
        }

        private void OnNodeRowPointerDown(ActNodeDescriptor descriptor, VisualElement row, PointerDownEvent evt)
        {
            if (evt.button != 0 || _session == null)
            {
                return;
            }

            CancelDrag();
            _dragDescriptor = descriptor;
            _dragPointerId = evt.pointerId;
            _dragStartPanel = new Vector2(evt.position.x, evt.position.y);
            _dragCandidate = true;
            _dragActive = false;
            _dragNode = null;
            _libraryDragRow = row;
            evt.StopPropagation();
        }

        private void BeginLibraryDrag(Vector2 panelPosition)
        {
            if (_dragDescriptor == null || _dragNode != null)
            {
                return;
            }

            try
            {
                _dragNode = _dragDescriptor.CreateNode();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActEditor] 无法实例化节点 " + _dragDescriptor.NodeType.FullName + "：" + exception.Message);
                ShowLibraryFeedback("无法创建节点：" + exception.Message, true);
                CancelDrag();
                return;
            }

            _dragActive = true;
            _dragGhost = new VisualElement();
            _dragGhost.name = "ActLibraryDragGhost";
            _dragGhost.pickingMode = PickingMode.Ignore;
            _dragGhost.style.position = Position.Absolute;
            _dragGhost.style.left = 0f;
            _dragGhost.style.top = 0f;
            _dragGhost.style.paddingLeft = 10f;
            _dragGhost.style.paddingRight = 10f;
            _dragGhost.style.paddingTop = 6f;
            _dragGhost.style.paddingBottom = 6f;
            _dragGhost.style.minWidth = 148f;
            _dragGhost.style.maxWidth = 300f;
            _dragGhost.style.backgroundColor = new Color(0.14f, 0.23f, 0.36f, 0.96f);
            _dragGhost.style.borderTopLeftRadius = 4f;
            _dragGhost.style.borderTopRightRadius = 4f;
            _dragGhost.style.borderBottomLeftRadius = 4f;
            _dragGhost.style.borderBottomRightRadius = 4f;
            _dragGhost.style.borderLeftWidth = 1.5f;
            _dragGhost.style.borderRightWidth = 1.5f;
            _dragGhost.style.borderTopWidth = 1.5f;
            _dragGhost.style.borderBottomWidth = 1.5f;

            _dragGhostTitle = new Label("＋ " + _dragDescriptor.DisplayName + "  ·  " + _dragDescriptor.Category);
            _dragGhostTitle.name = "ActLibraryDragTitle";
            _dragGhostTitle.style.fontSize = 11f;
            _dragGhostTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            _dragGhostTitle.style.color = TitleColor;
            _dragGhostTitle.style.whiteSpace = WhiteSpace.Normal;
            _dragGhost.Add(_dragGhostTitle);

            _dragGhostTip = new Label("拖到轨道行上放置");
            _dragGhostTip.name = "ActLibraryDragTip";
            _dragGhostTip.style.fontSize = 10f;
            _dragGhostTip.style.color = MutedColor;
            _dragGhostTip.style.whiteSpace = WhiteSpace.Normal;
            _dragGhostTip.style.marginTop = 2f;
            _dragGhost.Add(_dragGhostTip);

            _overlay.Add(_dragGhost);
            ShowLibraryFeedback("拖动「" + _dragDescriptor.DisplayName + "」到时间轴轨道行；按 Esc 或离开窗口取消。", false);
            UpdateLibraryDrag(panelPosition);
        }

        private void UpdateLibraryDrag(Vector2 panelPosition)
        {
            if (!_dragActive || _dragNode == null)
            {
                return;
            }

            if (_dragGhost != null)
            {
                var rootLocal = rootVisualElement.WorldToLocal(panelPosition);
                _dragGhost.style.left = rootLocal.x + 14f;
                _dragGhost.style.top = rootLocal.y + 16f;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            ActDrop drop;
            if (asset == null || _timelineCanvas == null)
            {
                drop = new ActDrop(-1, 0f, _dragNode.length, "请先打开一个 Act");
            }
            else
            {
                // 主画布位于滚动视图内，WorldToLocal 已得到含滚动的内容坐标；仅允许落在当前可见视口内。
                var canvasLocal = _timelineCanvas.WorldToLocal(panelPosition);
                var scroll = _timelineScroll == null ? Vector2.zero : _timelineScroll.scrollOffset;
                var viewport = new Rect(scroll.x, scroll.y,
                    Mathf.Max(1f, _timelineScroll == null ? _timelineCanvas.layout.width : _timelineScroll.layout.width),
                    Mathf.Max(1f, _timelineScroll == null ? _timelineCanvas.layout.height : _timelineScroll.layout.height));
                drop = ActTimelineEdits.MapDrop(asset, canvasLocal, viewport, scroll,
                    _timelineCanvas.PixelsPerSecond, _timelineCanvas.RowHeight, _dragNode.length,
                    _snapEnabled ? _snapStep : 0f);
            }

            _dropPreview = drop;
            if (_timelineCanvas != null)
            {
                _timelineCanvas.DropPreview = drop;
                _timelineCanvas.Refresh();
            }

            UpdateDragGhost(drop);
        }

        private void UpdateDragGhost(ActDrop drop)
        {
            if (_dragGhost == null || _dragGhostTip == null)
            {
                return;
            }

            if (drop.Allowed)
            {
                _dragGhostTip.text = "松开放置 → 轨道 " + (drop.TrackIndex + 1) + " · " +
                                     drop.Start.ToString("0.00", CultureInfo.InvariantCulture) + " s（时长 " +
                                     drop.Length.ToString("0.00", CultureInfo.InvariantCulture) + " s）";
                _dragGhostTip.style.color = new Color(0.62f, 0.86f, 1f, 1f);
                SetDragGhostAccent(new Color(0.42f, 0.78f, 1f, 1f), new Color(0.14f, 0.23f, 0.36f, 0.96f));
            }
            else
            {
                _dragGhostTip.text = "✗ 无法放置：" + (drop.Error ?? "请拖到轨道行内");
                _dragGhostTip.style.color = new Color(1f, 0.58f, 0.55f, 1f);
                SetDragGhostAccent(new Color(1f, 0.38f, 0.34f, 1f), new Color(0.33f, 0.13f, 0.13f, 0.96f));
            }
        }

        private void SetDragGhostAccent(Color border, Color background)
        {
            if (_dragGhost == null)
            {
                return;
            }

            _dragGhost.style.backgroundColor = background;
            _dragGhost.style.borderLeftColor = border;
            _dragGhost.style.borderRightColor = border;
            _dragGhost.style.borderTopColor = border;
            _dragGhost.style.borderBottomColor = border;
        }

        private void OnRootPointerMove(PointerMoveEvent evt)
        {
            if (!_dragCandidate && !_dragActive)
            {
                return;
            }

            var panelPosition = new Vector2(evt.position.x, evt.position.y);
            if (!_dragActive)
            {
                if ((panelPosition - _dragStartPanel).sqrMagnitude < DragThreshold * DragThreshold)
                {
                    return;
                }

                BeginLibraryDrag(panelPosition);
                return;
            }

            UpdateLibraryDrag(panelPosition);
        }

        private void OnRootPointerUp(PointerUpEvent evt)
        {
            if (!_dragCandidate && !_dragActive)
            {
                return;
            }

            if (!_dragActive)
            {
                var clicked = _dragDescriptor;
                CancelDrag();
                if (clicked != null)
                {
                    ShowLibraryFeedback("按住「" + clicked.DisplayName + "」拖到时间轴轨道行即可放置。", false);
                }

                return;
            }

            var panelPosition = new Vector2(evt.position.x, evt.position.y);
            UpdateLibraryDrag(panelPosition);
            var drop = _dropPreview ?? new ActDrop(-1, 0f, _dragNode.length, "请拖到轨道行内");
            var descriptor = _dragDescriptor;
            var node = _dragNode;
            var asset = _session == null ? null : _session.CurrentAsset;
            var inserted = false;
            var error = drop.Error;
            var newTrackIndex = drop.TrackIndex;
            var newNodeIndex = -1;

            if (asset != null && drop.Allowed && ActTimelineEdits.TryInsert(asset, drop, node, out error))
            {
                inserted = true;
                newNodeIndex = asset.tracks[newTrackIndex].nodes.Count - 1;
            }

            _dragCandidate = false;
            _dragActive = false;
            _dragDescriptor = null;
            _dragNode = null;
            _libraryDragRow = null;
            _dropPreview = null;
            RemoveDragGhost();
            if (_timelineCanvas != null)
            {
                _timelineCanvas.DropPreview = null;
            }

            if (inserted)
            {
                var created = new ActNodeRef(newTrackIndex, newNodeIndex);
                SetSelectionInternal(new[] { created }, created, created);
                _inspectorTimeErrorText = null;
                ShowLibraryFeedback("已添加「" + descriptor.DisplayName + "」到轨道 " + (newTrackIndex + 1) + " · " +
                                    drop.Start.ToString("0.00", CultureInfo.InvariantCulture) + " s。", false);
                ShowTimelineFeedback("已放置「" + descriptor.DisplayName + "」→ 轨道 " + (newTrackIndex + 1) + " · " +
                                     drop.Start.ToString("0.00", CultureInfo.InvariantCulture) + " s（可撤销）", false);
                RefreshEditor(false, true);
            }
            else
            {
                ShowLibraryFeedback("未添加节点，已取消：" + (error ?? "请拖到轨道行内"), true);
                RefreshTimelineCanvasState();
            }
        }

        private void OnRootPointerLeave(PointerLeaveEvent evt)
        {
            if (!_dragCandidate && !_dragActive)
            {
                return;
            }

            CancelDrag();
            ShowLibraryFeedback("已取消拖动（指针离开窗口），未修改资产。", false);
        }

        private void CancelDrag()
        {
            var wasDragging = _dragCandidate || _dragActive;
            _dragCandidate = false;
            _dragActive = false;
            _dragDescriptor = null;
            _dragNode = null;
            _libraryDragRow = null;
            _dropPreview = null;
            RemoveDragGhost();
            if (_timelineCanvas != null)
            {
                _timelineCanvas.DropPreview = null;
                if (wasDragging)
                {
                    _timelineCanvas.Refresh();
                }
            }
        }

        private void RemoveDragGhost()
        {
            if (_dragGhost != null)
            {
                _dragGhost.RemoveFromHierarchy();
                _dragGhost = null;
                _dragGhostTitle = null;
                _dragGhostTip = null;
            }
        }

        private void ShowLibraryFeedback(string message, bool isError)
        {
            if (_nodeLibraryFeedback == null)
            {
                return;
            }

            _nodeLibraryFeedback.text = message ?? string.Empty;
            _nodeLibraryFeedback.style.color = isError ? DangerColor : MutedColor;
        }

        private void RefreshNodeLibraryFeedback()
        {
            if (_nodeLibraryFeedback == null)
            {
                return;
            }

            _nodeLibraryFeedback.text = string.Empty;
            _nodeLibraryFeedback.style.color = MutedColor;
        }
    }
}
