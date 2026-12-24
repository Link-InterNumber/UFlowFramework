using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>时间轴布局常量：行高、刻度尺高度、轨道头宽度与内容尾部空白。</summary>
    public static class ActTimelineLayout
    {
        /// <summary>兼容旧常量：默认缩放（像素/秒）。Default zoom alias kept for tests and callers.</summary>
        public const float PixelsPerSecond = ActTimelineViewport.DefaultPixelsPerSecond;

        /// <summary>每条轨道行的高度（像素）。Height of one track row in pixels.</summary>
        public const float RowHeight = 46f;

        /// <summary>独立刻度尺画布的高度（像素）。Height of the pinned ruler canvas in pixels.</summary>
        public const float RulerHeight = 26f;

        /// <summary>左侧轨道头列宽度（像素）。Width of the pinned track-header column in pixels.</summary>
        public const float TrackHeaderWidth = 188f;

        /// <summary>时间轴最小内容宽度（像素）。Minimum timeline content width in pixels.</summary>
        public const float MinCanvasWidth = 420f;

        /// <summary>内容末尾额外保留的空白秒数（与视口常量同步）。Tail seconds kept after content.</summary>
        public const float TailSeconds = ActTimelineViewport.TailSeconds;

        /// <summary>主画布底部保留的空白高度（像素）：底部状态条（拖动/吸附/钳制提示）画在这条留白里，不遮挡节点块。</summary>
        public const float BottomPadding = 26f;

        /// <summary>轨道区域的最小高度（像素）。Minimum rows viewport height.</summary>
        public const float MinRowsHeight = 140f;
    }

    /// <summary>刻度尺的自适应主/次刻度计算（纯逻辑，随像素/秒缩放选择主刻度步长）。</summary>
    internal static class ActTimelineScale
    {
        public const int MinorDivisions = 5;
        private const float MinMajorPixels = 68f;
        private static readonly float[] Steps =
        {
            0.01f, 0.02f, 0.05f, 0.1f, 0.2f, 0.5f, 1f, 2f, 5f, 10f, 15f, 30f, 60f, 120f, 300f, 600f
        };

        /// <summary>选择使主刻度间距不小于约 68 像素的最小“整”秒步长。Picks a readable major tick step.</summary>
        public static float MajorStep(float pixelsPerSecond)
        {
            if (!(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond))
            {
                return 1f;
            }

            for (var i = 0; i < Steps.Length; i++)
            {
                if (Steps[i] * pixelsPerSecond >= MinMajorPixels)
                {
                    return Steps[i];
                }
            }

            return Steps[Steps.Length - 1];
        }

        public static float MinorStep(float pixelsPerSecond)
        {
            return MajorStep(pixelsPerSecond) / MinorDivisions;
        }

        /// <summary>按主刻度步长选择小数位并追加 s；使用固定区域格式避免逗号小数。Formats a seconds label.</summary>
        public static string FormatTime(float seconds, float majorStep)
        {
            var format = majorStep >= 1f ? "0" : majorStep >= 0.1f ? "0.0" : "0.00";
            return seconds.ToString(format, CultureInfo.InvariantCulture) + "s";
        }
    }

    /// <summary>
    /// 主时间轴画布（位于固定刻度尺下方、轨道头列右侧）：用 Painter2D 绘制轨道行、节点块、选区、
    /// 拖动预览/吸附指示/框选框与播放头。只在状态变化时 MarkDirtyRepaint，不逐帧重建列表。
    /// Custom-painted rows canvas (grid, node blocks, selection, drag preview, snap guide, marquee, playhead).
    /// </summary>
    internal sealed class ActTimelineCanvas : VisualElement
    {
        private readonly HashSet<long> _errorNodes = new HashSet<long>();
        private readonly HashSet<long> _selectedNodes = new HashSet<long>();

        public ActTimelineCanvas()
        {
            name = "ActTimelineCanvas";
            pickingMode = PickingMode.Position;
            generateVisualContent += OnGenerateVisualContent;
        }

        public ActAsset Asset { get; set; }

        public float PixelsPerSecond { get; set; } = ActTimelineLayout.PixelsPerSecond;

        public float RowHeight { get; set; } = ActTimelineLayout.RowHeight;

        public float PlayheadTime { get; set; }

        public bool SnapEnabled { get; set; } = true;

        public float SnapStep { get; set; } = ActSnapEngine.DefaultStep;

        /// <summary>当前是否显示拖动预览；为 false 时节点按资产原值绘制。Whether drag previews should be painted.</summary>
        public bool DragActive { get; set; }

        /// <summary>当前拖动会话（只读用于绘制预览、原位置虚影、吸附线与状态标签）。</summary>
        public ActDragSession DragSession { get; set; }

        /// <summary>框选框（主画布坐标，含负数/越界时由绘制器裁剪）；null 表示未框选。</summary>
        public Rect? Marquee { get; set; }

        public ActDrop? DropPreview { get; set; }

        /// <summary>未打开 Act 或没有任何轨道时显示的引导文字。Empty-state guidance text.</summary>
        public string EmptyMessage { get; set; } = "还没有轨道。点击上方「+ 轨道」添加轨道，再从节点库拖入节点。";

        public static long NodeKey(int trackIndex, int nodeIndex)
        {
            return ((long)(trackIndex + 1) << 32) | (uint)(nodeIndex + 1);
        }

        public bool HasError(int trackIndex, int nodeIndex)
        {
            return _errorNodes.Contains(NodeKey(trackIndex, nodeIndex));
        }

        public bool IsSelected(int trackIndex, int nodeIndex)
        {
            return _selectedNodes.Contains(NodeKey(trackIndex, nodeIndex));
        }

        public int SelectedCount => _selectedNodes.Count;

        public void SetErrorNodes(IEnumerable<ActProblem> problems)
        {
            _errorNodes.Clear();
            if (problems != null)
            {
                foreach (var problem in problems)
                {
                    if (problem.IsError && problem.TrackIndex >= 0 && problem.NodeIndex >= 0)
                    {
                        _errorNodes.Add(NodeKey(problem.TrackIndex, problem.NodeIndex));
                    }
                }
            }

            MarkDirtyRepaint();
        }

        public void SetSelection(IReadOnlyList<ActNodeRef> selection)
        {
            _selectedNodes.Clear();
            if (selection != null)
            {
                for (var i = 0; i < selection.Count; i++)
                {
                    _selectedNodes.Add(NodeKey(selection[i].TrackIndex, selection[i].NodeIndex));
                }
            }

            MarkDirtyRepaint();
        }

        public void Refresh()
        {
            MarkDirtyRepaint();
        }

        private void OnGenerateVisualContent(MeshGenerationContext mesh)
        {
            ActTimelinePainter.Paint(mesh, this);
        }
    }

    /// <summary>
    /// 固定在顶部的刻度尺画布：绘制主/次刻度、秒标签与可抓取的播放头把手/时间气泡；横向滚动与主画布同步。
    /// Pinned ruler canvas: ticks, second labels and the draggable playhead handle with a time pill.
    /// </summary>
    internal sealed class ActTimelineRulerCanvas : VisualElement
    {
        public ActTimelineRulerCanvas()
        {
            name = "ActTimelineRulerCanvas";
            pickingMode = PickingMode.Position;
            generateVisualContent += OnGenerateVisualContent;
        }

        public float PixelsPerSecond { get; set; } = ActTimelineLayout.PixelsPerSecond;

        public float PlayheadTime { get; set; }

        public void Refresh()
        {
            MarkDirtyRepaint();
        }

        private void OnGenerateVisualContent(MeshGenerationContext mesh)
        {
            ActTimelinePainter.PaintRuler(mesh, this);
        }
    }

    /// <summary>时间轴画布绘制实现；只读取画布/会话状态，不持有资产或修改数据。</summary>
    internal static class ActTimelinePainter
    {
        private static readonly Color CanvasBackground = new Color(0.075f, 0.085f, 0.105f, 1f);
        private static readonly Color RulerBackground = new Color(0.105f, 0.12f, 0.15f, 1f);
        private static readonly Color RowEven = new Color(0.095f, 0.108f, 0.135f, 1f);
        private static readonly Color RowOdd = new Color(0.085f, 0.097f, 0.122f, 1f);
        private static readonly Color Separator = new Color(0.24f, 0.27f, 0.33f, 0.75f);
        private static readonly Color GridLine = new Color(0.48f, 0.55f, 0.66f, 0.12f);
        private static readonly Color SnapGridLine = new Color(0.55f, 0.68f, 0.85f, 0.075f);
        private static readonly Color TickColor = new Color(0.58f, 0.64f, 0.74f, 0.9f);
        private static readonly Color RulerText = new Color(0.66f, 0.72f, 0.82f, 1f);
        private static readonly Color BlockText = new Color(0.96f, 0.97f, 1f, 1f);
        private static readonly Color BlockSubText = new Color(0.9f, 0.94f, 1f, 0.72f);
        private static readonly Color SelectedBorder = new Color(1f, 1f, 1f, 0.98f);
        private static readonly Color SelectedTint = new Color(0.36f, 0.68f, 1f, 1f);
        private static readonly Color ErrorBorder = new Color(1f, 0.36f, 0.32f, 1f);
        private static readonly Color ValidDrop = new Color(0.42f, 0.78f, 1f, 1f);
        private static readonly Color RejectDrop = new Color(1f, 0.38f, 0.34f, 1f);
        private static readonly Color PlayheadColor = new Color(1f, 0.77f, 0.3f, 1f);
        private static readonly Color PlayModeMarkerColor = new Color(1f, 0.78f, 0.38f, 1f);
        private static readonly Color PlayModeBadgeFill = new Color(0.36f, 0.27f, 0.08f, 0.98f);
        private static readonly Color PlayModeBadgeBorder = new Color(1f, 0.76f, 0.36f, 0.95f);
        private static readonly Color MutedText = new Color(0.62f, 0.68f, 0.77f, 1f);
        private static readonly Color DragValid = new Color(0.42f, 0.9f, 1f, 1f);
        private static readonly Color DragClamped = new Color(1f, 0.76f, 0.36f, 1f);
        private static readonly Color DragDiscarded = new Color(1f, 0.38f, 0.34f, 1f);
        private static readonly Color SnapGuide = new Color(0.46f, 0.95f, 1f, 1f);
        private static readonly Color MarqueeFill = new Color(0.35f, 0.65f, 1f, 0.16f);
        private static readonly Color MarqueeBorder = new Color(0.56f, 0.83f, 1f, 0.98f);

        public static void Paint(MeshGenerationContext mesh, ActTimelineCanvas canvas)
        {
            var width = canvas.layout.width;
            var height = canvas.layout.height;
            if (!(width > 0f) || !(height > 0f))
            {
                return;
            }

            var painter = mesh.painter2D;
            var rowHeight = canvas.RowHeight;
            var pps = canvas.PixelsPerSecond;
            var asset = canvas.Asset;
            var tracks = asset == null ? null : asset.tracks;
            var drag = canvas.DragActive ? canvas.DragSession : null;

            FillRect(painter, new Rect(0f, 0f, width, height), CanvasBackground);

            var majorStep = ActTimelineScale.MajorStep(pps);
            DrawGrid(painter, canvas, width, height, pps, majorStep, rowHeight);

            if (tracks == null || tracks.Count == 0)
            {
                var emptyMessage = string.IsNullOrEmpty(canvas.EmptyMessage)
                    ? "还没有轨道。点击上方「+ 轨道」添加轨道，再从节点库拖入节点。"
                    : canvas.EmptyMessage;
                mesh.DrawText(emptyMessage, new Vector2(14f, 18f), 12f, MutedText);
            }
            else
            {
                for (var trackIndex = 0; trackIndex < tracks.Count; trackIndex++)
                {
                    var rowTop = trackIndex * rowHeight;
                    if (rowTop >= height)
                    {
                        break;
                    }

                    var rowRect = new Rect(0f, rowTop, width, rowHeight);
                    FillRect(painter, rowRect, trackIndex % 2 == 0 ? RowEven : RowOdd);

                    var preview = canvas.DropPreview;
                    if (preview.HasValue && preview.Value.HasTrack && preview.Value.TrackIndex == trackIndex)
                    {
                        FillRect(painter, rowRect,
                            preview.Value.Allowed
                                ? new Color(0.24f, 0.55f, 0.95f, 0.18f)
                                : new Color(0.95f, 0.32f, 0.28f, 0.2f));
                    }

                    DrawLine(painter, new Vector2(0f, rowTop + rowHeight), new Vector2(width, rowTop + rowHeight),
                        Separator, 1f);

                    var track = tracks[trackIndex];
                    if (track == null)
                    {
                        mesh.DrawText("轨道数据丢失", new Vector2(10f, rowTop + 15f), 11f, ErrorBorder);
                        continue;
                    }

                    if (track.nodes == null)
                    {
                        continue;
                    }

                    for (var nodeIndex = 0; nodeIndex < track.nodes.Count; nodeIndex++)
                    {
                        if (drag != null && IsDragged(drag, trackIndex, nodeIndex))
                        {
                            continue;
                        }

                        var node = track.nodes[nodeIndex];
                        if (node == null)
                        {
                            PaintInvalidNode(mesh, painter, 0f, rowTop, rowHeight, "节点丢失", ErrorBorder);
                            continue;
                        }

                        PaintNode(mesh, painter, canvas, track, node, trackIndex, nodeIndex, rowTop, rowHeight, pps);
                    }

                    if (preview.HasValue && preview.Value.HasTrack && preview.Value.TrackIndex == trackIndex)
                    {
                        PaintDropFeedback(mesh, painter, preview.Value, rowTop, rowHeight, pps, width);
                    }
                }
            }

            if (drag != null && asset != null && tracks != null)
            {
                PaintDragPreview(mesh, painter, canvas, drag, width, height, rowHeight, pps);
            }

            PaintSnapGuide(mesh, painter, canvas, drag, width, height, pps);

            if (canvas.Marquee.HasValue)
            {
                PaintMarquee(painter, canvas.Marquee.Value, width, height);
            }

            var playheadX = Mathf.Clamp(canvas.PlayheadTime * pps, 0f, width);
            DrawLine(painter, new Vector2(playheadX, 0f), new Vector2(playheadX, height), PlayheadColor, 1.5f);
        }

        private static bool IsDragged(ActDragSession drag, int trackIndex, int nodeIndex)
        {
            if (drag == null || drag.Nodes == null)
            {
                return false;
            }

            for (var i = 0; i < drag.Nodes.Count; i++)
            {
                if (drag.Nodes[i].TrackIndex == trackIndex && drag.Nodes[i].NodeIndex == nodeIndex)
                {
                    return true;
                }
            }

            return false;
        }

        private static void DrawGrid(Painter2D painter, ActTimelineCanvas canvas, float width, float height,
            float pps, float majorStep, float rowHeight)
        {
            // 吸附网格：开启吸附且步长足够宽时画出淡竖线，让「吸附到网格」可见；过密时不画（避免糊成一片）。
            if (canvas.SnapEnabled && canvas.SnapStep > 0f && !float.IsInfinity(canvas.SnapStep))
            {
                var stepPixels = canvas.SnapStep * pps;
                if (stepPixels >= 8f && width / stepPixels <= 600f)
                {
                    var count = Mathf.FloorToInt(width / stepPixels);
                    for (var index = 1; index <= count; index++)
                    {
                        var x = index * stepPixels;
                        DrawLine(painter, new Vector2(x, 0f), new Vector2(x, height), SnapGridLine, 1f);
                    }
                }
            }

            for (var index = 1; ; index++)
            {
                var x = index * majorStep * pps;
                if (x > width)
                {
                    break;
                }

                DrawLine(painter, new Vector2(x, 0f), new Vector2(x, height), GridLine, 1f);
            }
        }

        public static void PaintRuler(MeshGenerationContext mesh, ActTimelineRulerCanvas ruler)
        {
            var width = ruler.layout.width;
            var height = ruler.layout.height;
            if (!(width > 0f) || !(height > 0f))
            {
                return;
            }

            var painter = mesh.painter2D;
            var pps = ruler.PixelsPerSecond;
            FillRect(painter, new Rect(0f, 0f, width, height), RulerBackground);

            var majorStep = ActTimelineScale.MajorStep(pps);
            var minorStep = majorStep / ActTimelineScale.MinorDivisions;

            // 次刻度与主刻度。
            for (var index = 0; ; index++)
            {
                var x = index * minorStep * pps;
                if (x > width)
                {
                    break;
                }

                var isMajor = index % ActTimelineScale.MinorDivisions == 0;
                var tickHeight = isMajor ? 8f : 4f;
                DrawLine(painter, new Vector2(x, height - tickHeight), new Vector2(x, height - 1f), TickColor, 1f);
            }

            // 主刻度时间标签。
            for (var index = 0; ; index++)
            {
                var seconds = index * majorStep;
                var x = seconds * pps;
                if (x > width - 4f)
                {
                    break;
                }

                if (index > 0 || x >= 0f)
                {
                    mesh.DrawText(ActTimelineScale.FormatTime(seconds, majorStep), new Vector2(x + 4f, 2f), 10f,
                        RulerText);
                }
            }

            DrawLine(painter, new Vector2(0f, height - 1f), new Vector2(width, height - 1f), Separator, 1f);

            // 可抓取的播放头把手：竖条 + 时间气泡。
            var playheadX = Mathf.Clamp(ruler.PlayheadTime * pps, 0f, width);
            FillRect(painter, new Rect(playheadX - 5f, 2f, 10f, height - 8f), PlayheadColor);
            FillRect(painter, new Rect(playheadX - 2f, height - 7f, 4f, 5f), new Color(0.22f, 0.16f, 0.05f, 0.9f));
            DrawLine(painter, new Vector2(playheadX, 0f), new Vector2(playheadX, height), PlayheadColor, 1.5f);

            var label = ruler.PlayheadTime.ToString("0.00", CultureInfo.InvariantCulture) + "s";
            var labelWidth = label.Length * 6.2f + 10f;
            var labelX = playheadX + 8f + labelWidth > width ? Mathf.Max(2f, playheadX - labelWidth - 4f) : playheadX + 8f;
            FillRect(painter, new Rect(labelX, 3f, labelWidth, 16f), new Color(0.05f, 0.06f, 0.08f, 0.92f));
            mesh.DrawText(label, new Vector2(labelX + 4f, 4f), 10f, PlayheadColor);
        }

        private static void PaintNode(MeshGenerationContext mesh, Painter2D painter, ActTimelineCanvas canvas,
            ActTrack track, ActNode node, int trackIndex, int nodeIndex, float rowTop, float rowHeight, float pps)
        {
            if (!ActSnapEngine.HasFiniteRange(node) || !(node.length >= ActNode.MinLength))
            {
                PaintInvalidNode(mesh, painter, 0f, rowTop, rowHeight, "时间无效", ErrorBorder);
                return;
            }

            var rect = ActSelectionEdits.NodeBlockRect(node, trackIndex, rowHeight, pps, 0f);
            if (rect.xMax < 0f || rect.xMin > canvas.layout.width + 400f)
            {
                return;
            }

            var hasError = canvas.HasError(trackIndex, nodeIndex);
            var selected = canvas.IsSelected(trackIndex, nodeIndex);

            var baseColor = track == null ? new Color(0.3f, 0.4f, 0.55f, 1f) : track.color;
            var fill = Color.Lerp(baseColor, new Color(0.12f, 0.14f, 0.18f, 1f), 0.22f);
            fill.a = 0.96f;
            if (hasError)
            {
                fill = Color.Lerp(fill, new Color(0.86f, 0.2f, 0.18f, 1f), 0.4f);
            }
            else if (selected)
            {
                fill = Color.Lerp(fill, Color.white, 0.16f);
                fill.a = 1f;
            }

            FillRect(painter, rect, fill);
            if (selected)
            {
                FillRect(painter, new Rect(rect.x, rect.y, Mathf.Min(4f, rect.width), rect.height), SelectedTint);
                StrokeRect(painter, rect, SelectedBorder, 2f);
                // 左右边缘手柄提示：可拖动改变时长。
                if (rect.width >= 16f)
                {
                    FillRect(painter, new Rect(rect.x + 3f, rect.y + 8f, 2f, rect.height - 16f), new Color(1f, 1f, 1f, 0.85f));
                    FillRect(painter, new Rect(rect.xMax - 5f, rect.y + 8f, 2f, rect.height - 16f), new Color(1f, 1f, 1f, 0.85f));
                }
            }
            else if (!hasError)
            {
                StrokeRect(painter, rect, new Color(1f, 1f, 1f, 0.16f), 1f);
                FillRect(painter, new Rect(rect.x + 1f, rect.y + 1f, Mathf.Max(0f, rect.width - 2f), 2f),
                    new Color(1f, 1f, 1f, 0.16f));
            }

            if (hasError)
            {
                StrokeRect(painter, rect, ErrorBorder, 2.5f);
                if (rect.width >= 28f)
                {
                    var badge = new Rect(rect.xMax - 16f, rect.y + 3f, 13f, 13f);
                    FillRect(painter, badge, ErrorBorder);
                    mesh.DrawText("!", new Vector2(badge.x + 4.5f, badge.y), 10f, new Color(0.1f, 0.02f, 0.02f, 1f));
                }
            }

            if (rect.width < 22f)
            {
                return;
            }

            var descriptor = ActNodeRegistry.Find(node.GetType());
            var label = descriptor == null ? node.GetType().Name : descriptor.DisplayName;
            if (string.IsNullOrEmpty(label))
            {
                label = node.GetType().Name;
            }

            var maxChars = Mathf.FloorToInt((rect.width - 16f) / 6.6f);
            if (maxChars < 1)
            {
                return;
            }

            if (label.Length > maxChars)
            {
                label = maxChars <= 1 ? "…" : label.Substring(0, maxChars - 1) + "…";
            }

            mesh.DrawText(label, new Vector2(rect.x + (selected ? 10f : 8f), rect.y + 7f), 11f, BlockText);

            // 仅 Play 模式执行的节点（音效、特效 Prefab 等）：时间轴块上以琥珀色竖条 + 「需 Play 模式预览」显著标记；
            // 文案来自 ActNodeDescriptor.PlayModePreviewText（与属性面板/节点库 tooltip 共用），普通节点仍显示起止时间。
            if (descriptor != null && descriptor.PlayModeOnly)
            {
                PaintPlayModeMarker(mesh, painter, rect, selected, hasError);
                return;
            }

            if (rect.width >= 96f)
            {
                var timeText = node.start.ToString("0.00", CultureInfo.InvariantCulture) + "s · " +
                               node.length.ToString("0.00", CultureInfo.InvariantCulture) + "s";
                mesh.DrawText(timeText, new Vector2(rect.x + (selected ? 10f : 8f), rect.y + 21f), 9f, BlockSubText);
            }
        }

        /// <summary>
        /// 在仅 Play 模式执行的节点块上绘制「需 Play 模式预览」标记：左侧琥珀色竖条始终可见；块宽足够时在第二行显示完整文案，
        /// 窄块回退为右上角 "P" 徽标（完整提示见属性面板与节点库 tooltip）。不改变节点块命中/选区几何。
        /// </summary>
        private static void PaintPlayModeMarker(MeshGenerationContext mesh, Painter2D painter, Rect rect, bool selected,
            bool hasError)
        {
            FillRect(painter, new Rect(rect.x + 1f, rect.y + 1f, 3f, rect.height - 2f), PlayModeMarkerColor);
            if (rect.width >= 74f)
            {
                mesh.DrawText(ActNodeDescriptor.PlayModePreviewText,
                    new Vector2(rect.x + (selected ? 10f : 8f), rect.y + 20f), 9f, PlayModeMarkerColor);
                return;
            }

            if (!hasError && rect.width >= 18f)
            {
                var badge = new Rect(rect.xMax - 14f, rect.y + 3f, 11f, 11f);
                FillRect(painter, badge, PlayModeBadgeFill);
                StrokeRect(painter, badge, PlayModeBadgeBorder, 1f);
                mesh.DrawText("P", new Vector2(badge.x + 3.2f, badge.y), 8.5f, PlayModeMarkerColor);
            }
        }

        private static void PaintInvalidNode(MeshGenerationContext mesh, Painter2D painter, float left, float rowTop,
            float rowHeight, string text, Color border)
        {
            var rect = new Rect(left, rowTop + 6f, 86f, rowHeight - 12f);
            FillRect(painter, rect, new Color(0.28f, 0.12f, 0.12f, 0.9f));
            StrokeRect(painter, rect, border, 1.5f);
            mesh.DrawText(text, new Vector2(rect.x + 8f, rect.y + 9f), 10f, BlockText);
        }

        private static void PaintDragPreview(MeshGenerationContext mesh, Painter2D painter, ActTimelineCanvas canvas,
            ActDragSession drag, float width, float height, float rowHeight, float pps)
        {
            var asset = canvas.Asset;
            if (asset == null || asset.tracks == null || drag.Nodes == null)
            {
                return;
            }

            Color stateColor;
            switch (drag.State)
            {
                case ActDragState.Valid:
                    stateColor = DragValid;
                    break;
                case ActDragState.Clamped:
                    stateColor = DragClamped;
                    break;
                default:
                    stateColor = DragDiscarded;
                    break;
            }

            for (var i = 0; i < drag.Nodes.Count; i++)
            {
                var pair = drag.Nodes[i];
                if (pair.TrackIndex < 0 || pair.TrackIndex >= asset.tracks.Count)
                {
                    continue;
                }

                var track = asset.tracks[pair.TrackIndex];
                if (track == null)
                {
                    continue;
                }

                var rowTop = pair.TrackIndex * rowHeight;
                if (rowTop >= height)
                {
                    continue;
                }

                // 原位置虚影（移动/拉边前）用低对比度描边显示，便于看出位移量。
                var originalRect = BlockRect(pair.OriginalStart, pair.OriginalLength, pair.TrackIndex, rowHeight, pps);
                if (originalRect.width > 0f && (pair.Start != pair.OriginalStart || pair.Length != pair.OriginalLength))
                {
                    StrokeRect(painter, originalRect, new Color(1f, 1f, 1f, 0.3f), 1f);
                }

                var rect = BlockRect(pair.Start, pair.Length, pair.TrackIndex, rowHeight, pps);
                if (rect.width <= 0f)
                {
                    continue;
                }

                var baseFill = track.color;
                var fill = Color.Lerp(baseFill, new Color(0.12f, 0.14f, 0.18f, 1f), 0.18f);
                fill = Color.Lerp(fill, stateColor, 0.22f);
                fill.a = drag.State == ActDragState.Discarded ? 0.6f : 0.98f;
                FillRect(painter, rect, fill);
                StrokeRect(painter, rect, stateColor, 2.5f);

                if (rect.width >= 16f)
                {
                    FillRect(painter, new Rect(rect.x + 3f, rect.y + 8f, 2f, rect.height - 16f), stateColor);
                    FillRect(painter, new Rect(rect.xMax - 5f, rect.y + 8f, 2f, rect.height - 16f), stateColor);
                }

                if (rect.width >= 30f)
                {
                    var node = pair.NodeIndex >= 0 && pair.NodeIndex < track.nodes.Count ? track.nodes[pair.NodeIndex] : null;
                    var label = node == null ? "节点" : DisplayName(node);
                    var maxChars = Mathf.FloorToInt((rect.width - 14f) / 6.6f);
                    if (maxChars >= 1)
                    {
                        if (label.Length > maxChars)
                        {
                            label = maxChars <= 1 ? "…" : label.Substring(0, maxChars - 1) + "…";
                        }

                        mesh.DrawText(label, new Vector2(rect.x + 8f, rect.y + 8f), 11f, BlockText);
                    }
                }
            }

            // 状态标签固定在画布底部左侧（避开顶部吸附指示标签与节点块），长文本按宽度截断。
            if (!drag.TryGetPrimary(out var primary))
            {
                return;
            }

            var tag = BuildDragTag(drag, primary, canvas.SnapStep);
            if (string.IsNullOrEmpty(tag))
            {
                return;
            }

            var tagMaxChars = Mathf.Max(12, Mathf.FloorToInt((width - 20f) / 6.3f));
            if (tag.Length > tagMaxChars)
            {
                tag = tag.Substring(0, tagMaxChars - 1) + "…";
            }

            var tagWidth = Mathf.Min(width - 8f, tag.Length * 6.3f + 14f);
            var tagX = 4f;
            var tagY = Mathf.Max(1f, height - 21f);
            FillRect(painter, new Rect(tagX, tagY, tagWidth, 18f), new Color(0.05f, 0.06f, 0.08f, 0.95f));
            StrokeRect(painter, new Rect(tagX, tagY, tagWidth, 18f), stateColor, 1f);
            mesh.DrawText(tag, new Vector2(tagX + 6f, tagY + 2.5f), 10f, stateColor);
        }

        private static string DisplayName(ActNode node)
        {
            var descriptor = ActNodeRegistry.Find(node.GetType());
            var label = descriptor == null ? node.GetType().Name : descriptor.DisplayName;
            return string.IsNullOrEmpty(label) ? node.GetType().Name : label;
        }

        private static string BuildDragTag(ActDragSession drag, ActNodePreview primary, float snapStep)
        {
            var start = primary.Start.ToString("0.00", CultureInfo.InvariantCulture);
            var length = primary.Length.ToString("0.00", CultureInfo.InvariantCulture);
            var end = (primary.Start + primary.Length).ToString("0.00", CultureInfo.InvariantCulture);
            var delta = (primary.Start - primary.OriginalStart).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
            var snapText = drag.Snap.Snapped ? " · 吸附 " + drag.Snap.Describe(snapStep) : string.Empty;
            if (drag.State == ActDragState.Discarded)
            {
                return "✗ 丢弃：" + (drag.Reason ?? "落点无效");
            }

            var clamped = drag.State == ActDragState.Clamped;
            var reason = drag.Reason ?? string.Empty;
            if (reason.StartsWith("已钳制：", System.StringComparison.Ordinal))
            {
                reason = reason.Substring("已钳制：".Length);
            }

            var clampNote = clamped ? " · " + (string.IsNullOrEmpty(reason) ? "已到合法边界" : reason) : string.Empty;
            switch (drag.Mode)
            {
                case ActDragMode.Move:
                {
                    var prefix = drag.Nodes.Count > 1 ? "移动 " + drag.Nodes.Count + " 个 → " + start + " s（" + delta + "）" : "移动 → " + start + " s";
                    if (clamped)
                    {
                        return "已钳制：" + prefix + (string.IsNullOrEmpty(clampNote) ? " · 已到合法边界" : clampNote);
                    }

                    return prefix + snapText;
                }
                case ActDragMode.ResizeStart:
                    return (clamped ? "已钳制：开始 " : "拖左缘：开始 ") + start + " s · 时长 " + length + " s" + (clamped ? (string.IsNullOrEmpty(clampNote) ? " · 已到合法边界" : clampNote) : snapText);
                default:
                    return (clamped ? "已钳制：时长 " : "拖右缘：时长 ") + length + " s · 结束 " + end + " s" + (clamped ? (string.IsNullOrEmpty(clampNote) ? " · 已到合法边界" : clampNote) : snapText);
            }
        }

        private static Rect BlockRect(float start, float length, int trackIndex, float rowHeight, float pps)
        {
            if (!ActSnapEngine.IsFinite(start) || !ActSnapEngine.IsFinite(length) || start < 0f || length <= 0f)
            {
                return new Rect(0f, 0f, 0f, 0f);
            }

            var left = start * pps;
            var right = Mathf.Max((start + length) * pps, left + ActSelectionEdits.MinBlockWidth);
            var top = trackIndex * rowHeight + ActSelectionEdits.BlockInset;
            return new Rect(left, top, right - left, Mathf.Max(1f, rowHeight - ActSelectionEdits.BlockInset * 2f));
        }

        private static void PaintSnapGuide(MeshGenerationContext mesh, Painter2D painter, ActTimelineCanvas canvas,
            ActDragSession drag, float width, float height, float pps)
        {
            if (drag == null || drag.State == ActDragState.Discarded || !drag.Snap.Snapped)
            {
                return;
            }

            var x = Mathf.Clamp(drag.Snap.IndicatorTime * pps, 0f, width);
            DrawLine(painter, new Vector2(x, 0f), new Vector2(x, height), SnapGuide, 1.5f);
            // 顶部菱形标记。
            painter.fillColor = SnapGuide;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x, 0f));
            painter.LineTo(new Vector2(x + 5f, 5f));
            painter.LineTo(new Vector2(x, 10f));
            painter.LineTo(new Vector2(x - 5f, 5f));
            painter.ClosePath();
            painter.Fill();

            var text = "吸附：" + drag.Snap.Describe(canvas.SnapStep);
            var tagWidth = text.Length * 6.2f + 12f;
            var tagX = Mathf.Clamp(x + 8f, 2f, Mathf.Max(2f, width - tagWidth - 2f));
            FillRect(painter, new Rect(tagX, 2f, tagWidth, 17f), new Color(0.04f, 0.09f, 0.11f, 0.95f));
            StrokeRect(painter, new Rect(tagX, 2f, tagWidth, 17f), SnapGuide, 1f);
            mesh.DrawText(text, new Vector2(tagX + 5f, 3.5f), 10f, SnapGuide);
        }

        private static void PaintMarquee(Painter2D painter, Rect marquee, float width, float height)
        {
            var xMin = Mathf.Max(0f, marquee.xMin);
            var yMin = Mathf.Max(0f, marquee.yMin);
            var xMax = Mathf.Min(width, marquee.xMax);
            var yMax = Mathf.Min(height, marquee.yMax);
            if (!(xMax - xMin > 0f) || !(yMax - yMin > 0f))
            {
                return;
            }

            var rect = new Rect(xMin, yMin, xMax - xMin, yMax - yMin);
            FillRect(painter, rect, MarqueeFill);
            StrokeRect(painter, rect, MarqueeBorder, 1.2f);
        }

        private static void PaintDropFeedback(MeshGenerationContext mesh, Painter2D painter, ActDrop drop,
            float rowTop, float rowHeight, float pps, float width)
        {
            var color = drop.Allowed ? ValidDrop : RejectDrop;
            var x = Mathf.Clamp(drop.Start * pps, 0f, width);
            DrawLine(painter, new Vector2(x, rowTop + 2f), new Vector2(x, rowTop + rowHeight - 2f), color, 2.5f);
            FillRect(painter, new Rect(x - 4f, rowTop + 1f, 8f, 4f), color);

            if (drop.Length > 0f)
            {
                var ghostWidth = Mathf.Max(drop.Length * pps, 6f);
                var ghostRect = new Rect(x, rowTop + 6f, Mathf.Min(ghostWidth, Mathf.Max(0f, width - x)), rowHeight - 12f);
                if (ghostRect.width > 1f)
                {
                    StrokeRect(painter, ghostRect, color, 1.5f);
                }
            }

            var tag = drop.Allowed
                ? drop.Start.ToString("0.00", CultureInfo.InvariantCulture) + " s"
                : "拒绝：" + drop.Error;
            var tagWidth = tag.Length * 10.5f + 12f;
            var tagX = Mathf.Clamp(x + 6f, 2f, Mathf.Max(2f, width - tagWidth - 2f));
            FillRect(painter, new Rect(tagX, rowTop + 3f, tagWidth, 17f), new Color(0.06f, 0.07f, 0.09f, 0.94f));
            mesh.DrawText(tag, new Vector2(tagX + 5f, rowTop + 4.5f), 10f, color);
        }

        private static void FillRect(Painter2D painter, Rect rect, Color color)
        {
            if (rect.width <= 0f || rect.height <= 0f)
            {
                return;
            }

            painter.fillColor = color;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.LineTo(new Vector2(rect.xMin, rect.yMax));
            painter.ClosePath();
            painter.Fill();
        }

        private static void StrokeRect(Painter2D painter, Rect rect, Color color, float lineWidth)
        {
            if (rect.width <= 0f || rect.height <= 0f)
            {
                return;
            }

            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.LineTo(new Vector2(rect.xMin, rect.yMax));
            painter.ClosePath();
            painter.Stroke();
        }

        private static void DrawLine(Painter2D painter, Vector2 from, Vector2 to, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            painter.BeginPath();
            painter.MoveTo(from);
            painter.LineTo(to);
            painter.Stroke();
        }
    }
}
