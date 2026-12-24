using System;
using System.Collections.Generic;
using System.Text;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 一次节点拖动/拉边手势的可变状态：记录手势开始前的原值、抓取偏移、当前候选结果、吸附与合法性反馈。
    /// 手势期间只修改此对象，不修改资产；提交时由 <see cref="ActDragEvaluator.TryCommit"/> 一次性写入并登记一条 Undo。
    /// Mutable state of a single drag/resize gesture. The asset is only written on commit (one Undo step).
    /// </summary>
    public sealed class ActDragSession
    {
        /// <summary>手势类型。Gesture kind.</summary>
        public ActDragMode Mode { get; internal set; }

        /// <summary>参与手势的节点（Move 为全部选中节点，拉边为单个节点）；PrimaryIndex 指向驱动位移的主节点。</summary>
        public List<ActNodePreview> Nodes { get; internal set; } = new List<ActNodePreview>();

        /// <summary>主节点在 <see cref="Nodes"/> 中的下标。Index of the node whose edge drives the gesture.</summary>
        public int PrimaryIndex { get; internal set; }

        /// <summary>指针相对主节点被抓取边的偏移（秒）：按下时 pointerTime − 边值。Pointer grab offset in seconds.</summary>
        public float GrabOffset { get; internal set; }

        /// <summary>主节点被抓取的原始开始时间。Primary node's original start.</summary>
        public float PrimaryOriginalStart { get; internal set; }

        /// <summary>主节点被抓取的原始时长。Primary node's original length.</summary>
        public float PrimaryOriginalLength { get; internal set; }

        /// <summary>当前吸附结果（吸附关闭或被钳制时为 None）。Current snap outcome.</summary>
        public ActSnapOutcome Snap { get; internal set; }

        /// <summary>当前拖动状态：合法 / 已钳制 / 将被丢弃。Current preview state.</summary>
        public ActDragState State { get; internal set; }

        /// <summary>钳制或丢弃时的中文原因；合法时为 null。Feedback reason for clamped/discarded, or null.</summary>
        public string Reason { get; internal set; }

        /// <summary>手势是否已经开始编辑（按下后是否已移动过）。Whether the pointer has moved enough to begin editing.</summary>
        public bool Started { get; internal set; }

        /// <summary>当前预览相对原值是否有变化。Whether any preview differs from the original values.</summary>
        public bool HasChanges
        {
            get
            {
                for (var i = 0; i < Nodes.Count; i++)
                {
                    var pair = Nodes[i];
                    if (pair.Start != pair.OriginalStart || pair.Length != pair.OriginalLength)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>主节点当前预览。Primary preview.</summary>
        public bool TryGetPrimary(out ActNodePreview primary)
        {
            if (PrimaryIndex >= 0 && PrimaryIndex < Nodes.Count)
            {
                primary = Nodes[PrimaryIndex];
                return true;
            }

            primary = default;
            return false;
        }
    }

    /// <summary>
    /// 拖动/拉边/微移的纯计算层：由原始值与指针时间计算候选新时间，处理 ≥0、≥0.01s、同轨道不重叠
    /// （端点相邻允许）与吸附；手势提交时一次 Undo 同时写入所有被拖节点，取消不改资产。
    /// Pure drag/resize/nudge evaluation with snapping, clamping and one-step Undo commit.
    /// </summary>
    public static class ActDragEvaluator
    {
        /// <summary>拖动判定阈值（像素）：指针移动小于该距离不算开始拖动。Drag threshold in pixels.</summary>
        public const float DragThresholdPixels = 3f;

        private const float TimeEpsilon = 1e-4f;

        /// <summary>
        /// 开始移动手势：为每个选中节点记录原时间，主节点取 <paramref name="primary"/>（通常为最近一次点击的节点）。
        /// <paramref name="pointerTime"/> 为按下时的指针时间；抓取偏移 = 指针时间 − 主节点开始时间。
        /// Starts a move gesture for the selection; returns null when there is nothing valid to move.
        /// </summary>
        public static ActDragSession BeginMove(ActAsset asset, IReadOnlyList<ActNodeRef> selection, ActNodeRef primary,
            float pointerTime)
        {
            if (asset == null || selection == null || selection.Count == 0)
            {
                return null;
            }

            var session = new ActDragSession { Mode = ActDragMode.Move };
            var primaryIndex = -1;
            for (var i = 0; i < selection.Count; i++)
            {
                if (!ActSelectionEdits.TryGetNode(asset, selection[i], out var node) || !ActSnapEngine.HasFiniteRange(node))
                {
                    continue;
                }

                if (selection[i] == primary)
                {
                    primaryIndex = session.Nodes.Count;
                }

                session.Nodes.Add(new ActNodePreview(selection[i].TrackIndex, selection[i].NodeIndex, node.id, node.start,
                    node.length));
            }

            if (session.Nodes.Count == 0)
            {
                return null;
            }

            if (primaryIndex < 0)
            {
                primaryIndex = 0;
            }

            return PrimeMove(session, primaryIndex, pointerTime);
        }

        /// <summary>
        /// 开始单节点的方向键微移：以主节点开始时间为基准，指针时间 = 基准 + 位移量。
        /// Starts a single-node move session for keyboard nudging.
        /// </summary>
        public static ActDragSession BeginMoveSingle(ActAsset asset, ActNodeRef reference, float pointerTime)
        {
            return BeginMove(asset, new[] { reference }, reference, pointerTime);
        }

        private static ActDragSession PrimeMove(ActDragSession session, int primaryIndex, float pointerTime)
        {
            session.PrimaryIndex = primaryIndex;
            var primary = session.Nodes[primaryIndex];
            session.PrimaryOriginalStart = primary.OriginalStart;
            session.PrimaryOriginalLength = primary.OriginalLength;
            session.GrabOffset = (ActSnapEngine.IsFinite(pointerTime) ? pointerTime : 0f) - primary.OriginalStart;
            session.State = ActDragState.Valid;
            return session;
        }

        /// <summary>开始拖左边缘（单个节点）：改变 start 与 length，结束时间保持不变。Left edge resize keeps the end fixed.</summary>
        public static ActDragSession BeginResizeStart(ActAsset asset, ActNodeRef reference, float pointerTime)
        {
            return BeginResize(asset, reference, pointerTime, ActDragMode.ResizeStart);
        }

        /// <summary>开始拖右边缘（单个节点）：只改变 length。Right edge resize only changes length.</summary>
        public static ActDragSession BeginResizeEnd(ActAsset asset, ActNodeRef reference, float pointerTime)
        {
            return BeginResize(asset, reference, pointerTime, ActDragMode.ResizeEnd);
        }

        private static ActDragSession BeginResize(ActAsset asset, ActNodeRef reference, float pointerTime,
            ActDragMode mode)
        {
            if (!ActSelectionEdits.TryGetNode(asset, reference, out var node) || !ActSnapEngine.HasFiniteRange(node))
            {
                return null;
            }

            var session = new ActDragSession { Mode = mode, PrimaryIndex = 0 };
            session.Nodes.Add(new ActNodePreview(reference.TrackIndex, reference.NodeIndex, node.id, node.start, node.length));
            session.PrimaryOriginalStart = node.start;
            session.PrimaryOriginalLength = node.length;
            var edge = mode == ActDragMode.ResizeStart ? node.start : node.End;
            session.GrabOffset = (ActSnapEngine.IsFinite(pointerTime) ? pointerTime : 0f) - edge;
            session.State = ActDragState.Valid;
            return session;
        }

        /// <summary>
        /// 更新移动手势：以主节点开始边为对象吸附（或直接取原始位移），保持选中节点间相对偏移；
        /// 所有被拖节点共同满足 ≥0 且不与各自轨道上的非选中节点重叠（端点相邻允许）。
        /// 落点越界/重叠时自动钳制到最近合法位移并标记 <see cref="ActDragState.Clamped"/>；选区自身数据非法而无法合法移动时丢弃。
        /// </summary>
        public static void EvaluateMove(ActAsset asset, ActDragSession session, float pointerTime, bool snapEnabled,
            float snapStep, float playhead)
        {
            if (asset == null || session == null || session.Mode != ActDragMode.Move || session.Nodes.Count == 0)
            {
                return;
            }

            if (!session.TryGetPrimary(out var primary))
            {
                return;
            }

            var rawStart = (ActSnapEngine.IsFinite(pointerTime) ? pointerTime : 0f) - session.GrabOffset;
            var snap = ActSnapOutcome.None;
            var targetStart = rawStart;
            if (snapEnabled)
            {
                snap = ActSnapEngine.SnapMoveStart(asset, session.Nodes, session.PrimaryIndex, rawStart, snapStep, playhead);
                targetStart = snap.Time;
            }

            var targetDelta = targetStart - session.PrimaryOriginalStart;
            if (!ComputeGroupDeltaBounds(asset, session.Nodes, out var lowerDelta, out var upperDelta, out var boundReason))
            {
                ApplyDelta(session, 0f);
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Discarded;
                session.Reason = boundReason;
                return;
            }

            var delta = targetDelta;
            var clamped = false;
            if (delta < lowerDelta - TimeEpsilon)
            {
                delta = lowerDelta;
                clamped = true;
            }
            else if (delta > upperDelta + TimeEpsilon)
            {
                delta = upperDelta;
                clamped = true;
            }

            ApplyDelta(session, delta);
            if (clamped)
            {
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Clamped;
                session.Reason = DescribeMoveClamp(delta, lowerDelta, upperDelta, session.Nodes, boundReason);
                return;
            }

            session.Snap = snapEnabled ? snap : ActSnapOutcome.None;
            session.State = ActDragState.Valid;
            session.Reason = null;
        }

        private static void ApplyDelta(ActDragSession session, float delta)
        {
            for (var i = 0; i < session.Nodes.Count; i++)
            {
                var pair = session.Nodes[i];
                pair.Start = pair.OriginalStart + delta;
                pair.Length = pair.OriginalLength;
                session.Nodes[i] = pair;
            }
        }

        /// <summary>
        /// 计算移动选区允许的统一位移区间 [lower, upper]：对每个被拖节点，其前一个非选中节点的结束时间（或 0）
        /// 与后一个非选中节点的开始时间（或 +∞）决定起止范围；所有节点区间求交。
        /// 端点相邻允许（半开区间）。若选区原本就重叠/非法导致区间为空返回 false。
        /// </summary>
        public static bool ComputeGroupDeltaBounds(ActAsset asset, IReadOnlyList<ActNodePreview> moving,
            out float lowerDelta, out float upperDelta, out string reason)
        {
            lowerDelta = float.NegativeInfinity;
            upperDelta = float.PositiveInfinity;
            reason = null;
            if (asset == null || asset.tracks == null || moving == null || moving.Count == 0)
            {
                reason = "没有可移动的节点";
                return false;
            }

            for (var i = 0; i < moving.Count; i++)
            {
                var pair = moving[i];
                if (pair.TrackIndex < 0 || pair.TrackIndex >= asset.tracks.Count)
                {
                    reason = "节点所在轨道已不存在";
                    return false;
                }

                var track = asset.tracks[pair.TrackIndex];
                if (track == null || track.nodes == null)
                {
                    reason = "轨道数据丢失，无法移动";
                    return false;
                }

                var minStart = 0f;
                var maxStart = float.PositiveInfinity;
                for (var n = 0; n < track.nodes.Count; n++)
                {
                    if (IsMoving(moving, pair.TrackIndex, n))
                    {
                        continue;
                    }

                    var other = track.nodes[n];
                    if (other == null || !ActSnapEngine.HasFiniteRange(other))
                    {
                        continue;
                    }

                    var otherEnd = other.End;
                    var otherStart = other.start;
                    if (otherEnd <= pair.OriginalStart + TimeEpsilon)
                    {
                        if (otherEnd > minStart)
                        {
                            minStart = otherEnd;
                        }
                    }
                    else if (otherStart >= pair.OriginalStart + pair.OriginalLength - TimeEpsilon)
                    {
                        // 被拖节点的最晚开始时间 = 后一个节点的开始时间 − 自身时长（否则会与后一个节点重叠）。
                        var latestStart = otherStart - pair.OriginalLength;
                        if (latestStart < maxStart)
                        {
                            maxStart = latestStart;
                        }
                    }
                    else
                    {
                        // 原始位置已与未选中的节点相交：选区起点本就非法，无法给出合法位移区间。
                        reason = "选区与同轨道其他节点重叠，无法移动";
                        return false;
                    }
                }

                var nodeLower = minStart - pair.OriginalStart;
                var nodeUpper = maxStart - pair.OriginalStart;
                if (nodeLower > lowerDelta)
                {
                    lowerDelta = nodeLower;
                }

                if (nodeUpper < upperDelta)
                {
                    upperDelta = nodeUpper;
                }
            }

            if (lowerDelta > upperDelta + TimeEpsilon)
            {
                reason = "选区在目标轨道上没有足够的合法空间";
                return false;
            }

            if (lowerDelta > 0f)
            {
                lowerDelta = 0f;
            }

            if (upperDelta < 0f)
            {
                upperDelta = 0f;
            }

            return true;
        }

        private static string DescribeMoveClamp(float delta, float lowerDelta, float upperDelta,
            IReadOnlyList<ActNodePreview> moving, string boundReason)
        {
            if (!string.IsNullOrEmpty(boundReason))
            {
                return boundReason;
            }

            if (delta <= lowerDelta + TimeEpsilon && lowerDelta < -TimeEpsilon)
            {
                return "已钳制：开始时间不得早于 0 且不能与同轨道节点重叠";
            }

            return "已钳制：不能与同轨道节点重叠";
        }

        /// <summary>
        /// 更新拖左边缘：右端（start + length）保持不变，新开始时间受前一个非选中节点的结束时间（或 0）
        /// 地限制且必须 ≤ 原结束时间 − 0.01s；吸附到网格/0/播放头/其他节点边界后钳制。
        /// </summary>
        public static void EvaluateResizeStart(ActAsset asset, ActDragSession session, float pointerTime,
            bool snapEnabled, float snapStep, float playhead)
        {
            if (asset == null || session == null || session.Mode != ActDragMode.ResizeStart || session.Nodes.Count != 1)
            {
                return;
            }

            var pair = session.Nodes[0];
            var originalEnd = pair.OriginalStart + pair.OriginalLength;
            var rawStart = (ActSnapEngine.IsFinite(pointerTime) ? pointerTime : 0f) - session.GrabOffset;
            var snap = ActSnapOutcome.None;
            var targetStart = rawStart;
            if (snapEnabled)
            {
                snap = ActSnapEngine.SnapResizeStart(asset, pair.TrackIndex, pair.NodeIndex, rawStart, snapStep, playhead);
                targetStart = snap.Time;
            }

            var track = TrackAt(asset, pair.TrackIndex);
            if (track == null || track.nodes == null)
            {
                pair.Start = pair.OriginalStart;
                pair.Length = pair.OriginalLength;
                session.Nodes[0] = pair;
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Discarded;
                session.Reason = "轨道数据丢失，无法调整时长";
                return;
            }

            var minStart = 0f;
            for (var n = 0; n < track.nodes.Count; n++)
            {
                if (n == pair.NodeIndex)
                {
                    continue;
                }

                var other = track.nodes[n];
                if (other == null || !ActSnapEngine.HasFiniteRange(other))
                {
                    continue;
                }

                if (other.End <= pair.OriginalStart + TimeEpsilon && other.End > minStart)
                {
                    minStart = other.End;
                }
            }

            var maxStart = originalEnd - ActNode.MinLength;
            if (minStart > maxStart + TimeEpsilon)
            {
                // 原始右端离前一个节点不足 0.01s，无法再合法调整。
                pair.Start = pair.OriginalStart;
                pair.Length = pair.OriginalLength;
                session.Nodes[0] = pair;
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Discarded;
                session.Reason = "左侧空间不足：时长至少 0.01 秒且不能与前一个节点重叠";
                return;
            }

            var clamped = false;
            var start = targetStart;
            if (start < minStart - TimeEpsilon)
            {
                start = minStart;
                clamped = true;
            }
            else if (start > maxStart + TimeEpsilon)
            {
                start = maxStart;
                clamped = true;
            }

            if (start < 0f)
            {
                start = 0f;
            }

            start = Mathf.Round(start * 1000f) / 1000f;
            if (start < minStart - TimeEpsilon)
            {
                start = minStart;
            }

            if (start > maxStart + TimeEpsilon)
            {
                start = maxStart;
            }

            pair.Start = Mathf.Max(0f, start);
            pair.Length = Mathf.Max(ActNode.MinLength, originalEnd - pair.Start);
            session.Nodes[0] = pair;
            if (clamped)
            {
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Clamped;
                session.Reason = "已钳制：时长至少 0.01 秒且不能与同轨道节点重叠";
            }
            else
            {
                session.Snap = snapEnabled ? snap : ActSnapOutcome.None;
                session.State = ActDragState.Valid;
                session.Reason = null;
            }
        }

        /// <summary>
        /// 更新拖右边缘：开始时间不变，新结束时间 = 开始时间 + length，受后一个非选中节点的开始时间（或 +∞）
        /// 与最小时长 0.01s 约束；吸附到网格/播放头/其他节点边界后钳制。
        /// </summary>
        public static void EvaluateResizeEnd(ActAsset asset, ActDragSession session, float pointerTime,
            bool snapEnabled, float snapStep, float playhead)
        {
            if (asset == null || session == null || session.Mode != ActDragMode.ResizeEnd || session.Nodes.Count != 1)
            {
                return;
            }

            var pair = session.Nodes[0];
            var rawEnd = (ActSnapEngine.IsFinite(pointerTime) ? pointerTime : 0f) - session.GrabOffset;
            var snap = ActSnapOutcome.None;
            var targetEnd = rawEnd;
            if (snapEnabled)
            {
                snap = ActSnapEngine.SnapResizeEnd(asset, pair.TrackIndex, pair.NodeIndex, rawEnd, snapStep, playhead);
                targetEnd = snap.Time;
            }

            var track = TrackAt(asset, pair.TrackIndex);
            if (track == null || track.nodes == null)
            {
                pair.Start = pair.OriginalStart;
                pair.Length = pair.OriginalLength;
                session.Nodes[0] = pair;
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Discarded;
                session.Reason = "轨道数据丢失，无法调整时长";
                return;
            }

            var minEnd = pair.OriginalStart + ActNode.MinLength;
            var maxEnd = float.PositiveInfinity;
            for (var n = 0; n < track.nodes.Count; n++)
            {
                if (n == pair.NodeIndex)
                {
                    continue;
                }

                var other = track.nodes[n];
                if (other == null || !ActSnapEngine.HasFiniteRange(other))
                {
                    continue;
                }

                if (other.start >= pair.OriginalStart + pair.OriginalLength - TimeEpsilon && other.start < maxEnd)
                {
                    maxEnd = other.start;
                }
            }

            var clamped = false;
            var end = targetEnd;
            if (end < minEnd - TimeEpsilon)
            {
                end = minEnd;
                clamped = true;
            }
            else if (end > maxEnd + TimeEpsilon)
            {
                end = maxEnd;
                clamped = true;
            }

            end = Mathf.Round(end * 1000f) / 1000f;
            if (end < minEnd - TimeEpsilon)
            {
                end = minEnd;
            }

            if (end > maxEnd + TimeEpsilon)
            {
                end = maxEnd;
            }

            pair.Start = pair.OriginalStart;
            pair.Length = Mathf.Max(ActNode.MinLength, end - pair.Start);
            session.Nodes[0] = pair;
            if (clamped)
            {
                session.Snap = ActSnapOutcome.None;
                session.State = ActDragState.Clamped;
                session.Reason = "已钳制：时长至少 0.01 秒且不能与同轨道节点重叠";
            }
            else
            {
                session.Snap = snapEnabled ? snap : ActSnapOutcome.None;
                session.State = ActDragState.Valid;
                session.Reason = null;
            }
        }

        /// <summary>
        /// 提交手势：若被丢弃或没有任何变化返回 false 且不登记 Undo、不修改资产；
        /// 否则先确认所有被拖节点仍位于原位置（id 与下标一致），再登记一次 Undo 并一次性写入全部新时间、SetDirty。
        /// 整次手势只产生一条 Undo 记录；Redo 可恢复同样的结果。
        /// </summary>
        public static bool TryCommit(ActAsset asset, ActDragSession session, string undoName, out string error)
        {
            error = null;
            if (asset == null || session == null)
            {
                error = "没有正在进行的拖动";
                return false;
            }

            if (session.State == ActDragState.Discarded)
            {
                error = session.Reason ?? "落点无效，已丢弃";
                return false;
            }

            if (!session.HasChanges)
            {
                return false;
            }

            for (var i = 0; i < session.Nodes.Count; i++)
            {
                var pair = session.Nodes[i];
                if (!ActSelectionEdits.TryGetNode(asset, new ActNodeRef(pair.TrackIndex, pair.NodeIndex), out var node))
                {
                    error = "拖动期间节点已变化，已取消本次手势";
                    return false;
                }

                if (!string.Equals(node.id, pair.Id, StringComparison.Ordinal) ||
                    node.start != pair.OriginalStart || node.length != pair.OriginalLength)
                {
                    error = "拖动期间节点已变化，已取消本次手势";
                    return false;
                }
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, string.IsNullOrEmpty(undoName) ? "编辑 Act 节点时间" : undoName);
            for (var i = 0; i < session.Nodes.Count; i++)
            {
                var pair = session.Nodes[i];
                ActSelectionEdits.TryGetNode(asset, new ActNodeRef(pair.TrackIndex, pair.NodeIndex), out var node);
                node.start = pair.Start;
                node.length = pair.Length;
            }

            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>把主节点移动到指定位移（方向键微移）：不吸附（精确步长），仍受 ≥0 与不重叠钳制；返回是否实际改变。</summary>
        public static bool TryNudge(ActAsset asset, IReadOnlyList<ActNodeRef> selection, ActNodeRef primary, float delta,
            out string error, out string feedback)
        {
            error = null;
            feedback = null;
            if (asset == null || selection == null || selection.Count == 0)
            {
                error = "没有选中的节点";
                return false;
            }

            if (!ActSnapEngine.IsFinite(delta) || delta == 0f)
            {
                error = "位移为 0";
                return false;
            }

            if (!ActSelectionEdits.TryGetNode(asset, primary, out var primaryNode))
            {
                error = "找不到主选节点";
                return false;
            }

            // 以主节点开始时间为抓取点（抓取偏移为 0），指针时间 = 原开始时间 + 位移 → 精确位移且不受吸附影响。
            var session = BeginMove(asset, selection, primary, primaryNode.start);
            if (session == null)
            {
                error = "没有可移动的节点";
                return false;
            }

            EvaluateMove(asset, session, primaryNode.start + delta, false, 0f, 0f);
            if (session.State == ActDragState.Discarded)
            {
                error = session.Reason ?? "无法移动";
                return false;
            }

            if (!session.HasChanges)
            {
                error = session.State == ActDragState.Clamped ? (session.Reason ?? "已到达合法边界") : "已到达合法边界";
                feedback = error;
                return false;
            }

            if (!TryCommit(asset, session, delta > 0f ? "微移 Act 节点（后）" : "微移 Act 节点（前）", out error))
            {
                return false;
            }

            if (session.State == ActDragState.Clamped)
            {
                feedback = session.Reason;
            }

            return true;
        }

        private static bool IsMoving(IReadOnlyList<ActNodePreview> moving, int trackIndex, int nodeIndex)
        {
            for (var i = 0; i < moving.Count; i++)
            {
                if (moving[i].TrackIndex == trackIndex && moving[i].NodeIndex == nodeIndex)
                {
                    return true;
                }
            }

            return false;
        }

        private static ActTrack TrackAt(ActAsset asset, int trackIndex)
        {
            if (asset == null || asset.tracks == null || trackIndex < 0 || trackIndex >= asset.tracks.Count)
            {
                return null;
            }

            return asset.tracks[trackIndex];
        }
    }

    /// <summary>剪贴板中的一个节点包装：用 [SerializeReference] 保留多态节点数据与字段值。Clipboard node wrapper.</summary>
    [Serializable]
    public sealed class ActClipboardNode
    {
        /// <summary>被复制的节点数据（复制时与源节点解耦；粘贴时分配新 id）。Copied node data.</summary>
        [SerializeReference]
        public ActNode node;
    }

    /// <summary>
    /// 节点剪贴板载荷：保留源 Act 内的相对轨道偏移与相对时间偏移，跨 Act 粘贴时映射到目标轨道/时间。
    /// Clipboard payload keeping relative track/time offsets for cross-Act paste.
    /// </summary>
    [Serializable]
    public sealed class ActClipboardPayload
    {
        /// <summary>载荷版本，便于将来兼容；当前为 1。Payload format version.</summary>
        public int version = 1;

        /// <summary>复制时选区最小轨道下标。Minimum source track index.</summary>
        public int anchorTrack;

        /// <summary>复制时选区最小开始时间（秒）。Minimum source start time.</summary>
        public float anchorStart;

        /// <summary>节点条目，按阅读顺序保存。Copied entries in reading order.</summary>
        public List<ActClipboardNode> entries = new List<ActClipboardNode>();

        /// <summary>每条条目相对 anchorTrack 的轨道偏移（并行数组，与 entries 等长）。Relative track offsets.</summary>
        public List<int> trackOffsets = new List<int>();

        /// <summary>每条条目相对 anchorStart 的开始时间偏移（秒，并行数组）。Relative start offsets in seconds.</summary>
        public List<float> startOffsets = new List<float>();

        /// <summary>条目数量。Number of entries.</summary>
        public int Count => entries == null ? 0 : entries.Count;

        /// <summary>载荷是否结构完整（数组等长、节点非空且时间范围合法）。Whether the payload is structurally sound.</summary>
        public bool IsValid
        {
            get
            {
                var count = Count;
                if (count == 0 || trackOffsets == null || startOffsets == null || trackOffsets.Count != count ||
                    startOffsets.Count != count || entries.Count > ActNodeClipboard.MaxCopiedNodes)
                {
                    return false;
                }

                for (var i = 0; i < count; i++)
                {
                    var entry = entries[i];
                    if (entry == null || entry.node == null || !ActSnapEngine.HasFiniteRange(entry.node) ||
                        entry.node.length < ActNode.MinLength - 1e-6f)
                    {
                        return false;
                    }

                    if (!ActSnapEngine.IsFinite(startOffsets[i]) || trackOffsets[i] < 0)
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }

    /// <summary>
    /// 节点剪贴板的复制/粘贴/副本/删除纯逻辑。复制只做 JSON 深拷贝、不改源节点；粘贴总是分配新 GUID id、
    /// 保留选中节点间的相对轨道与相对偏移，并自动寻找不重叠的合法落点（必要时前移或把轨道钳制到最后一条）。
    /// 剪贴板内容保存在进程内静态载荷，并同步到 <see cref="SessionState"/>（同一编辑器会话内跨窗口/域重载可用），
    /// 不覆盖系统剪贴板；每次粘贴/副本/删除各登记一条 Undo。
    /// Copy/paste/duplicate/delete logic for Act nodes. The clipboard is an in-process payload mirrored into
    /// SessionState (survives window close and domain reload in the same editor session) and never touches
    /// the OS clipboard. Paste always assigns fresh GUID ids and finds an overlap-free landing spot.
    /// </summary>
    public static class ActNodeClipboard
    {
        /// <summary>单次复制允许的最大节点数。Maximum nodes accepted by one copy.</summary>
        public const int MaxCopiedNodes = 500;

        /// <summary>SessionState 中保存剪贴板 JSON 的键。SessionState key holding serialized clipboard JSON.</summary>
        public const string SessionClipboardKey = "UFlow.ActEditor.NodeClipboard";

        private static ActClipboardPayload _memory;

        /// <summary>当前是否有可粘贴的剪贴板内容（含本会话持久化的内容）。Whether a clipboard payload is available.</summary>
        public static bool HasPayload
        {
            get
            {
                if (_memory != null && _memory.IsValid)
                {
                    return true;
                }

                var json = SessionState.GetString(SessionClipboardKey, string.Empty);
                return !string.IsNullOrEmpty(json) && TryDeserialize(json, out var payload, out _);
            }
        }

        /// <summary>清空内存与 SessionState 中的剪贴板（测试隔离用）。Clears both in-memory and SessionState clipboard.</summary>
        public static void Clear()
        {
            _memory = null;
            SessionState.SetString(SessionClipboardKey, string.Empty);
            SessionState.EraseString(SessionClipboardKey);
        }

        /// <summary>
        /// 把选中的节点复制为剪贴板载荷：按阅读顺序（轨道 → 开始时间 → 节点下标）收集，保留相对轨道偏移与相对时间偏移；
        /// 通过 JSON 深拷贝与源节点解耦，不修改资产与源节点 id。空选区返回 false 并给出原因。
        /// </summary>
        public static bool TryCopy(ActAsset asset, IReadOnlyList<ActNodeRef> selection, out ActClipboardPayload payload,
            out string error)
        {
            payload = null;
            error = null;
            if (asset == null || asset.tracks == null)
            {
                error = "没有打开的 Act";
                return false;
            }

            if (selection == null || selection.Count == 0)
            {
                error = "没有选中的节点可复制";
                return false;
            }

            if (selection.Count > MaxCopiedNodes)
            {
                error = "一次最多复制 " + MaxCopiedNodes + " 个节点";
                return false;
            }

            var ordered = new List<ActNodeRef>(selection);
            ActSelectionEdits.Sort(asset, ordered);
            var anchorTrack = int.MaxValue;
            var anchorStart = float.MaxValue;
            var entries = new List<ActClipboardNode>(ordered.Count);
            var tracks = new List<int>(ordered.Count);
            var starts = new List<float>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                if (!ActSelectionEdits.TryGetNode(asset, ordered[i], out var node) || !ActSnapEngine.HasFiniteRange(node))
                {
                    error = "选中的节点已失效，请重新选择";
                    return false;
                }

                ActClipboardNode clone;
                try
                {
                    clone = CloneNode(node);
                }
                catch (Exception exception)
                {
                    error = "复制节点失败：" + exception.Message;
                    return false;
                }

                if (clone == null || clone.node == null)
                {
                    error = "复制节点失败：节点类型无法序列化";
                    return false;
                }

                entries.Add(clone);
                tracks.Add(ordered[i].TrackIndex);
                starts.Add(node.start);
                if (ordered[i].TrackIndex < anchorTrack)
                {
                    anchorTrack = ordered[i].TrackIndex;
                }

                if (node.start < anchorStart)
                {
                    anchorStart = node.start;
                }
            }

            payload = new ActClipboardPayload
            {
                version = 1,
                anchorTrack = anchorTrack,
                anchorStart = anchorStart,
                entries = entries
            };
            for (var i = 0; i < entries.Count; i++)
            {
                payload.trackOffsets.Add(tracks[i] - anchorTrack);
                payload.startOffsets.Add(starts[i] - anchorStart);
            }

            return true;
        }

        /// <summary>把载荷序列化为 JSON（供 SessionState 持久化）。Serializes a payload to JSON.</summary>
        public static string Serialize(ActClipboardPayload payload)
        {
            return payload == null ? string.Empty : JsonUtility.ToJson(payload, false);
        }

        /// <summary>从 JSON 反序列化载荷并校验结构。Deserializes and validates a payload.</summary>
        public static bool TryDeserialize(string json, out ActClipboardPayload payload, out string error)
        {
            payload = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "剪贴板内容为空";
                return false;
            }

            try
            {
                payload = JsonUtility.FromJson<ActClipboardPayload>(json);
            }
            catch (Exception exception)
            {
                error = "剪贴板内容已损坏：" + exception.Message;
                payload = null;
                return false;
            }

            if (payload == null || !payload.IsValid)
            {
                error = "剪贴板内容无效或已过期";
                payload = null;
                return false;
            }

            return true;
        }

        /// <summary>把载荷存入内存与 SessionState（覆盖旧内容；空载荷清空）。Stores a payload for later paste.</summary>
        public static void Store(ActClipboardPayload payload)
        {
            if (payload == null || !payload.IsValid)
            {
                Clear();
                return;
            }

            _memory = payload;
            SessionState.SetString(SessionClipboardKey, Serialize(payload));
        }

        /// <summary>读取当前剪贴板载荷（优先内存，其次 SessionState）。Loads the current clipboard payload.</summary>
        public static bool TryLoad(out ActClipboardPayload payload)
        {
            if (_memory != null && _memory.IsValid)
            {
                payload = _memory;
                return true;
            }

            var json = SessionState.GetString(SessionClipboardKey, string.Empty);
            if (TryDeserialize(json, out payload, out _))
            {
                _memory = payload;
                return true;
            }

            payload = null;
            return false;
        }

        /// <summary>
        /// 复制当前选区到剪贴板（不修改资产、不登记 Undo）。成功返回 true；空选区/失败给出原因。
        /// Copies the selection into the clipboard without touching the asset or Undo.
        /// </summary>
        public static bool TryCopyToClipboard(ActAsset asset, IReadOnlyList<ActNodeRef> selection, out string error)
        {
            if (!TryCopy(asset, selection, out var payload, out error))
            {
                return false;
            }

            Store(payload);
            return true;
        }

        /// <summary>
        /// 粘贴剪贴板内容到目标 Act：锚点 = (<paramref name="focusTrack"/>, <paramref name="focusTime"/>)，默认焦点轨道为 0；
        /// 每条节点落到 focusTrack + 相对轨道偏移（越界钳制到最后一条轨道），开始时间 = 合法基准时间 + 相对偏移；
        /// 若与现有节点重叠则自动把整组向后移动到最近的合法基准时间。成功时登记一条 Undo、分配新 id、
        /// 把新节点追加到各自轨道末尾并返回新引用（按阅读顺序）。不修改剪贴板本身。
        /// </summary>
        public static bool TryPaste(ActAsset asset, ActClipboardPayload payload, int focusTrack, float focusTime,
            out List<ActNodeRef> created, out string error)
        {
            created = null;
            error = null;
            if (asset == null || asset.tracks == null)
            {
                error = "没有打开的 Act";
                return false;
            }

            if (asset.tracks.Count == 0)
            {
                error = "目标 Act 没有轨道，无法粘贴";
                return false;
            }

            if (payload == null || !payload.IsValid)
            {
                error = "剪贴板为空或内容已无效";
                return false;
            }

            var count = payload.Count;
            if (!ActSnapEngine.IsFinite(focusTime) || focusTime < 0f)
            {
                focusTime = 0f;
            }

            if (focusTrack < 0 || focusTrack >= asset.tracks.Count)
            {
                focusTrack = 0;
            }

            // 目标轨道映射：锚点轨道 + 相对偏移，越界钳制到最后一条有效轨道。
            var targetTracks = new int[count];
            var offsets = new float[count];
            var lengths = new float[count];
            for (var i = 0; i < count; i++)
            {
                var track = focusTrack + payload.trackOffsets[i];
                if (track < 0)
                {
                    track = 0;
                }
                else if (track >= asset.tracks.Count)
                {
                    track = asset.tracks.Count - 1;
                }

                if (asset.tracks[track] == null || asset.tracks[track].nodes == null)
                {
                    error = "目标轨道数据丢失，无法粘贴";
                    return false;
                }

                targetTracks[i] = track;
                offsets[i] = payload.startOffsets[i];
                lengths[i] = payload.entries[i].node.length;
            }

            // 源选区跨轨道被钳制到同一目标轨道时，保持阅读顺序把后一个节点沿相对偏移向后推，避免彼此重叠。
            // 只有轨道钳制导致多个源轨道合并时才会调整相对偏移；正常情况下相对偏移原样保留。
            var mergedTracks = new HashSet<int>();
            for (var i = 0; i < count; i++)
            {
                var targetTrack = targetTracks[i];
                if (!mergedTracks.Add(targetTrack))
                {
                    continue;
                }

                // 收集落在该目标轨道上的所有粘贴节点，按原相对偏移排序后依次消除重叠。
                var indices = new List<int>();
                for (var j = 0; j < count; j++)
                {
                    if (targetTracks[j] == targetTrack)
                    {
                        indices.Add(j);
                    }
                }

                indices.Sort((left, right) =>
                {
                    var byOffset = offsets[left].CompareTo(offsets[right]);
                    return byOffset != 0 ? byOffset : left.CompareTo(right);
                });
                var cursor = float.NegativeInfinity;
                for (var k = 0; k < indices.Count; k++)
                {
                    var index = indices[k];
                    if (offsets[index] < cursor)
                    {
                        offsets[index] = cursor;
                    }

                    cursor = offsets[index] + lengths[index];
                }
            }

            // 同一目标轨道上的粘贴节点仍不得重叠（源选区自身非法、同一位置重叠时才可能发生）。
            for (var i = 0; i < count; i++)
            {
                for (var j = i + 1; j < count; j++)
                {
                    if (targetTracks[i] != targetTracks[j])
                    {
                        continue;
                    }

                    if (offsets[i] < offsets[j] + lengths[j] - 1e-4f && offsets[i] + lengths[i] > offsets[j] + 1e-4f)
                    {
                        error = "目标轨道上粘贴的节点会相互重叠，已取消粘贴";
                        return false;
                    }
                }
            }

            // 寻找最小合法基准时间 ≥ focusTime：遇到冲突则把基准推到「冲突节点的结束 − 该粘贴节点的相对偏移」。
            var baseTime = Mathf.Max(0f, focusTime);
            var resolved = false;
            for (var iteration = 0; iteration < 1000; iteration++)
            {
                var nextBase = baseTime;
                for (var i = 0; i < count; i++)
                {
                    var track = asset.tracks[targetTracks[i]];
                    var start = baseTime + offsets[i];
                    var end = start + lengths[i];
                    for (var n = 0; n < track.nodes.Count; n++)
                    {
                        var other = track.nodes[n];
                        if (other == null || !ActSnapEngine.HasFiniteRange(other))
                        {
                            continue;
                        }

                        if (start < other.End - 1e-5f && end > other.start + 1e-5f)
                        {
                            var candidate = other.End - offsets[i];
                            if (candidate > nextBase)
                            {
                                nextBase = candidate;
                            }
                        }
                    }
                }

                if (nextBase <= baseTime + 1e-5f)
                {
                    resolved = true;
                    break;
                }

                baseTime = nextBase;
            }

            if (!resolved)
            {
                error = "目标轨道附近没有足够的合法空间可粘贴";
                return false;
            }

            // 克隆并写回：先全部克隆成功，再登记 Undo 与修改资产，避免半途失败留下脏数据。
            var nodes = new List<ActNode>(count);
            var usedIds = new HashSet<string>(StringComparer.Ordinal);
            CollectIds(asset, usedIds);
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var wrapper = CloneNode(payload.entries[i].node);
                    var clone = wrapper == null ? null : wrapper.node;
                    if (clone == null)
                    {
                        error = "粘贴失败：节点类型无法实例化";
                        return false;
                    }

                    // 粘贴一律分配新 id，即使剪贴板里的 id 在当前 Act 中未冲突。
                    string id;
                    do
                    {
                        clone.AssignNewId();
                        id = clone.id;
                    } while (string.IsNullOrEmpty(id) || usedIds.Contains(id));

                    usedIds.Add(id);
                    clone.start = Mathf.Round((baseTime + offsets[i]) * 1000f) / 1000f;
                    clone.length = Mathf.Max(ActNode.MinLength, Mathf.Round(lengths[i] * 1000f) / 1000f);
                    nodes.Add(clone);
                }
            }
            catch (Exception exception)
            {
                error = "粘贴失败：" + exception.Message;
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "粘贴 Act 节点");
            var createdRefs = new List<ActNodeRef>(count);
            for (var i = 0; i < count; i++)
            {
                var track = asset.tracks[targetTracks[i]];
                track.nodes.Add(nodes[i]);
                createdRefs.Add(new ActNodeRef(targetTracks[i], track.nodes.Count - 1));
            }

            EditorUtility.SetDirty(asset);
            ActSelectionEdits.Sort(asset, createdRefs);
            created = createdRefs;
            return true;
        }

        /// <summary>
        /// 复制选中节点（Ctrl/Cmd+D）：在新位置生成带新 id 的副本并保留相对轨道/偏移；默认落到原选区之后
        /// （基准时间 = 原选区最大结束时间），若与后续节点重叠则由 <see cref="TryPaste"/> 自动后移。一次 Undo。
        /// Duplicates the selection with fresh ids after the original selection; one Undo.
        /// </summary>
        public static bool TryDuplicate(ActAsset asset, IReadOnlyList<ActNodeRef> selection, out List<ActNodeRef> created,
            out string error, float? targetBaseTime = null)
        {
            created = null;
            error = null;
            if (!TryCopy(asset, selection, out var payload, out error))
            {
                return false;
            }

            var focusTrack = payload.anchorTrack;
            var focusTime = targetBaseTime ?? (payload.anchorStart + MaxEndOffset(payload));
            if (!ActSnapEngine.IsFinite(focusTime) || focusTime < 0f)
            {
                focusTime = 0f;
            }

            return TryPaste(asset, payload, focusTrack, focusTime, out created, out error);
        }

        /// <summary>
        /// 删除选中节点：同一轨道内按下标降序移除，一次 Undo 与 SetDirty；节点引用已失效的条目被忽略。
        /// 返回实际删除的节点数；空选区或全部失效返回 0 且不登记 Undo。
        /// Removes the selected nodes with a single Undo step. Null/missing refs are ignored.
        /// </summary>
        public static int DeleteNodes(ActAsset asset, IReadOnlyList<ActNodeRef> selection, out string error)
        {
            error = null;
            if (asset == null || asset.tracks == null)
            {
                error = "没有打开的 Act";
                return 0;
            }

            if (selection == null || selection.Count == 0)
            {
                error = "没有选中的节点";
                return 0;
            }

            var valid = new List<ActNodeRef>();
            for (var i = 0; i < selection.Count; i++)
            {
                if (ActSelectionEdits.IsValid(asset, selection[i]) && !ActSelectionEdits.Contains(valid, selection[i]))
                {
                    valid.Add(selection[i]);
                }
            }

            if (valid.Count == 0)
            {
                error = "选中的节点已失效";
                return 0;
            }

            valid.Sort((left, right) =>
            {
                var byTrack = right.TrackIndex.CompareTo(left.TrackIndex);
                return byTrack != 0 ? byTrack : right.NodeIndex.CompareTo(left.NodeIndex);
            });

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "删除 Act 节点");
            var removed = 0;
            for (var i = 0; i < valid.Count; i++)
            {
                var track = asset.tracks[valid[i].TrackIndex];
                if (track == null || track.nodes == null || valid[i].NodeIndex >= track.nodes.Count)
                {
                    continue;
                }

                track.nodes.RemoveAt(valid[i].NodeIndex);
                removed++;
            }

            if (removed == 0)
            {
                error = "没有可删除的节点";
                return 0;
            }

            EditorUtility.SetDirty(asset);
            return removed;
        }

        /// <summary>选区中每个节点相对 anchorStart 的结束偏移的最大值。Maximum end offset relative to anchorStart.</summary>
        private static float MaxEndOffset(ActClipboardPayload payload)
        {
            var max = 0f;
            for (var i = 0; i < payload.Count; i++)
            {
                var end = payload.startOffsets[i] + payload.entries[i].node.length;
                if (end > max)
                {
                    max = end;
                }
            }

            return max;
        }

        /// <summary>使用 JSON 深拷贝一个节点（不修改源节点、不分配新 id）。Deep-clones a node through JSON.</summary>
        private static ActClipboardNode CloneNode(ActNode node)
        {
            if (node == null)
            {
                return null;
            }

            var wrapper = new ActClipboardNode { node = node };
            var json = JsonUtility.ToJson(wrapper, false);
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            return JsonUtility.FromJson<ActClipboardNode>(json);
        }

        private static void CollectIds(ActAsset asset, HashSet<string> ids)
        {
            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    var node = track.nodes[n];
                    if (node != null && !string.IsNullOrEmpty(node.id))
                    {
                        ids.Add(node.id);
                    }
                }
            }
        }
    }
}
