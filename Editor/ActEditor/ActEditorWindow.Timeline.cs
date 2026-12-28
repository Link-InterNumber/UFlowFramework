using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 中间时间轴：固定刻度尺 + 固定轨道头列 + 可纵横滚动的主画布；刻度尺擦洗、Ctrl+滚轮锚定缩放、
    /// 滚轮纵向滚动、Shift+滚轮/横向滚动条/Middle-drag 平移、单选/多选/范围/框选、拖动/拉边/方向键微移、
    /// 吸附与指示、撤销与反馈。所有时间计算在 <see cref="ActDragEvaluator"/> 等纯逻辑里，这里只做事件绑定与绘制状态同步。
    /// </summary>
    public sealed partial class ActEditorWindow
    {
        private static readonly Color TrackHeaderBackground = new Color(0.135f, 0.15f, 0.18f, 1f);
        private static readonly Color TrackHeaderSelected = new Color(0.16f, 0.25f, 0.36f, 1f);
        private const string SessionZoomKey = "UFlow.ActEditor.Zoom";
        private const string SessionSnapEnabledKey = "UFlow.ActEditor.SnapEnabled";
        private const string SessionSnapStepKey = "UFlow.ActEditor.SnapStep";
        private const float TimelineDragThreshold = 3f;

        private ActTimelineCanvas _timelineCanvas;
        private ActTimelineRulerCanvas _rulerCanvas;
        private ScrollView _timelineScroll;
        private ScrollView _rulerScroll;
        private ScrollView _trackHeaderScroll;
        private VisualElement _trackHeaderColumn;
        private readonly List<VisualElement> _trackHeaderRows = new List<VisualElement>();
        private readonly List<VisualElement> _trackHeaderColorBars = new List<VisualElement>();
        private Label _playheadLabel;
        private Label _timelineFeedbackLabel;
        private Button _addTrackButton;
        private Button _deleteTrackButton;
        private Button _zoomInButton;
        private Button _zoomOutButton;
        private Button _zoomResetButton;
        private Label _zoomLabel;
        private Toggle _snapToggle;
        private FloatField _snapStepField;
        private VisualElement _trackDeletePrompt;
        private Label _trackDeletePromptLabel;
        private Label _timelineFooterLabel;
        private int _pendingDeleteTrack = -1;

        private float _pixelsPerSecond = ActTimelineViewport.DefaultPixelsPerSecond;
        private bool _snapEnabled = true;
        private float _snapStep = ActSnapEngine.DefaultStep;
        private float _contentSeconds = ActTimelineViewport.MinContentSeconds;
        private bool _syncingScroll;
        private Vector2 _pendingScroll;
        private bool _hasPendingScroll;
        private int _pendingScrollAttempts;

        private bool _scrubActive;
        private int _scrubPointerId = -1;
        private bool _panActive;
        private int _panPointerId = -1;
        private Vector2 _panStartPanel;
        private Vector2 _panStartScroll;
        private bool _marqueePointerDown;
        private bool _marqueeActive;
        private int _marqueePointerId = -1;
        private Vector2 _marqueeStartCanvas;
        private bool _marqueeAdditive;
        private float _blankClickTime;
        private bool _nodeDragPointerDown;
        private bool _nodeDragStarted;
        private int _nodeDragPointerId = -1;
        private Vector2 _nodeDragStartPanel;
        private float _nodeDragPressTime;
        private ActDragMode _nodeDragMode;
        private ActNodeRef _nodeDragPressedRef;
        private bool _nodeDragPressedWasSelected;
        private ActDragSession _nodeDragSession;
        private bool _pointerCaptureOutHandling;
        private bool _releasingTimelinePointer;
        private VisualElement _rootHost;

        // ------------------------------------------------------------------ build

        private VisualElement BuildTimeline()
        {
            var panel = new VisualElement();
            panel.name = "ActTimelinePanel";
            panel.style.flexGrow = 1f;
            panel.style.flexShrink = 1f;
            panel.style.minWidth = 260f;
            panel.style.minHeight = 0f;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.marginLeft = 8f;
            panel.style.marginRight = 8f;
            panel.style.marginBottom = 8f;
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

            var header = new VisualElement();
            header.name = "ActTimelineHeader";
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.marginBottom = 5f;
            header.style.flexWrap = Wrap.Wrap;

            var headingLabel = new Label("时间轴");
            headingLabel.style.fontSize = 11f;
            headingLabel.style.letterSpacing = 1f;
            headingLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            headingLabel.style.color = MutedColor;
            headingLabel.style.marginRight = 10f;
            header.Add(headingLabel);

            _playheadLabel = new Label("播放头 0.00 s / 总时长 0.00 s");
            _playheadLabel.name = "ActPlayheadLabel";
            _playheadLabel.style.fontSize = 10f;
            _playheadLabel.style.color = MutedColor;
            _playheadLabel.style.marginRight = 10f;
            header.Add(_playheadLabel);

            // 吸附：开关 + 步长。
            _snapToggle = new Toggle("吸附") { name = "ActSnapToggle", value = _snapEnabled };
            _snapToggle.tooltip = "吸附开关：开启后拖动/拉边吸附到网格、其他节点边界、播放头与 0；方向键微移使用同一步长。";
            _snapToggle.style.marginLeft = 0f;
            _snapToggle.style.marginRight = 4f;
            _snapToggle.style.marginTop = 0f;
            _snapToggle.style.marginBottom = 0f;
            _snapToggle.style.fontSize = 10f;
            _snapToggle.RegisterValueChangedCallback(OnSnapToggleChanged);
            header.Add(_snapToggle);

            var stepCaption = new Label("步长");
            stepCaption.style.fontSize = 10f;
            stepCaption.style.color = MutedColor;
            stepCaption.style.marginRight = 2f;
            header.Add(stepCaption);

            _snapStepField = new FloatField { name = "ActSnapStepField", value = _snapStep, isDelayed = true };
            _snapStepField.tooltip = "吸附步长（秒），范围 0.001–10；回车或失去焦点提交。默认 0.1 s。";
            _snapStepField.style.width = 58f;
            _snapStepField.style.marginLeft = 0f;
            _snapStepField.style.marginRight = 8f;
            _snapStepField.style.marginTop = 0f;
            _snapStepField.style.marginBottom = 0f;
            _snapStepField.style.fontSize = 10f;
            _snapStepField.RegisterValueChangedCallback(OnSnapStepChanged);
            header.Add(_snapStepField);

            // 缩放控件。
            _zoomOutButton = new Button(() => ZoomBySteps(-1)) { text = "−", name = "ActZoomOutButton", tooltip = "缩小时间轴（每步 ×0.8）" };
            StyleSmallButton(_zoomOutButton);
            _zoomOutButton.style.width = 22f;
            _zoomOutButton.style.paddingLeft = 0f;
            _zoomOutButton.style.paddingRight = 0f;
            header.Add(_zoomOutButton);

            _zoomLabel = new Label("100 px/s");
            _zoomLabel.name = "ActZoomLabel";
            _zoomLabel.style.fontSize = 10f;
            _zoomLabel.style.color = MutedColor;
            _zoomLabel.style.width = 62f;
            _zoomLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _zoomLabel.tooltip = "当前缩放：像素/秒。Ctrl+滚轮以指针时间为中心缩放；也可用两侧按钮或「重置」。";
            header.Add(_zoomLabel);

            _zoomInButton = new Button(() => ZoomBySteps(1)) { text = "+", name = "ActZoomInButton", tooltip = "放大时间轴（每步 ×1.25）" };
            StyleSmallButton(_zoomInButton);
            _zoomInButton.style.width = 22f;
            _zoomInButton.style.paddingLeft = 0f;
            _zoomInButton.style.paddingRight = 0f;
            header.Add(_zoomInButton);

            _zoomResetButton = new Button(() => ResetZoom()) { text = "重置", name = "ActZoomResetButton", tooltip = "重置缩放到 100 px/s" };
            StyleSmallButton(_zoomResetButton);
            header.Add(_zoomResetButton);

            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            spacer.style.minWidth = 6f;
            header.Add(spacer);

            _addTrackButton = new Button(OnAddTrackClicked) { text = "+ 轨道", name = "ActAddTrackButton", tooltip = "在末尾添加一条空轨道（可撤销）" };
            StyleSmallButton(_addTrackButton);
            header.Add(_addTrackButton);

            _deleteTrackButton = new Button(() => RequestDeleteTrack(_selectedTrack))
            {
                text = "删除轨道", name = "ActDeleteTrackButton", tooltip = "删除当前选中的轨道（有确认，可撤销）"
            };
            StyleSmallButton(_deleteTrackButton);
            header.Add(_deleteTrackButton);

            panel.Add(header);

            _trackDeletePrompt = new VisualElement();
            _trackDeletePrompt.name = "ActTrackDeletePrompt";
            _trackDeletePrompt.style.flexDirection = FlexDirection.Row;
            _trackDeletePrompt.style.alignItems = Align.Center;
            _trackDeletePrompt.style.flexWrap = Wrap.Wrap;
            _trackDeletePrompt.style.paddingLeft = 8f;
            _trackDeletePrompt.style.paddingRight = 8f;
            _trackDeletePrompt.style.paddingTop = 4f;
            _trackDeletePrompt.style.paddingBottom = 4f;
            _trackDeletePrompt.style.marginBottom = 4f;
            _trackDeletePrompt.style.backgroundColor = new Color(0.32f, 0.14f, 0.13f, 0.9f);
            _trackDeletePrompt.style.borderTopLeftRadius = 3f;
            _trackDeletePrompt.style.borderTopRightRadius = 3f;
            _trackDeletePrompt.style.borderBottomLeftRadius = 3f;
            _trackDeletePrompt.style.borderBottomRightRadius = 3f;
            _trackDeletePrompt.style.display = DisplayStyle.None;

            _trackDeletePromptLabel = new Label();
            _trackDeletePromptLabel.name = "ActTrackDeletePromptLabel";
            _trackDeletePromptLabel.style.fontSize = 11f;
            _trackDeletePromptLabel.style.color = new Color(1f, 0.86f, 0.84f, 1f);
            _trackDeletePromptLabel.style.whiteSpace = WhiteSpace.Normal;
            _trackDeletePromptLabel.style.flexShrink = 1f;
            _trackDeletePrompt.Add(_trackDeletePromptLabel);

            var confirmDelete = new Button(ConfirmDeleteTrack) { text = "确认删除", name = "ActConfirmDeleteTrackButton" };
            StyleSmallButton(confirmDelete);
            confirmDelete.style.marginLeft = 8f;
            _trackDeletePrompt.Add(confirmDelete);

            var cancelDelete = new Button(HideTrackDeletePrompt) { text = "取消", name = "ActCancelDeleteTrackButton" };
            StyleSmallButton(cancelDelete);
            _trackDeletePrompt.Add(cancelDelete);
            panel.Add(_trackDeletePrompt);

            // 手势即时反馈（拖动/拉边/吸附/钳制/取消/复制粘贴等）。
            _timelineFeedbackLabel = new Label();
            _timelineFeedbackLabel.name = "ActTimelineFeedback";
            _timelineFeedbackLabel.style.fontSize = 10.5f;
            _timelineFeedbackLabel.style.color = MutedColor;
            _timelineFeedbackLabel.style.whiteSpace = WhiteSpace.Normal;
            _timelineFeedbackLabel.style.marginBottom = 4f;
            _timelineFeedbackLabel.style.minHeight = 14f;
            panel.Add(_timelineFeedbackLabel);

            panel.Add(BuildTimelineBody());

            _timelineFooterLabel = new Label();
            _timelineFooterLabel.name = "ActTimelineFooter";
            _timelineFooterLabel.style.fontSize = 10f;
            _timelineFooterLabel.style.color = MutedColor;
            _timelineFooterLabel.style.whiteSpace = WhiteSpace.Normal;
            _timelineFooterLabel.style.marginTop = 6f;
            panel.Add(_timelineFooterLabel);

            return panel;
        }

        private VisualElement BuildTimelineBody()
        {
            var body = new VisualElement();
            body.name = "ActTimelineBody";
            body.style.flexDirection = FlexDirection.Column;
            body.style.flexGrow = 1f;
            // 轨道多时内容高度会超过窗口：必须允许整条高度链收缩，否则 ScrollView 会被内容撑高而不是内部滚动。
            body.style.flexShrink = 1f;
            body.style.minHeight = ActTimelineLayout.MinRowsHeight;
            body.style.backgroundColor = new Color(0.075f, 0.085f, 0.105f, 1f);
            body.style.borderTopLeftRadius = 3f;
            body.style.borderTopRightRadius = 3f;
            body.style.borderBottomLeftRadius = 3f;
            body.style.borderBottomRightRadius = 3f;
            AddBorder(body, new Color(0.27f, 0.3f, 0.35f, 0.7f));

            // 固定刻度尺行。
            var rulerRow = new VisualElement();
            rulerRow.name = "ActTimelineRulerRow";
            rulerRow.style.flexDirection = FlexDirection.Row;
            rulerRow.style.height = ActTimelineLayout.RulerHeight;
            rulerRow.style.minHeight = ActTimelineLayout.RulerHeight;
            rulerRow.style.flexShrink = 0f;
            rulerRow.style.backgroundColor = new Color(0.105f, 0.12f, 0.15f, 1f);
            body.Add(rulerRow);

            var rulerCorner = new VisualElement();
            rulerCorner.name = "ActTimelineRulerCorner";
            rulerCorner.style.width = ActTimelineLayout.TrackHeaderWidth;
            rulerCorner.style.minWidth = ActTimelineLayout.TrackHeaderWidth;
            rulerCorner.style.maxWidth = ActTimelineLayout.TrackHeaderWidth;
            rulerCorner.style.flexShrink = 0f;
            rulerCorner.style.height = ActTimelineLayout.RulerHeight;
            rulerCorner.style.justifyContent = Justify.Center;
            rulerCorner.style.paddingLeft = 8f;
            rulerCorner.style.backgroundColor = new Color(0.11f, 0.125f, 0.15f, 1f);
            rulerCorner.style.borderRightWidth = 1f;
            rulerCorner.style.borderRightColor = new Color(0.24f, 0.27f, 0.33f, 0.75f);
            rulerCorner.style.borderBottomWidth = 1f;
            rulerCorner.style.borderBottomColor = new Color(0.24f, 0.27f, 0.33f, 0.75f);
            var cornerLabel = new Label("轨道 / 秒");
            cornerLabel.style.fontSize = 9.5f;
            cornerLabel.style.color = MutedColor;
            cornerLabel.style.letterSpacing = 0.5f;
            rulerCorner.Add(cornerLabel);
            rulerRow.Add(rulerCorner);

            _rulerScroll = new ScrollView(ScrollViewMode.Horizontal);
            _rulerScroll.name = "ActTimelineRulerScroll";
            _rulerScroll.style.flexGrow = 1f;
            _rulerScroll.style.flexShrink = 1f;
            _rulerScroll.style.height = ActTimelineLayout.RulerHeight;
            _rulerScroll.style.minHeight = ActTimelineLayout.RulerHeight;
            _rulerScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _rulerScroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            _rulerScroll.mouseWheelScrollSize = 0f;
            ResetScrollViewChrome(_rulerScroll);
            _rulerCanvas = new ActTimelineRulerCanvas();
            _rulerCanvas.style.height = ActTimelineLayout.RulerHeight;
            _rulerCanvas.style.minHeight = ActTimelineLayout.RulerHeight;
            _rulerCanvas.style.flexShrink = 0f;
            _rulerCanvas.SetEnabled(true);
            _rulerScroll.Add(_rulerCanvas);
            rulerRow.Add(_rulerScroll);

            // 轨道行：左侧固定轨道头列（仅纵向滚动）+ 右侧主画布（纵横滚动）。
            var rowsRow = new VisualElement();
            rowsRow.name = "ActTimelineRows";
            rowsRow.style.flexDirection = FlexDirection.Row;
            rowsRow.style.flexGrow = 1f;
            rowsRow.style.flexShrink = 1f;
            rowsRow.style.minHeight = 0f;
            body.Add(rowsRow);

            var headerViewport = new VisualElement();
            headerViewport.name = "ActTrackHeaderViewport";
            headerViewport.style.width = ActTimelineLayout.TrackHeaderWidth;
            headerViewport.style.minWidth = ActTimelineLayout.TrackHeaderWidth;
            headerViewport.style.maxWidth = ActTimelineLayout.TrackHeaderWidth;
            headerViewport.style.flexShrink = 0f;
            headerViewport.style.overflow = Overflow.Hidden;
            headerViewport.style.backgroundColor = new Color(0.11f, 0.125f, 0.15f, 1f);
            headerViewport.style.borderRightWidth = 1f;
            headerViewport.style.borderRightColor = new Color(0.24f, 0.27f, 0.33f, 0.75f);
            headerViewport.style.minHeight = 0f;
            rowsRow.Add(headerViewport);

            _trackHeaderScroll = new ScrollView(ScrollViewMode.Vertical);
            _trackHeaderScroll.name = "ActTrackHeaderScroll";
            _trackHeaderScroll.style.flexGrow = 1f;
            _trackHeaderScroll.style.minHeight = 0f;
            _trackHeaderScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _trackHeaderScroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            _trackHeaderScroll.mouseWheelScrollSize = 0f;
            ResetScrollViewChrome(_trackHeaderScroll);
            _trackHeaderColumn = new VisualElement();
            _trackHeaderColumn.name = "ActTrackHeaders";
            _trackHeaderColumn.style.flexDirection = FlexDirection.Column;
            _trackHeaderColumn.style.width = ActTimelineLayout.TrackHeaderWidth;
            _trackHeaderColumn.style.flexShrink = 0f;
            _trackHeaderScroll.Add(_trackHeaderColumn);
            headerViewport.Add(_trackHeaderScroll);

            _timelineScroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
            _timelineScroll.name = "ActTimelineScroll";
            _timelineScroll.style.flexGrow = 1f;
            _timelineScroll.style.flexShrink = 1f;
            _timelineScroll.style.minHeight = 0f;
            _timelineScroll.style.minWidth = 0f;
            _timelineScroll.style.backgroundColor = new Color(0.075f, 0.085f, 0.105f, 1f);
            _timelineScroll.horizontalScrollerVisibility = ScrollerVisibility.Auto;
            _timelineScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _timelineScroll.mouseWheelScrollSize = 0f;
            ResetScrollViewChrome(_timelineScroll);
            _timelineCanvas = new ActTimelineCanvas();
            _timelineCanvas.style.flexShrink = 0f;
            _timelineCanvas.style.height = 200f;
            _timelineCanvas.style.width = 600f;
            _timelineScroll.Add(_timelineCanvas);
            rowsRow.Add(_timelineScroll);

            return body;
        }

        private static void ResetScrollViewChrome(ScrollView scroll)
        {
            if (scroll == null)
            {
                return;
            }

            scroll.style.marginLeft = 0f;
            scroll.style.marginRight = 0f;
            scroll.style.marginTop = 0f;
            scroll.style.marginBottom = 0f;
            scroll.style.paddingLeft = 0f;
            scroll.style.paddingRight = 0f;
            scroll.style.paddingTop = 0f;
            scroll.style.paddingBottom = 0f;
            scroll.contentContainer.style.marginLeft = 0f;
            scroll.contentContainer.style.marginRight = 0f;
            scroll.contentContainer.style.marginTop = 0f;
            scroll.contentContainer.style.marginBottom = 0f;
            scroll.contentContainer.style.paddingLeft = 0f;
            scroll.contentContainer.style.paddingRight = 0f;
            scroll.contentContainer.style.paddingTop = 0f;
            scroll.contentContainer.style.paddingBottom = 0f;
        }

        private void RegisterTimelineCallbacks()
        {
            if (_timelineCanvas == null || rootVisualElement == null)
            {
                return;
            }

            _timelineCanvas.RegisterCallback<PointerDownEvent>(OnTimelinePointerDown);
            _rulerCanvas.RegisterCallback<PointerDownEvent>(OnRulerPointerDown);
            rootVisualElement.RegisterCallback<PointerMoveEvent>(OnTimelinePointerMove);
            rootVisualElement.RegisterCallback<PointerUpEvent>(OnTimelinePointerUp);
            rootVisualElement.RegisterCallback<PointerCaptureOutEvent>(OnTimelinePointerCaptureOut);

            _timelineScroll.RegisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);
            _rulerScroll.RegisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);
            _trackHeaderScroll.RegisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);

            _timelineScroll.horizontalScroller.valueChanged += OnHorizontalScrollerChanged;
            _timelineScroll.verticalScroller.valueChanged += OnVerticalScrollerChanged;
            _timelineCanvas.RegisterCallback<GeometryChangedEvent>(OnTimelineCanvasGeometryChanged);
            _rulerCanvas.RegisterCallback<GeometryChangedEvent>(OnRulerCanvasGeometryChanged);
        }

        private void UnregisterTimelineCallbacks()
        {
            if (_timelineCanvas != null)
            {
                _timelineCanvas.UnregisterCallback<PointerDownEvent>(OnTimelinePointerDown);
                _timelineCanvas.UnregisterCallback<GeometryChangedEvent>(OnTimelineCanvasGeometryChanged);
            }

            if (_rulerCanvas != null)
            {
                _rulerCanvas.UnregisterCallback<PointerDownEvent>(OnRulerPointerDown);
                _rulerCanvas.UnregisterCallback<GeometryChangedEvent>(OnRulerCanvasGeometryChanged);
            }

            if (rootVisualElement != null)
            {
                rootVisualElement.UnregisterCallback<PointerMoveEvent>(OnTimelinePointerMove);
                rootVisualElement.UnregisterCallback<PointerUpEvent>(OnTimelinePointerUp);
                rootVisualElement.UnregisterCallback<PointerCaptureOutEvent>(OnTimelinePointerCaptureOut);
            }

            if (_timelineScroll != null)
            {
                _timelineScroll.UnregisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);
                _timelineScroll.horizontalScroller.valueChanged -= OnHorizontalScrollerChanged;
                _timelineScroll.verticalScroller.valueChanged -= OnVerticalScrollerChanged;
            }

            if (_rulerScroll != null)
            {
                _rulerScroll.UnregisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);
            }

            if (_trackHeaderScroll != null)
            {
                _trackHeaderScroll.UnregisterCallback<WheelEvent>(OnTimelineWheel, TrickleDown.TrickleDown);
            }
        }

        // ------------------------------------------------------------------ scroll sync

        private void OnHorizontalScrollerChanged(float value)
        {
            if (_syncingScroll)
            {
                return;
            }

            _syncingScroll = true;
            if (_rulerScroll != null)
            {
                _rulerScroll.scrollOffset = new Vector2(value, 0f);
            }

            _syncingScroll = false;
        }

        private void OnVerticalScrollerChanged(float value)
        {
            if (_syncingScroll)
            {
                return;
            }

            _syncingScroll = true;
            if (_trackHeaderScroll != null)
            {
                _trackHeaderScroll.scrollOffset = new Vector2(0f, value);
            }

            _syncingScroll = false;
        }

        private void OnTimelineCanvasGeometryChanged(GeometryChangedEvent evt)
        {
            if (_hasPendingScroll)
            {
                // 画布宽度变化会先触发本事件；ScrollView 的滚动范围可能尚未刷新，这里只尝试一次，
                // 未真正生效时由 ApplyPendingScrollIfNeeded 在后续帧重试，保证锚定缩放生效。
                ApplyPendingScrollIfNeeded();
            }

            SyncRulerScroll();
            SyncHeaderScroll();
        }

        private void OnRulerCanvasGeometryChanged(GeometryChangedEvent evt)
        {
            SyncRulerScroll();
        }

        private void SyncRulerScroll()
        {
            if (_syncingScroll || _timelineScroll == null || _rulerScroll == null)
            {
                return;
            }

            _syncingScroll = true;
            _rulerScroll.scrollOffset = new Vector2(_timelineScroll.scrollOffset.x, 0f);
            _syncingScroll = false;
        }

        private void SyncHeaderScroll()
        {
            if (_syncingScroll || _timelineScroll == null || _trackHeaderScroll == null)
            {
                return;
            }

            _syncingScroll = true;
            _trackHeaderScroll.scrollOffset = new Vector2(0f, _timelineScroll.scrollOffset.y);
            _syncingScroll = false;
        }

        /// <summary>直接设置三处滚动偏移（不钳制，调用方已计算目标值）。Sets scroll offsets on all three panes.</summary>
        private void ApplyScrollRaw(Vector2 offset)
        {
            _syncingScroll = true;
            if (_timelineScroll != null)
            {
                _timelineScroll.scrollOffset = offset;
            }

            if (_rulerScroll != null)
            {
                _rulerScroll.scrollOffset = new Vector2(offset.x, 0f);
            }

            if (_trackHeaderScroll != null)
            {
                _trackHeaderScroll.scrollOffset = new Vector2(0f, offset.y);
            }

            _syncingScroll = false;
        }

        /// <summary>
        /// 按内容/视口尺寸钳制并应用滚动；新内容宽度要等本轮布局结束 ScrollView 才更新滚动范围，
        /// 因此记录待应用值并在后续帧重试，直到实际滚动偏移与目标一致。
        /// </summary>
        private void ApplyScrollTarget(Vector2 target, float contentWidth, float contentHeight)
        {
            if (_timelineScroll == null)
            {
                return;
            }

            var viewportWidth = _timelineScroll.layout.width;
            var viewportHeight = _timelineScroll.layout.height;
            var clamped = new Vector2(
                ActTimelineViewport.ClampScroll(target.x, contentWidth, viewportWidth),
                ActTimelineViewport.ClampScroll(target.y, contentHeight, viewportHeight));
            ApplyScrollRaw(clamped);
            _pendingScroll = clamped;
            _hasPendingScroll = true;
            _pendingScrollAttempts = 0;
            SchedulePendingScroll(0);
        }

        private void SchedulePendingScroll(long delayMs)
        {
            if (_timelineCanvas != null)
            {
                _timelineCanvas.schedule.Execute(ApplyPendingScrollIfNeeded).ExecuteLater(delayMs);
            }
        }

        private void ApplyPendingScrollIfNeeded()
        {
            if (!_hasPendingScroll || _timelineScroll == null)
            {
                return;
            }

            var actual = _timelineScroll.scrollOffset;
            if (Mathf.Abs(actual.x - _pendingScroll.x) < 0.5f && Mathf.Abs(actual.y - _pendingScroll.y) < 0.5f)
            {
                _hasPendingScroll = false;
                return;
            }

            ApplyScrollRaw(_pendingScroll);
            actual = _timelineScroll.scrollOffset;
            _pendingScrollAttempts++;
            if ((Mathf.Abs(actual.x - _pendingScroll.x) < 0.5f && Mathf.Abs(actual.y - _pendingScroll.y) < 0.5f) ||
                _pendingScrollAttempts >= 8)
            {
                _hasPendingScroll = false;
                return;
            }

            SchedulePendingScroll(16);
        }

        private void ResetTimelineScroll()
        {
            _hasPendingScroll = false;
            _pendingScrollAttempts = 0;
            _pendingScroll = Vector2.zero;
            ApplyScrollRaw(Vector2.zero);
        }

        // ------------------------------------------------------------------ zoom

        private void OnZoomOutClicked()
        {
            ZoomBySteps(-1);
        }

        private void OnZoomInClicked()
        {
            ZoomBySteps(1);
        }

        /// <summary>以播放头（若可见）或视口中心为锚点按步长缩放。</summary>
        private void ZoomBySteps(int steps)
        {
            ApplyZoom(ActTimelineViewport.ZoomBySteps(_pixelsPerSecond, steps));
        }

        private void ResetZoom()
        {
            ApplyZoom(ActTimelineViewport.DefaultPixelsPerSecond);
        }

        private void ApplyZoom(float newPixelsPerSecond)
        {
            if (_timelineScroll == null || _timelineCanvas == null)
            {
                return;
            }

            var oldPps = _pixelsPerSecond;
            newPixelsPerSecond = ActTimelineViewport.ClampPixelsPerSecond(newPixelsPerSecond);
            if (Mathf.Approximately(oldPps, newPixelsPerSecond))
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            var duration = asset == null ? 0f : asset.Duration;
            var newContentSeconds = ActTimelineViewport.ContentSeconds(duration, _playheadTime);
            var newContentWidth = Mathf.Max(ActTimelineLayout.MinCanvasWidth, newContentSeconds * newPixelsPerSecond);
            var viewportWidth = Mathf.Max(1f, _timelineScroll.layout.width);
            var scroll = _timelineScroll.scrollOffset;
            var playheadViewportX = Mathf.Clamp(_playheadTime * oldPps - scroll.x, 0f, viewportWidth);
            var newScrollX = ActTimelineViewport.ZoomAnchorScroll(playheadViewportX, scroll.x, oldPps, newPixelsPerSecond);
            _pixelsPerSecond = newPixelsPerSecond;
            RefreshTimeline(false);
            ApplyScrollTarget(new Vector2(newScrollX, scroll.y), newContentWidth, _timelineCanvas.layout.height);
            RefreshTimelineCanvasState();
            SaveTimelineViewState();
            ShowTimelineFeedback("缩放 " + Mathf.RoundToInt(_pixelsPerSecond) + " px/s（以播放头为锚保持位置）", false);
        }

        /// <summary>Ctrl/Cmd+滚轮：以指针所在时间为锚缩放，缩放前后指针下的时间保持不变。</summary>
        private void ZoomAtPanelPoint(float wheelDeltaY, Vector2 panelPos)
        {
            if (_timelineScroll == null || _timelineCanvas == null)
            {
                return;
            }

            var oldPps = _pixelsPerSecond;
            var newPps = ActTimelineViewport.ZoomByWheel(oldPps, wheelDeltaY);
            if (Mathf.Approximately(oldPps, newPps))
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            var duration = asset == null ? 0f : asset.Duration;
            var scroll = _timelineScroll.scrollOffset;
            var canvasLocal = _timelineCanvas.WorldToLocal(panelPos);
            var pointerViewportX = canvasLocal.x - scroll.x;
            var anchorTime = (scroll.x + pointerViewportX) / oldPps;
            var newContentSeconds = ActTimelineViewport.ContentSeconds(duration, _playheadTime);
            var newContentWidth = Mathf.Max(ActTimelineLayout.MinCanvasWidth, newContentSeconds * newPps);
            var newScrollX = ActTimelineViewport.ZoomAnchorScroll(pointerViewportX, scroll.x, oldPps, newPps);
            _pixelsPerSecond = newPps;
            RefreshTimeline(false);
            ApplyScrollTarget(new Vector2(newScrollX, scroll.y), newContentWidth, _timelineCanvas.layout.height);
            UpdateZoomLabel();
            ShowTimelineFeedback("缩放 " + Mathf.RoundToInt(_pixelsPerSecond) + " px/s · 锚点 " +
                                 Mathf.Clamp(anchorTime, 0f, newContentSeconds).ToString("0.00", CultureInfo.InvariantCulture) + " s（指针下时间保持）", false);
            SaveTimelineViewState();
        }

        private void UpdateZoomLabel()
        {
            if (_zoomLabel != null)
            {
                _zoomLabel.text = Mathf.RoundToInt(_pixelsPerSecond) + " px/s";
            }
        }

        private void SaveTimelineViewState()
        {
            SessionState.SetFloat(SessionZoomKey, _pixelsPerSecond);
            SessionState.SetBool(SessionSnapEnabledKey, _snapEnabled);
            SessionState.SetFloat(SessionSnapStepKey, _snapStep);
        }

        private void RestoreTimelineViewState()
        {
            _pixelsPerSecond = ActTimelineViewport.ClampPixelsPerSecond(SessionState.GetFloat(SessionZoomKey, ActTimelineViewport.DefaultPixelsPerSecond));
            _snapEnabled = SessionState.GetBool(SessionSnapEnabledKey, true);
            var step = SessionState.GetFloat(SessionSnapStepKey, ActSnapEngine.DefaultStep);
            _snapStep = step > 0f && !float.IsInfinity(step) && !float.IsNaN(step) ? ActSnapEngine.SanitizeStep(step) : ActSnapEngine.DefaultStep;
        }

        // ------------------------------------------------------------------ snap controls

        private void OnSnapToggleChanged(ChangeEvent<bool> evt)
        {
            _snapEnabled = evt.newValue;
            SaveTimelineViewState();
            RefreshTimelineCanvasState();
            ShowTimelineFeedback(_snapEnabled ? "吸附已开启 · 步长 " + FormatStep(_snapStep) + " s" : "吸附已关闭", false);
        }

        private void OnSnapStepChanged(ChangeEvent<float> evt)
        {
            var value = evt.newValue;
            if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
            {
                ShowTimelineFeedback("吸附步长无效：须为 0.001–10 之间的秒数，已恢复为 " + FormatStep(_snapStep) + " s。", true);
                _snapStepField.SetValueWithoutNotify(_snapStep);
                return;
            }

            var sanitized = ActSnapEngine.SanitizeStep(value);
            if (Mathf.Abs(sanitized - value) > 1e-6f)
            {
                ShowTimelineFeedback("吸附步长已钳制到 " + FormatStep(sanitized) + " s（允许 0.001–10）。", true);
            }
            else
            {
                ShowTimelineFeedback("吸附步长 = " + FormatStep(sanitized) + " s（方向键与 Shift 微移同用此步长）", false);
            }

            _snapStep = sanitized;
            _snapStepField.SetValueWithoutNotify(sanitized);
            SaveTimelineViewState();
            RefreshTimelineCanvasState();
        }

        private static string FormatStep(float step)
        {
            return step.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ timeline refresh

        private void RefreshTimeline(bool rebuildHeaders)
        {
            if (_timelineCanvas == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            var trackCount = asset == null || asset.tracks == null ? 0 : asset.tracks.Count;
            var pps = ActTimelineViewport.ClampPixelsPerSecond(_pixelsPerSecond);
            _pixelsPerSecond = pps;
            var duration = asset == null ? 0f : asset.Duration;
            _contentSeconds = ActTimelineViewport.ContentSeconds(duration, _playheadTime);
            var contentWidth = Mathf.Max(ActTimelineLayout.MinCanvasWidth, _contentSeconds * pps);
            var canvasHeight = Mathf.Max(trackCount, 1) * ActTimelineLayout.RowHeight + ActTimelineLayout.BottomPadding;

            _timelineCanvas.Asset = asset;
            _timelineCanvas.PixelsPerSecond = pps;
            _timelineCanvas.RowHeight = ActTimelineLayout.RowHeight;
            _timelineCanvas.PlayheadTime = _playheadTime;
            _timelineCanvas.SnapEnabled = _snapEnabled;
            _timelineCanvas.SnapStep = _snapStep;
            _timelineCanvas.DropPreview = _dropPreview;
            _timelineCanvas.SetSelection(_selection);
            _timelineCanvas.EmptyMessage = asset == null
                ? "未打开 Act：在左侧文件列表中点选或新建一个 Act。"
                : "还没有轨道。点击上方「+ 轨道」添加轨道，再从节点库拖入节点。";
            _timelineCanvas.style.width = contentWidth;
            _timelineCanvas.style.minWidth = contentWidth;
            _timelineCanvas.style.height = canvasHeight;
            _timelineCanvas.style.minHeight = canvasHeight;

            _rulerCanvas.PixelsPerSecond = pps;
            _rulerCanvas.PlayheadTime = _playheadTime;
            _rulerCanvas.style.width = contentWidth;
            _rulerCanvas.style.minWidth = contentWidth;
            _rulerCanvas.style.height = ActTimelineLayout.RulerHeight;

            if (rebuildHeaders || _trackHeaderRows.Count != trackCount)
            {
                RebuildTrackHeaders(asset);
            }

            UpdateTrackHeaderSelection();
            UpdateZoomLabel();
            _deleteTrackButton?.SetEnabled(asset != null && _selectedTrack >= 0 && _selectedTrack < trackCount);
            _addTrackButton?.SetEnabled(asset != null);
            UpdatePlayheadLabel(duration);
            _timelineCanvas.Refresh();
            _rulerCanvas.Refresh();
        }

        private void UpdatePlayheadLabel(float duration)
        {
            if (_playheadLabel != null)
            {
                _playheadLabel.text = "播放头 " + _playheadTime.ToString("0.00", CultureInfo.InvariantCulture) +
                                      " s / 总时长 " + duration.ToString("0.00", CultureInfo.InvariantCulture) + " s";
            }
        }

        private void RefreshTimelineCanvasState()
        {
            if (_timelineCanvas == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            _timelineCanvas.Asset = asset;
            _timelineCanvas.PixelsPerSecond = _pixelsPerSecond;
            _timelineCanvas.PlayheadTime = _playheadTime;
            _timelineCanvas.SnapEnabled = _snapEnabled;
            _timelineCanvas.SnapStep = _snapStep;
            _timelineCanvas.SetSelection(_selection);
            _timelineCanvas.DropPreview = _dropPreview;
            _timelineCanvas.DragActive = _nodeDragStarted && _nodeDragSession != null;
            _timelineCanvas.DragSession = _nodeDragSession;
            _timelineCanvas.Refresh();
            _rulerCanvas.PixelsPerSecond = _pixelsPerSecond;
            _rulerCanvas.PlayheadTime = _playheadTime;
            _rulerCanvas.Refresh();
            UpdateTrackHeaderSelection();
            if (_deleteTrackButton != null)
            {
                var count = asset == null || asset.tracks == null ? 0 : asset.tracks.Count;
                _deleteTrackButton.SetEnabled(asset != null && _selectedTrack >= 0 && _selectedTrack < count);
            }

            UpdatePlayheadLabel(asset == null ? 0f : asset.Duration);
            RefreshTimelineFooter();
        }

        private void RefreshTimelineFooter()
        {
            if (_timelineFooterLabel == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                _timelineFooterLabel.text = "打开或新建一个 Act 后，即可从左侧节点库拖入节点。";
                _timelineFooterLabel.style.color = MutedColor;
                return;
            }

            var summary = ActEditorValidation.Summarize(_problems);
            if (summary.HasBlockingErrors)
            {
                _timelineFooterLabel.text = "✗ 当前 Act 有 " + summary.BlockingErrorCount +
                    " 个结构 Error，已阻止预览/播放：带错误的节点块以红色描边；详情见上方校验摘要或选中节点的属性面板。" +
                    (summary.NodeErrorCount > 0 ? "另有 " + summary.NodeErrorCount + " 个节点错误，修复结构错误后这些节点将被跳过。" : string.Empty);
                _timelineFooterLabel.style.color = DangerColor;
            }
            else if (summary.NodeErrorCount > 0)
            {
                _timelineFooterLabel.text = "⚠ 有 " + summary.NodeErrorCount + " 个节点出问题（红色描边）：预览/播放时会跳过这些节点，其余节点照常执行；详情见上方校验摘要或选中节点的属性面板。";
                _timelineFooterLabel.style.color = WarningColor;
            }
            else
            {
                _timelineFooterLabel.text = "提示：刻度尺点击/拖动擦洗播放头；空白拖动框选；Ctrl/Cmd 多选、Shift 范围；拖节点移动、拖左右边缘改时长；方向键微移（Shift ×5）；Delete 删除；Ctrl+C/V/D 复制粘贴/副本；Ctrl+S 保存；Esc 取消/清选。";
                _timelineFooterLabel.style.color = MutedColor;
            }
        }

        private void ShowTimelineFeedback(string message, bool isError)
        {
            if (_timelineFeedbackLabel == null)
            {
                return;
            }

            _timelineFeedbackLabel.text = message ?? string.Empty;
            _timelineFeedbackLabel.style.color = isError ? DangerColor : AccentColor;
        }

        private void ShowTimelineWarningFeedback(string message)
        {
            if (_timelineFeedbackLabel == null)
            {
                return;
            }

            _timelineFeedbackLabel.text = message ?? string.Empty;
            _timelineFeedbackLabel.style.color = WarningColor;
        }

        // ------------------------------------------------------------------ playhead scrubbing

        private void OnRulerPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0 || _session == null || _timelineCanvas == null || _session.CurrentAsset == null)
            {
                return;
            }

            if (IsTimelineGestureBusy())
            {
                return;
            }

            if (_pendingDeleteTrack >= 0)
            {
                HideTrackDeletePrompt();
            }

            _scrubActive = true;
            _scrubPointerId = evt.pointerId;
            CaptureTimelinePointer(evt.pointerId);
            ScrubToPanelPoint(new Vector2(evt.position.x, evt.position.y));
            evt.StopPropagation();
        }

        private void ScrubToPanelPoint(Vector2 panelPos)
        {
            if (_rulerCanvas == null)
            {
                return;
            }

            var local = _rulerCanvas.WorldToLocal(panelPos);
            var width = Mathf.Max(1f, _contentSeconds * _pixelsPerSecond);
            var time = ActTimelineViewport.PlayheadFromCanvasX(local.x, _pixelsPerSecond, width);
            SetPlayheadTime(time);
        }

        /// <summary>设置播放头时间（钳制到当前内容范围并按 0.01s 取整）；超出当前内容时随擦洗扩展画布。</summary>
        private void SetPlayheadTime(float time)
        {
            if (!ActSnapEngine.IsFinite(time))
            {
                return;
            }

            var maxTime = Mathf.Max(0f, _contentSeconds);
            var rounded = Mathf.Round(Mathf.Clamp(time, 0f, maxTime) * 100f) / 100f;
            if (Mathf.Abs(rounded - _playheadTime) < 1e-6f)
            {
                return;
            }

            _playheadTime = rounded;
            ScrubPreviewTo(rounded);
            RefreshTimeline(false);
            if (_timelineCanvas != null)
            {
                var asset = _session == null ? null : _session.CurrentAsset;
                _timelineFooterLabel.tooltip = string.Empty;
                UpdatePlayheadLabel(asset == null ? 0f : asset.Duration);
            }
        }

        /// <summary>
        /// 播放头拖动/点击 → 立即驱动当前活动专用场景里的真实目标（Seek/求值到该时间）：自动暂停自动推进，只把本次真正越过的
        /// 事件键边界写入预览日志；没有目标或 Act 时只移动播放头，不影响编辑。
        /// </summary>
        private void ScrubPreviewTo(float time)
        {
            if (_preview == null || _preview.IsDisposed)
            {
                return;
            }

            if (_preview.Asset == null)
            {
                return;
            }

            // 专用场景未加载/非活动或未选目标：只移动播放头，不读写任何场景对象，也不报错打断编辑。
            if (!_preview.IsDedicatedSceneActive || _preview.Target == null)
            {
                return;
            }

            if (!_preview.ScrubTo(time) && !string.IsNullOrEmpty(_preview.LastActionMessage))
            {
                ShowTimelineWarningFeedback("无法擦洗预览：" + _preview.LastActionMessage);
            }
        }

        /// <summary>
        /// 指针捕获在 PointerUp 之前被收回（编辑器失去焦点、系统弹窗等）：UI Toolkit 不再投递 up，
        /// 必须主动取消进行中的时间轴手势，否则手势标志会一直为真，时间轴拒绝后续所有操作。
        /// </summary>
        private void OnTimelinePointerCaptureOut(PointerCaptureOutEvent evt)
        {
            if (_pointerCaptureOutHandling || _releasingTimelinePointer || rootVisualElement == null ||
                !ReferenceEquals(evt.target, rootVisualElement) || !IsTimelineGestureBusy())
            {
                return;
            }

            _pointerCaptureOutHandling = true;
            try
            {
                CancelTimelineGesture();
            }
            finally
            {
                _pointerCaptureOutHandling = false;
            }

            RefreshTimelineCanvasState();
            ShowTimelineWarningFeedback("指针捕获被中断（窗口失去焦点或捕获被收回）：已取消本次拖动，未修改资产。");
        }

        // ------------------------------------------------------------------ wheel

        private void OnTimelineWheel(WheelEvent evt)
        {
            if (_session == null || _timelineCanvas == null || _session.CurrentAsset == null)
            {
                return;
            }

            if (IsTimelineGestureBusy())
            {
                return;
            }

            var delta = evt.delta;
            var ctrl = evt.ctrlKey || evt.commandKey;
            var shift = evt.shiftKey;
            var panelPos = new Vector2(evt.mousePosition.x, evt.mousePosition.y);
            // 本处理器挂在 TrickleDown 阶段并停止传播：ScrollView 自身的滚轮处理不会再执行，
            // 因此缩放/纵向滚动/Shift 平移完全由这里决定。
            if (ctrl)
            {
                ZoomAtPanelPoint(delta.y != 0f ? delta.y : delta.x, panelPos);
                evt.StopPropagation();
                return;
            }

            var scroll = _timelineScroll.scrollOffset;
            var target = ActTimelineViewport.ScrollByWheel(scroll, delta.x, delta.y, shift);
            var clamped = new Vector2(
                ActTimelineViewport.ClampScroll(target.x, _timelineCanvas.layout.width, _timelineScroll.layout.width),
                ActTimelineViewport.ClampScroll(target.y, _timelineCanvas.layout.height, _timelineScroll.layout.height));
            ApplyScrollRaw(clamped);
            evt.StopPropagation();
        }

        // ------------------------------------------------------------------ pointer gestures

        private bool IsTimelineGestureBusy()
        {
            return _scrubActive || _panActive || _marqueePointerDown || _marqueeActive || _nodeDragPointerDown || _nodeDragStarted;
        }

        /// <summary>
        /// 时间轴手势捕获指针时必须捕获 <see cref="rootVisualElement"/>，不能捕获刻度尺/画布等子元素：
        /// UI Toolkit 在存在指针捕获时只把后续 PointerMove / PointerUp 派发给捕获元素本身（不冒泡到祖先），
        /// 而时间轴的 move/up 处理器挂在窗口根上。捕获子元素会让拖动过程收不到 move（播放头不再跟随、预览不更新），
        /// 也收不到 up（手势标志永不释放，捕获长期霸占指针，整个窗口点不动，直到焦点切走重置）。
        /// Capture the window root (not a child canvas): while a pointer is captured UI Toolkit dispatches
        /// subsequent move/up only to the capturing element, and the timeline handlers live on the root.
        /// </summary>
        private void CaptureTimelinePointer(int pointerId)
        {
            if (rootVisualElement != null && pointerId >= 0)
            {
                PointerCaptureHelper.CapturePointer(rootVisualElement, pointerId);
            }
        }

        private void ReleaseTimelinePointer(int pointerId)
        {
            if (rootVisualElement != null && pointerId >= 0 &&
                PointerCaptureHelper.HasPointerCapture(rootVisualElement, pointerId))
            {
                // 主动释放时不要把手势当「被中断」取消：PointerCaptureOut 可能同步派发。
                _releasingTimelinePointer = true;
                try
                {
                    PointerCaptureHelper.ReleasePointer(rootVisualElement, pointerId);
                }
                finally
                {
                    _releasingTimelinePointer = false;
                }
            }
        }

        private void OnTimelinePointerDown(PointerDownEvent evt)
        {
            if (_session == null || _timelineCanvas == null)
            {
                return;
            }

            var asset = _session.CurrentAsset;
            if (asset == null)
            {
                return;
            }

            if (_pendingDeleteTrack >= 0)
            {
                HideTrackDeletePrompt();
            }

            if (IsTimelineGestureBusy() || _dragCandidate || _dragActive)
            {
                return;
            }

            var panelPos = new Vector2(evt.position.x, evt.position.y);
            if (evt.button == 1)
            {
                _panActive = true;
                _panPointerId = evt.pointerId;
                _panStartPanel = panelPos;
                _panStartScroll = _timelineScroll.scrollOffset;
                CaptureTimelinePointer(evt.pointerId);
                ShowTimelineFeedback("平移中：拖动以移动时间轴（中键拖动）", false);
                evt.StopPropagation();
                return;
            }

            if (evt.button != 0)
            {
                return;
            }

            var local = _timelineCanvas.WorldToLocal(panelPos);
            if (local.x < 0f || local.y < 0f)
            {
                return;
            }

            var ctrl = evt.ctrlKey || evt.commandKey;
            var shift = evt.shiftKey;
            var hit = ActSelectionEdits.TryHitNodeWithEdge(asset, local, ActTimelineLayout.RowHeight, _pixelsPerSecond, 0f,
                out var reference, out var mode);
            if (hit)
            {
                var wasSelected = IsSelected(reference);
                if (ctrl)
                {
                    if (wasSelected)
                    {
                        // Ctrl/Cmd 点击已选中节点：取消该节点选择，不开始拖动。
                        RemoveFromSelection(reference);
                        evt.StopPropagation();
                        return;
                    }

                    AddToSelection(reference);
                }
                else if (shift)
                {
                    ApplyShiftRange(reference);
                }
                else if (!wasSelected)
                {
                    SelectSingle(reference);
                }
                else
                {
                    // 保持多选以便整组拖动，只更新主选节点（属性面板/编辑主对象）。
                    SetPrimaryReference(reference);
                }

                // 拖边缘只调整被按下的单个节点：多选时先收敛为单选。
                if (mode != ActDragMode.Move && _selection.Count > 1)
                {
                    SelectSingle(reference);
                }

                _nodeDragPointerDown = true;
                _nodeDragStarted = false;
                _nodeDragPointerId = evt.pointerId;
                _nodeDragStartPanel = panelPos;
                // 抓取偏移以按下瞬间的指针时间为准（而非越过拖动阈值时的位置），否则拖动起点会漂移。
                _nodeDragPressTime = local.x / _pixelsPerSecond;
                _nodeDragMode = mode;
                _nodeDragPressedRef = reference;
                _nodeDragPressedWasSelected = wasSelected && !ctrl && !shift;
                ApplyNodeGestureCursor(mode);
                if (!ctrl && !shift)
                {
                    _selectionAnchor = reference;
                }

                CaptureTimelinePointer(evt.pointerId);
                evt.StopPropagation();
                return;
            }

            // 空白区域：按下进入「框选候选」。拖动超过阈值 → 框选；未拖动即松开 → 点击空白：移动播放头并清空选择。
            _blankClickTime = ActTimelineViewport.PlayheadFromCanvasX(Mathf.Max(0f, local.x), _pixelsPerSecond,
                Mathf.Max(1f, _contentSeconds * _pixelsPerSecond));
            _marqueePointerDown = true;
            _marqueeActive = false;
            _marqueePointerId = evt.pointerId;
            _marqueeStartCanvas = local;
            _marqueeAdditive = ctrl;
            CaptureTimelinePointer(evt.pointerId);
            evt.StopPropagation();
        }

        private void OnTimelinePointerMove(PointerMoveEvent evt)
        {
            if (_session == null || _timelineCanvas == null)
            {
                return;
            }

            var panelPos = new Vector2(evt.position.x, evt.position.y);
            if (_scrubActive)
            {
                ScrubToPanelPoint(panelPos);
                return;
            }

            if (_panActive)
            {
                var delta = panelPos - _panStartPanel;
                var target = _panStartScroll - delta;
                var clamped = new Vector2(
                    ActTimelineViewport.ClampScroll(target.x, _timelineCanvas.layout.width, _timelineScroll.layout.width),
                    ActTimelineViewport.ClampScroll(target.y, _timelineCanvas.layout.height, _timelineScroll.layout.height));
                ApplyScrollRaw(clamped);
                return;
            }

            if (_marqueePointerDown || _marqueeActive)
            {
                UpdateMarquee(panelPos);
                return;
            }

            if (_nodeDragPointerDown || _nodeDragStarted)
            {
                UpdateNodeDrag(panelPos);
                return;
            }

            UpdateTimelineHoverTooltip(panelPos);
        }

        private void OnTimelinePointerUp(PointerUpEvent evt)
        {
            if (_session == null || _timelineCanvas == null)
            {
                return;
            }

            var panelPos = new Vector2(evt.position.x, evt.position.y);

            if (_scrubActive)
            {
                ScrubToPanelPoint(panelPos);
                _scrubActive = false;
                ReleaseTimelinePointer(_scrubPointerId);
                _scrubPointerId = -1;
                ShowTimelineFeedback("播放头 " + _playheadTime.ToString("0.00", CultureInfo.InvariantCulture) + " s", false);
                return;
            }

            if (_panActive)
            {
                _panActive = false;
                ReleaseTimelinePointer(_panPointerId);
                _panPointerId = -1;
                ShowTimelineFeedback("已平移时间轴（横向滚动 " + Mathf.RoundToInt(_timelineScroll.scrollOffset.x) + " px）", false);
                return;
            }

            if (_marqueePointerDown || _marqueeActive)
            {
                FinishMarquee(panelPos, evt);
                return;
            }

            if (_nodeDragPointerDown || _nodeDragStarted)
            {
                FinishNodeDrag(panelPos, evt);
                return;
            }
        }

        // ------------------------------------------------------------------ marquee selection

        private void UpdateMarquee(Vector2 panelPos)
        {
            var local = _timelineCanvas.WorldToLocal(panelPos);
            if (!_marqueeActive)
            {
                if ((local - _marqueeStartCanvas).sqrMagnitude < TimelineDragThreshold * TimelineDragThreshold)
                {
                    return;
                }

                _marqueeActive = true;
            }

            var rect = Rect.MinMaxRect(
                Mathf.Min(_marqueeStartCanvas.x, local.x),
                Mathf.Min(_marqueeStartCanvas.y, local.y),
                Mathf.Max(_marqueeStartCanvas.x, local.x),
                Mathf.Max(_marqueeStartCanvas.y, local.y));
            _timelineCanvas.Marquee = rect;
            _timelineCanvas.Refresh();
        }

        private void FinishMarquee(Vector2 panelPos, PointerUpEvent evt)
        {
            var wasActive = _marqueeActive;
            var additive = _marqueeAdditive;
            var start = _marqueeStartCanvas;
            var local = _timelineCanvas.WorldToLocal(panelPos);
            _marqueePointerDown = false;
            _marqueeActive = false;
            _marqueeAdditive = false;
            ReleaseTimelinePointer(_marqueePointerId);
            _marqueePointerId = -1;
            _timelineCanvas.Marquee = null;

            var asset = _session == null ? null : _session.CurrentAsset;
            if (wasActive && asset != null)
            {
                var rect = Rect.MinMaxRect(Mathf.Min(start.x, local.x), Mathf.Min(start.y, local.y),
                    Mathf.Max(start.x, local.x), Mathf.Max(start.y, local.y));
                var found = ActSelectionEdits.InMarquee(asset, rect, ActTimelineLayout.RowHeight, _pixelsPerSecond, 0f);
                if (additive && _selection.Count > 0)
                {
                    var merged = new List<ActNodeRef>(_selection);
                    for (var i = 0; i < found.Count; i++)
                    {
                        if (!ActSelectionEdits.Contains(merged, found[i]))
                        {
                            merged.Add(found[i]);
                        }
                    }

                    ActSelectionEdits.Sort(asset, merged);
                    if (merged.Count > 0)
                    {
                        SetSelection(merged, merged[0], _selectionAnchor.IsValid ? _selectionAnchor : merged[0]);
                    }
                    else
                    {
                        RefreshTimelineCanvasState();
                    }

                    ShowTimelineFeedback("框选追加 " + found.Count + " 个节点 · 当前共选 " + _selection.Count + " 个", false);
                }
                else if (found.Count > 0)
                {
                    SetSelection(found, found[found.Count - 1], found[0]);
                    ShowTimelineFeedback("框选了 " + found.Count + " 个节点（拖动任一选中块可整体移动；方向键微移）", false);
                }
                else
                {
                    if (!additive)
                    {
                        ClearSelection();
                    }
                    else
                    {
                        RefreshTimelineCanvasState();
                    }

                    ShowTimelineFeedback("框选未命中节点", false);
                }

                return;
            }

            // 未拖动：点击空白 → 清空选择（Ctrl 时保留）并移动播放头。
            if (!additive && _selection.Count > 0)
            {
                ClearSelection();
            }
            else
            {
                RefreshTimelineCanvasState();
            }

            if (asset != null)
            {
                SetPlayheadTime(_blankClickTime);
                ShowTimelineFeedback("点击空白：播放头 " + _playheadTime.ToString("0.00", CultureInfo.InvariantCulture) + " s" +
                                     (additive ? "（保留当前选择）" : "，已清空节点选择"), false);
            }
        }

        // ------------------------------------------------------------------ node dragging

        private void UpdateNodeDrag(Vector2 panelPos)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                EndNodeDragState();
                return;
            }

            if (!_nodeDragStarted)
            {
                if ((panelPos - _nodeDragStartPanel).sqrMagnitude < TimelineDragThreshold * TimelineDragThreshold)
                {
                    return;
                }

                switch (_nodeDragMode)
                {
                    case ActDragMode.ResizeStart:
                        _nodeDragSession = ActDragEvaluator.BeginResizeStart(asset, _nodeDragPressedRef, _nodeDragPressTime);
                        break;
                    case ActDragMode.ResizeEnd:
                        _nodeDragSession = ActDragEvaluator.BeginResizeEnd(asset, _nodeDragPressedRef, _nodeDragPressTime);
                        break;
                    default:
                        _nodeDragSession = ActDragEvaluator.BeginMove(asset, _selection, _nodeDragPressedRef, _nodeDragPressTime);
                        break;
                }

                if (_nodeDragSession == null)
                {
                    EndNodeDragState();
                    return;
                }

                _nodeDragSession.Started = true;
                _nodeDragStarted = true;
                _timelineCanvas.DragActive = true;
                _timelineCanvas.DragSession = _nodeDragSession;
            }

            EvaluateAndPaintDrag(asset, panelPos);
        }

        private void EvaluateAndPaintDrag(ActAsset asset, Vector2 panelPos)
        {
            var session = _nodeDragSession;
            if (session == null || _timelineCanvas == null)
            {
                return;
            }

            var local = _timelineCanvas.WorldToLocal(panelPos);
            var pointerTime = local.x / _pixelsPerSecond;
            switch (session.Mode)
            {
                case ActDragMode.ResizeStart:
                    ActDragEvaluator.EvaluateResizeStart(asset, session, pointerTime, _snapEnabled, _snapStep, _playheadTime);
                    break;
                case ActDragMode.ResizeEnd:
                    ActDragEvaluator.EvaluateResizeEnd(asset, session, pointerTime, _snapEnabled, _snapStep, _playheadTime);
                    break;
                default:
                    ActDragEvaluator.EvaluateMove(asset, session, pointerTime, _snapEnabled, _snapStep, _playheadTime);
                    break;
            }

            _timelineCanvas.DragActive = true;
            _timelineCanvas.DragSession = session;
            _timelineCanvas.Refresh();
            ApplyNodeGestureCursor(session.Mode);
            ShowDragFeedback(session);
        }

        private void ShowDragFeedback(ActDragSession session)
        {
            if (_timelineFeedbackLabel == null || session == null)
            {
                return;
            }

            if (session.State == ActDragState.Discarded)
            {
                ShowTimelineFeedback("✗ 丢弃：" + (session.Reason ?? "落点无效") + "（松开不会修改资产、不登记撤销）", true);
                return;
            }

            if (session.State == ActDragState.Clamped)
            {
                ShowTimelineWarningFeedback(ClampText(session.Reason) + " · 松开将提交钳制后的合法位置（一次撤销），Esc 取消");
                return;
            }

            session.TryGetPrimary(out var primary);
            var snapText = session.Snap.Snapped ? " · 吸附到 " + session.Snap.Describe(_snapStep) : string.Empty;
            var start = primary.Start.ToString("0.00", CultureInfo.InvariantCulture);
            var length = primary.Length.ToString("0.00", CultureInfo.InvariantCulture);
            if (session.Mode == ActDragMode.Move)
            {
                var prefix = session.Nodes.Count > 1 ? "拖动 " + session.Nodes.Count + " 个节点 → 开始 " + start + " s" : "拖动节点 → 开始 " + start + " s";
                ShowTimelineFeedback(prefix + snapText + " · 松开提交（一次撤销），Esc 取消", false);
            }
            else if (session.Mode == ActDragMode.ResizeStart)
            {
                ShowTimelineFeedback("拖左缘 → 开始 " + start + " s · 时长 " + length + " s" + snapText + " · 松开提交（一次撤销），Esc 取消", false);
            }
            else
            {
                ShowTimelineFeedback("拖右缘 → 时长 " + length + " s · 结束 " + (primary.Start + primary.Length).ToString("0.00", CultureInfo.InvariantCulture) + " s" + snapText + " · 松开提交（一次撤销），Esc 取消", false);
            }
        }

        private void FinishNodeDrag(Vector2 panelPos, PointerUpEvent evt)
        {
            try
            {
                FinishNodeDragCore(panelPos, evt);
            }
            finally
            {
                // 无论提交、丢弃还是仅点击，松手后都要清掉根上的手势指针并按指针所在位置恢复悬停指针。
                RestoreHoverAfterNodeGesture(panelPos);
            }
        }

        private void FinishNodeDragCore(Vector2 panelPos, PointerUpEvent evt)
        {
            var wasStarted = _nodeDragStarted;
            var mode = _nodeDragMode;
            var pressed = _nodeDragPressedRef;
            var wasSelected = _nodeDragPressedWasSelected;
            var ctrl = evt.ctrlKey || evt.commandKey;
            var shift = evt.shiftKey;
            var session = _nodeDragSession;
            var asset = _session == null ? null : _session.CurrentAsset;
            var pointerId = _nodeDragPointerId;

            if (wasStarted && session != null && asset != null)
            {
                EvaluateAndPaintDrag(asset, panelPos);
                if (session.State == ActDragState.Discarded)
                {
                    EndNodeDragState();
                    ShowTimelineFeedback("已丢弃拖动：" + (session.Reason ?? "落点无效") + "；未修改资产、未登记撤销。", true);
                    RefreshTimelineCanvasState();
                    return;
                }

                if (!session.HasChanges)
                {
                    var clampedNoMove = session.State == ActDragState.Clamped;
                    EndNodeDragState();
                    RefreshTimelineCanvasState();
                    if (clampedNoMove)
                    {
                        ShowTimelineWarningFeedback("已钳制：当前位置已是合法边界，未修改资产。");
                    }
                    else
                    {
                        ShowTimelineFeedback("拖动结束：位置未变化，未修改资产。", false);
                    }

                    return;
                }

                var undoName = mode == ActDragMode.Move ? "移动 Act 节点" : "调整 Act 节点时长";
                if (ActDragEvaluator.TryCommit(asset, session, undoName, out var error))
                {
                    var clamped = session.State == ActDragState.Clamped;
                    var summary = BuildCommittedSummary(session);
                    EndNodeDragState();
                    _inspectorTimeErrorText = null;
                    RefreshEditor(false, true);
                    ShowTimelineFeedback((clamped ? "已钳制并提交：" : "已提交：") + summary + "（一次撤销，Ctrl+Z 可撤销）", false);
                }
                else
                {
                    EndNodeDragState();
                    RefreshTimelineCanvasState();
                    ShowTimelineFeedback(error ?? "未提交拖动（节点在拖动期间已变化）", true);
                }

                return;
            }

            // 未达到拖动阈值：作为普通点击处理。
            EndNodeDragState(pointerId);
            if (mode == ActDragMode.Move && wasSelected && !ctrl && !shift && _selection.Count > 1)
            {
                // 点击多选中的节点（未拖动）→ 收敛为单选该节点。
                SelectSingle(pressed);
            }
        }

        private void EndNodeDragState(int pointerId = -1)
        {
            var id = pointerId >= 0 ? pointerId : _nodeDragPointerId;
            ReleaseTimelinePointer(id);
            if (rootVisualElement != null)
            {
                rootVisualElement.style.cursor = StyleKeyword.Null;
            }

            if (_nodeDragPointerDown || _nodeDragStarted)
            {
                _nodeDragPointerDown = false;
                _nodeDragStarted = false;
                _nodeDragPointerId = -1;
                _nodeDragSession = null;
                if (_timelineCanvas != null)
                {
                    _timelineCanvas.DragActive = false;
                    _timelineCanvas.DragSession = null;
                    _timelineCanvas.Refresh();
                }
            }
        }

        /// <summary>
        /// 节点手势进行期间，指针被捕获在窗口根上：根容器的 cursor 决定实际显示的鼠标指针
        /// （UI Toolkit 在捕获时读捕获元素的计算样式）。按手势类型设置：移动=MoveArrow，左右拉边=ResizeHorizontal。
        /// </summary>
        private void ApplyNodeGestureCursor(ActDragMode mode)
        {
            var cursor = ActEditorCursors.ForMode(mode);
            if (rootVisualElement != null)
            {
                rootVisualElement.style.cursor = cursor;
            }

            if (_timelineCanvas != null)
            {
                _timelineCanvas.style.cursor = cursor;
            }
        }

        /// <summary>节点手势结束（松手/取消）后：清掉根上的手势指针，按指针当前位置重算画布悬停指针与 tooltip。</summary>
        private void RestoreHoverAfterNodeGesture(Vector2 panelPos)
        {
            if (rootVisualElement != null)
            {
                rootVisualElement.style.cursor = StyleKeyword.Null;
            }

            UpdateTimelineHoverTooltip(panelPos);
        }

        /// <summary>统一「已钳制：」前缀，避免模型原因本身带前缀时在反馈/节点标签上重复。</summary>
        private static string ClampText(string reason)
        {
            var text = string.IsNullOrEmpty(reason) ? "已到合法边界" : reason;
            return text.StartsWith("已钳制", StringComparison.Ordinal) ? text : "已钳制：" + text;
        }

        private static string BuildCommittedSummary(ActDragSession session)
        {
            if (session == null || !session.TryGetPrimary(out var primary))
            {
                return string.Empty;
            }

            var start = primary.Start.ToString("0.00", CultureInfo.InvariantCulture);
            var length = primary.Length.ToString("0.00", CultureInfo.InvariantCulture);
            switch (session.Mode)
            {
                case ActDragMode.Move:
                    return (session.Nodes.Count > 1 ? "已移动 " + session.Nodes.Count + " 个节点" : "已移动节点") +
                           " → 开始 " + start + " s";
                case ActDragMode.ResizeStart:
                    return "已调整左缘 → 开始 " + start + " s · 时长 " + length + " s";
                default:
                    return "已调整右缘 → 时长 " + length + " s";
            }
        }

        /// <summary>
        /// 取消当前时间轴手势（Esc / 禁用窗口 / 撤销刷新 / 切换 Act）：不提交任何节点时间、不登记 Undo；
        /// 清除拖动预览、吸附指示与框选框。返回是否确实取消了某个进行中的手势。
        /// </summary>
        private bool CancelTimelineGesture()
        {
            var wasActive = IsTimelineGestureBusy();
            ReleaseTimelinePointer(_scrubPointerId);
            ReleaseTimelinePointer(_panPointerId);
            ReleaseTimelinePointer(_marqueePointerId);
            ReleaseTimelinePointer(_nodeDragPointerId);
            _scrubActive = false;
            _scrubPointerId = -1;
            _panActive = false;
            _panPointerId = -1;
            _marqueePointerDown = false;
            _marqueeActive = false;
            _marqueeAdditive = false;
            _marqueePointerId = -1;
            _nodeDragPointerDown = false;
            _nodeDragStarted = false;
            _nodeDragPointerId = -1;
            _nodeDragSession = null;
            if (rootVisualElement != null)
            {
                rootVisualElement.style.cursor = StyleKeyword.Null;
            }

            if (_timelineCanvas != null)
            {
                _timelineCanvas.Marquee = null;
                _timelineCanvas.DragActive = false;
                _timelineCanvas.DragSession = null;
                _timelineCanvas.style.cursor = StyleKeyword.Null;
                if (wasActive)
                {
                    _timelineCanvas.Refresh();
                }
            }

            return wasActive;
        }

        private void UpdateTimelineHoverTooltip(Vector2 panelPos)
        {
            if (_timelineCanvas == null)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || !ActSelectionEdits.TryHitNodeWithEdge(asset, _timelineCanvas.WorldToLocal(panelPos),
                    ActTimelineLayout.RowHeight, _pixelsPerSecond, 0f, out var reference, out var mode))
            {
                // 不在节点块上：画布恢复默认箭头指针（悬停态不显示节点手势指针）。
                if (_timelineCanvas.style.cursor.keyword != StyleKeyword.Null)
                {
                    _timelineCanvas.style.cursor = StyleKeyword.Null;
                }

                if (!string.IsNullOrEmpty(_timelineCanvas.tooltip))
                {
                    _timelineCanvas.tooltip = null;
                }

                return;
            }

            var cursor = ActEditorCursors.ForMode(mode);
            if (_timelineCanvas.style.cursor.keyword == StyleKeyword.Null || !_timelineCanvas.style.cursor.value.Equals(cursor))
            {
                _timelineCanvas.style.cursor = cursor;
            }

            var text = DescribeTimelineHoverTooltip(asset, reference, mode, _problems);
            if (text == null)
            {
                return;
            }

            if (_timelineCanvas.tooltip != text)
            {
                _timelineCanvas.tooltip = text;
            }
        }

        /// <summary>
        /// 构建时间轴节点块的悬停 tooltip 文本（显示名、轨道/节点、起止、拖动提示与校验消息）；仅 Play 模式执行的节点在第 3 行
        /// 显示「需 Play 模式预览」标记（与属性面板徽标/节点库 tooltip 共用 <see cref="ActNodeDescriptor.PlayModePreviewText"/>）。
        /// 未命中节点时返回 null。真实悬停与测试共用此纯文本构建。
        /// Builds the timeline node hover tooltip text; returns null when the reference does not resolve to a node.
        /// </summary>
        public static string DescribeTimelineHoverTooltip(ActAsset asset, ActNodeRef reference, ActDragMode mode,
            IReadOnlyList<ActProblem> problems)
        {
            if (asset == null || !ActSelectionEdits.TryGetNode(asset, reference, out var node))
            {
                return null;
            }

            var descriptor = ActNodeRegistry.Find(node.GetType());
            var display = descriptor == null ? node.GetType().Name : descriptor.DisplayName;
            var text = display + " · 轨道 " + (reference.TrackIndex + 1) + " · 节点 " + (reference.NodeIndex + 1) +
                       "\n开始 " + node.start.ToString("0.00", CultureInfo.InvariantCulture) + " s · 时长 " +
                       node.length.ToString("0.00", CultureInfo.InvariantCulture) + " s" +
                       (descriptor != null && descriptor.PlayModeOnly
                           ? "\n▶ " + ActNodeDescriptor.PlayModePreviewText + "（仅 Play 模式执行；EditMode 下只校验，不实例化/不播放）"
                           : string.Empty) +
                       (mode == ActDragMode.ResizeStart ? "\n拖动左缘：调整开始与时长（结束时间固定）" :
                           mode == ActDragMode.ResizeEnd ? "\n拖动右缘：调整时长" :
                           "\n拖动：移动选中项；Ctrl/Cmd 多选、Shift 范围、空白拖动框选") +
                       "\n方向键微移（Shift ×5）；Delete 删除；Ctrl+C/V/D 复制粘贴/副本；Esc 取消";
            if (problems != null)
            {
                for (var i = 0; i < problems.Count; i++)
                {
                    var problem = problems[i];
                    if (problem.TrackIndex == reference.TrackIndex && problem.NodeIndex == reference.NodeIndex)
                    {
                        text += "\n" + (problem.IsError ? "✗ Error：" : "⚠ Warning：") + problem.Message;
                    }
                }
            }

            return text;
        }

        // ------------------------------------------------------------------ track headers

        private void RebuildTrackHeaders(ActAsset asset)
        {
            if (_trackHeaderColumn == null)
            {
                return;
            }

            _trackHeaderColumn.Clear();
            _trackHeaderRows.Clear();
            _trackHeaderColorBars.Clear();
            var count = asset == null || asset.tracks == null ? 0 : asset.tracks.Count;
            for (var i = 0; i < count; i++)
            {
                var track = asset.tracks[i];
                var row = track == null ? BuildMissingTrackHeader(i) : BuildTrackHeader(i, track);
                _trackHeaderRows.Add(row);
                _trackHeaderColumn.Add(row);
            }

            if (asset != null && count == 0)
            {
                var hint = new Label("（无轨道）");
                hint.style.fontSize = 10f;
                hint.style.color = MutedColor;
                hint.style.paddingLeft = 8f;
                hint.style.paddingTop = 8f;
                _trackHeaderColumn.Add(hint);
            }

            // 与主画布同高的底部留白，保证纵向滚动量一致。
            var tail = new VisualElement();
            tail.style.height = ActTimelineLayout.BottomPadding;
            tail.style.flexShrink = 0f;
            _trackHeaderColumn.Add(tail);
        }

        private VisualElement BuildMissingTrackHeader(int index)
        {
            var row = new VisualElement();
            row.name = "ActTrackHeader_" + index;
            row.style.height = ActTimelineLayout.RowHeight;
            row.style.minHeight = ActTimelineLayout.RowHeight;
            row.style.flexShrink = 0f;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 8f;
            row.style.paddingRight = 6f;
            row.style.backgroundColor = TrackHeaderBackground;
            row.style.borderBottomWidth = 1f;
            row.style.borderBottomColor = new Color(0.24f, 0.27f, 0.33f, 0.75f);
            var label = new Label("轨道 " + (index + 1) + " · 数据丢失");
            label.style.fontSize = 10f;
            label.style.color = DangerColor;
            row.Add(label);
            var deleteButton = MakeTrackDeleteButton(index);
            row.Add(deleteButton);
            return row;
        }

        private VisualElement BuildTrackHeader(int index, ActTrack track)
        {
            var row = new VisualElement();
            row.name = "ActTrackHeader_" + index;
            row.style.height = ActTimelineLayout.RowHeight;
            row.style.minHeight = ActTimelineLayout.RowHeight;
            row.style.flexShrink = 0f;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 4f;
            row.style.paddingRight = 4f;
            row.style.backgroundColor = TrackHeaderBackground;
            row.style.borderBottomWidth = 1f;
            row.style.borderBottomColor = new Color(0.24f, 0.27f, 0.33f, 0.75f);
            row.tooltip = "轨道 " + (index + 1) + "：" + track.name + "（点击选中轨道）";

            var colorBar = new VisualElement();
            colorBar.style.width = 3f;
            colorBar.style.height = 24f;
            colorBar.style.flexShrink = 0f;
            colorBar.style.backgroundColor = track.color;
            colorBar.style.marginRight = 4f;
            row.Add(colorBar);
            _trackHeaderColorBars.Add(colorBar);

            var colorField = new ColorField
            {
                name = "ActTrackColor_" + index,
                showAlpha = false,
                value = track.color,
                tooltip = "轨道颜色：点击色块打开颜色选择器（写入 Undo）"
            };
            colorField.label = string.Empty;
            colorField.showEyeDropper = false;
            colorField.hdr = false;
            colorField.style.width = 26f;
            colorField.style.minWidth = 26f;
            colorField.style.flexShrink = 0f;
            colorField.style.marginLeft = 0f;
            colorField.style.marginRight = 4f;
            colorField.style.marginTop = 0f;
            colorField.style.marginBottom = 0f;
            colorField.RegisterValueChangedCallback(evt => OnTrackColorChanged(index, evt.newValue));
            // 点击颜色/名称控件（事件被控件自身消费、不会冒泡到行）时也选中该轨道，保证「删除轨道」等轨道级操作作用于它。
            colorField.RegisterCallback<FocusInEvent>(_ => OnTrackHeaderControlFocused(index));
            row.Add(colorField);

            var nameField = new TextField
            {
                name = "ActTrackName_" + index,
                value = track.name,
                isDelayed = true,
                tooltip = "轨道名称（回车或失去焦点后提交；空名称会被拒绝）"
            };
            nameField.style.flexGrow = 1f;
            nameField.style.flexShrink = 1f;
            nameField.style.minWidth = 40f;
            nameField.style.marginLeft = 0f;
            nameField.style.marginRight = 2f;
            nameField.style.marginTop = 0f;
            nameField.style.marginBottom = 0f;
            nameField.RegisterValueChangedCallback(evt => OnTrackNameChanged(index, evt.newValue, nameField));
            nameField.RegisterCallback<FocusInEvent>(_ => OnTrackHeaderControlFocused(index));
            row.Add(nameField);

            row.Add(MakeTrackDeleteButton(index));

            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0 && _pendingDeleteTrack != index)
                {
                    SelectTrack(index);
                }
            });

            return row;
        }

        private Button MakeTrackDeleteButton(int index)
        {
            var button = new Button(() => RequestDeleteTrack(index))
            {
                text = "×",
                name = "ActTrackDelete_" + index,
                tooltip = "删除轨道（有确认，可撤销）"
            };
            button.style.width = 20f;
            button.style.height = 20f;
            button.style.minWidth = 20f;
            button.style.flexShrink = 0f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 0f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.paddingTop = 0f;
            button.style.paddingBottom = 0f;
            button.style.fontSize = 12f;
            button.style.color = DangerColor;
            return button;
        }

        private void UpdateTrackHeaderSelection()
        {
            for (var i = 0; i < _trackHeaderRows.Count; i++)
            {
                var row = _trackHeaderRows[i];
                if (row == null)
                {
                    continue;
                }

                row.style.backgroundColor = _selectedTrack == i ? TrackHeaderSelected : TrackHeaderBackground;
            }
        }

        // ------------------------------------------------------------------ track operations

        private void OnAddTrackClicked()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null)
            {
                return;
            }

            HideTrackDeletePrompt();
            var index = ActTimelineEdits.AddTrack(asset);
            if (index < 0)
            {
                return;
            }

            ResetSelectionState();
            _selectedTrack = index;
            _selectedNode = -1;
            _selectionAnchor = ActNodeRef.None;
            SaveSelectionToSession();
            _inspectorTimeErrorText = null;
            ShowFeedback("已添加轨道：" + asset.tracks[index].name, false);
            ShowTimelineFeedback("已添加轨道（可撤销）", false);
            RefreshEditor(true, true);
        }

        private void RequestDeleteTrack(int index)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || asset.tracks == null || index < 0 || index >= asset.tracks.Count)
            {
                return;
            }

            var track = asset.tracks[index];
            _pendingDeleteTrack = index;
            var name = track == null ? "<丢失的轨道>" : track.name;
            var nodes = track == null ? 0 : track.NodeCount;
            _trackDeletePromptLabel.text = nodes > 0
                ? "删除轨道「" + name + "」将同时移除其中 " + nodes + " 个节点（可撤销）。"
                : "删除轨道「" + name + "」？（可撤销）";
            UpdateTrackDeletePromptState();
        }

        private void ConfirmDeleteTrack()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            var index = _pendingDeleteTrack;
            _pendingDeleteTrack = -1;
            if (asset == null || asset.tracks == null || index < 0 || index >= asset.tracks.Count)
            {
                HideTrackDeletePrompt();
                return;
            }

            var name = asset.tracks[index] == null ? "<丢失的轨道>" : asset.tracks[index].name;
            var removed = ActTimelineEdits.RemoveTrack(asset, index);
            if (_trackDeletePrompt != null)
            {
                _trackDeletePrompt.style.display = DisplayStyle.None;
            }

            if (!removed)
            {
                return;
            }

            AdjustSelectionAfterTrackRemoved(asset, index);
            _inspectorTimeErrorText = null;
            ShowFeedback("已删除轨道：" + name, false);
            ShowTimelineFeedback("已删除轨道（可撤销）", false);
            RefreshEditor(true, true);
        }

        private void AdjustSelectionAfterTrackRemoved(ActAsset asset, int removedIndex)
        {
            for (var i = _selection.Count - 1; i >= 0; i--)
            {
                var reference = _selection[i];
                if (reference.TrackIndex == removedIndex)
                {
                    _selection.RemoveAt(i);
                }
                else if (reference.TrackIndex > removedIndex)
                {
                    _selection[i] = new ActNodeRef(reference.TrackIndex - 1, reference.NodeIndex);
                }
            }

            if (_selectionAnchor.IsValid)
            {
                if (_selectionAnchor.TrackIndex == removedIndex)
                {
                    _selectionAnchor = ActNodeRef.None;
                }
                else if (_selectionAnchor.TrackIndex > removedIndex)
                {
                    _selectionAnchor = new ActNodeRef(_selectionAnchor.TrackIndex - 1, _selectionAnchor.NodeIndex);
                }
            }

            if (_selectedTrack == removedIndex)
            {
                if (_selection.Count > 0)
                {
                    _selectedTrack = _selection[0].TrackIndex;
                    _selectedNode = _selection[0].NodeIndex;
                }
                else
                {
                    _selectedTrack = -1;
                    _selectedNode = -1;
                }
            }
            else if (_selectedTrack > removedIndex)
            {
                _selectedTrack--;
            }

            EnsureSelectionValid();
            if (_selectionAnchor == ActNodeRef.None && _selection.Count > 0)
            {
                _selectionAnchor = _selection[0];
            }

            SaveSelectionToSession();
        }

        private void HideTrackDeletePrompt()
        {
            _pendingDeleteTrack = -1;
            if (_trackDeletePrompt != null)
            {
                _trackDeletePrompt.style.display = DisplayStyle.None;
            }
        }

        private void UpdateTrackDeletePromptState()
        {
            if (_trackDeletePrompt == null)
            {
                return;
            }

            var visible = _pendingDeleteTrack >= 0;
            _trackDeletePrompt.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void SelectTrack(int index)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || asset.tracks == null || index < 0 || index >= asset.tracks.Count)
            {
                return;
            }

            if (_pendingDeleteTrack >= 0 && _pendingDeleteTrack != index)
            {
                HideTrackDeletePrompt();
            }

            if (_selectedTrack == index && _selectedNode == -1 && _selection.Count == 0)
            {
                return;
            }

            ResetSelectionState();
            _selectedTrack = index;
            _selectedNode = -1;
            SaveSelectionToSession();
            _inspectorTimeErrorText = null;
            RefreshTimelineCanvasState();
            RefreshInspector();
        }

        private void OnTrackNameChanged(int index, string newName, TextField field)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || asset.tracks == null || index < 0 || index >= asset.tracks.Count ||
                asset.tracks[index] == null)
            {
                return;
            }

            var track = asset.tracks[index];
            var trimmed = newName == null ? string.Empty : newName.Trim();
            if (string.Equals(track.name, trimmed, System.StringComparison.Ordinal))
            {
                if (!string.Equals(newName, track.name, System.StringComparison.Ordinal))
                {
                    field.SetValueWithoutNotify(track.name);
                }

                return;
            }

            if (trimmed.Length == 0)
            {
                ShowFeedback("轨道名称不能为空，已恢复为「" + track.name + "」。", true);
                field.SetValueWithoutNotify(track.name);
                return;
            }

            if (ActTimelineEdits.RenameTrack(asset, index, trimmed))
            {
                ShowFeedback("已重命名轨道 " + (index + 1) + "：" + trimmed, false);
                // 只更新行 tooltip 与画布，不重建轨道头（避免销毁正在提交/编辑的文本控件）。
                if (index >= 0 && index < _trackHeaderRows.Count && _trackHeaderRows[index] != null)
                {
                    _trackHeaderRows[index].tooltip = "轨道 " + (index + 1) + "：" + trimmed + "（点击选中轨道）";
                }

                RefreshTimeline(false);
                RefreshValidation();
                RefreshToolbar();
            }
            else
            {
                field.SetValueWithoutNotify(track.name);
            }
        }

        private void OnTrackColorChanged(int index, Color color)
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            if (asset == null || asset.tracks == null || index < 0 || index >= asset.tracks.Count ||
                asset.tracks[index] == null)
            {
                return;
            }

            if (!ActTimelineEdits.SetTrackColor(asset, index, color))
            {
                return;
            }

            ShowFeedback("已修改轨道 " + (index + 1) + " 的颜色。", false);
            // 只更新该行色标与画布，不重建轨道头（ColorField 的颜色选择器交互中重建会打断取色）。
            if (index >= 0 && index < _trackHeaderColorBars.Count && _trackHeaderColorBars[index] != null)
            {
                _trackHeaderColorBars[index].style.backgroundColor = color;
            }

            RefreshTimeline(false);
            RefreshToolbar();
        }

        /// <summary>名称/颜色控件获得焦点时选中其轨道（控件自身消费点击事件，不会冒泡到轨道行）。</summary>
        private void OnTrackHeaderControlFocused(int index)
        {
            if (_pendingDeleteTrack >= 0 && _pendingDeleteTrack != index)
            {
                HideTrackDeletePrompt();
            }

            SelectTrack(index);
        }
    }
}
