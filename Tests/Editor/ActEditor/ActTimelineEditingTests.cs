using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 03 增强时间轴编辑的纯逻辑测试：吸附、拖动/拉边/微移、框选与范围选择、剪贴板粘贴、
    /// 视口缩放/滚动数学与校验摘要/预览门禁。UI 交互在真实窗口里另行取证。
    /// Pure-logic tests for ticket 03: snapping, drag/resize/nudge evaluation, marquee/range selection,
    /// clipboard paste, viewport zoom/scroll math and validation summary/preview gating.
    /// </summary>
    public class ActTimelineEditingTests
    {
        private ActAsset _asset;
        private readonly List<string> _tempFolders = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            Undo.IncrementCurrentGroup();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_asset);
            UnityEngine.Object.DestroyImmediate(_asset);
            ActNodeClipboard.Clear();
            for (var i = _tempFolders.Count - 1; i >= 0; i--)
            {
                if (AssetDatabase.IsValidFolder(_tempFolders[i]))
                {
                    AssetDatabase.DeleteAsset(_tempFolders[i]);
                }
            }

            _tempFolders.Clear();
            AssetDatabase.Refresh();
        }

        private static MarkerProbe Node(string id, float start, float length, string label = "x")
        {
            return new MarkerProbe { id = id, start = start, length = length, label = label };
        }

        private static ActNodeRef Ref(int track, int node)
        {
            return new ActNodeRef(track, node);
        }

        private List<ActNodePreview> Moving(ActAsset asset, params ActNodeRef[] refs)
        {
            var list = new List<ActNodePreview>();
            for (var i = 0; i < refs.Length; i++)
            {
                if (!ActSelectionEdits.TryGetNode(asset, refs[i], out var node))
                {
                    continue;
                }

                list.Add(new ActNodePreview(refs[i].TrackIndex, refs[i].NodeIndex, node.id, node.start, node.length));
            }

            return list;
        }

        // ------------------------------------------------------------------ snapping

        [Test]
        public void Snap_GridRoundsToStepClampsAtZeroAndSanitizesInvalidSteps()
        {
            Assert.That(ActSnapEngine.DefaultStep, Is.EqualTo(0.1f));
            Assert.That(ActSnapEngine.SanitizeStep(0f), Is.EqualTo(0.1f));
            Assert.That(ActSnapEngine.SanitizeStep(-1f), Is.EqualTo(0.1f));
            Assert.That(ActSnapEngine.SanitizeStep(float.NaN), Is.EqualTo(0.1f));
            Assert.That(ActSnapEngine.SanitizeStep(float.PositiveInfinity), Is.EqualTo(0.1f));
            Assert.That(ActSnapEngine.SanitizeStep(100f), Is.EqualTo(ActSnapEngine.MaxStep));
            Assert.That(ActSnapEngine.SanitizeStep(0.0001f), Is.EqualTo(ActSnapEngine.MinStep));
            Assert.That(ActSnapEngine.SanitizeStep(0.25f), Is.EqualTo(0.25f));

            _asset.tracks[0].nodes.Add(Node("moving", 0.5f, 0.6f));
            var moving = Moving(_asset, Ref(0, 0));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, moving, 0, 0.37f, 0.1f, 0f).Time, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, moving, 0, 0.34f, 0.1f, 0f).Time, Is.EqualTo(0.3f).Within(1e-5f));
            var atZero = ActSnapEngine.SnapMoveStart(_asset, moving, 0, 0.03f, 0.1f, 0f);
            Assert.That(atZero.Time, Is.EqualTo(0f));
            Assert.That(atZero.Snapped, Is.True);
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, moving, 0, -0.4f, 0.1f, 0f).Time, Is.EqualTo(0f));

            var resizedStart = ActSnapEngine.SnapResizeStart(_asset, 0, 0, 0.37f, 0.1f, 0f);
            Assert.That(resizedStart.Time, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(resizedStart.Source, Is.EqualTo(ActSnapSource.Grid));
            var resizedEnd = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 0.46f, 0.1f, 0f);
            Assert.That(resizedEnd.Time, Is.EqualTo(0.5f).Within(1e-5f));

            // Invalid step falls back to the default 0.1 grid; no crash on NaN input.
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, moving, 0, 0.37f, float.NaN, 0f).Time, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, moving, 0, float.NaN, 0.1f, 0f).Time, Is.EqualTo(0f));
            Assert.That(ActSnapEngine.SnapMoveStart(null, null, 0, 0.37f, 0.1f, 0f).Time, Is.EqualTo(0.4f).Within(1e-5f));
        }

        [Test]
        public void Snap_MovePicksNearestNodeBoundaryPlayheadOrZeroOverGrid()
        {
            // Boundaries deliberately off the 0.1s grid so the nearest target is distinguishable from the grid.
            _asset.tracks[0].nodes.Add(Node("anchor", 2.04f, 0.98f)); // [2.04, 3.02)
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("other-track", 5.07f, 1.0f)); // [5.07, 6.07)

            // Only the node that will be dragged is in the moving list (the anchor on track 0 must stay a snap target).
            _asset.tracks[1].nodes.Add(Node("moving", 0.5f, 0.6f));
            var dragging = Moving(_asset, Ref(1, 1));

            // 2.03 is 0.01 from the anchor's start 2.04 and 0.03 from grid 2.0 → node boundary wins.
            var toStart = ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 2.03f, 0.1f, 0f);
            Assert.That(toStart.Source, Is.EqualTo(ActSnapSource.NodeStart));
            Assert.That(toStart.Time, Is.EqualTo(2.04f).Within(1e-5f));
            Assert.That(toStart.IndicatorTime, Is.EqualTo(2.04f).Within(1e-5f));
            Assert.That(toStart.TargetTrackIndex, Is.EqualTo(0));
            Assert.That(toStart.TargetNodeIndex, Is.EqualTo(0));
            Assert.That(toStart.AlignedEnd, Is.False);

            // 3.03 is 0.01 from the anchor's end 3.02 and 0.03 from grid 3.0 → node end wins.
            var toEnd = ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 3.03f, 0.1f, 0f);
            Assert.That(toEnd.Source, Is.EqualTo(ActSnapSource.NodeEnd));
            Assert.That(toEnd.Time, Is.EqualTo(3.02f).Within(1e-5f));
            Assert.That(toEnd.IndicatorTime, Is.EqualTo(3.02f).Within(1e-5f));

            // 2.95: grid 3.0 (0.05) beats node end 3.02 (0.07).
            var grid = ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 2.95f, 0.1f, 0f);
            Assert.That(grid.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(grid.Time, Is.EqualTo(3.0f).Within(1e-5f));

            // A boundary on another track is a valid target too: 5.09 → other-track start 5.07 (0.02) vs grid 5.1 (0.01) → grid.
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 5.09f, 0.1f, 0f).Source, Is.EqualTo(ActSnapSource.Grid));
            var crossTrack = ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 5.06f, 0.1f, 0f);
            Assert.That(crossTrack.Source, Is.EqualTo(ActSnapSource.NodeStart));
            Assert.That(crossTrack.TargetTrackIndex, Is.EqualTo(1));
            Assert.That(crossTrack.TargetNodeIndex, Is.EqualTo(0));
            Assert.That(crossTrack.Time, Is.EqualTo(5.07f).Within(1e-5f));

            // Playhead: 1.34 is 0.03 from playhead 1.37 and 0.04 from grid 1.3 → playhead wins; 1.30 stays on grid.
            var toPlayhead = ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 1.34f, 0.1f, 1.37f);
            Assert.That(toPlayhead.Source, Is.EqualTo(ActSnapSource.Playhead));
            Assert.That(toPlayhead.Time, Is.EqualTo(1.37f).Within(1e-5f));
            Assert.That(toPlayhead.IndicatorTime, Is.EqualTo(1.37f).Within(1e-5f));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 1.30f, 0.1f, 1.37f).Source, Is.EqualTo(ActSnapSource.Grid));

            // Zero: raw 0.03 → grid 0.0 (tie keeps grid) but time is 0; raw 0.04 → grid 0.0 (0.04) vs zero 0.0 (0.04) tie grid.
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 0.04f, 0.1f, 0f).Time, Is.EqualTo(0f));
            // Negative playhead is ignored (not a valid target), negative raw start follows grid clamp to 0.
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 0.95f, 0.1f, -5f).Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, -0.3f, 0.1f, 0f).Time, Is.EqualTo(0f));

            // The moving node itself is never a snap target: its own start is 0.5 (not a grid point).
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 0.54f, 0.1f, 0f).Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(ActSnapEngine.SnapMoveStart(_asset, dragging, 0, 0.54f, 0.1f, 0f).Time, Is.EqualTo(0.5f).Within(1e-5f));
            // But the moving node's own original boundary is excluded — verify by asking for a target equal to its start
            // from a different raw point where nothing else is near: 0.47 → grid 0.5 (0.03) vs self-start 0.5 (excluded, would tie anyway);
            // use dragging node at a non-grid start by rebuilding moving with start 0.47 length 0.6 and raw 0.47.
            _asset.tracks[1].nodes[1].start = 0.47f;
            var selfExcluded = ActSnapEngine.SnapMoveStart(_asset, Moving(_asset, Ref(1, 1)), 0, 0.47f, 0.1f, 0f);
            Assert.That(selfExcluded.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(selfExcluded.Time, Is.EqualTo(0.5f).Within(1e-5f));

            // End-aligned move: dragging [0.5, 1.1) (length 0.6): raw 1.45 aligns its end to anchor start 2.04 → start 1.44.
            _asset.tracks[1].nodes[1].start = 0.5f;
            var endAligned = ActSnapEngine.SnapMoveStart(_asset, Moving(_asset, Ref(1, 1)), 0, 1.45f, 0.1f, 0f);
            Assert.That(endAligned.AlignedEnd, Is.True);
            Assert.That(endAligned.Time, Is.EqualTo(1.44f).Within(1e-5f));
            Assert.That(endAligned.IndicatorTime, Is.EqualTo(2.04f).Within(1e-5f));
            Assert.That(endAligned.Source, Is.EqualTo(ActSnapSource.NodeStart));
            // End-aligned candidates never produce a negative start.
            var nearZero = ActSnapEngine.SnapMoveStart(_asset, Moving(_asset, Ref(1, 1)), 0, 0.1f, 0.1f, 0f);
            Assert.That(nearZero.Time, Is.GreaterThanOrEqualTo(0f));
        }

        [Test]
        public void Snap_ResizeEdgesUseNodeBoundariesPlayheadAndExcludeSelf()
        {
            _asset.tracks[0].nodes.Add(Node("a", 1.04f, 0.5f)); // [1.04, 1.54)
            _asset.tracks[0].nodes.Add(Node("b", 3.07f, 0.9f)); // [3.07, 3.97)

            var leftToNeighbour = ActSnapEngine.SnapResizeStart(_asset, 0, 0, 3.05f, 0.1f, 0f);
            Assert.That(leftToNeighbour.Source, Is.EqualTo(ActSnapSource.NodeStart));
            Assert.That(leftToNeighbour.Time, Is.EqualTo(3.07f).Within(1e-5f));
            Assert.That(leftToNeighbour.TargetNodeIndex, Is.EqualTo(1));
            Assert.That(leftToNeighbour.IndicatorTime, Is.EqualTo(3.07f).Within(1e-5f));

            var rightToNeighbour = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 3.05f, 0.1f, 0f);
            Assert.That(rightToNeighbour.Source, Is.EqualTo(ActSnapSource.NodeStart));
            Assert.That(rightToNeighbour.Time, Is.EqualTo(3.07f).Within(1e-5f));
            Assert.That(rightToNeighbour.TargetTrackIndex, Is.EqualTo(0));
            Assert.That(rightToNeighbour.TargetNodeIndex, Is.EqualTo(1));

            // Self boundaries are never targets: raw end 1.56 is near own end 1.54 but that is excluded → grid 1.6 (0.04) vs 1.54...
            // own end 1.54 excluded; b start 3.07 far; so grid 1.6 wins.
            var selfIgnored = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 1.56f, 0.1f, 0f);
            Assert.That(selfIgnored.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(selfIgnored.Time, Is.EqualTo(1.6f).Within(1e-5f));

            // 0 is never an end-edge snap target (end must be > start), and resize end ignores other nodes before the start.
            var endNearZero = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 0.06f, 0.1f, 0f);
            Assert.That(endNearZero.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(endNearZero.Time, Is.EqualTo(0.1f).Within(1e-5f));

            // Playhead wins when closer than grid: raw end 2.32, playhead 2.33, grid 2.3 (0.02) vs playhead (0.01) → playhead.
            var rightToPlayhead = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 2.32f, 0.1f, 2.33f);
            Assert.That(rightToPlayhead.Source, Is.EqualTo(ActSnapSource.Playhead));
            Assert.That(rightToPlayhead.Time, Is.EqualTo(2.33f).Within(1e-5f));

            // Left edge can snap to zero: raw 0.03 → 0.
            var leftToZero = ActSnapEngine.SnapResizeStart(_asset, 0, 0, 0.03f, 0.1f, 0f);
            Assert.That(leftToZero.Source, Is.EqualTo(ActSnapSource.Zero));
            Assert.That(leftToZero.Time, Is.EqualTo(0f));
            Assert.That(ActSnapEngine.SnapResizeStart(_asset, 0, 0, 0.03f, 0.1f, 0.03f).Source, Is.EqualTo(ActSnapSource.Playhead));

            // End edge can also snap to another node's end: raw 3.94 → b end 3.97 (0.03) vs grid 3.9 (0.04) → NodeEnd.
            var endToEnd = ActSnapEngine.SnapResizeEnd(_asset, 0, 0, 3.94f, 0.1f, 0f);
            Assert.That(endToEnd.Source, Is.EqualTo(ActSnapSource.NodeEnd));
            Assert.That(endToEnd.Time, Is.EqualTo(3.97f).Within(1e-5f));

            // Snap descriptions are human readable and carry the snapped/guide time.
            Assert.That(leftToNeighbour.Describe(0.1f), Does.Contain("节点开始").And.Contain("3.07"));
            Assert.That(selfIgnored.Describe(0.1f), Does.Contain("网格").And.Contain("0.1"));
            Assert.That(rightToPlayhead.Describe(0.1f), Does.Contain("播放头").And.Contain("2.33"));
            Assert.That(ActSnapOutcome.None.Describe(0.1f), Is.EqualTo(string.Empty));
            Assert.That(ActSnapOutcome.None.Snapped, Is.False);
        }

        // ------------------------------------------------------------------ move drag

        [Test]
        public void MoveDrag_SingleNodeSnapsKeepsLengthAndCommitsExactlyOneUndo()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.5f, 1.0f));
            var origin = _asset.tracks[0].nodes[0];
            var session = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 0) }, Ref(0, 0), 0.7f);
            Assert.That(session, Is.Not.Null);
            Assert.That(session.GrabOffset, Is.EqualTo(0.2f).Within(1e-5f));

            ActDragEvaluator.EvaluateMove(_asset, session, 1.7f, true, 0.1f, 0f);
            Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(session.HasChanges, Is.True);
            var primary = session.Nodes[0];
            Assert.That(primary.Start, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(primary.Length, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(session.Snap.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(session.Snap.Time, Is.EqualTo(1.5f).Within(1e-5f));

            // Preview only: the asset is untouched until commit.
            Assert.That(origin.start, Is.EqualTo(0.5f));
            Assert.That(origin.length, Is.EqualTo(1.0f));

            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "移动 Act 节点", out var error), Is.True, error);
            Assert.That(origin.start, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(origin.length, Is.EqualTo(1.0f));

            // A second commit of the same (now stale) session is rejected without writing anything.
            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "移动 Act 节点", out error), Is.False);

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(origin.start, Is.EqualTo(0.5f), "One gesture must undo as one step.");
            Assert.That(origin.length, Is.EqualTo(1.0f));
            Undo.PerformRedo();
            Assert.That(origin.start, Is.EqualTo(1.5f));
        }

        [Test]
        public void MoveDrag_GroupKeepsRelativeOffsetsAcrossTracksAndOnlyMovesDraggedNodes()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.5f));
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.5f));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.4f, 0.2f));
            _asset.tracks[1].nodes.Add(Node("d", 2.5f, 0.5f));

            var a = _asset.tracks[0].nodes[0];
            var b = _asset.tracks[0].nodes[1];
            var c = _asset.tracks[1].nodes[0];
            var d = _asset.tracks[1].nodes[1];
            var selection = new[] { Ref(0, 0), Ref(1, 0) };
            var session = ActDragEvaluator.BeginMove(_asset, selection, Ref(0, 0), 0.3f);
            ActDragEvaluator.EvaluateMove(_asset, session, 0.8f, false, 0.1f, 0f);
            Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(session.Snap.Snapped, Is.False, "Snap indicator is empty while snapping is off.");
            Assert.That(session.Nodes[0].Start, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(session.Nodes[1].Start, Is.EqualTo(0.9f).Within(1e-5f));
            Assert.That(session.Nodes[1].Start - session.Nodes[0].Start, Is.EqualTo(0.2f).Within(1e-5f), "Relative offset is preserved.");
            Assert.That(session.Nodes[0].Length, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(session.Nodes[1].Length, Is.EqualTo(0.2f).Within(1e-5f));

            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "移动 Act 节点", out var error), Is.True, error);
            Assert.That(a.start, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(c.start, Is.EqualTo(0.9f).Within(1e-5f));
            Assert.That(b.start, Is.EqualTo(2.0f), "Unselected nodes do not move.");
            Assert.That(d.start, Is.EqualTo(2.5f));

            Undo.PerformUndo();
            Assert.That(a.start, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(c.start, Is.EqualTo(0.4f).Within(1e-5f));
        }

        [Test]
        public void MoveDrag_ClampsAtZeroAndAgainstNeighboursAndAllowsTouchingEndpoints()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.5f, 0.5f)); // [0.5, 1.0)
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.5f)); // [2.0, 2.5)
            var a = _asset.tracks[0].nodes[0];
            var b = _asset.tracks[0].nodes[1];

            // Drag a left past zero → clamped to 0, reported as Clamped without a snap indicator.
            var left = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 0) }, Ref(0, 0), 0.6f);
            ActDragEvaluator.EvaluateMove(_asset, left, 0.0f, false, 0.1f, 0f);
            Assert.That(left.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(left.Nodes[0].Start, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(left.Reason, Does.Contain("0"));
            Assert.That(left.Snap.Snapped, Is.False);

            // Drag b left into a → clamped to a's end 1.0 (touching allowed, no overlap).
            var back = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 1) }, Ref(0, 1), 2.1f);
            ActDragEvaluator.EvaluateMove(_asset, back, 0.6f, false, 0.1f, 0f);
            Assert.That(back.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(back.Nodes[0].Start, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(back.Reason, Does.Contain("钳制"));

            // Plain drag of b to exactly a's end is valid (adjacent ok, no clamp): grab b at its start 2.1 → pointer 1.1.
            var adjacent = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 1) }, Ref(0, 1), 2.1f);
            ActDragEvaluator.EvaluateMove(_asset, adjacent, 1.1f, false, 0.1f, 0f);
            Assert.That(adjacent.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(adjacent.Nodes[0].Start, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(adjacent.HasChanges, Is.True);
            Assert.That(b.start, Is.EqualTo(2.0f), "Preview only: b is untouched until commit.");

            // Drag a right into b → clamped to touch b's start (1.5), no overlap.
            var right = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 0) }, Ref(0, 0), 0.6f);
            ActDragEvaluator.EvaluateMove(_asset, right, 2.0f, true, 0.1f, 0f);
            Assert.That(right.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(right.Nodes[0].Start, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(right.Nodes[0].Start + right.Nodes[0].Length, Is.EqualTo(2.0f).Within(1e-5f), "Touching the next node is allowed.");
            Assert.That(right.Snap.Snapped, Is.False, "A clamped position does not show a snap indicator.");
            Assert.That(right.Reason, Does.Contain("钳制"));
            Assert.That(ActDragEvaluator.TryCommit(_asset, right, "移动 Act 节点", out var error), Is.True, error);
            Assert.That(a.start, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(ActTimelineEdits.RangeError(_asset.tracks[0], a.start, a.length, 0), Is.Null);
            Assert.That(b.start, Is.EqualTo(2.0f));
        }

        [Test]
        public void MoveDrag_GroupClampsByTightestTrackWhilePreservingOffsets()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.3f));
            _asset.tracks[0].nodes.Add(Node("b", 0.8f, 0.3f));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.0f, 0.3f));
            _asset.tracks[1].nodes.Add(Node("d", 0.5f, 0.3f));

            var a = _asset.tracks[0].nodes[0];
            var c = _asset.tracks[1].nodes[0];
            var b = _asset.tracks[0].nodes[1];
            var d = _asset.tracks[1].nodes[1];
            var session = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 0), Ref(1, 0) }, Ref(0, 0), 0.3f);
            // Pointer moves +0.4s: a would be 0.6 (max 0.5 before b) and c would be 0.4 (max 0.2 before d) → whole group clamped by +0.2.
            ActDragEvaluator.EvaluateMove(_asset, session, 0.7f, false, 0.1f, 0f);
            Assert.That(session.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(session.Nodes[0].Start, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(session.Nodes[1].Start, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(session.Nodes[0].Start - session.Nodes[0].OriginalStart, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(session.Nodes[1].Start - session.Nodes[1].OriginalStart, Is.EqualTo(0.2f).Within(1e-5f), "Both nodes share the same clamped delta.");

            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "移动 Act 节点", out var error), Is.True, error);
            Assert.That(a.start, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(c.start, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(b.start, Is.EqualTo(0.8f), "Unselected neighbour stays put.");
            Assert.That(d.start, Is.EqualTo(0.5f));
            Assert.That(ActTimelineEdits.RangeError(_asset.tracks[0], a.start, a.length, 0), Is.Null);
            Assert.That(ActTimelineEdits.RangeError(_asset.tracks[1], c.start, c.length, 0), Is.Null);
        }

        [Test]
        public void MoveDrag_DiscardsWhenSelectionAlreadyOverlapsOrCommitIsStale()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.0f, 1.0f));
            _asset.tracks[0].nodes.Add(Node("b", 0.5f, 1.0f)); // pre-existing overlap (invalid data)
            var b = _asset.tracks[0].nodes[1];

            var overlapping = ActDragEvaluator.BeginMove(_asset, new[] { Ref(0, 1) }, Ref(0, 1), 0.6f);
            ActDragEvaluator.EvaluateMove(_asset, overlapping, 2.0f, true, 0.1f, 0f);
            Assert.That(overlapping.State, Is.EqualTo(ActDragState.Discarded));
            Assert.That(overlapping.Reason, Does.Contain("重叠"));
            Assert.That(overlapping.Snap.Snapped, Is.False, "A discarded drag shows no snap indicator.");
            Assert.That(ActDragEvaluator.TryCommit(_asset, overlapping, "移动 Act 节点", out var error), Is.False);
            Assert.That(error, Does.Contain("重叠"));
            Assert.That(b.start, Is.EqualTo(0.5f), "Discarded drag never modifies the asset.");
            Assert.That(ActDragEvaluator.BeginMove(_asset, Array.Empty<ActNodeRef>(), Ref(0, 0), 0f), Is.Null);
            Assert.That(ActDragEvaluator.BeginMove(null, new[] { Ref(0, 0) }, Ref(0, 0), 0f), Is.Null);
            Assert.That(ActDragEvaluator.BeginMove(_asset, new[] { Ref(3, 9) }, Ref(3, 9), 0f), Is.Null);

            // Stale commit: the node changes externally between evaluation and commit → rejected, no write, no Undo.
            var fresh = ActAsset.CreateNew();
            fresh.tracks[0].nodes.Add(Node("x", 0.2f, 0.5f));
            try
            {
                var x = fresh.tracks[0].nodes[0];
                var session = ActDragEvaluator.BeginMove(fresh, new[] { Ref(0, 0) }, Ref(0, 0), 0.3f);
                ActDragEvaluator.EvaluateMove(fresh, session, 1.3f, false, 0.1f, 0f);
                Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
                x.start = 2.5f; // external change (e.g. undo/another edit) before release
                Assert.That(ActDragEvaluator.TryCommit(fresh, session, "移动 Act 节点", out error), Is.False);
                Assert.That(error, Does.Contain("已变化"));
                Assert.That(x.start, Is.EqualTo(2.5f), "Stale gesture must not overwrite newer data.");
            }
            finally
            {
                Undo.ClearUndo(fresh);
                UnityEngine.Object.DestroyImmediate(fresh);
            }
        }

        [Test]
        public void DragCancel_LeavesAssetCleanAndRegistersNoUndoStep()
        {
            var folder = "Assets/__Act03Tests_" + Guid.NewGuid().ToString("N");
            _tempFolders.Add(folder);
            AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(folder));
            var asset = ActAsset.CreateNew();
            asset.tracks[0].nodes.Add(Node("a", 0.5f, 0.5f));
            var path = folder + "/CancelProbe.asset";
            AssetDatabase.CreateAsset(asset, path);
            var loaded = AssetDatabase.LoadAssetAtPath<ActAsset>(path);
            try
            {
                Assert.That(loaded, Is.Not.Null);
                var node = loaded.tracks[0].nodes[0];
                AssetDatabase.SaveAssets();
                Assert.That(EditorUtility.IsDirty(loaded), Is.False);

                // One prior undoable edit, then save so the asset is clean before the gesture.
                Undo.IncrementCurrentGroup();
                ActTimelineEdits.AddTrack(loaded);
                AssetDatabase.SaveAssetIfDirty(loaded);
                Assert.That(EditorUtility.IsDirty(loaded), Is.False);
                Assert.That(loaded.tracks.Count, Is.EqualTo(2));

                // Press + move + Esc-cancel: no commit, no SetDirty, no undo record.
                var session = ActDragEvaluator.BeginMove(loaded, new[] { Ref(0, 0) }, Ref(0, 0), 0.6f);
                ActDragEvaluator.EvaluateMove(loaded, session, 1.6f, true, 0.1f, 0f);
                Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
                Assert.That(node.start, Is.EqualTo(0.5f), "Preview must not touch the asset.");
                Assert.That(EditorUtility.IsDirty(loaded), Is.False, "Preview must not mark the asset dirty.");

                // Cancelling = dropping the session without TryCommit.
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(loaded.tracks.Count, Is.EqualTo(1), "The first Undo must revert the earlier AddTrack, proving the cancelled drag added no Undo step.");
                Assert.That(node.start, Is.EqualTo(0.5f));
                Assert.That(EditorUtility.IsDirty(loaded), Is.True);
            }
            finally
            {
                Undo.ClearUndo(asset);
                Undo.ClearUndo(loaded);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // ------------------------------------------------------------------ resize drags

        [Test]
        public void ResizeStartDrag_ChangesStartAndLengthKeepingEndFixedWithMinLengthAndNeighbourClamps()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.0f, 0.5f));
            _asset.tracks[0].nodes.Add(Node("b", 1.0f, 1.0f)); // [1.0, 2.0)
            var b = _asset.tracks[0].nodes[1];

            // Grab the left edge (pointer at 1.0) and drag it to 0.6 with snapping off → start 0.6, length 1.4, end stays 2.0.
            var session = ActDragEvaluator.BeginResizeStart(_asset, Ref(0, 1), 1.0f);
            Assert.That(session.Mode, Is.EqualTo(ActDragMode.ResizeStart));
            Assert.That(session.GrabOffset, Is.EqualTo(0f).Within(1e-5f));
            ActDragEvaluator.EvaluateResizeStart(_asset, session, 0.6f, false, 0.1f, 0f);
            Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(session.Nodes[0].Start, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(session.Nodes[0].Length, Is.EqualTo(1.4f).Within(1e-5f));
            Assert.That(session.Nodes[0].Start + session.Nodes[0].Length, Is.EqualTo(2.0f).Within(1e-5f));
            Assert.That(b.start, Is.EqualTo(1.0f), "Preview does not touch the asset.");
            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "调整 Act 节点时长", out var error), Is.True, error);
            Assert.That(b.start, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(b.length, Is.EqualTo(1.4f).Within(1e-5f));
            Undo.PerformUndo();
            Assert.That(b.start, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(b.length, Is.EqualTo(1.0f).Within(1e-5f));

            // Drag left edge into a → clamped to a's end 0.5; end 2.0 fixed → length 1.5.
            var leftClamp = ActDragEvaluator.BeginResizeStart(_asset, Ref(0, 1), 1.0f);
            ActDragEvaluator.EvaluateResizeStart(_asset, leftClamp, 0.2f, false, 0.1f, 0f);
            Assert.That(leftClamp.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(leftClamp.Nodes[0].Start, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(leftClamp.Nodes[0].Length, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(leftClamp.Reason, Does.Contain("钳制"));

            // Drag left edge past the right end → clamped so length stays 0.01 (end 2.0 → start 1.99).
            var minLength = ActDragEvaluator.BeginResizeStart(_asset, Ref(0, 1), 1.0f);
            ActDragEvaluator.EvaluateResizeStart(_asset, minLength, 2.6f, false, 0.1f, 0f);
            Assert.That(minLength.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(minLength.Nodes[0].Start, Is.EqualTo(1.99f).Within(1e-5f));
            Assert.That(minLength.Nodes[0].Length, Is.EqualTo(0.01f).Within(1e-5f));
            Assert.That(minLength.Nodes[0].Start + minLength.Nodes[0].Length, Is.EqualTo(2.0f).Within(1e-5f));

            // With snapping on, the left edge snaps to the grid: raw 1.27 → 1.3, length 0.7.
            var snapped = ActDragEvaluator.BeginResizeStart(_asset, Ref(0, 1), 1.0f);
            ActDragEvaluator.EvaluateResizeStart(_asset, snapped, 1.27f, true, 0.1f, 0f);
            Assert.That(snapped.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(snapped.Nodes[0].Start, Is.EqualTo(1.3f).Within(1e-5f));
            Assert.That(snapped.Nodes[0].Length, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(snapped.Snap.Source, Is.EqualTo(ActSnapSource.Grid));
            Assert.That(snapped.Snap.IndicatorTime, Is.EqualTo(1.3f).Within(1e-5f));

            // Snapping to the playhead: raw 1.27 with playhead 1.31 → 1.31 (0.04) vs grid 1.3 (0.03) → grid; use 1.29 → playhead 1.31 (0.02) vs 1.3 (0.01) → grid; use playhead 1.28.
            var toPlayhead = ActDragEvaluator.BeginResizeStart(_asset, Ref(0, 1), 1.0f);
            ActDragEvaluator.EvaluateResizeStart(_asset, toPlayhead, 1.28f, true, 0.1f, 1.275f);
            Assert.That(toPlayhead.Snap.Source, Is.EqualTo(ActSnapSource.Playhead));
            Assert.That(toPlayhead.Nodes[0].Start, Is.EqualTo(1.275f).Within(1e-5f));
            Assert.That(toPlayhead.Nodes[0].Start + toPlayhead.Nodes[0].Length, Is.EqualTo(2.0f).Within(1e-5f));

            // Missing/invalid inputs are rejected safely.
            Assert.That(ActDragEvaluator.BeginResizeStart(_asset, Ref(5, 5), 0f), Is.Null);
            Assert.That(ActDragEvaluator.BeginResizeStart(null, Ref(0, 0), 0f), Is.Null);
        }

        [Test]
        public void ResizeEndDrag_KeepsStartClampsMinLengthAndNextNeighbourAndSnapsToPlayhead()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.5f, 0.5f)); // [0.5, 1.0)
            _asset.tracks[0].nodes.Add(Node("b", 1.2f, 0.3f)); // [1.2, 1.5)
            var a = _asset.tracks[0].nodes[0];

            // Grab right edge at 1.0 and drag to 1.15 → length 0.65, start stays 0.5.
            var session = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            Assert.That(session.Mode, Is.EqualTo(ActDragMode.ResizeEnd));
            Assert.That(session.GrabOffset, Is.EqualTo(0f).Within(1e-5f));
            ActDragEvaluator.EvaluateResizeEnd(_asset, session, 1.15f, false, 0.1f, 0f);
            Assert.That(session.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(session.Nodes[0].Start, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(session.Nodes[0].Length, Is.EqualTo(0.65f).Within(1e-5f));
            Assert.That(ActDragEvaluator.TryCommit(_asset, session, "调整 Act 节点时长", out var error), Is.True, error);
            Assert.That(a.start, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(a.length, Is.EqualTo(0.65f).Within(1e-5f));
            Undo.PerformUndo();
            Assert.That(a.length, Is.EqualTo(0.5f).Within(1e-5f));

            // Drag right edge left past the start → minimum length 0.01, start stays 0.5.
            var minLength = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            ActDragEvaluator.EvaluateResizeEnd(_asset, minLength, 0.2f, false, 0.1f, 0f);
            Assert.That(minLength.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(minLength.Nodes[0].Start, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(minLength.Nodes[0].Length, Is.EqualTo(0.01f).Within(1e-5f));
            Assert.That(minLength.Reason, Does.Contain("0.01"));

            // Drag right edge into b → clamped to b's start 1.2 (touching allowed, no overlap), length 0.7.
            var rightClamp = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            ActDragEvaluator.EvaluateResizeEnd(_asset, rightClamp, 3.0f, false, 0.1f, 0f);
            Assert.That(rightClamp.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(rightClamp.Nodes[0].Length, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(rightClamp.Nodes[0].Start + rightClamp.Nodes[0].Length, Is.EqualTo(1.2f).Within(1e-5f));
            Assert.That(rightClamp.Snap.Snapped, Is.False);
            Assert.That(ActDragEvaluator.TryCommit(_asset, rightClamp, "调整 Act 节点时长", out error), Is.True, error);
            Assert.That(a.length, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(ActTimelineEdits.RangeError(_asset.tracks[0], a.start, a.length, 0), Is.Null);
            Undo.PerformUndo();
            Assert.That(a.length, Is.EqualTo(0.5f).Within(1e-5f));

            // Snap to grid: raw 1.17 → grid 1.2 → end 1.2 → length 0.7, state Valid (touching b).
            var grid = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            ActDragEvaluator.EvaluateResizeEnd(_asset, grid, 1.17f, true, 0.1f, 0f);
            Assert.That(grid.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(grid.Nodes[0].Length, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(grid.Snap.Source, Is.EqualTo(ActSnapSource.Grid));

            // Snap to playhead when closer: raw 1.16, playhead 1.17 → 1.17 (0.01) vs grid 1.2 (0.04) → end 1.17, length 0.67.
            var playhead = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            ActDragEvaluator.EvaluateResizeEnd(_asset, playhead, 1.16f, true, 0.1f, 1.17f);
            Assert.That(playhead.State, Is.EqualTo(ActDragState.Valid));
            Assert.That(playhead.Snap.Source, Is.EqualTo(ActSnapSource.Playhead));
            Assert.That(playhead.Snap.IndicatorTime, Is.EqualTo(1.17f).Within(1e-5f));
            Assert.That(playhead.Nodes[0].Start, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(playhead.Nodes[0].Length, Is.EqualTo(0.67f).Within(1e-5f));

            // A snap target that would overlap b is clamped, not committed: raw end 1.30 snaps to 1.3 (> b.start 1.2) → clamped 1.2.
            var snapThenClamp = ActDragEvaluator.BeginResizeEnd(_asset, Ref(0, 0), 1.0f);
            ActDragEvaluator.EvaluateResizeEnd(_asset, snapThenClamp, 1.30f, true, 0.1f, 0f);
            Assert.That(snapThenClamp.State, Is.EqualTo(ActDragState.Clamped));
            Assert.That(snapThenClamp.Nodes[0].Length, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(snapThenClamp.Snap.Snapped, Is.False);

            Assert.That(ActDragEvaluator.BeginResizeEnd(_asset, Ref(9, 9), 0f), Is.Null);
        }

        // ------------------------------------------------------------------ nudge

        [Test]
        public void Nudge_UsesSnapStepShiftMultiplierAndRespectsLimits()
        {
            Assert.That(ActSnapEngine.NudgeDelta(0.1f, false, 1), Is.EqualTo(0.1f).Within(1e-6f));
            Assert.That(ActSnapEngine.NudgeDelta(0.1f, false, -1), Is.EqualTo(-0.1f).Within(1e-6f));
            Assert.That(ActSnapEngine.NudgeDelta(0.1f, true, 1), Is.EqualTo(0.5f).Within(1e-6f), "Shift uses a bigger step (×5).");
            Assert.That(ActSnapEngine.NudgeDelta(0.1f, true, -1), Is.EqualTo(-0.5f).Within(1e-6f));
            Assert.That(ActSnapEngine.NudgeDelta(0.25f, false, 1), Is.EqualTo(0.25f).Within(1e-6f));
            Assert.That(ActSnapEngine.NudgeDelta(float.NaN, false, 1), Is.EqualTo(0.1f).Within(1e-6f));
            Assert.That(ActSnapEngine.NudgeDelta(0.1f, true, 0), Is.EqualTo(0f));

            _asset.tracks[0].nodes.Add(Node("a", 0.5f, 0.5f));
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.5f));
            var a = _asset.tracks[0].nodes[0];
            var selection = new[] { Ref(0, 0) };

            // Plain arrow: +1 step.
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), ActSnapEngine.NudgeDelta(0.1f, false, 1), out var error, out var feedback), Is.True, error);
            Assert.That(a.start, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(feedback, Is.Null);

            // Shift arrow: +0.5.
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), ActSnapEngine.NudgeDelta(0.1f, true, 1), out error, out feedback), Is.True, error);
            Assert.That(a.start, Is.EqualTo(1.1f).Within(1e-5f));

            // Another +0.5 fits exactly before b (1.1 → 1.6, end 2.1? No: b starts 2.0, a length 0.5 → max start 1.5) → clamped to 1.5.
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), 0.5f, out error, out feedback), Is.True, error);
            Assert.That(a.start, Is.EqualTo(1.5f).Within(1e-5f), "Nudge clamps to the last legal start instead of overlapping b.");
            Assert.That(feedback, Does.Contain("钳制"));

            // Already at the boundary: no change, no Undo, feedback explains.
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), 0.1f, out error, out feedback), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);
            Assert.That(a.start, Is.EqualTo(1.5f).Within(1e-5f));

            // One nudge = one undo step; nudge back left works.
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(a.start, Is.EqualTo(1.1f).Within(1e-5f), "A single clamped nudge must be one undo step.");
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), -0.1f, out error, out feedback), Is.True, error);
            Assert.That(a.start, Is.EqualTo(1.0f).Within(1e-5f));

            // Nudge toward zero: 0.05 - 0.1 → clamped to 0 and still recorded; next attempt has no effect.
            a.start = 0.05f;
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), -0.1f, out error, out feedback), Is.True, error);
            Assert.That(a.start, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(feedback, Does.Contain("钳制"));
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), -0.1f, out error, out feedback), Is.False);

            // Group nudge preserves offsets and clamps by the tightest track: a(0.2) on track0 before b(0.8), c(0.0) on track1 before d(0.5).
            var group = ActAsset.CreateNew();
            try
            {
                group.tracks[0].nodes.Add(Node("a", 0.2f, 0.3f));
                group.tracks[0].nodes.Add(Node("b", 0.8f, 0.3f));
                group.tracks.Add(ActTrack.CreateDefault(2));
                group.tracks[1].nodes.Add(Node("c", 0.0f, 0.3f));
                group.tracks[1].nodes.Add(Node("d", 0.5f, 0.3f));
                var selectionGroup = new[] { Ref(0, 0), Ref(1, 0) };
                // Requested +0.3: track0 could go to 0.5 (+0.3) but track1's neighbour d limits c to 0.2 (+0.2) → clamped to +0.2.
                Assert.That(ActDragEvaluator.TryNudge(group, selectionGroup, Ref(0, 0), 0.3f, out error, out feedback), Is.True, error);
                Assert.That(group.tracks[0].nodes[0].start, Is.EqualTo(0.4f).Within(1e-5f));
                Assert.That(group.tracks[1].nodes[0].start, Is.EqualTo(0.2f).Within(1e-5f));
                Assert.That(group.tracks[1].nodes[0].start - group.tracks[0].nodes[0].start, Is.EqualTo(-0.2f).Within(1e-5f), "Relative offset is kept.");
                Assert.That(feedback, Does.Contain("钳制"), "Group nudge reports when the tightest track limited the move.");
                Undo.PerformUndo();
                Assert.That(group.tracks[0].nodes[0].start, Is.EqualTo(0.2f).Within(1e-5f));
                Assert.That(group.tracks[1].nodes[0].start, Is.EqualTo(0f).Within(1e-5f));
            }
            finally
            {
                Undo.ClearUndo(group);
                UnityEngine.Object.DestroyImmediate(group);
            }

            Assert.That(ActDragEvaluator.TryNudge(_asset, Array.Empty<ActNodeRef>(), Ref(0, 0), 0.1f, out error, out feedback), Is.False);
            Assert.That(ActDragEvaluator.TryNudge(_asset, selection, Ref(0, 0), 0f, out error, out feedback), Is.False);
            Assert.That(ActDragEvaluator.TryNudge(null, selection, Ref(0, 0), 0.1f, out error, out feedback), Is.False);
        }

        // ------------------------------------------------------------------ selection

        [Test]
        public void Marquee_SelectsOnlyBlocksWithPositiveAreaIntersectionSortedByTrackAndTime()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.5f, 1.0f)); // x 50..150, row0 y 6..40
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.5f)); // x 200..250
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.5f, 1.0f)); // x 50..150, row1 y 52..86
            _asset.tracks[1].nodes.Add(null);
            const float rowHeight = ActTimelineLayout.RowHeight;
            const float ruler = ActTimelineLayout.RulerHeight;
            const float pps = 100f;

            // Marquee over track 0 only, intersecting a.
            var onlyA = ActSelectionEdits.InMarquee(_asset, new Rect(40f, ruler + 2f, 120f, rowHeight - 4f), rowHeight, pps, ruler);
            Assert.That(onlyA, Is.EqualTo(new[] { Ref(0, 0) }));

            // Marquee spanning both rows and time 0.4..1.6s selects a and c (track 0 before track 1).
            var both = ActSelectionEdits.InMarquee(_asset, new Rect(40f, ruler + 2f, 120f, rowHeight * 2f - 4f), rowHeight, pps, ruler);
            Assert.That(both, Is.EqualTo(new[] { Ref(0, 0), Ref(1, 0) }));

            // Marquee covering x 60..260 across both rows selects a, b, c in reading order.
            var three = ActSelectionEdits.InMarquee(_asset, new Rect(60f, ruler + 2f, 200f, rowHeight * 2f), rowHeight, pps, ruler);
            Assert.That(three, Is.EqualTo(new[] { Ref(0, 0), Ref(0, 1), Ref(1, 0) }));

            // Touching an edge is not an intersection: x 150..250 touches a's right edge (150) but selects only b.
            var touchRight = ActSelectionEdits.InMarquee(_asset, new Rect(150f, ruler + 2f, 100f, rowHeight), rowHeight, pps, ruler);
            Assert.That(touchRight, Is.EqualTo(new[] { Ref(0, 1) }));
            // Touching a's top edge (y = ruler+6) from above selects nothing.
            Assert.That(ActSelectionEdits.InMarquee(_asset, new Rect(60f, ruler - 4f, 100f, 10f), rowHeight, pps, ruler), Is.Empty);
            // Touching the row boundary only: marquee entirely in the padding above blocks selects nothing.
            Assert.That(ActSelectionEdits.InMarquee(_asset, new Rect(60f, ruler, 100f, 5f), rowHeight, pps, ruler), Is.Empty);

            // Degenerate / invalid marquee or missing data yields an empty list without throwing.
            Assert.That(ActSelectionEdits.InMarquee(_asset, new Rect(60f, ruler + 10f, 0f, 20f), rowHeight, pps, ruler), Is.Empty);
            Assert.That(ActSelectionEdits.InMarquee(_asset, new Rect(60f, ruler + 10f, 10f, -1f), rowHeight, pps, ruler), Is.Empty);
            Assert.That(ActSelectionEdits.InMarquee(_asset, new Rect(float.NaN, ruler, 10f, 10f), rowHeight, pps, ruler), Is.Empty);
            Assert.That(ActSelectionEdits.InMarquee(null, new Rect(0f, 0f, 100f, 100f), rowHeight, pps, ruler), Is.Empty);

            // Tiny blocks use the same minimum painted width as the painter, so they remain marquee-selectable.
            _asset.tracks[0].nodes.Add(Node("tiny", 4.0f, 0.01f)); // x 400..406
            var tiny = ActSelectionEdits.InMarquee(_asset, new Rect(401f, ruler + 10f, 2f, 10f), rowHeight, pps, ruler);
            Assert.That(tiny, Is.EqualTo(new[] { Ref(0, 2) }));

            // Selection helpers: contains/is valid/try get.
            Assert.That(ActSelectionEdits.Contains(both, Ref(1, 0)), Is.True);
            Assert.That(ActSelectionEdits.Contains(both, Ref(0, 1)), Is.False);
            Assert.That(ActSelectionEdits.Contains(null, Ref(0, 0)), Is.False);
            Assert.That(ActSelectionEdits.IsValid(_asset, Ref(0, 0)), Is.True);
            Assert.That(ActSelectionEdits.IsValid(_asset, Ref(1, 1)), Is.False, "Null nodes are not selectable.");
            Assert.That(ActSelectionEdits.IsValid(_asset, Ref(5, 0)), Is.False);
            Assert.That(ActSelectionEdits.IsValid(null, Ref(0, 0)), Is.False);
        }

        [Test]
        public void NodeHitTest_ClassifiesLeftEdgeBodyAndRightEdgeHandles()
        {
            _asset.tracks[0].nodes.Add(Node("a", 1.0f, 1.0f)); // x 100..200, row0 y ruler+6..ruler+40
            _asset.tracks[0].nodes.Add(Node("tiny", 4.0f, 0.01f)); // x 400..406 (painted min width 6)
            const float rowHeight = ActTimelineLayout.RowHeight;
            const float ruler = ActTimelineLayout.RulerHeight;

            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(102f, ruler + 20f), rowHeight, 100f, ruler, out var r, out var m), Is.True);
            Assert.That(r, Is.EqualTo(Ref(0, 0)));
            Assert.That(m, Is.EqualTo(ActDragMode.ResizeStart));

            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(107f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.Move));

            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(150f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.Move));

            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(198f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.ResizeEnd));
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(193f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.Move));

            // Padding above/below the block, empty time, ruler area or outside rows are not node hits.
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(150f, ruler + 2f), rowHeight, 100f, ruler, out _, out _), Is.False);
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(300f, ruler + 20f), rowHeight, 100f, ruler, out _, out _), Is.False);
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(150f, ruler - 2f), rowHeight, 100f, ruler, out _, out _), Is.False);
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(150f, ruler + rowHeight * 3f), rowHeight, 100f, ruler, out _, out _), Is.False);
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(null, new Vector2(150f, ruler + 20f), rowHeight, 100f, ruler, out _, out _), Is.False);

            // A 6px-wide tiny block is split into three ~2px zones: left edge, body, right edge, and stays hittable.
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(401f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(r, Is.EqualTo(Ref(0, 1)));
            Assert.That(m, Is.EqualTo(ActDragMode.ResizeStart));
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(403f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.Move));
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(405f, ruler + 20f), rowHeight, 100f, ruler, out r, out m), Is.True);
            Assert.That(m, Is.EqualTo(ActDragMode.ResizeEnd));
            Assert.That(ActSelectionEdits.TryHitNodeWithEdge(_asset, new Vector2(408f, ruler + 20f), rowHeight, 100f, ruler, out _, out _), Is.False);
        }

        [Test]
        public void ShiftRangeSelection_FollowsReadingOrderAcrossTracksInclusiveAndHandlesInvalidAnchors()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.0f, 0.5f)); // index 0
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.5f)); // index 1
            _asset.tracks[0].nodes.Add(Node("c", 0.8f, 0.5f)); // index 2
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("d", 0.2f, 0.5f)); // track 1 index 0
            _asset.tracks[1].nodes.Add(null);

            // Reading order: track0 by start → a(idx0), c(idx2), b(idx1); then track1 → d(idx0).
            var order = ActSelectionEdits.OrderedNodeRefs(_asset);
            Assert.That(order, Is.EqualTo(new[] { Ref(0, 0), Ref(0, 2), Ref(0, 1), Ref(1, 0) }));

            Assert.That(ActSelectionEdits.InRange(_asset, Ref(0, 1), Ref(0, 0)), Is.EqualTo(new[] { Ref(0, 0), Ref(0, 2), Ref(0, 1) }));
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(0, 0), Ref(1, 0)), Is.EqualTo(new[] { Ref(0, 0), Ref(0, 2), Ref(0, 1), Ref(1, 0) }));
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(1, 0), Ref(0, 2)), Is.EqualTo(new[] { Ref(0, 2), Ref(0, 1), Ref(1, 0) }), "Anchor may be after target.");
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(0, 0), Ref(0, 0)), Is.EqualTo(new[] { Ref(0, 0) }));

            // Invalid anchor falls back to selecting only the valid target; invalid target selects nothing.
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(7, 7), Ref(0, 2)), Is.EqualTo(new[] { Ref(0, 2) }));
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(0, 0), Ref(7, 7)), Is.Empty);
            Assert.That(ActSelectionEdits.InRange(_asset, Ref(0, 0), Ref(1, 1)), Is.Empty, "Null node target is not selectable.");
            Assert.That(ActSelectionEdits.InRange(null, Ref(0, 0), Ref(0, 0)), Is.Empty);

            // Equal start times fall back to node index order deterministically.
            var tie = ActAsset.CreateNew();
            try
            {
                tie.tracks[0].nodes.Add(Node("first", 1.0f, 0.5f));
                tie.tracks[0].nodes.Add(Node("second", 1.0f, 0.5f));
                Assert.That(ActSelectionEdits.OrderedNodeRefs(tie), Is.EqualTo(new[] { Ref(0, 0), Ref(0, 1) }));
            }
            finally
            {
                Undo.ClearUndo(tie);
                UnityEngine.Object.DestroyImmediate(tie);
            }
        }

        // ------------------------------------------------------------------ clipboard

        [Test]
        public void Clipboard_CopyDoesNotMutateSourceAndPayloadRoundTripsThroughJson()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.5f, "alpha"));
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.4f, "beta"));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.6f, 0.3f, "gamma"));
            var a = (MarkerProbe)_asset.tracks[0].nodes[0];
            var c = (MarkerProbe)_asset.tracks[1].nodes[0];
            a.magnitude = 7;
            c.magnitude = 9;

            Assert.That(ActNodeClipboard.TryCopy(_asset, new[] { Ref(1, 0), Ref(0, 0) }, out var payload, out var error), Is.True, error);
            Assert.That(payload.Count, Is.EqualTo(2));
            Assert.That(payload.anchorTrack, Is.EqualTo(0));
            Assert.That(payload.anchorStart, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(payload.trackOffsets, Is.EqualTo(new[] { 0, 1 }), "Entries are in reading order (track 0 then track 1).");
            Assert.That(payload.startOffsets[0], Is.EqualTo(0f).Within(1e-5f));
            Assert.That(payload.startOffsets[1], Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(payload.entries[0].node, Is.Not.SameAs(a), "Clipboard holds a deep copy.");
            Assert.That(payload.entries[0].node, Is.TypeOf<MarkerProbe>());
            Assert.That(((MarkerProbe)payload.entries[0].node).label, Is.EqualTo("alpha"));
            Assert.That(((MarkerProbe)payload.entries[0].node).magnitude, Is.EqualTo(7));
            Assert.That(payload.entries[0].node.id, Is.EqualTo("a"));

            // Source nodes and asset are untouched by copying.
            Assert.That(a.id, Is.EqualTo("a"));
            Assert.That(a.start, Is.EqualTo(0.2f));
            Assert.That(c.label, Is.EqualTo("gamma"));
            Assert.That(ActNodeClipboard.TryCopy(_asset, Array.Empty<ActNodeRef>(), out payload, out error), Is.False);
            Assert.That(error, Does.Contain("没有选中"));
            Assert.That(ActNodeClipboard.TryCopy(null, new[] { Ref(0, 0) }, out payload, out error), Is.False);

            // JSON round trip keeps polymorphic type, fields and relative layout.
            Assert.That(ActNodeClipboard.TryCopy(_asset, new[] { Ref(0, 0), Ref(1, 0) }, out payload, out error), Is.True, error);
            var json = ActNodeClipboard.Serialize(payload);
            Assert.That(json, Is.Not.Empty);
            Assert.That(ActNodeClipboard.TryDeserialize(json, out var restored, out error), Is.True, error);
            Assert.That(restored.Count, Is.EqualTo(2));
            Assert.That(restored.entries[0].node, Is.TypeOf<MarkerProbe>());
            Assert.That(((MarkerProbe)restored.entries[0].node).label, Is.EqualTo("alpha"));
            Assert.That(((MarkerProbe)restored.entries[0].node).magnitude, Is.EqualTo(7));
            Assert.That(restored.trackOffsets, Is.EqualTo(new[] { 0, 1 }));
            Assert.That(restored.startOffsets[1], Is.EqualTo(0.4f).Within(1e-5f));

            Assert.That(ActNodeClipboard.TryDeserialize("", out _, out error), Is.False);
            Assert.That(ActNodeClipboard.TryDeserialize("not-json", out _, out error), Is.False);
            Assert.That(ActNodeClipboard.TryDeserialize("{}", out _, out error), Is.False);

            // Store → SessionState mirror → Clear → reload from SessionState still works.
            ActNodeClipboard.Store(payload);
            Assert.That(ActNodeClipboard.HasPayload, Is.True);
            Assert.That(SessionState.GetString(ActNodeClipboard.SessionClipboardKey, string.Empty), Is.Not.Empty);
            ActNodeClipboard.Clear();
            Assert.That(ActNodeClipboard.HasPayload, Is.False);
            Assert.That(ActNodeClipboard.TryLoad(out _), Is.False);
            SessionState.SetString(ActNodeClipboard.SessionClipboardKey, json);
            Assert.That(ActNodeClipboard.HasPayload, Is.True);
            Assert.That(ActNodeClipboard.TryLoad(out var loaded), Is.True);
            Assert.That(loaded.Count, Is.EqualTo(2));
            Assert.That(ActNodeClipboard.TryCopyToClipboard(_asset, new[] { Ref(0, 1) }, out error), Is.True, error);
            Assert.That(ActNodeClipboard.TryLoad(out var single), Is.True);
            Assert.That(single.Count, Is.EqualTo(1));
            Assert.That(((MarkerProbe)single.entries[0].node).label, Is.EqualTo("beta"));
        }

        [Test]
        public void Clipboard_PasteMapsRelativeTracksOffsetsAssignsNewIdsAndShiftsToAvoidOverlap()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.5f, "alpha"));
            _asset.tracks[0].nodes.Add(Node("b", 2.0f, 0.4f, "beta"));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.6f, 0.3f, "gamma"));

            Assert.That(ActNodeClipboard.TryCopy(_asset, new[] { Ref(0, 0), Ref(1, 0) }, out var payload, out var error), Is.True, error);
            var sourceIds = _asset.tracks.SelectMany(t => t.nodes).Where(n => n != null).Select(n => n.id).ToList();

            // Paste at track 0 / time 3.0 → track offsets 0 and 1 kept, relative start offset 0.4 kept, all new ids.
            Assert.That(ActNodeClipboard.TryPaste(_asset, payload, 0, 3.0f, out var created, out error), Is.True, error);
            Assert.That(created, Is.EqualTo(new[] { Ref(0, 2), Ref(1, 1) }));
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(2));
            var pastedA = (MarkerProbe)_asset.tracks[0].nodes[2];
            var pastedC = (MarkerProbe)_asset.tracks[1].nodes[1];
            Assert.That(pastedA.start, Is.EqualTo(3.0f).Within(1e-5f));
            Assert.That(pastedA.length, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(pastedC.start, Is.EqualTo(3.4f).Within(1e-5f));
            Assert.That(pastedC.length, Is.EqualTo(0.3f).Within(1e-5f));
            Assert.That(pastedA.label, Is.EqualTo("alpha"));
            Assert.That(pastedC.label, Is.EqualTo("gamma"));
            Assert.That(pastedA.id, Is.Not.EqualTo("a").And.Not.EqualTo("b").And.Not.EqualTo("c"));
            Assert.That(pastedC.id, Is.Not.EqualTo("a").And.Not.EqualTo("b").And.Not.EqualTo("c"));
            Assert.That(pastedA.id, Is.Not.EqualTo(pastedC.id));
            Assert.That(Guid.TryParse(pastedA.id, out _), Is.True);
            Assert.That(Guid.TryParse(pastedC.id, out _), Is.True);
            Assert.That(sourceIds, Does.Contain("a").And.Contain("c"), "Source ids are preserved.");
            Assert.That(_asset.tracks[0].nodes[0].id, Is.EqualTo("a"));

            // One paste = one undo step; redo brings the same ids back.
            var createdIds = new[] { pastedA.id, pastedC.id };
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(2));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(1));
            Undo.PerformRedo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(2));
            Assert.That(new[] { ((ActNode)_asset.tracks[0].nodes[2]).id, ((ActNode)_asset.tracks[1].nodes[1]).id }, Is.EqualTo(createdIds));

            // Paste at 0.2s (occupied): whole group shifts forward so nothing overlaps.
            // Track0 [0.2,0.7) overlaps a [0.2,0.7) → base candidate 0.7; track1 [0.6,0.9) overlaps c [0.6,0.9) → base candidate 0.5;
            // base 0.7: track0 [0.7,1.2) touches a's end and is free; track1 [1.1,1.4) is free → lands at base 0.7 (track0: 0.7, track1: 1.1).
            Assert.That(ActNodeClipboard.TryPaste(_asset, payload, 0, 0.2f, out created, out error), Is.True, error);
            var shiftedA = (MarkerProbe)_asset.tracks[0].nodes[created[0].NodeIndex];
            var shiftedC = (MarkerProbe)_asset.tracks[1].nodes[created[1].NodeIndex];
            Assert.That(shiftedA.start, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(shiftedC.start, Is.EqualTo(1.1f).Within(1e-5f), "Relative offset (0.4s) is preserved after the group shifts.");
            Assert.That(shiftedC.start - shiftedA.start, Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(ActValidator.Validate(_asset), Is.Empty, "Pasted data must not introduce overlaps.");
            Undo.PerformUndo();
            Assert.That(ActValidator.Validate(_asset), Is.Empty);

            // Pasting with a negative/NaN focus time is treated as 0; invalid payloads are rejected without changes.
            Assert.That(ActNodeClipboard.TryPaste(_asset, payload, 0, -3f, out created, out error), Is.True, error);
            Assert.That(((ActNode)_asset.tracks[0].nodes[created[0].NodeIndex]).start, Is.EqualTo(0.7f).Within(1e-5f), "Negative focus time clamps to 0 and still finds a free slot.");
            Undo.PerformUndo();
            Assert.That(ActNodeClipboard.TryPaste(_asset, null, 0, 0f, out created, out error), Is.False);
            Assert.That(ActNodeClipboard.TryPaste(null, payload, 0, 0f, out created, out error), Is.False);
            var before = _asset.tracks[0].nodes.Count;
            Assert.That(ActNodeClipboard.TryPaste(_asset, new ActClipboardPayload(), 0, 0f, out created, out error), Is.False);
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(before));

            // Pasting the same payload twice produces four distinct ids and no overlaps.
            Assert.That(ActNodeClipboard.TryPaste(_asset, payload, 0, 3.0f, out var first, out error), Is.True, error);
            Assert.That(ActNodeClipboard.TryPaste(_asset, payload, 0, 3.0f, out var second, out error), Is.True, error);
            var allIds = _asset.tracks.SelectMany(t => t.nodes).Where(n => n != null).Select(n => n.id).ToList();
            Assert.That(allIds.Count, Is.EqualTo(allIds.Distinct().Count()), "Every pasted node gets a unique id even when pasted twice at the same spot.");
            Assert.That(ActValidator.Validate(_asset), Is.Empty);
        }

        [Test]
        public void Clipboard_PasteWorksAcrossActsClampsTracksAndKeepsLegalContent()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.5f, "alpha"));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("c", 0.6f, 0.3f, "gamma"));
            Assert.That(ActNodeClipboard.TryCopy(_asset, new[] { Ref(0, 0), Ref(1, 0) }, out var payload, out var error), Is.True, error);

            var target = ActAsset.CreateNew(); // single track only: both nodes must map onto track 0 without overlap
            try
            {
                target.tracks[0].nodes.Add(Node("existing", 0.0f, 0.4f, "existing"));
                Assert.That(ActNodeClipboard.TryPaste(target, payload, 0, 0.0f, out var created, out error), Is.True, error);
                Assert.That(target.tracks.Count, Is.EqualTo(1), "Paste never adds or removes tracks.");
                Assert.That(created.Count, Is.EqualTo(2));
                Assert.That(created[0].TrackIndex, Is.EqualTo(0));
                Assert.That(created[1].TrackIndex, Is.EqualTo(0));
                var first = (MarkerProbe)target.tracks[0].nodes[created[0].NodeIndex];
                var second = (MarkerProbe)target.tracks[0].nodes[created[1].NodeIndex];
                Assert.That(first.label, Is.EqualTo("alpha"));
                Assert.That(second.label, Is.EqualTo("gamma"));
                // Both clamped onto track 0: second is pushed to start after the first instead of overlapping it or the existing node.
                Assert.That(first.start, Is.EqualTo(0.4f).Within(1e-5f), "Group shifts past the existing [0,0.4) node.");
                Assert.That(second.start, Is.GreaterThanOrEqualTo(first.start + first.length - 1e-5f));
                Assert.That(ActValidator.Validate(target), Is.Empty, "Cross-Act paste must leave the target free of overlaps.");
                Assert.That(first.id, Is.Not.EqualTo("a").And.Not.EqualTo("c").And.Not.EqualTo("existing"));
                Assert.That(second.id, Is.Not.EqualTo("a").And.Not.EqualTo("c").And.Not.EqualTo("existing"));
                Assert.That(first.id, Is.Not.EqualTo(second.id));
                Assert.That(target.tracks[0].nodes[0].id, Is.EqualTo("existing"), "Existing nodes are untouched.");

                // Undo on the target reverts only the pasted nodes.
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(target.tracks[0].nodes.Count, Is.EqualTo(1));
                Undo.PerformRedo();
                Assert.That(target.tracks[0].nodes.Count, Is.EqualTo(3));

                // Focus track beyond the target range falls back to the first track and still pastes legally.
                Assert.That(ActNodeClipboard.TryPaste(target, payload, 5, 10.0f, out created, out error), Is.True, error);
                Assert.That(created.All(r => r.TrackIndex == 0), Is.True);
                Assert.That(ActValidator.Validate(target), Is.Empty);

                // Target with no tracks rejects paste with feedback instead of throwing.
                var emptyTracks = ActAsset.CreateNew();
                try
                {
                    emptyTracks.tracks.Clear();
                    Assert.That(ActNodeClipboard.TryPaste(emptyTracks, payload, 0, 0f, out created, out error), Is.False);
                    Assert.That(error, Does.Contain("轨道"));
                }
                finally
                {
                    Undo.ClearUndo(emptyTracks);
                    UnityEngine.Object.DestroyImmediate(emptyTracks);
                }
            }
            finally
            {
                Undo.ClearUndo(target);
                UnityEngine.Object.DestroyImmediate(target);
            }

            // Source asset is completely unaffected by pasting elsewhere.
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[0].nodes[0].id, Is.EqualTo("a"));
        }

        [Test]
        public void Duplicate_PlacesCopiesAfterSelectionWithNewIdsAndOneUndo()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.2f, 0.5f, "alpha"));
            _asset.tracks[0].nodes.Add(Node("b", 1.0f, 0.3f, "beta"));
            _asset.tracks[0].nodes.Add(Node("c", 2.0f, 0.5f, "gamma"));

            // Single node duplicate: would start right after the original (0.2 + 0.5 = 0.7) but b occupies [1.0,1.3) → shifts to 1.3.
            Assert.That(ActNodeClipboard.TryDuplicate(_asset, new[] { Ref(0, 0) }, out var created, out var error), Is.True, error);
            Assert.That(created.Count, Is.EqualTo(1));
            var copy = (MarkerProbe)_asset.tracks[0].nodes[created[0].NodeIndex];
            Assert.That(copy.start, Is.EqualTo(1.3f).Within(1e-5f));
            Assert.That(copy.length, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(copy.label, Is.EqualTo("alpha"));
            Assert.That(copy.id, Is.Not.EqualTo("a"));
            Undo.PerformUndo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3));
            Undo.PerformRedo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(4));
            Undo.PerformUndo();

            // Multi-node duplicate: a and b (their span ends at 1.3s) would start at 1.3 and overlap c at 2.0 → auto-shift past c.
            Assert.That(ActNodeClipboard.TryDuplicate(_asset, new[] { Ref(0, 0), Ref(0, 1) }, out created, out error), Is.True, error);
            Assert.That(created.Count, Is.EqualTo(2));
            var firstCopy = (MarkerProbe)_asset.tracks[0].nodes[created[0].NodeIndex];
            var secondCopy = (MarkerProbe)_asset.tracks[0].nodes[created[1].NodeIndex];
            Assert.That(secondCopy.start - firstCopy.start, Is.EqualTo(0.8f).Within(1e-5f), "Relative offset between duplicates is preserved.");
            Assert.That(created[0].NodeIndex, Is.GreaterThan(2), "Duplicates are appended after existing nodes.");
            Assert.That(ActValidator.Validate(_asset), Is.Empty);
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(5));
            Assert.That(new[] { firstCopy.id, secondCopy.id }.Distinct().Count(), Is.EqualTo(2));
            Assert.That(new[] { "a", "b", "c" }, Does.Not.Contain(firstCopy.id).And.Not.Contain(secondCopy.id));

            Undo.PerformUndo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3));
            Assert.That(_asset.tracks[0].nodes[0].id, Is.EqualTo("a"));
            Assert.That(_asset.tracks[0].nodes[2].id, Is.EqualTo("c"));

            Assert.That(ActNodeClipboard.TryDuplicate(_asset, Array.Empty<ActNodeRef>(), out created, out error), Is.False);
            Assert.That(error, Does.Not.Contain("null"));
        }

        [Test]
        public void DeleteNodes_RemovesSelectedWithOneUndoAndIgnoresStaleReferences()
        {
            _asset.tracks[0].nodes.Add(Node("a", 0.0f, 0.5f));
            _asset.tracks[0].nodes.Add(Node("b", 1.0f, 0.5f));
            _asset.tracks[0].nodes.Add(Node("c", 2.0f, 0.5f));
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(Node("d", 0.0f, 0.5f));

            var removed = ActNodeClipboard.DeleteNodes(_asset, new[] { Ref(0, 0), Ref(0, 2), Ref(1, 0), Ref(5, 5), Ref(0, 0) }, out var error);
            Assert.That(removed, Is.EqualTo(3), error);
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[0].nodes[0].id, Is.EqualTo("b"));
            Assert.That(_asset.tracks[1].nodes, Is.Empty);

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3));
            Assert.That(_asset.tracks[0].nodes.Select(n => n.id), Is.EqualTo(new[] { "a", "b", "c" }));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(1));
            Undo.PerformRedo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(1));

            // No valid selection → no change and no new Undo step; the previous Redo still stands as the latest step.
            Assert.That(ActNodeClipboard.DeleteNodes(_asset, new[] { Ref(9, 9) }, out error), Is.EqualTo(0));
            Assert.That(ActNodeClipboard.DeleteNodes(_asset, Array.Empty<ActNodeRef>(), out error), Is.EqualTo(0));
            Assert.That(ActNodeClipboard.DeleteNodes(_asset, null, out error), Is.EqualTo(0));
            Assert.That(ActNodeClipboard.DeleteNodes(null, new[] { Ref(0, 0) }, out error), Is.EqualTo(0));
            Undo.PerformUndo();
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(3), "Failed deletes must not have added an Undo record.");
        }

        // ------------------------------------------------------------------ viewport math

        [Test]
        public void Viewport_ZoomAroundPointerKeepsPointerTimeFixedAndRespectsBounds()
        {
            // 100 px/s, scrolled 150 px, pointer 200 px into viewport → canvas x = 350 → time 3.5 s.
            var newPps = ActTimelineViewport.ZoomByWheel(100f, 2f);
            Assert.That(newPps, Is.EqualTo(100f * Mathf.Pow(1.12f, 2f)).Within(1e-3f));
            var anchorScroll = ActTimelineViewport.ZoomAnchorScroll(200f, 150f, 100f, newPps);
            Assert.That((anchorScroll + 200f) / newPps, Is.EqualTo(3.5f).Within(1e-4f), "The time under the pointer stays fixed after zooming in.");

            // Zooming out around a pointer at the viewport's left edge (anchor time = scroll/pps) keeps it fixed too.
            var newPpsOut = ActTimelineViewport.ZoomByWheel(newPps, -1f);
            var scrollOut = ActTimelineViewport.ZoomAnchorScroll(0f, anchorScroll, newPps, newPpsOut);
            Assert.That(scrollOut / newPpsOut, Is.EqualTo(anchorScroll / newPps).Within(1e-4f));
            Assert.That(scrollOut, Is.GreaterThanOrEqualTo(0f));

            // Zooming out near the left edge clamps scroll at 0 without throwing (anchor would be -5px → 0).
            Assert.That(ActTimelineViewport.ZoomAnchorScroll(10f, 0f, 100f, 50f), Is.EqualTo(0f).Within(1e-4f));

            // Combined helper clamps to content bounds: content 20s at 125.44 px/s, viewport 500 px.
            var scroll = ActTimelineViewport.ZoomScrollByWheel(200f, 150f, 100f, 2f, 20f * newPps, 500f, out var pps);
            Assert.That(pps, Is.EqualTo(newPps).Within(1e-3f));
            Assert.That(scroll, Is.EqualTo(anchorScroll).Within(1e-3f));

            // Zoom bounds and step controls.
            Assert.That(ActTimelineViewport.ZoomByWheel(1200f, 10f), Is.EqualTo(ActTimelineViewport.MaxPixelsPerSecond));
            Assert.That(ActTimelineViewport.ZoomByWheel(20f, -10f), Is.EqualTo(ActTimelineViewport.MinPixelsPerSecond));
            Assert.That(ActTimelineViewport.ZoomByWheel(100f, 0f), Is.EqualTo(100f));
            Assert.That(ActTimelineViewport.ZoomByWheel(100f, float.NaN), Is.EqualTo(100f));
            Assert.That(ActTimelineViewport.ZoomBySteps(100f, 1), Is.EqualTo(125f).Within(1e-4f));
            Assert.That(ActTimelineViewport.ZoomBySteps(100f, -1), Is.EqualTo(80f).Within(1e-4f));
            Assert.That(ActTimelineViewport.ZoomBySteps(100f, 0), Is.EqualTo(100f));
            Assert.That(ActTimelineViewport.ZoomBySteps(100f, 99), Is.EqualTo(ActTimelineViewport.MaxPixelsPerSecond));
            Assert.That(ActTimelineViewport.ZoomBySteps(100f, -99), Is.EqualTo(ActTimelineViewport.MinPixelsPerSecond));
            Assert.That(ActTimelineViewport.ClampPixelsPerSecond(0f), Is.EqualTo(100f));
            Assert.That(ActTimelineViewport.ClampPixelsPerSecond(float.NaN), Is.EqualTo(100f));
            Assert.That(ActTimelineViewport.ClampPixelsPerSecond(5f), Is.EqualTo(20f));
            Assert.That(ActTimelineViewport.ClampPixelsPerSecond(99999f), Is.EqualTo(1200f));
            Assert.That(ActTimelineViewport.DefaultPixelsPerSecond, Is.EqualTo(ActTimelineLayout.PixelsPerSecond));

            // Wheel zoom in at the pointer's time: canvas-space pointer x = scroll + viewportX; time before equals time after.
            var oldScroll = 150f;
            var pointerViewportX = 200f;
            var timeUnderPointer = (oldScroll + pointerViewportX) / 100f;
            var zoomedScroll = ActTimelineViewport.ZoomScrollByWheel(pointerViewportX, oldScroll, 100f, 3f, 100f * 100f, 400f, out var zoomedPps);
            Assert.That((zoomedScroll + pointerViewportX) / zoomedPps, Is.EqualTo(timeUnderPointer).Within(1e-4f));
        }

        [Test]
        public void Viewport_ScrollClampingContentExtentPlayheadScrubAndWheelMapping()
        {
            Assert.That(ActTimelineViewport.ClampScroll(-5f, 1000f, 100f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.ClampScroll(950f, 1000f, 100f), Is.EqualTo(900f));
            Assert.That(ActTimelineViewport.ClampScroll(500f, 50f, 100f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.ClampScroll(float.NaN, 1000f, 100f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.ClampScroll(50f, float.NaN, 100f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.ClampScroll(50f, 1000f, 100f), Is.EqualTo(50f));

            Assert.That(ActTimelineViewport.ContentSeconds(0f, 0f), Is.EqualTo(4f));
            Assert.That(ActTimelineViewport.ContentSeconds(10f, 0f), Is.EqualTo(12f));
            Assert.That(ActTimelineViewport.ContentSeconds(2f, 6.5f), Is.EqualTo(8.5f), "Scrubbing past the last node extends the canvas.");
            Assert.That(ActTimelineViewport.ContentSeconds(float.NaN, -5f), Is.EqualTo(4f));

            // Playhead scrubbing: clamp to canvas, round to 0.01 s, negative clicks clamp to 0.
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(345f, 100f, 800f), Is.EqualTo(3.45f).Within(1e-5f));
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(123.456f, 100f, 800f), Is.EqualTo(1.23f).Within(1e-5f));
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(1000f, 100f, 800f), Is.EqualTo(8f).Within(1e-5f));
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(-50f, 100f, 800f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(345f, 0f, 800f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.PlayheadFromCanvasX(float.NaN, 100f, 800f), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.TimeFromCanvasX(345f, 100f), Is.EqualTo(3.45f).Within(1e-5f));
            Assert.That(ActTimelineViewport.CanvasXFromTime(3.45f, 100f), Is.EqualTo(345f).Within(1e-4f));
            Assert.That(ActTimelineViewport.TimeFromCanvasX(100f, float.NaN), Is.EqualTo(0f));
            Assert.That(ActTimelineViewport.CanvasXFromTime(float.NaN, 100f), Is.EqualTo(0f));

            // Plain wheel scrolls vertically (wheel down = delta.y < 0 → offset grows); Shift+wheel pans horizontally.
            var down = ActTimelineViewport.ScrollByWheel(Vector2.zero, 0f, -3f, false);
            Assert.That(down.y, Is.EqualTo(96f).Within(1e-4f));
            Assert.That(down.x, Is.EqualTo(0f));
            var up = ActTimelineViewport.ScrollByWheel(new Vector2(0f, 100f), 0f, 2f, false);
            Assert.That(up.y, Is.EqualTo(36f).Within(1e-4f), "Wheel up moves the view up.");
            var pan = ActTimelineViewport.ScrollByWheel(new Vector2(100f, 40f), 0f, -2f, true);
            Assert.That(pan.x, Is.EqualTo(164f).Within(1e-4f), "Shift+wheel down pans the timeline to the right.");
            Assert.That(pan.y, Is.EqualTo(40f), "Shift+wheel does not scroll vertically.");
            var panLeft = ActTimelineViewport.ScrollByWheel(new Vector2(50f, 40f), 0f, 2f, true);
            Assert.That(panLeft.x, Is.EqualTo(0f), "Panning never produces negative scroll offsets.");
            var trackpadX = ActTimelineViewport.ScrollByWheel(Vector2.zero, -1f, 0f, false);
            Assert.That(trackpadX.x, Is.EqualTo(32f).Within(1e-4f));
            Assert.That(ActTimelineViewport.ScrollByWheel(new Vector2(10f, 10f), float.NaN, float.NaN, false), Is.EqualTo(new Vector2(10f, 10f)));
        }

        // ------------------------------------------------------------------ validation feedback

        [Test]
        public void Validation_SummaryFormattingAndPreviewGateBlocksOnlyOnBlockingErrors()
        {
            var track = _asset.tracks[0];
            track.nodes.Add(new ValidatedProbe { id = "warn-only", key = "ok", amount = -1f });
            var warnProblems = ActValidator.Validate(_asset);
            var warnSummary = ActEditorValidation.Summarize(warnProblems);
            Assert.That(warnSummary.ErrorCount, Is.EqualTo(0));
            Assert.That(warnSummary.WarningCount, Is.EqualTo(1));
            Assert.That(warnSummary.HasErrors, Is.False);
            Assert.That(warnSummary.BlockingErrorCount, Is.EqualTo(0));
            Assert.That(warnSummary.NodeErrorCount, Is.EqualTo(0));
            Assert.That(ActEditorValidation.CanPreview(warnProblems, out var reason), Is.True, "Warnings never block preview.");
            Assert.That(reason, Is.Null);

            // Add an overlapping node → two located Errors (both sides) and the Warning remains.
            track.nodes.Add(new ValidatedProbe { id = "second", key = "ok", amount = 1f, start = 0.5f });
            var problems = ActValidator.Validate(_asset);
            var summary = ActEditorValidation.Summarize(problems);
            Assert.That(summary.ErrorCount, Is.EqualTo(2));
            Assert.That(summary.WarningCount, Is.EqualTo(1));
            Assert.That(summary.Total, Is.EqualTo(3));
            Assert.That(summary.HasErrors, Is.True);
            Assert.That(summary.BlockingErrorCount, Is.EqualTo(2), "Overlap is a structural (Act-scope) error.");
            Assert.That(summary.NodeErrorCount, Is.EqualTo(0));
            Assert.That(summary.HasBlockingErrors, Is.True);
            Assert.That(ActEditorValidation.CanPreview(problems, out reason), Is.False);
            Assert.That(reason, Does.Contain("2 个 Error").And.Contain("轨道 1").And.Contain("节点 1").And.Contain("重叠"));

            var firstError = problems.First(p => p.IsError);
            Assert.That(ActEditorValidation.FormatLocation(firstError), Is.EqualTo("轨道 1 · 节点 2"), "The overlap is reported on the later node first.");
            Assert.That(ActEditorValidation.FormatLine(firstError), Does.StartWith("Error · 轨道 1 · 节点 2：").And.Contain("重叠"));
            Assert.That(ActEditorValidation.FormatLocation(new ActProblem(ActProblemSeverity.Error, "x", 0, 0)), Is.EqualTo("轨道 1 · 节点 1"));
            Assert.That(ActEditorValidation.FormatLocation(new ActProblem(ActProblemSeverity.Error, "x")), Is.EqualTo("全局"));
            Assert.That(ActEditorValidation.FormatLocation(new ActProblem(ActProblemSeverity.Error, "x", 2)), Is.EqualTo("轨道 3"));
            Assert.That(ActEditorValidation.FormatLine(new ActProblem(ActProblemSeverity.Warning, "注意", 1, 0)), Is.EqualTo("Warning · 轨道 2 · 节点 1：注意"));

            Assert.That(ActEditorValidation.ProblemsForNode(problems, 0, 0).Count, Is.EqualTo(2), "Node 0 has its overlap Error plus its own Warning.");
            Assert.That(ActEditorValidation.ProblemsForNode(problems, 0, 1).Any(p => p.IsError && p.Message.Contains("重叠")), Is.True);
            Assert.That(ActEditorValidation.ProblemsForNode(problems, 0, 9), Is.Empty);
            Assert.That(ActEditorValidation.ProblemsForNode(null, 0, 0), Is.Empty);
            Assert.That(ActEditorValidation.ProblemsForNode(problems, -1, 0), Is.Empty);

            Assert.That(ActEditorValidation.TryGetTimeProblem(problems, 0, 0, out var timeProblem), Is.True);
            Assert.That(timeProblem.IsError, Is.True);
            Assert.That(timeProblem.Message, Does.Contain("重叠"));
            Assert.That(ActEditorValidation.TryGetTimeProblem(problems, 0, 1, out _), Is.True);

            // A custom-field Error is node-local: it is reported under the node but only disables/skips that node,
            // so preview is NOT blocked. It is not a time/overlap problem for the time fields either.
            var custom = ActAsset.CreateNew();
            try
            {
                custom.tracks[0].nodes.Add(new ValidatedProbe { id = "custom", key = "", amount = 1f });
                var customProblems = ActValidator.Validate(custom);
                var customSummary = ActEditorValidation.Summarize(customProblems);
                Assert.That(customSummary.ErrorCount, Is.EqualTo(1));
                Assert.That(customSummary.NodeErrorCount, Is.EqualTo(1));
                Assert.That(customSummary.BlockingErrorCount, Is.EqualTo(0));
                Assert.That(customSummary.HasBlockingErrors, Is.False);
                Assert.That(customSummary.HasErrors, Is.True, "HasErrors stays 'any error' for UI/tests.");
                Assert.That(ActEditorValidation.CanPreview(customProblems, out var customReason), Is.True,
                    "A node-local Error only skips that node and never blocks the preview.");
                Assert.That(customReason, Is.Null);
                Assert.That(ActEditorValidation.BuildBlockReason(customProblems), Is.Empty,
                    "No blocking error → no block reason.");
                var customError = customProblems.First(p => p.IsError);
                Assert.That(customError.Scope, Is.EqualTo(ActProblemScope.Node));
                Assert.That(customError.BlocksPlayback, Is.False);
                Assert.That(ActEditorValidation.FormatLine(customError),
                    Is.EqualTo("Error（该节点将被跳过） · 轨道 1 · 节点 1：key 不能为空"));
                Assert.That(ActEditorValidation.TryGetTimeProblem(customProblems, 0, 0, out _), Is.False);
                Assert.That(ActEditorValidation.ProblemsForNode(customProblems, 0, 0).Single().Message, Is.EqualTo("key 不能为空"));
            }
            finally
            {
                Undo.ClearUndo(custom);
                UnityEngine.Object.DestroyImmediate(custom);
            }

            // Null/empty inputs are handled safely.
            Assert.That(ActEditorValidation.Summarize(null).Total, Is.EqualTo(0));
            Assert.That(ActEditorValidation.CanPreview(null, out reason), Is.True);
            Assert.That(ActEditorValidation.CanPreview(Array.Empty<ActProblem>(), out reason), Is.True);
            Assert.That(ActEditorValidation.BuildBlockReason(null), Is.Empty);
            var many = new List<ActProblem>
            {
                new ActProblem(ActProblemSeverity.Error, "e1", 0, 0),
                new ActProblem(ActProblemSeverity.Warning, "w1", 0, 1),
                new ActProblem(ActProblemSeverity.Error, "e2", 1, 0),
                new ActProblem(ActProblemSeverity.Error, "e3", 1, 1),
                new ActProblem(ActProblemSeverity.Error, "e4", 2, 3)
            };
            var blockReason = ActEditorValidation.BuildBlockReason(many, 2);
            Assert.That(blockReason, Does.Contain("4 个 Error").And.Contain("轨道 1 · 节点 1：e1").And.Contain("轨道 2 · 节点 1：e2").And.Contain("…"));
            Assert.That(blockReason, Does.Not.Contain("w1"));
            Assert.That(ActEditorValidation.BuildBlockReason(many, 0), Does.Contain("e1"), "maxItems below 1 is clamped to at least one item.");

            // Start < 0 / length < 0.01 from external data edits are detected and reported as time problems.
            var bad = ActAsset.CreateNew();
            try
            {
                bad.tracks[0].nodes.Add(Node("neg", -0.5f, 1f));
                bad.tracks[0].nodes.Add(Node("short", 2f, 0.001f));
                var badProblems = ActValidator.Validate(bad);
                Assert.That(ActEditorValidation.CanPreview(badProblems, out var badReason), Is.False);
                Assert.That(badReason, Does.Contain("Error"));
                Assert.That(ActEditorValidation.TryGetTimeProblem(badProblems, 0, 0, out _), Is.True);
                Assert.That(ActEditorValidation.TryGetTimeProblem(badProblems, 0, 1, out _), Is.True);
            }
            finally
            {
                Undo.ClearUndo(bad);
                UnityEngine.Object.DestroyImmediate(bad);
            }
        }
    }
}
