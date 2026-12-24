using System.Collections.Generic;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 拖放预检结果：命中的轨道、落点开始时间、时长与拒绝原因。被拒绝时仍保留命中的轨道与时间，
    /// 供界面绘制红色落点与原因；不在任何轨道行内时 <see cref="HasTrack"/> 为 false。
    /// Drop preview including rejection details so the UI can highlight invalid targets.
    /// </summary>
    public readonly struct ActDrop
    {
        /// <summary>命中的轨道下标；不在轨道行上时为 -1。Zero-based track index, or -1 outside track rows.</summary>
        public int TrackIndex { get; }

        /// <summary>建议的节点开始时间（秒）。Proposed node start in seconds.</summary>
        public float Start { get; }

        /// <summary>参与校验的节点时长（秒）。Node length used for validation.</summary>
        public float Length { get; }

        /// <summary>拒绝原因；可放置时为 null。Rejection reason, or null when allowed.</summary>
        public string Error { get; }

        /// <summary>是否命中了某条轨道行（即使因重叠被拒绝）。Whether a track row was hit.</summary>
        public bool HasTrack => TrackIndex >= 0;

        /// <summary>是否可以创建节点。Whether dropping here creates a node.</summary>
        public bool Allowed => TrackIndex >= 0 && Error == null;

        internal ActDrop(int trackIndex, float start, float length, string error)
        {
            TrackIndex = trackIndex;
            Start = start;
            Length = length;
            Error = error;
        }
    }

    /// <summary>
    /// 时间轴编辑的纯逻辑层：指针/缩放/滚动/行高 → 轨道与开始时间、落点重叠与范围拒绝、
    /// 命中测试、轨道增删改名改色与节点插入。所有资产改动只在成功提交时登记一次 Undo。
    /// Pure editing logic for the timeline: drop mapping, hit testing, node insertion and track
    /// mutations. Undo is registered only when a mutation commits.
    /// </summary>
    public static class ActTimelineEdits
    {
        /// <summary>
        /// 把指针位置映射为轨道与开始时间并预检落点。<paramref name="viewport"/> 与 <paramref name="pointer"/>
        /// 使用同一坐标系（轨道区域），<paramref name="scroll"/> 为像素滚动量；<paramref name="pixelsPerSecond"/>
        /// 为缩放，<paramref name="rowHeight"/> 为轨道行高，<paramref name="length"/> 为待创建节点时长。
        /// <paramref name="snapStep"/> 大于 0 时把开始时间吸附到最近的网格步长（默认 0 不吸附）。
        /// 不含轨道头与刻度尺；指针在轨道区域外、行越界、开始为负、时长过短或与同轨道节点重叠都返回拒绝原因。
        /// Maps a pointer to a track row and start time, applying optional grid snapping and overlap checks.
        /// </summary>
        public static ActDrop MapDrop(ActAsset asset, Vector2 pointer, Rect viewport, Vector2 scroll,
            float pixelsPerSecond, float rowHeight, float length, float snapStep = 0f)
        {
            if (asset == null || asset.tracks == null || !IsFinite(pointer) || !IsFinite(viewport) ||
                !IsFinite(scroll) || !(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond) ||
                !(rowHeight > 0f) || float.IsInfinity(rowHeight) || !viewport.Contains(pointer))
            {
                return new ActDrop(-1, 0f, length, "请拖到轨道行内");
            }

            var local = pointer - viewport.position + scroll;
            var trackIndex = Mathf.FloorToInt(local.y / rowHeight);
            if (trackIndex < 0 || trackIndex >= asset.tracks.Count)
            {
                return new ActDrop(-1, 0f, length, "请拖到轨道行内");
            }

            var start = local.x / pixelsPerSecond;
            if (!(start >= 0f) || float.IsInfinity(start))
            {
                return new ActDrop(trackIndex, 0f, length, "开始时间须为非负有限数");
            }

            if (snapStep > 0f && !float.IsInfinity(snapStep))
            {
                start = Mathf.Max(0f, Mathf.Round(start / snapStep) * snapStep);
            }

            var error = RangeError(asset.tracks[trackIndex], start, length);
            return new ActDrop(trackIndex, start, length, error);
        }

        /// <summary>
        /// 把新节点插入落点轨道并分配唯一新 id；提交前在资产上重查落点（防止映射后状态已变）。
        /// 成功时登记一次 Undo 并标记资产为脏；被拒绝时不修改资产、不登记 Undo。
        /// Inserts a fresh node at a valid drop, rechecking the asset first. Registers Undo only on commit.
        /// </summary>
        public static bool TryInsert(ActAsset asset, ActDrop drop, ActNode node)
        {
            return TryInsert(asset, drop, node, out _);
        }

        /// <inheritdoc cref="TryInsert(ActAsset,ActDrop,ActNode)"/>
        public static bool TryInsert(ActAsset asset, ActDrop drop, ActNode node, out string error)
        {
            error = null;
            if (asset == null || asset.tracks == null || node == null)
            {
                error = "缺少 Act 或节点";
                return false;
            }

            if (!drop.HasTrack || drop.TrackIndex >= asset.tracks.Count)
            {
                error = drop.Error ?? "请拖到轨道行内";
                return false;
            }

            var track = asset.tracks[drop.TrackIndex];
            if (track == null || track.nodes == null)
            {
                error = "轨道数据丢失";
                return false;
            }

            if (drop.Error != null)
            {
                error = drop.Error;
                return false;
            }

            var rangeError = RangeError(track, drop.Start, node.length);
            if (rangeError != null)
            {
                error = rangeError;
                return false;
            }

            if (ContainsNode(asset, node))
            {
                error = "节点已属于当前 Act";
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "添加 Act 节点");
            do
            {
                node.AssignNewId();
            } while (string.IsNullOrEmpty(node.id) || ContainsId(asset, node.id));

            node.start = drop.Start;
            track.nodes.Add(node);
            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>
        /// 在轨道区域内做节点命中测试（坐标 y=0 为第一条轨道顶部）。若数据异常导致重叠，返回绘制顺序靠上的节点。
        /// Hit-tests node blocks in track-area coordinates. Returns the topmost node when data overlaps.
        /// </summary>
        public static bool TryHitNode(ActAsset asset, Vector2 local, float rowHeight, float pixelsPerSecond,
            out int trackIndex, out int nodeIndex, float minBlockWidth = 8f)
        {
            trackIndex = -1;
            nodeIndex = -1;
            if (asset == null || asset.tracks == null || !(rowHeight > 0f) || float.IsInfinity(rowHeight) ||
                !(pixelsPerSecond > 0f) || float.IsInfinity(pixelsPerSecond) || !IsFinite(local) ||
                local.x < 0f || local.y < 0f)
            {
                return false;
            }

            var row = Mathf.FloorToInt(local.y / rowHeight);
            if (row < 0 || row >= asset.tracks.Count)
            {
                return false;
            }

            var track = asset.tracks[row];
            if (track == null || track.nodes == null)
            {
                return false;
            }

            for (var i = track.nodes.Count - 1; i >= 0; i--)
            {
                var node = track.nodes[i];
                if (node == null || !(node.start >= 0f) || float.IsInfinity(node.start))
                {
                    continue;
                }

                var left = node.start * pixelsPerSecond;
                var end = node.End;
                if (!(end >= node.start) || float.IsInfinity(end))
                {
                    continue;
                }

                var right = Mathf.Max(end * pixelsPerSecond, left + Mathf.Max(minBlockWidth, 0f));
                if (local.x >= left && local.x <= right)
                {
                    trackIndex = row;
                    nodeIndex = i;
                    return true;
                }
            }

            return false;
        }

        /// <summary>在末尾添加一条具有唯一默认名称的空轨道，返回新轨道下标；失败返回 -1。</summary>
        public static int AddTrack(ActAsset asset)
        {
            if (asset == null)
            {
                return -1;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "添加 Act 轨道");
            if (asset.tracks == null)
            {
                asset.tracks = new List<ActTrack>();
            }

            var track = ActTrack.CreateDefault(asset.tracks.Count + 1);
            track.name = NextTrackName(asset.tracks);
            asset.tracks.Add(track);
            EditorUtility.SetDirty(asset);
            return asset.tracks.Count - 1;
        }

        /// <summary>删除指定轨道（其节点随轨道一并移除）；成功返回 true 并登记 Undo。</summary>
        public static bool RemoveTrack(ActAsset asset, int index)
        {
            if (!HasTrackIndex(asset, index))
            {
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "删除 Act 轨道");
            asset.tracks.RemoveAt(index);
            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>
        /// 重命名轨道（去除首尾空白）。空名称、轨道无效或名称未变化时返回 false 且不登记 Undo。
        /// Renames a track; blank, invalid or unchanged input is rejected without Undo.
        /// </summary>
        public static bool RenameTrack(ActAsset asset, int index, string name)
        {
            if (!HasTrackIndex(asset, index) || asset.tracks[index] == null)
            {
                return false;
            }

            var trimmed = name == null ? null : name.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(asset.tracks[index].name, trimmed, System.StringComparison.Ordinal))
            {
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "重命名 Act 轨道");
            asset.tracks[index].name = trimmed;
            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>修改轨道颜色（保持不透明）。颜色未变化时返回 false；成功登记 Undo。Sets an opaque track color.</summary>
        public static bool SetTrackColor(ActAsset asset, int index, Color color)
        {
            if (!HasTrackIndex(asset, index) || asset.tracks[index] == null)
            {
                return false;
            }

            color.a = 1f;
            var current = asset.tracks[index].color;
            if (current.r == color.r && current.g == color.g && current.b == color.b && current.a == color.a)
            {
                return false;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(asset, "修改 Act 轨道颜色");
            asset.tracks[index].color = color;
            EditorUtility.SetDirty(asset);
            return true;
        }

        /// <summary>
        /// 检查在给定开始时间与时长下，轨道是否无重叠且满足约束；返回 null 表示合法。
        /// 同轨道半开区间 [start, end) 相交即冲突，端点相邻允许；<paramref name="except"/> 用于忽略自身下标。
        /// Returns null when the interval is valid; overlaps use half-open [start, end) intervals.
        /// </summary>
        public static string RangeError(ActTrack track, float start, float length, int except = -1)
        {
            if (track == null || track.nodes == null)
            {
                return "轨道数据丢失";
            }

            if (!(start >= 0f) || float.IsInfinity(start))
            {
                return "开始时间须为非负有限数";
            }

            var end = start + length;
            if (!(length >= ActNode.MinLength) || float.IsInfinity(length) || float.IsInfinity(end) || end <= start)
            {
                return "时长至少为 0.01 秒，结束时间须有效";
            }

            for (var i = 0; i < track.nodes.Count; i++)
            {
                var other = track.nodes[i];
                if (i == except || other == null)
                {
                    continue;
                }

                if (start < other.End && end > other.start)
                {
                    return "与同轨道第 " + (i + 1) + " 个节点重叠";
                }
            }

            return null;
        }

        private static bool HasTrackIndex(ActAsset asset, int index)
        {
            return asset != null && asset.tracks != null && index >= 0 && index < asset.tracks.Count;
        }

        private static string NextTrackName(List<ActTrack> tracks)
        {
            for (var number = tracks.Count + 1; ; number++)
            {
                var candidate = ActTrack.DefaultName + " " + number;
                var used = false;
                for (var i = 0; i < tracks.Count; i++)
                {
                    if (tracks[i] != null && string.Equals(tracks[i].name, candidate, System.StringComparison.Ordinal))
                    {
                        used = true;
                        break;
                    }
                }

                if (!used)
                {
                    return candidate;
                }
            }
        }

        private static bool ContainsNode(ActAsset asset, ActNode node)
        {
            for (var i = 0; i < asset.tracks.Count; i++)
            {
                var track = asset.tracks[i];
                if (track?.nodes != null && track.nodes.Contains(node))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsId(ActAsset asset, string id)
        {
            for (var i = 0; i < asset.tracks.Count; i++)
            {
                var track = asset.tracks[i];
                if (track?.nodes == null)
                {
                    continue;
                }

                for (var j = 0; j < track.nodes.Count; j++)
                {
                    var other = track.nodes[j];
                    if (other != null && string.Equals(other.id, id, System.StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsFinite(Vector2 value)
        {
            return !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsInfinity(value.x) && !float.IsInfinity(value.y);
        }

        private static bool IsFinite(Rect value)
        {
            return IsFinite(value.position) && !float.IsNaN(value.width) && !float.IsNaN(value.height) &&
                   !float.IsInfinity(value.width) && !float.IsInfinity(value.height);
        }
    }
}
