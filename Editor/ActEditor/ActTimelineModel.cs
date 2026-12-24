using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 时间轴内一个节点的轻量引用（轨道下标 + 轨道内节点下标，均从 0 开始）。多选、批量编辑与校验定位共用。
    /// Lightweight reference to a node inside an Act (zero-based track and node indices).
    /// </summary>
    public readonly struct ActNodeRef : IEquatable<ActNodeRef>
    {
        /// <summary>轨道下标；无引用时为 -1。Zero-based track index, or -1 for none.</summary>
        public int TrackIndex { get; }

        /// <summary>轨道内节点下标；无引用时为 -1。Zero-based node index, or -1 for none.</summary>
        public int NodeIndex { get; }

        /// <summary>是否指向一个具体位置（下标均非负）。Whether both indices are non-negative.</summary>
        public bool IsValid => TrackIndex >= 0 && NodeIndex >= 0;

        /// <summary>空引用（-1, -1）。Empty reference.</summary>
        public static ActNodeRef None => new ActNodeRef(-1, -1);

        public ActNodeRef(int trackIndex, int nodeIndex)
        {
            TrackIndex = trackIndex;
            NodeIndex = nodeIndex;
        }

        public bool Equals(ActNodeRef other)
        {
            return TrackIndex == other.TrackIndex && NodeIndex == other.NodeIndex;
        }

        public override bool Equals(object obj)
        {
            return obj is ActNodeRef other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (TrackIndex * 397) ^ NodeIndex;
        }

        public static bool operator ==(ActNodeRef left, ActNodeRef right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(ActNodeRef left, ActNodeRef right)
        {
            return !left.Equals(right);
        }

        public override string ToString()
        {
            return "T" + TrackIndex + "N" + NodeIndex;
        }
    }

    /// <summary>
    /// 一次节点拖动/拉边/微移的候选结果：记录拖动开始前的原始时间与当前预览时间。
    /// 拖动期间资产不被修改；只有手势提交时才把预览写入资产并登记一次 Undo。
    /// One evaluated drag candidate; originals stay untouched until the gesture commits.
    /// </summary>
    public struct ActNodePreview
    {
        /// <summary>所在轨道下标。Zero-based track index.</summary>
        public int TrackIndex;

        /// <summary>轨道内节点下标。Zero-based node index.</summary>
        public int NodeIndex;

        /// <summary>节点 id（用于提交时确认仍是同一节点）。Node id confirming the same node at commit time.</summary>
        public string Id;

        /// <summary>手势开始前的开始时间（秒）。Start before the gesture.</summary>
        public float OriginalStart;

        /// <summary>手势开始前的时长（秒）。Length before the gesture.</summary>
        public float OriginalLength;

        /// <summary>当前预览的开始时间（秒）。Preview start in seconds.</summary>
        public float Start;

        /// <summary>当前预览的时长（秒）。Preview length in seconds.</summary>
        public float Length;

        /// <summary>创建预览项。Creates a preview item.</summary>
        public ActNodePreview(int trackIndex, int nodeIndex, string id, float start, float length)
        {
            TrackIndex = trackIndex;
            NodeIndex = nodeIndex;
            Id = id;
            OriginalStart = start;
            OriginalLength = length;
            Start = start;
            Length = length;
        }

        /// <summary>恢复为手势开始前的时间。Resets the preview to the original time.</summary>
        public void Reset()
        {
            Start = OriginalStart;
            Length = OriginalLength;
        }
    }

    /// <summary>节点拖动的手势类型。Kind of node transform gesture.</summary>
    public enum ActDragMode
    {
        /// <summary>移动一个或多个节点（改变 start，保留相对偏移）。Move the selection (changes start, keeps offsets).</summary>
        Move,

        /// <summary>拖左边缘：改变 start 与 length，结束时间不变。Drag left edge: changes start and length, keeping the end.</summary>
        ResizeStart,

        /// <summary>拖右边缘：只改变 length。Drag right edge: changes length only.</summary>
        ResizeEnd
    }

    /// <summary>拖动预览状态：合法、被钳制到合法范围、或将被丢弃（松开不生效）。State of a drag preview.</summary>
    public enum ActDragState
    {
        /// <summary>落点完全合法，松开即提交。The proposed position is legal and will commit on release.</summary>
        Valid,

        /// <summary>落点被自动钳制到最近合法范围，松开提交钳制后的位置。The position was clamped to a legal range.</summary>
        Clamped,

        /// <summary>落点无效/在轨道区域外，松开丢弃且不修改资产。The drop is rejected; releasing leaves the asset untouched.</summary>
        Discarded
    }

    /// <summary>吸附命中的目标类型。Which kind of target the snap hit.</summary>
    public enum ActSnapSource
    {
        /// <summary>未吸附（吸附关闭，或结果被钳制后不再显示吸附）。No active snap.</summary>
        None,

        /// <summary>吸附到吸附步长网格。Snapped to the snap-step grid.</summary>
        Grid,

        /// <summary>吸附到时间 0。Snapped to time zero.</summary>
        Zero,

        /// <summary>吸附到播放头时间。Snapped to the playhead time.</summary>
        Playhead,

        /// <summary>吸附到另一个节点的开始时间。Snapped to another node's start.</summary>
        NodeStart,

        /// <summary>吸附到另一个节点的结束时间。Snapped to another node's end.</summary>
        NodeEnd
    }

    /// <summary>
    /// 吸附结果：被吸附的边值、指示线位置与命中来源。时间轴据此绘制吸附指示与文字。
    /// Result of snapping one edge: the snapped edge time, the guide time and which target produced it.
    /// </summary>
    public readonly struct ActSnapOutcome
    {
        /// <summary>是否命中吸附目标。Whether a snap target was chosen.</summary>
        public bool Snapped { get; }

        /// <summary>吸附后的边值：移动/拖左缘时为开始时间，拖右缘时为结束时间（秒）。Snapped edge time.</summary>
        public float Time { get; }

        /// <summary>吸附指示线所在时间（秒）：目标边界/播放头/0/网格线。Time where the guide line is drawn.</summary>
        public float IndicatorTime { get; }

        /// <summary>命中来源。Target kind.</summary>
        public ActSnapSource Source { get; }

        /// <summary>命中的其他节点所在轨道；非节点边界时为 -1。Target node's track, or -1.</summary>
        public int TargetTrackIndex { get; }

        /// <summary>命中的其他节点下标；非节点边界时为 -1。Target node index, or -1.</summary>
        public int TargetNodeIndex { get; }

        /// <summary>
        /// 移动时若为 true，表示是把被拖节点的结束边对齐到了目标边界（<see cref="Time"/> = 目标边界 − 节点时长）；
        /// 否则是把开始边对齐到目标边界。<see cref="IndicatorTime"/> 始终是目标边界本身。
        /// When true the moving node's end edge was aligned to the target boundary instead of its start.
        /// </summary>
        public bool AlignedEnd { get; }

        /// <summary>未吸附的空结果。Empty outcome.</summary>
        public static ActSnapOutcome None => default;

        public ActSnapOutcome(bool snapped, float time, float indicatorTime, ActSnapSource source,
            int targetTrackIndex = -1, int targetNodeIndex = -1, bool alignedEnd = false)
        {
            Snapped = snapped;
            Time = snapped ? time : 0f;
            IndicatorTime = snapped ? indicatorTime : 0f;
            Source = snapped ? source : ActSnapSource.None;
            TargetTrackIndex = snapped ? targetTrackIndex : -1;
            TargetNodeIndex = snapped ? targetNodeIndex : -1;
            AlignedEnd = snapped && alignedEnd;
        }

        /// <summary>给作者看的中文吸附来源描述（如「网格 0.10s」「节点结束 3.00s」「播放头 2.50s」）。</summary>
        public string Describe(float step)
        {
            switch (Source)
            {
                case ActSnapSource.Grid:
                    return "网格 " + ActSnapEngine.SanitizeStep(step).ToString("0.###", CultureInfo.InvariantCulture) + "s";
                case ActSnapSource.Zero:
                    return "起点 0.00s";
                case ActSnapSource.Playhead:
                    return "播放头 " + Time.ToString("0.00", CultureInfo.InvariantCulture) + "s";
                case ActSnapSource.NodeStart:
                    return "节点开始 " + IndicatorTime.ToString("0.00", CultureInfo.InvariantCulture) + "s";
                case ActSnapSource.NodeEnd:
                    return "节点结束 " + IndicatorTime.ToString("0.00", CultureInfo.InvariantCulture) + "s";
                default:
                    return string.Empty;
            }
        }
    }

    /// <summary>
    /// 吸附计算的纯逻辑：以被拖动的一条边为对象，在网格、0、播放头、其他节点开始/结束边界中选最近目标。
    /// 网格候选始终存在（开启吸附时）；其他目标只在比网格更近时才胜出（严格小于，平局保留网格）。
    /// 吸附结果不负责范围/重叠合法性，由 <see cref="ActDragEvaluator"/> 随后钳制。
    /// Pure snapping math: picks the nearest of the grid, zero, playhead and other node boundaries.
    /// Legality (min length, no overlap) is enforced afterwards by <see cref="ActDragEvaluator"/>.
    /// </summary>
    public static class ActSnapEngine
    {
        /// <summary>默认吸附步长（秒）。Default snap step in seconds.</summary>
        public const float DefaultStep = 0.1f;

        /// <summary>允许的最小吸附步长（秒）。Smallest accepted snap step.</summary>
        public const float MinStep = 0.001f;

        /// <summary>允许的最大吸附步长（秒）。Largest accepted snap step.</summary>
        public const float MaxStep = 10f;

        /// <summary>Shift 微移相对普通方向键的步长倍数。Shift-nudge multiplier over the regular arrow-key step.</summary>
        public const float ShiftNudgeMultiplier = 5f;

        private const float TieEpsilon = 1e-5f;

        /// <summary>
        /// 规范化吸附步长：NaN/Inf/≤0 回退到默认 0.1s，其余钳制到 [0.001, 10] 秒。
        /// Sanitizes a snap step; invalid values fall back to <see cref="DefaultStep"/>.
        /// </summary>
        public static float SanitizeStep(float step)
        {
            if (float.IsNaN(step) || float.IsInfinity(step) || step <= 0f)
            {
                return DefaultStep;
            }

            return Mathf.Clamp(step, MinStep, MaxStep);
        }

        /// <summary>
        /// 方向键微移的位移量：方向（+1 向后 / −1 向前）× 吸附步长；按住 Shift 时步长放大 5 倍。
        /// Arrow-key nudge delta: direction × snap step, ×5 while Shift is held.
        /// </summary>
        public static float NudgeDelta(float snapStep, bool shift, int direction)
        {
            if (direction == 0)
            {
                return 0f;
            }

            var step = SanitizeStep(snapStep);
            if (shift)
            {
                step *= ShiftNudgeMultiplier;
            }

            return direction > 0 ? step : -step;
        }

        /// <summary>是否为有限且非负的时间值。Whether a time is finite and non-negative.</summary>
        public static bool IsUsableTime(float time)
        {
            return !float.IsNaN(time) && !float.IsInfinity(time) && time >= 0f;
        }

        /// <summary>
        /// 拖动单个/多个节点时，为「主节点开始边」找吸附目标。会同时考虑主节点开始边对齐边界、以及主节点结束边
        /// 对齐边界（此时开始边候选 = 边界 − 主节点时长）；主节点与其他被移动节点不作为吸附目标，其余任意轨道
        /// 上的节点开始/结束边界都可作为目标。
        /// Snaps the primary node's start edge while moving; aligns either its start or its end edge to any other
        /// node's boundary on any track (moving nodes themselves are excluded as targets).
        /// </summary>
        public static ActSnapOutcome SnapMoveStart(ActAsset asset, IReadOnlyList<ActNodePreview> moving,
            int primaryIndex, float rawStart, float step, float playhead)
        {
            step = SanitizeStep(step);
            if (!IsFinite(rawStart))
            {
                rawStart = 0f;
            }

            var hasPrimary = moving != null && primaryIndex >= 0 && primaryIndex < moving.Count;
            var primaryLength = hasPrimary ? moving[primaryIndex].OriginalLength : 0f;
            var best = BuildGridOutcome(rawStart, step);
            var bestDistance = Mathf.Abs(best.Time - rawStart);

            ConsiderFixedTarget(ref best, ref bestDistance, Mathf.Abs(rawStart), 0f, ActSnapSource.Zero);
            if (IsUsableTime(playhead))
            {
                ConsiderFixedTarget(ref best, ref bestDistance, Mathf.Abs(playhead - rawStart), playhead,
                    ActSnapSource.Playhead);
            }

            if (asset == null || asset.tracks == null)
            {
                return best;
            }

            for (var trackIndex = 0; trackIndex < asset.tracks.Count; trackIndex++)
            {
                var track = asset.tracks[trackIndex];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var nodeIndex = 0; nodeIndex < track.nodes.Count; nodeIndex++)
                {
                    var node = track.nodes[nodeIndex];
                    if (node == null || IsMoving(moving, trackIndex, nodeIndex) || !HasFiniteRange(node))
                    {
                        continue;
                    }

                    // 开始边对齐到 other.start / other.end。
                    ConsiderBoundary(ref best, ref bestDistance, rawStart, node.start, ActSnapSource.NodeStart,
                        trackIndex, nodeIndex);
                    ConsiderBoundary(ref best, ref bestDistance, rawStart, node.End, ActSnapSource.NodeEnd,
                        trackIndex, nodeIndex);

                    // 结束边对齐到边界：开始边候选 = 边界 − 主节点时长。
                    if (hasPrimary && primaryLength > 0f)
                    {
                        var candidateStart = node.start - primaryLength;
                        if (candidateStart >= 0f)
                        {
                            ConsiderEndAligned(ref best, ref bestDistance, rawStart, candidateStart, node.start,
                                ActSnapSource.NodeStart, trackIndex, nodeIndex);
                        }

                        candidateStart = node.End - primaryLength;
                        if (candidateStart >= 0f)
                        {
                            ConsiderEndAligned(ref best, ref bestDistance, rawStart, candidateStart, node.End,
                                ActSnapSource.NodeEnd, trackIndex, nodeIndex);
                        }
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// 拖左边缘时，为新的开始边找吸附目标（网格、0、播放头、其他节点开始/结束边界；排除自身）。
        /// 不考虑最小时长与重叠限制，由评估器钳制。
        /// Snaps the new start edge while resizing the left edge; limits are applied by the evaluator.
        /// </summary>
        public static ActSnapOutcome SnapResizeStart(ActAsset asset, int trackIndex, int nodeIndex, float rawStart,
            float step, float playhead)
        {
            step = SanitizeStep(step);
            if (!IsFinite(rawStart))
            {
                rawStart = 0f;
            }

            var best = BuildGridOutcome(rawStart, step);
            var bestDistance = Mathf.Abs(best.Time - rawStart);

            ConsiderFixedTarget(ref best, ref bestDistance, Mathf.Abs(rawStart), 0f, ActSnapSource.Zero);
            if (IsUsableTime(playhead))
            {
                ConsiderFixedTarget(ref best, ref bestDistance, Mathf.Abs(playhead - rawStart), playhead,
                    ActSnapSource.Playhead);
            }

            ConsiderOtherBoundaries(ref best, ref bestDistance, asset, trackIndex, nodeIndex, rawStart, step);
            return best;
        }

        /// <summary>
        /// 拖右边缘时，为新的结束边找吸附目标（网格、播放头、其他节点开始/结束边界；排除自身）。
        /// 0 不作为结束边目标（节点时长至少 0.01s，结束边不会为 0）。限制由评估器钳制。
        /// Snaps the new end edge while resizing the right edge; limits are applied by the evaluator.
        /// </summary>
        public static ActSnapOutcome SnapResizeEnd(ActAsset asset, int trackIndex, int nodeIndex, float rawEnd,
            float step, float playhead)
        {
            step = SanitizeStep(step);
            if (!IsFinite(rawEnd))
            {
                rawEnd = 0f;
            }

            var best = BuildGridOutcome(rawEnd, step);
            var bestDistance = Mathf.Abs(best.Time - rawEnd);

            if (IsUsableTime(playhead))
            {
                ConsiderFixedTarget(ref best, ref bestDistance, Mathf.Abs(playhead - rawEnd), playhead,
                    ActSnapSource.Playhead);
            }

            ConsiderOtherBoundaries(ref best, ref bestDistance, asset, trackIndex, nodeIndex, rawEnd, step);
            return best;
        }

        private static void ConsiderOtherBoundaries(ref ActSnapOutcome best, ref float bestDistance, ActAsset asset,
            int trackIndex, int nodeIndex, float rawEdge, float step)
        {
            if (asset == null || asset.tracks == null)
            {
                return;
            }

            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    if (t == trackIndex && n == nodeIndex)
                    {
                        continue;
                    }

                    var node = track.nodes[n];
                    if (node == null || !HasFiniteRange(node))
                    {
                        continue;
                    }

                    ConsiderBoundary(ref best, ref bestDistance, rawEdge, node.start, ActSnapSource.NodeStart, t, n);
                    ConsiderBoundary(ref best, ref bestDistance, rawEdge, node.End, ActSnapSource.NodeEnd, t, n);
                }
            }
        }

        private static ActSnapOutcome BuildGridOutcome(float raw, float step)
        {
            var snapped = Mathf.Round(raw / step) * step;
            if (Mathf.Abs(snapped) < 1e-6f)
            {
                // 网格值为 0 时直接标为「起点 0」，比「网格」更能说明吸附目标。
                return new ActSnapOutcome(true, 0f, 0f, ActSnapSource.Zero);
            }

            if (snapped < 0f)
            {
                snapped = 0f;
            }

            return new ActSnapOutcome(true, snapped, snapped, ActSnapSource.Grid);
        }

        private static void ConsiderFixedTarget(ref ActSnapOutcome best, ref float bestDistance, float distance,
            float target, ActSnapSource source)
        {
            if (distance < bestDistance - TieEpsilon)
            {
                bestDistance = distance;
                best = new ActSnapOutcome(true, target, target, source);
            }
        }

        private static void ConsiderBoundary(ref ActSnapOutcome best, ref float bestDistance, float rawEdge,
            float boundary, ActSnapSource source, int trackIndex, int nodeIndex)
        {
            if (!IsUsableTime(boundary))
            {
                return;
            }

            var distance = Mathf.Abs(boundary - rawEdge);
            if (distance < bestDistance - TieEpsilon)
            {
                bestDistance = distance;
                best = new ActSnapOutcome(true, boundary, boundary, source, trackIndex, nodeIndex);
            }
        }

        private static void ConsiderEndAligned(ref ActSnapOutcome best, ref float bestDistance, float rawStart,
            float candidateStart, float boundary, ActSnapSource source, int trackIndex, int nodeIndex)
        {
            if (!IsUsableTime(boundary) || candidateStart < 0f)
            {
                return;
            }

            var distance = Mathf.Abs(candidateStart - rawStart);
            if (distance < bestDistance - TieEpsilon)
            {
                bestDistance = distance;
                best = new ActSnapOutcome(true, candidateStart, boundary, source, trackIndex, nodeIndex, true);
            }
        }

        private static bool IsMoving(IReadOnlyList<ActNodePreview> moving, int trackIndex, int nodeIndex)
        {
            if (moving == null)
            {
                return false;
            }

            for (var i = 0; i < moving.Count; i++)
            {
                if (moving[i].TrackIndex == trackIndex && moving[i].NodeIndex == nodeIndex)
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool HasFiniteRange(ActNode node)
        {
            if (node == null)
            {
                return false;
            }

            var start = node.start;
            var length = node.length;
            var end = start + length;
            return !float.IsNaN(start) && !float.IsInfinity(start) && start >= 0f &&
                   !float.IsNaN(length) && !float.IsInfinity(length) && length >= 0f &&
                   !float.IsNaN(end) && !float.IsInfinity(end);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    /// <summary>
    /// 时间轴视口的纯数学：指针 ↔ 时间映射、以指针为锚的缩放、滚动钳制与播放头擦洗换算。
    /// 缩放/滚动本身由窗口写入 ScrollView；这里只做可测试的数值计算。
    /// Pure viewport math: time/pixel mapping, pointer-anchored zoom, scroll clamping and playhead scrubbing.
    /// </summary>
    public static class ActTimelineViewport
    {
        /// <summary>最小缩放（像素/秒）。Minimum zoom in pixels per second.</summary>
        public const float MinPixelsPerSecond = 20f;

        /// <summary>最大缩放（像素/秒）。Maximum zoom in pixels per second.</summary>
        public const float MaxPixelsPerSecond = 1200f;

        /// <summary>默认缩放（像素/秒）。Default zoom in pixels per second.</summary>
        public const float DefaultPixelsPerSecond = 100f;

        /// <summary>缩放按钮每步的倍率。Multiplier per zoom button step.</summary>
        public const float ButtonZoomFactor = 1.25f;

        /// <summary>滚轮每个增量单位的缩放倍率底数（1.12^delta）。Zoom base per wheel delta unit.</summary>
        public const float WheelZoomBase = 1.12f;

        /// <summary>单个滚轮增量单位对应的滚动像素。Scroll pixels per wheel delta unit.</summary>
        public const float WheelScrollPixels = 32f;

        /// <summary>内容在最后一个节点/播放头之后保留的空白秒数。Tail seconds kept after content.</summary>
        public const float TailSeconds = 2f;

        /// <summary>内容最小秒数（保证空 Act 也有可点击/可擦洗的宽度）。Minimum content seconds.</summary>
        public const float MinContentSeconds = 4f;

        /// <summary>把缩放钳制到允许范围；非法值回退到默认缩放。Clamps zoom to the allowed range.</summary>
        public static float ClampPixelsPerSecond(float pixelsPerSecond)
        {
            if (float.IsNaN(pixelsPerSecond) || float.IsInfinity(pixelsPerSecond) || pixelsPerSecond <= 0f)
            {
                return DefaultPixelsPerSecond;
            }

            return Mathf.Clamp(pixelsPerSecond, MinPixelsPerSecond, MaxPixelsPerSecond);
        }

        /// <summary>
        /// Ctrl+滚轮缩放：向上滚（delta &gt; 0）放大、向下滚缩小；倍率为 1.12^delta，delta 钳制在 [-6, 6]。
        /// Ctrl+wheel zoom: positive delta zooms in with factor 1.12^delta.
        /// </summary>
        public static float ZoomByWheel(float currentPixelsPerSecond, float wheelDeltaY)
        {
            var current = ClampPixelsPerSecond(currentPixelsPerSecond);
            if (!ActSnapEngine.IsFinite(wheelDeltaY) || wheelDeltaY == 0f)
            {
                return current;
            }

            var delta = Mathf.Clamp(wheelDeltaY, -6f, 6f);
            return ClampPixelsPerSecond(current * Mathf.Pow(WheelZoomBase, delta));
        }

        /// <summary>缩放按钮：正步数放大、负步数缩小，每次乘/除 1.25。Zoom button step (±1 → ×1.25 or ÷1.25).</summary>
        public static float ZoomBySteps(float currentPixelsPerSecond, int steps)
        {
            var current = ClampPixelsPerSecond(currentPixelsPerSecond);
            if (steps == 0)
            {
                return current;
            }

            var factor = Mathf.Pow(ButtonZoomFactor, Mathf.Clamp(steps, -12, 12));
            return ClampPixelsPerSecond(current * factor);
        }

        /// <summary>
        /// 以视口内的指针像素为锚缩放后的横向滚动量：缩放前后指针下的时间保持不变。
        /// 返回未钳制的滚动值（调用方用 <see cref="ClampScroll"/> 钳制）。
        /// Scroll offset after zooming around a viewport pixel so the time under the pointer stays fixed.
        /// </summary>
        public static float ZoomAnchorScroll(float pointerViewportX, float oldScrollX, float oldPixelsPerSecond,
            float newPixelsPerSecond)
        {
            oldPixelsPerSecond = ClampPixelsPerSecond(oldPixelsPerSecond);
            newPixelsPerSecond = ClampPixelsPerSecond(newPixelsPerSecond);
            if (!ActSnapEngine.IsFinite(pointerViewportX) || !ActSnapEngine.IsFinite(oldScrollX))
            {
                return 0f;
            }

            var anchorTime = (oldScrollX + pointerViewportX) / oldPixelsPerSecond;
            return Mathf.Max(0f, anchorTime * newPixelsPerSecond - pointerViewportX);
        }

        /// <summary>把滚动量钳制到 [0, max(0, contentSize − viewportSize)]；非法输入回退到 0。Clamps a scroll offset.</summary>
        public static float ClampScroll(float value, float contentSize, float viewportSize)
        {
            if (!ActSnapEngine.IsFinite(value) || !ActSnapEngine.IsFinite(contentSize) || !ActSnapEngine.IsFinite(viewportSize))
            {
                return 0f;
            }

            var max = Mathf.Max(0f, contentSize - viewportSize);
            return Mathf.Clamp(value, 0f, max);
        }

        /// <summary>
        /// 时间轴内容的秒数：至少 4 秒，并在最后一个节点/播放头之后留 2 秒空白。
        /// Content length in seconds: at least 4 s with a 2 s tail after the last node/playhead.
        /// </summary>
        public static float ContentSeconds(float duration, float playhead)
        {
            if (!ActSnapEngine.IsFinite(duration) || duration < 0f)
            {
                duration = 0f;
            }

            if (!ActSnapEngine.IsFinite(playhead) || playhead < 0f)
            {
                playhead = 0f;
            }

            return Mathf.Max(MinContentSeconds, Mathf.Max(duration, playhead) + TailSeconds);
        }

        /// <summary>
        /// 滚轮滚动目标：普通滚轮纵向滚动（delta.y &gt; 0 向上滚，滚动量减小）；Shift+滚轮横向平移
        /// （delta.y &gt; 0 向左平移，滚动量减小）；delta.x（触控板横向）始终作用于横向。delta 单位 × 32 像素。
        /// 返回未钳制的滚动量，调用方再用 <see cref="ClampScroll"/> 钳制。
        /// Wheel target scroll offset: plain wheel scrolls vertically, Shift+wheel pans horizontally.
        /// </summary>
        public static Vector2 ScrollByWheel(Vector2 currentOffset, float wheelDeltaX, float wheelDeltaY, bool shift)
        {
            var x = ActSnapEngine.IsFinite(currentOffset.x) ? currentOffset.x : 0f;
            var y = ActSnapEngine.IsFinite(currentOffset.y) ? currentOffset.y : 0f;
            var dx = ActSnapEngine.IsFinite(wheelDeltaX) ? wheelDeltaX : 0f;
            var dy = ActSnapEngine.IsFinite(wheelDeltaY) ? wheelDeltaY : 0f;
            if (shift)
            {
                x -= (dy + dx) * WheelScrollPixels;
            }
            else
            {
                x -= dx * WheelScrollPixels;
                y -= dy * WheelScrollPixels;
            }

            return new Vector2(Mathf.Max(0f, x), Mathf.Max(0f, y));
        }

        /// <summary>
        /// 把一次滚轮缩放下的指针锚定换算成目标横向滚动量：缩放倍率由 <see cref="ZoomByWheel"/> 得到，
        /// 锚定像素由 <see cref="ZoomAnchorScroll"/> 计算，最后按内容宽度钳制。
        /// Computes the clamped horizontal scroll after a Ctrl+wheel zoom anchored at a viewport x.
        /// </summary>
        public static float ZoomScrollByWheel(float pointerViewportX, float oldScrollX, float oldPixelsPerSecond,
            float wheelDeltaY, float contentWidth, float viewportWidth, out float newPixelsPerSecond)
        {
            newPixelsPerSecond = ZoomByWheel(oldPixelsPerSecond, wheelDeltaY);
            var anchored = ZoomAnchorScroll(pointerViewportX, oldScrollX, oldPixelsPerSecond, newPixelsPerSecond);
            return ClampScroll(anchored, contentWidth, viewportWidth);
        }

        /// <summary>画布像素 → 时间（秒），不钳制。Canvas x → time in seconds.</summary>
        public static float TimeFromCanvasX(float canvasX, float pixelsPerSecond)
        {
            if (!ActSnapEngine.IsFinite(canvasX) || !(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond))
            {
                return 0f;
            }

            return canvasX / pixelsPerSecond;
        }

        /// <summary>时间（秒）→ 画布像素。Time → canvas x.</summary>
        public static float CanvasXFromTime(float time, float pixelsPerSecond)
        {
            if (!ActSnapEngine.IsFinite(time) || !(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond))
            {
                return 0f;
            }

            return time * pixelsPerSecond;
        }

        /// <summary>
        /// 刻度尺/空白点击或拖动把画布 x 换算为播放头时间：钳制到 [0, canvasWidth/pps]，按 0.01s 取整。
        /// Maps a canvas x to a scrubbed playhead time (clamped, rounded to 0.01 s).
        /// </summary>
        public static float PlayheadFromCanvasX(float canvasX, float pixelsPerSecond, float canvasWidth)
        {
            if (!(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond) || !ActSnapEngine.IsFinite(canvasX))
            {
                return 0f;
            }

            var maxTime = canvasWidth > 0f && ActSnapEngine.IsFinite(canvasWidth) ? canvasWidth / pixelsPerSecond : 0f;
            var time = Mathf.Clamp(canvasX / pixelsPerSecond, 0f, Mathf.Max(0f, maxTime));
            return Mathf.Round(Mathf.Max(0f, time) * 100f) / 100f;
        }
    }

    /// <summary>
    /// 多选与框选的纯逻辑：节点块矩形、框选求交、Shift 范围、合法引用与排序。
    /// Pure multi-selection helpers: block rectangles, marquee intersection, shift ranges and ordering.
    /// </summary>
    public static class ActSelectionEdits
    {
        /// <summary>节点块在画布坐标中的绘制内缩（行顶部/底部各 6px）。Vertical inset of a node block inside its row.</summary>
        public const float BlockInset = 6f;

        /// <summary>窄节点块的最小可绘制/可选宽度（像素）。Minimum painted/hit block width in pixels.</summary>
        public const float MinBlockWidth = 6f;

        /// <summary>引用是否存在且节点非空。Whether the reference resolves to a non-null node.</summary>
        public static bool IsValid(ActAsset asset, ActNodeRef reference)
        {
            return TryGetNode(asset, reference, out var node) && node != null;
        }

        /// <summary>解析引用为节点；越界或空节点返回 false。Resolves a reference to its node.</summary>
        public static bool TryGetNode(ActAsset asset, ActNodeRef reference, out ActNode node)
        {
            node = null;
            if (asset == null || asset.tracks == null || reference.TrackIndex < 0 ||
                reference.TrackIndex >= asset.tracks.Count)
            {
                return false;
            }

            var track = asset.tracks[reference.TrackIndex];
            if (track == null || track.nodes == null || reference.NodeIndex < 0 ||
                reference.NodeIndex >= track.nodes.Count)
            {
                return false;
            }

            node = track.nodes[reference.NodeIndex];
            return node != null;
        }

        /// <summary>选择集合是否包含该引用。Whether the selection contains the reference.</summary>
        public static bool Contains(IReadOnlyList<ActNodeRef> selection, ActNodeRef reference)
        {
            if (selection == null)
            {
                return false;
            }

            for (var i = 0; i < selection.Count; i++)
            {
                if (selection[i] == reference)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 节点块在画布坐标（刻度尺下方为轨道行，x = time × 像素/秒）中的矩形；与绘制器使用同一几何。
        /// Canvas-space rectangle of a node block, shared with the painter so marquee selection matches what is drawn.
        /// </summary>
        public static Rect NodeBlockRect(ActNode node, int trackIndex, float rowHeight, float pixelsPerSecond,
            float rulerHeight)
        {
            if (node == null || !(rowHeight > 0f) || !(pixelsPerSecond > 0f) || float.IsInfinity(rowHeight) ||
                float.IsInfinity(pixelsPerSecond) || !ActSnapEngine.HasFiniteRange(node))
            {
                return new Rect(0f, 0f, 0f, 0f);
            }

            var left = node.start * pixelsPerSecond;
            var right = Mathf.Max((node.start + node.length) * pixelsPerSecond, left + MinBlockWidth);
            var top = rulerHeight + trackIndex * rowHeight + BlockInset;
            return new Rect(left, top, right - left, Mathf.Max(1f, rowHeight - BlockInset * 2f));
        }

        /// <summary>
        /// 命中节点块并判断指针是否落在可拖拽的边缘手柄上：左/右边缘各取 <paramref name="handleWidth"/> 像素
        /// （窄块按块宽的三分之一收窄，最少 1.5 像素），其余区域为移动。<paramref name="canvasLocal"/> 为含刻度尺的
        /// 画布坐标（y=0 为刻度尺顶部），与命中测试/绘制保持同一几何。未命中任何节点块返回 false。
        /// Hit-tests a node block and classifies the pointer as left-edge, right-edge or body drag.
        /// </summary>
        public static bool TryHitNodeWithEdge(ActAsset asset, Vector2 canvasLocal, float rowHeight,
            float pixelsPerSecond, float rulerHeight, out ActNodeRef reference, out ActDragMode mode,
            float handleWidth = 6f)
        {
            reference = ActNodeRef.None;
            mode = ActDragMode.Move;
            if (!(canvasLocal.y >= rulerHeight) || canvasLocal.x < 0f)
            {
                return false;
            }

            var trackAreaLocal = new Vector2(canvasLocal.x, canvasLocal.y - rulerHeight);
            if (!ActTimelineEdits.TryHitNode(asset, trackAreaLocal, rowHeight, pixelsPerSecond, out var trackIndex,
                    out var nodeIndex, MinBlockWidth))
            {
                return false;
            }

            var node = asset.tracks[trackIndex].nodes[nodeIndex];
            var rect = NodeBlockRect(node, trackIndex, rowHeight, pixelsPerSecond, rulerHeight);
            // The row-level hit test above accepts the whole row; narrow it to the painted block rectangle so clicks in
            // the 6px row padding remain blank-area clicks (marquee / playhead) instead of hitting a node.
            if (canvasLocal.y < rect.yMin || canvasLocal.y > rect.yMax || canvasLocal.x < rect.xMin ||
                canvasLocal.x > rect.xMax)
            {
                return false;
            }

            reference = new ActNodeRef(trackIndex, nodeIndex);
            var edge = Mathf.Min(Mathf.Max(1.5f, handleWidth), Mathf.Max(1.5f, rect.width / 3f));
            if (canvasLocal.x <= rect.xMin + edge)
            {
                mode = ActDragMode.ResizeStart;
            }
            else if (canvasLocal.x >= rect.xMax - edge)
            {
                mode = ActDragMode.ResizeEnd;
            }
            else
            {
                mode = ActDragMode.Move;
            }

            return true;
        }

        /// <summary>
        /// 框选求交：返回节点块矩形与选框矩形（画布坐标）有正面积相交的所有节点，按轨道/时间排序。
        /// 选框宽或高 ≤ 0 时返回空列表；仅触碰边界不算相交。
        /// Returns every node whose block rectangle overlaps the marquee rectangle with positive area.
        /// </summary>
        public static List<ActNodeRef> InMarquee(ActAsset asset, Rect marquee, float rowHeight, float pixelsPerSecond,
            float rulerHeight)
        {
            var result = new List<ActNodeRef>();
            if (asset == null || asset.tracks == null || !(marquee.width > 0f) || !(marquee.height > 0f) ||
                !ActSnapEngine.IsFinite(marquee.x) || !ActSnapEngine.IsFinite(marquee.y) ||
                !ActSnapEngine.IsFinite(marquee.width) || !ActSnapEngine.IsFinite(marquee.height) ||
                !(rowHeight > 0f) || !(pixelsPerSecond > 0f) || float.IsInfinity(rowHeight) ||
                float.IsInfinity(pixelsPerSecond) || !ActSnapEngine.IsFinite(rulerHeight))
            {
                return result;
            }

            var marqueeXMin = marquee.xMin;
            var marqueeXMax = marquee.xMax;
            var marqueeYMin = marquee.yMin;
            var marqueeYMax = marquee.yMax;
            for (var trackIndex = 0; trackIndex < asset.tracks.Count; trackIndex++)
            {
                var track = asset.tracks[trackIndex];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var nodeIndex = 0; nodeIndex < track.nodes.Count; nodeIndex++)
                {
                    var node = track.nodes[nodeIndex];
                    if (node == null || !ActSnapEngine.HasFiniteRange(node))
                    {
                        continue;
                    }

                    var rect = NodeBlockRect(node, trackIndex, rowHeight, pixelsPerSecond, rulerHeight);
                    if (marqueeXMin < rect.xMax && marqueeXMax > rect.xMin &&
                        marqueeYMin < rect.yMax && marqueeYMax > rect.yMin)
                    {
                        result.Add(new ActNodeRef(trackIndex, nodeIndex));
                    }
                }
            }

            Sort(asset, result);
            return result;
        }

        /// <summary>
        /// Shift 范围选择：按时间轴阅读顺序（轨道升序 → 轨道内开始时间升序 → 节点下标升序）取 anchor 到 target
        /// 之间的全部节点（含两端）。anchor 失效时只选中 target。
        /// Shift range selection in reading order (track → start time → index), inclusive of both ends.
        /// </summary>
        public static List<ActNodeRef> InRange(ActAsset asset, ActNodeRef anchor, ActNodeRef target)
        {
            var ordered = OrderedNodeRefs(asset);
            var result = new List<ActNodeRef>();
            var targetPosition = -1;
            var anchorPosition = -1;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i] == target)
                {
                    targetPosition = i;
                }

                if (ordered[i] == anchor)
                {
                    anchorPosition = i;
                }
            }

            if (targetPosition < 0)
            {
                return result;
            }

            if (anchorPosition < 0)
            {
                result.Add(target);
                return result;
            }

            var from = Mathf.Min(anchorPosition, targetPosition);
            var to = Mathf.Max(anchorPosition, targetPosition);
            for (var i = from; i <= to; i++)
            {
                result.Add(ordered[i]);
            }

            return result;
        }

        /// <summary>按时间轴阅读顺序列出全部有效节点引用（轨道升序 → 开始时间 → 节点下标）。</summary>
        public static List<ActNodeRef> OrderedNodeRefs(ActAsset asset)
        {
            var refs = new List<ActNodeRef>();
            if (asset == null || asset.tracks == null)
            {
                return refs;
            }

            for (var trackIndex = 0; trackIndex < asset.tracks.Count; trackIndex++)
            {
                var track = asset.tracks[trackIndex];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var nodeIndex = 0; nodeIndex < track.nodes.Count; nodeIndex++)
                {
                    if (track.nodes[nodeIndex] != null)
                    {
                        refs.Add(new ActNodeRef(trackIndex, nodeIndex));
                    }
                }
            }

            var keyed = new List<KeyValuePair<ActNodeRef, float>>(refs.Count);
            for (var i = 0; i < refs.Count; i++)
            {
                TryGetNode(asset, refs[i], out var node);
                var start = node == null || float.IsNaN(node.start) || float.IsInfinity(node.start) ? float.MaxValue : node.start;
                keyed.Add(new KeyValuePair<ActNodeRef, float>(refs[i], start));
            }

            keyed.Sort((left, right) =>
            {
                var byTrack = left.Key.TrackIndex.CompareTo(right.Key.TrackIndex);
                if (byTrack != 0)
                {
                    return byTrack;
                }

                var byStart = left.Value.CompareTo(right.Value);
                if (byStart != 0)
                {
                    return byStart;
                }

                return left.Key.NodeIndex.CompareTo(right.Key.NodeIndex);
            });

            refs.Clear();
            for (var i = 0; i < keyed.Count; i++)
            {
                refs.Add(keyed[i].Key);
            }

            return refs;
        }

        /// <summary>按时间轴阅读顺序原地排序引用列表（轨道 → 开始时间 → 节点下标）。</summary>
        public static void Sort(ActAsset asset, List<ActNodeRef> refs)
        {
            if (refs == null || refs.Count < 2)
            {
                return;
            }

            var order = OrderedNodeRefs(asset);
            refs.Sort((left, right) => OrderIndex(order, left).CompareTo(OrderIndex(order, right)));
        }

        private static int OrderIndex(List<ActNodeRef> order, ActNodeRef reference)
        {
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i] == reference)
                {
                    return i;
                }
            }

            return int.MaxValue;
        }
    }

    /// <summary>校验摘要：Error/Warning 数量与是否阻塞预览。Validation summary for the toolbar and gating.</summary>
    public readonly struct ActValidationSummary
    {
        /// <summary>Error 总数（含只跳过单个节点、不阻塞整条的节点局部错误）。Total error count.</summary>
        public int ErrorCount { get; }

        /// <summary>Warning 数量。Number of non-blocking warnings.</summary>
        public int WarningCount { get; }

        /// <summary>阻塞整条 Act 预览/播放的 Error 数（结构/全局错误）。Errors that block the whole Act.</summary>
        public int BlockingErrorCount { get; }

        /// <summary>只禁用并跳过该节点的 Error 数。Node-local errors that only skip the node.</summary>
        public int NodeErrorCount => ErrorCount > BlockingErrorCount ? ErrorCount - BlockingErrorCount : 0;

        /// <summary>问题总数。Total problem count.</summary>
        public int Total => ErrorCount + WarningCount;

        /// <summary>是否存在任意 Error（含节点局部错误）。Whether any error exists.</summary>
        public bool HasErrors => ErrorCount > 0;

        /// <summary>是否存在阻塞整条预览的 Error（结构/全局错误）；节点局部 Error 不阻塞。Whether any error blocks the whole Act.</summary>
        public bool HasBlockingErrors => BlockingErrorCount > 0;

        /// <summary>
        /// 创建摘要。<paramref name="blockingErrorCount"/> 省略（-1）时按旧语义把全部 Error 视为阻塞，
        /// 以兼容手工构造摘要的调用方；<see cref="ActEditorValidation.Summarize"/> 会显式传入按作用域统计的数量。
        /// </summary>
        public ActValidationSummary(int errorCount, int warningCount, int blockingErrorCount = -1)
        {
            ErrorCount = errorCount < 0 ? 0 : errorCount;
            WarningCount = warningCount < 0 ? 0 : warningCount;
            BlockingErrorCount = blockingErrorCount < 0
                ? ErrorCount
                : (blockingErrorCount > ErrorCount ? ErrorCount : blockingErrorCount);
        }
    }

    /// <summary>
    /// 校验反馈的纯逻辑：汇总数量、格式化定位文案、判断可否预览（有 Error 时禁用并给出原因，Warning 不阻塞）。
    /// 与 <see cref="ActValidator"/> 配套，供工具条、属性区、时间轴与测试共用，不依赖 UI。
    /// Pure validation-feedback helpers: counts, located text and preview gating (errors block, warnings do not).
    /// </summary>
    public static class ActEditorValidation
    {
        /// <summary>统计 Error / Warning 数量；列表为空或 null 时均为 0。Counts errors and warnings.</summary>
        public static ActValidationSummary Summarize(IReadOnlyList<ActProblem> problems)
        {
            if (problems == null)
            {
                return new ActValidationSummary(0, 0);
            }

            var errors = 0;
            var warnings = 0;
            var blocking = 0;
            for (var i = 0; i < problems.Count; i++)
            {
                if (problems[i].IsError)
                {
                    errors++;
                    if (problems[i].BlocksPlayback)
                    {
                        blocking++;
                    }
                }
                else
                {
                    warnings++;
                }
            }

            return new ActValidationSummary(errors, warnings, blocking);
        }

        /// <summary>定位文案：「轨道 1 · 节点 2」/「轨道 1」/「全局」。Locates a problem for display.</summary>
        public static string FormatLocation(ActProblem problem)
        {
            if (problem.TrackIndex < 0)
            {
                return "全局";
            }

            if (problem.NodeIndex < 0)
            {
                return "轨道 " + (problem.TrackIndex + 1);
            }

            return "轨道 " + (problem.TrackIndex + 1) + " · 节点 " + (problem.NodeIndex + 1);
        }

        /// <summary>
        /// 一行可读文案：「Error · 轨道 1 · 节点 2：与同轨道第 1 个节点重叠」。
        /// Single-line readable text including severity, location and reason.
        /// </summary>
        public static string FormatLine(ActProblem problem)
        {
            var severity = !problem.IsError ? "Warning" : (problem.Scope == ActProblemScope.Node ? "Error（该节点将被跳过）" : "Error");
            return severity + " · " + FormatLocation(problem) + "：" + problem.Message;
        }

        /// <summary>
        /// 预览/播放门禁：没有阻塞整条 Act 的 Error 时返回 true（Warning 与节点局部 Error 不阻塞——后者只跳过该节点）；
        /// 有结构/全局 Error 时返回 false 并给出原因（包含问题数与最多前 <paramref name="maxItems"/> 条带定位的 Error）。
        /// Preview gate: only blocking (structural/global) errors block and produce a located reason;
        /// node-local errors only skip their node, warnings never block.
        /// </summary>
        public static bool CanPreview(IReadOnlyList<ActProblem> problems, out string reason, int maxItems = 3)
        {
            var summary = Summarize(problems);
            if (!summary.HasBlockingErrors)
            {
                reason = null;
                return true;
            }

            reason = BuildBlockReason(problems, maxItems);
            return false;
        }

        /// <summary>构造阻塞原因文案：阻塞 Error 数量 + 前若干条含轨道的阻塞 Error，例如「有 2 个 Error：轨道 1 · 节点 1：…」。</summary>
        public static string BuildBlockReason(IReadOnlyList<ActProblem> problems, int maxItems = 3)
        {
            var summary = Summarize(problems);
            if (!summary.HasBlockingErrors)
            {
                return string.Empty;
            }

            if (maxItems < 1)
            {
                maxItems = 1;
            }

            var builder = new System.Text.StringBuilder();
            builder.Append("有 ").Append(summary.BlockingErrorCount).Append(" 个 Error：");
            var shown = 0;
            for (var i = 0; i < problems.Count && shown < maxItems; i++)
            {
                var problem = problems[i];
                if (!problem.BlocksPlayback)
                {
                    continue;
                }

                if (shown > 0)
                {
                    builder.Append("；");
                }

                builder.Append(FormatLocation(problem)).Append("：").Append(problem.Message);
                shown++;
            }

            if (summary.BlockingErrorCount > shown)
            {
                builder.Append("；…");
            }

            return builder.ToString();
        }

        /// <summary>列出针对某个节点的全部问题（保持原顺序）。Returns problems located at the given node.</summary>
        public static List<ActProblem> ProblemsForNode(IReadOnlyList<ActProblem> problems, int trackIndex, int nodeIndex)
        {
            var result = new List<ActProblem>();
            if (problems == null || trackIndex < 0 || nodeIndex < 0)
            {
                return result;
            }

            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                if (problem.TrackIndex == trackIndex && problem.NodeIndex == nodeIndex)
                {
                    result.Add(problem);
                }
            }

            return result;
        }

        /// <summary>某节点是否存在与时间/时长/重叠相关的 Error（用于在属性面板时间字段下直接展示）。</summary>
        public static bool TryGetTimeProblem(IReadOnlyList<ActProblem> problems, int trackIndex, int nodeIndex,
            out ActProblem problem)
        {
            problem = default;
            if (problems == null)
            {
                return false;
            }

            for (var i = 0; i < problems.Count; i++)
            {
                var candidate = problems[i];
                if (candidate.TrackIndex != trackIndex || candidate.NodeIndex != nodeIndex || !candidate.IsError)
                {
                    continue;
                }

                var message = candidate.Message ?? string.Empty;
                if (message.IndexOf("重叠", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("时长", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("开始", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("时间", StringComparison.Ordinal) >= 0)
                {
                    problem = candidate;
                    return true;
                }
            }

            return false;
        }
    }
}
