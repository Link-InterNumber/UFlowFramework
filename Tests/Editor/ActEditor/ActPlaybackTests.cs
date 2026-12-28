using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 04 内核语义接缝：半开区间进入/退出、起点 0 与首尾相接、大步长与小步长一致、同刻顺序、
    /// Stop/Dispose 退出与释放一次、Seek 静默重建、异步 Prepare 门禁、异常路径、通道与物理步钩子。
    /// 只通过公共内核 API 与探针节点观察行为，不读取内核私有结构。
    /// </summary>
    public class ActPlaybackTests : ActRuntimeTestBase
    {
        private ActAsset _asset;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        private ActTrack TrackWith(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private static KernelProbeNode Probe(string tag, float start, float length, string id = null)
        {
            return new KernelProbeNode { tag = tag, id = id ?? tag + "-id", start = start, length = length };
        }

        // ---------------------------------------------------------------- 编译上下文接缝

        [Test]
        public void CompileContext_ExposesPlaybackSeamCanonicalSlotAndNodeMetadata_ForLaterBuiltInNodes()
        {
            var b = Probe("B", 0.5f, 1f, "b-id");
            var a = Probe("A", 0f, 0.25f, "a-id");
            TrackWith(b);
            TrackWith(a);
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.Prepare(null), Is.True);
            Assert.That(playback.IsPrepared, Is.True);
            Assert.That(b.LastCompileContext, Is.Not.Null);
            Assert.That(a.LastCompileContext, Is.Not.Null);
            Assert.That(b.LastCompileContext.Playback, Is.SameAs(playback));
            Assert.That(a.LastCompileContext.Playback, Is.SameAs(playback));
            Assert.That(b.LastCompileContext.Target, Is.SameAs(Target));
            Assert.That(b.LastCompileContext.Runner, Is.SameAs(Runner));
            Assert.That(b.LastCompileContext.Node, Is.SameAs(b));
            Assert.That(b.LastCompileContext.NodeSlot, Is.EqualTo(0));
            Assert.That(b.LastCompileContext.TrackIndex, Is.EqualTo(0));
            Assert.That(b.LastCompileContext.NodeIndex, Is.EqualTo(0));
            Assert.That(a.LastCompileContext.NodeSlot, Is.EqualTo(1));
            Assert.That(a.LastCompileContext.TrackIndex, Is.EqualTo(1));
            Assert.That(a.LastCompileContext.NodeIndex, Is.EqualTo(0));
            Assert.That(a.LastCompileContext.Length, Is.EqualTo(0.25f));

            Assert.That(playback.NodeCount, Is.EqualTo(2));
            Assert.That(playback.GetNodeId(0), Is.EqualTo("b-id"));
            Assert.That(playback.GetTrackIndex(0), Is.EqualTo(0));
            Assert.That(playback.GetNodeIndex(0), Is.EqualTo(0));
            Assert.That(playback.GetNodeStart(0), Is.EqualTo(0.5f));
            Assert.That(playback.GetNodeLength(0), Is.EqualTo(1f));
            Assert.That(playback.GetNodeEnd(0), Is.EqualTo(1.5f));
            Assert.That(playback.GetNodeId(1), Is.EqualTo("a-id"));
            Assert.That(playback.GetNodeStart(1), Is.EqualTo(0f));
            Assert.That(playback.GetNodeEnd(1), Is.EqualTo(0.25f));
            Assert.That(playback.GetNodeId(-1), Is.Null);
            Assert.That(playback.GetNodeId(2), Is.Null);
            Assert.That(playback.GetTrackIndex(9), Is.EqualTo(-1));
            Assert.That(playback.FindNodeSlot("a-id"), Is.EqualTo(1));
            Assert.That(playback.FindNodeSlot("missing"), Is.EqualTo(-1));
            Assert.That(playback.FindNodeSlot(null), Is.EqualTo(-1));
            Assert.That(playback.Duration, Is.EqualTo(1.5f));
            Assert.That(playback.Time, Is.Zero);
        }

        // ---------------------------------------------------------------- 边界与半开区间

        [Test]
        public void SingleNode_EntersAndExitsExactlyOnceInsideHalfOpenInterval()
        {
            var node = Probe("A", 1f, 1f);
            TrackWith(node);
            using var playback = CompilePrepared(_asset);

            Assert.That(playback.Duration, Is.EqualTo(2f));
            Assert.That(playback.ActiveCount, Is.Zero, "Compile/Prepare alone must not enter any node.");

            playback.Advance(0.5f);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(node.LastRuntime.EnterCalls, Is.Zero);

            playback.Advance(0.5f);
            Assert.That(playback.Time, Is.EqualTo(1f));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(0), Is.True);
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), "Entered exactly at start, once.");
            Assert.That(node.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));
            Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(1), "First frame at start ticks once with local 0.");
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0f));
            Assert.That(node.LastRuntime.ExitCalls, Is.Zero);

            playback.Advance(0.25f);
            playback.Advance(0.25f);
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), "Repeated ticks while active never re-enter.");
            Assert.That(node.LastRuntime.ExitCalls, Is.Zero);
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.5f));

            // Half-open: reaching end exits, and never enters at t == end.
            playback.Advance(0.5f);
            Assert.That(playback.Time, Is.EqualTo(2f));
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(1f), "Settled at u=1 before exit.");
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));

            // Further advances at the end are no-ops; no duplicate exit/tick.
            var ticksAtEnd = node.LastRuntime.TickCalls;
            playback.Advance(0.5f);
            playback.Advance(0f);
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(ticksAtEnd));
            Assert.That(playback.ActiveCount, Is.Zero);

            // The shared node data never changed.
            Assert.That(node.start, Is.EqualTo(1f));
            Assert.That(node.length, Is.EqualTo(1f));
            Assert.That(node.CreateRuntimeCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.DisposeCalls, Is.Zero);
            playback.Dispose();
            playback.Dispose();
            Assert.That(node.LastRuntime.DisposeCalls, Is.EqualTo(1), "Dispose is idempotent.");
        }

        [Test]
        public void ZeroStartNode_EntersOnFirstEvaluationIncludingWhenFirstStepIsLarge()
        {
            // First tick dt=0 (host calls Tick(0) or starts from a zero-length frame): enter + tick(0).
            var node = Probe("Z", 0f, 1f);
            TrackWith(node);
            using (var playback = CompilePrepared(_asset))
            {
                playback.Advance(0f);
                Assert.That(playback.Time, Is.EqualTo(0f));
                Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
                Assert.That(node.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));
                Assert.That(node.LastRuntime.TickLocals, Is.EqualTo(new[] { 0f }));
                Assert.That(playback.ActiveCount, Is.EqualTo(1));

                playback.Advance(0f);
                Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), "Staying at start must not re-enter.");
                Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(1));

                playback.Advance(0.5f);
                Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.5f));
                playback.Advance(0.5f);
                Assert.That(playback.ActiveCount, Is.Zero);
                Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
                Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
                Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
                Assert.That(node.LastRuntime.TickLocals.Last(), Is.EqualTo(1f));
            }

            // A large first step from 0 still enters at t=0 and ticks at the target; never misses or duplicates entry.
            ProbeLog.Clear();
            var big = Probe("Z2", 0f, 1f);
            _asset.tracks[0].nodes.Clear();
            _asset.tracks[0].nodes.Add(big);
            using (var playback = CompilePrepared(_asset))
            {
                playback.Advance(0.75f);
                Assert.That(big.LastRuntime.EnterCalls, Is.EqualTo(1), "Enter boundary at t=0 must be processed on the first advance.");
                Assert.That(big.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));
                Assert.That(big.LastRuntime.TickLocals, Is.EqualTo(new[] { 0.75f }));
                Assert.That(playback.ActiveCount, Is.EqualTo(1));
            }
        }

        [Test]
        public void TouchingEndpoints_ExitBeforeNextEnterAtSameTimeAndBothBoundariesFire()
        {
            var first = Probe("N1", 0f, 1f);
            var second = Probe("N2", 1f, 1f);
            TrackWith(first, second);
            using var playback = CompilePrepared(_asset);

            playback.Advance(1f);
            Assert.That(playback.Time, Is.EqualTo(1f));
            Assert.That(playback.ActiveCount, Is.EqualTo(1), "Half-open endpoints: N1 left, N2 active.");
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("N1-id")), Is.False);
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("N2-id")), Is.True);
            Assert.That(first.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(first.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(second.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(second.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));

            // N1 settled to u=1 before its exit; N2 entered at 0 and got the target tick.
            Assert.That(first.LastRuntime.TickLocals.Last(), Is.EqualTo(1f));
            Assert.That(second.LastRuntime.TickLocals, Is.EqualTo(new[] { 0f }));
            Assert.That(TraceTag("N1").Last(e => e.Contains(":tick")), Does.EndWith("/1"));

            // Direction of same-time processing: N1 exit precedes N2 enter.
            var exitIndex = ProbeLog.Entries.IndexOf("N1:exit@1/1");
            var enterIndex = ProbeLog.Entries.IndexOf("N2:enter@1/0");
            Assert.That(exitIndex, Is.GreaterThanOrEqualTo(0));
            Assert.That(enterIndex, Is.GreaterThan(exitIndex), "Exit must precede enter at the same boundary time.");

            playback.Advance(1f);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(second.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(second.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
        }

        [Test]
        public void ManyBoundariesInOneStep_AreProcessedInTimeOrderWithEndBeforeStartAndCanonicalNodeOrder()
        {
            // t=1 is a busy boundary: three nodes end and three nodes start at the same time.
            // Tracks are given in "reverse" insertion order so the canonical order (track asc, start asc, id asc) is observable.
            var endTrack2 = Probe("E-t2", 0f, 1f);
            var endTrack0 = Probe("E-t0", 0f, 1f);
            var startTrack0 = Probe("S-t0", 1f, 1f);
            var endTrack1 = Probe("E-t1", 0f, 1f);
            var startTrack1 = Probe("S-t1", 1f, 1f);
            var startTrack2 = Probe("S-t2", 1f, 1f);
            TrackWith(endTrack0, startTrack0); // track 0
            TrackWith(endTrack1, startTrack1); // track 1
            TrackWith(endTrack2, startTrack2); // track 2

            using var playback = CompilePrepared(_asset);
            Assert.That(playback.Duration, Is.EqualTo(2f));

            // One giant step from before the boundary to inside the second set: all boundaries in (0,2) process in order.
            playback.Advance(1.5f);
            Assert.That(playback.Time, Is.EqualTo(1.5f));
            Assert.That(playback.ActiveCount, Is.EqualTo(3));
            foreach (var node in new[] { endTrack0, endTrack1, endTrack2 })
            {
                Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), node.tag);
                Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1), node.tag);
                Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }), node.tag);
                Assert.That(node.LastRuntime.TickLocals.Contains(1f), Is.True, "u=1 must be settled before exit for " + node.tag);
                Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(1f), node.tag);
            }

            foreach (var node in new[] { startTrack0, startTrack1, startTrack2 })
            {
                Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), node.tag);
                Assert.That(node.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }), node.tag);
                Assert.That(node.LastRuntime.ExitCalls, Is.Zero, node.tag);
                Assert.That(node.LastRuntime.TickLocals, Is.EqualTo(new[] { 0.5f }), node.tag);
            }

            var exits = Trace("exit");
            var enters = Trace("enter");
            Assert.That(exits, Is.EqualTo(new[] { "E-t0:exit@1/1", "E-t1:exit@1/1", "E-t2:exit@1/1" }));
            Assert.That(enters, Is.EqualTo(new[]
            {
                "E-t0:enter@0/0", "E-t1:enter@0/0", "E-t2:enter@0/0",
                "S-t0:enter@1/0", "S-t1:enter@1/0", "S-t2:enter@1/0"
            }));

            // The canonical slots are track asc → start asc → id asc; track 0's end node (id E-t0) sorts before S-t0 (start 0 < 1).
            Assert.That(playback.GetNodeId(0), Is.EqualTo("E-t0-id"));
            Assert.That(playback.GetNodeId(1), Is.EqualTo("S-t0-id"));
            Assert.That(playback.GetNodeId(2), Is.EqualTo("E-t1-id"));
            Assert.That(playback.GetNodeId(3), Is.EqualTo("S-t1-id"));
            Assert.That(playback.GetNodeId(4), Is.EqualTo("E-t2-id"));
            Assert.That(playback.GetNodeId(5), Is.EqualTo("S-t2-id"));
            Assert.That(playback.GetTrackIndex(3), Is.EqualTo(1));
            Assert.That(playback.GetNodeIndex(3), Is.EqualTo(1));
        }

        [Test]
        public void CanonicalSlotOrder_IsTrackAscThenStartAsc_EvenWhenListOrderOrIdDiffer()
        {
            // Track 0 has a node starting later with a high id; track 1 starts at 0 with a low id.
            // Canonical order is track asc first, so track 0 still precedes track 1, and within track 0 start asc wins.
            var track0Late = Probe("L0", 0.5f, 0.5f, "zz-late");
            var track0Early = Probe("E0", 0f, 0.5f, "zz-early");
            var track1 = Probe("T1", 0f, 1f, "aa-track1");
            TrackWith(track0Late, track0Early);
            TrackWith(track1);
            using var playback = CompilePrepared(_asset);

            Assert.That(playback.GetNodeId(0), Is.EqualTo("zz-early"));
            Assert.That(playback.GetTrackIndex(0), Is.EqualTo(0));
            Assert.That(playback.GetNodeId(1), Is.EqualTo("zz-late"));
            Assert.That(playback.GetTrackIndex(1), Is.EqualTo(0));
            Assert.That(playback.GetNodeId(2), Is.EqualTo("aa-track1"));
            Assert.That(playback.GetTrackIndex(2), Is.EqualTo(1));

            playback.Advance(0.25f);
            Assert.That(Trace("enter"), Is.EqualTo(new[] { "E0:enter@0/0", "T1:enter@0/0" }));
            Assert.That(Trace("tick"), Is.EqualTo(new[] { "E0:tick@0.25/0.25", "T1:tick@0.25/0.25" }));

            playback.Advance(0.25f);
            // At t=0.5: E0 exits, L0 enters; T1 is still active and was settled at the boundary too.
            Assert.That(Trace("tick"), Does.Contain("T1:tick@0.5/0.5"));
            Assert.That(Trace("enter"), Does.Contain("L0:enter@0.5/0"));
            playback.Advance(0.25f);
            Assert.That(playback.ActiveCount, Is.EqualTo(2));
            Assert.That(TraceTag("E0").Last(e => e.Contains(":tick")), Does.EndWith("/0.5"));
            Assert.That(TraceTag("L0").Last(e => e.Contains(":tick")), Does.EndWith("/0.25"));
        }

        // ---------------------------------------------------------------- 大步长 / 小步长一致

        [Test]
        public void LargeStepAndManySmallSteps_ProduceSameEnterExitTimesActiveSetAndFinalLocals()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 0.5f, 1.5f);
            var c = Probe("C", 1.5f, 1.2f);
            TrackWith(a);
            TrackWith(b);
            TrackWith(c);
            var duration = _asset.Duration;
            Assert.That(duration, Is.EqualTo(2.7f).Within(1e-5f));

            using var large = CompilePrepared(_asset);
            large.Advance(duration);
            var largeResult = Snapshot(new[] { a, b, c });

            ProbeLog.Clear();
            foreach (var node in new[] { a, b, c })
            {
                node.LastRuntime = null;
                node.CreateRuntimeCalls = 0;
            }

            using var small = CompilePrepared(_asset);
            const int steps = 27; // 0.1s each, 2.7 total
            for (var i = 0; i < steps; i++)
            {
                small.Advance(0.1f);
            }

            Assert.That(small.Time, Is.EqualTo(duration).Within(1e-5f));
            Assert.That(large.Time, Is.EqualTo(duration).Within(1e-5f));
            var smallResult = Snapshot(new[] { a, b, c });
            Assert.That(smallResult, Is.EqualTo(largeResult),
                "Big-step vs small-step must agree on enter/exit counts, locals and order.\nLarge:\n" + largeResult + "\nSmall:\n" + smallResult);

            // A crosses end at 1.0 before C enters; B crosses end at 2.0 after C entered at 1.5.
            Assert.That(a.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(b.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1.5f }));
            Assert.That(c.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1.2f }));

            static string Snapshot(KernelProbeNode[] nodes)
            {
                var parts = new List<string>();
                foreach (var node in nodes)
                {
                    var rt = node.LastRuntime;
                    parts.Add(node.tag + "|enter=" + string.Join(",", rt.EnterLocals.Select(ProbeLog.Fmt)) +
                              "|exit=" + string.Join(",", rt.ExitLocals.Select(ProbeLog.Fmt)) +
                              "|lastTick=" + ProbeLog.Fmt(rt.LastTickLocal));
                }

                // Full timeline of enter/exit events only (ticks legitimately differ per frame count).
                parts.Add("order=" + string.Join(",", Trace("enter", "exit")));
                return string.Join("\n", parts);
            }
        }

        [Test]
        public void LargeStepOverBoundary_SettlesUOneBeforeExitAndEnterTargetOnce_NoDuplicateTicksAtTarget()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 1f, 1f);
            TrackWith(a, b);
            using var playback = CompilePrepared(_asset);

            // Step lands exactly on A's end while B starts: must settle A at 1, exit A, enter B at 0, and tick B at 0 once.
            playback.Advance(1f);
            Assert.That(a.LastRuntime.TickLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(a.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(b.LastRuntime.TickLocals, Is.EqualTo(new[] { 0f }));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));

            // Step past both nodes in one go from 0 in a fresh session.
            ProbeLog.Clear();
            a.LastRuntime = null;
            b.LastRuntime = null;
            using var second = CompilePrepared(_asset);
            second.Advance(5f);
            Assert.That(second.Time, Is.EqualTo(2f));
            Assert.That(second.ActiveCount, Is.Zero);
            Assert.That(a.LastRuntime.TickLocals, Is.EqualTo(new[] { 1f }), "Only the u=1 settlement, no tick at entry for the middle of a big step.");
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickLocals, Is.EqualTo(new[] { 1f }), "Entered at 1.0 then the step ends exactly at 2.0: only the u=1 settlement tick before exit.");
            Assert.That(b.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(Trace("enter", "exit"), Is.EqualTo(new[]
            {
                "A:enter@0/0", "A:exit@1/1", "B:enter@1/0", "B:exit@2/1"
            }));
        }

        // ---------------------------------------------------------------- 停止 / 释放

        [Test]
        public void DisposeMidInterval_ExitsActiveNodesAtCurrentLocalAndDisposesEachRuntimeOnce()
        {
            var a = Probe("A", 0f, 2f);
            var b = Probe("B", 1f, 2f);
            TrackWith(a);
            TrackWith(b);
            var playback = CompilePrepared(_asset);
            playback.Advance(1.25f);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.EqualTo(2));

            playback.Dispose();
            Assert.That(playback.IsDisposed, Is.True);
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1.25f }));
            Assert.That(b.LastRuntime.ExitLocals, Is.EqualTo(new[] { 0.25f }));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(playback.ActiveCount, Is.Zero);

            // After dispose: no hooks, Advance/Seek/Prepare are no-ops returning safely.
            var ticks = a.LastRuntime.TickCalls + b.LastRuntime.TickCalls;
            playback.Advance(0.5f);
            Assert.That(playback.Seek(0.5f), Is.False);
            playback.Dispose();
            Assert.That(a.LastRuntime.TickCalls + b.LastRuntime.TickCalls, Is.EqualTo(ticks));
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.DisposeCalls, Is.EqualTo(1));
        }

        [Test]
        public void DisposeAfterNaturalEnd_DoesNotExitTwiceAndDisposesOnce()
        {
            var a = Probe("A", 0f, 1f);
            TrackWith(a);
            var playback = CompilePrepared(_asset);
            playback.Advance(1f);
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            playback.Dispose();
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "Already exited at end; Dispose must not exit again.");
            Assert.That(a.LastRuntime.DisposeCalls, Is.EqualTo(1));
        }

        // ---------------------------------------------------------------- Seek

        [Test]
        public void Seek_IsSilentSilentRebuildEquivalentToForwardPlayback_AndRestoresBackward()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 0.5f, 1.5f);
            var c = Probe("C", 1.5f, 1.2f);
            TrackWith(a);
            TrackWith(b);
            TrackWith(c);
            var duration = _asset.Duration;

            // Reference: forward playback to 1.75 in small steps, record final state.
            using (var forward = CompilePrepared(_asset))
            {
                for (var i = 0; i < 35; i++)
                {
                    forward.Advance(0.05f);
                }

                Assert.That(forward.Time, Is.EqualTo(1.75f).Within(1e-5f));
                Assert.That(forward.ActiveCount, Is.EqualTo(2));
                var refA = a.LastRuntime.TickLocals.Last();
                var refB = b.LastRuntime.TickLocals.Last();
                var refC = c.LastRuntime.TickLocals.Last();
                Assert.That(refA, Is.EqualTo(1f));
                Assert.That(refB, Is.EqualTo(1.25f).Within(1e-5f));
                Assert.That(refC, Is.EqualTo(0.25f).Within(1e-5f));
                Assert.That(Trace("enter"), Is.EqualTo(new[] { "A:enter@0/0", "B:enter@0.5/0", "C:enter@1.5/0" }));
                Assert.That(Trace("exit"), Is.EqualTo(new[] { "A:exit@1/1" }));
            }

            // Fresh session: seek directly to 1.75 — same active set, same last locals; hooks ran to rebuild.
            ProbeLog.Clear();
            foreach (var node in new[] { a, b, c })
            {
                node.LastRuntime = null;
            }

            using var seeker = CompilePrepared(_asset);
            Assert.That(seeker.Seek(1.75f), Is.True);
            Assert.That(seeker.Time, Is.EqualTo(1.75f));
            Assert.That(seeker.ActiveCount, Is.EqualTo(2));
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("A-id")), Is.False);
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("B-id")), Is.True);
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("C-id")), Is.True);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1), "Seek rebuilds state by entering/exiting as needed.");
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(b.LastRuntime.LastTickLocal, Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That(c.LastRuntime.LastTickLocal, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(seeker.IsSeeking, Is.False, "IsSeeking only true during the seek rebuild.");
            Assert.That(Trace("enter"), Is.EqualTo(new[] { "A:enter@0/0", "B:enter@0.5/0", "C:enter@1.5/0" }));
            Assert.That(Trace("exit"), Is.EqualTo(new[] { "A:exit@1/1" }));

            // Backward seek: A active again, C/B rebuilt; the previously active B/C are silently exited at
            // their local times in the old state first (time stays at the pre-seek 1.75 while exiting), then the
            // rebuild from 0 runs. No duplicate enters inside one rebuild.
            ProbeLog.Clear();
            Assert.That(seeker.Seek(0.25f), Is.True);
            Assert.That(seeker.Time, Is.EqualTo(0.25f));
            Assert.That(seeker.ActiveCount, Is.EqualTo(1));
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("A-id")), Is.True);
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("B-id")), Is.False);
            Assert.That(a.LastRuntime.LastTickLocal, Is.EqualTo(0.25f));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "A was not active at 1.75, so the backward rebuild does not exit it again.");
            Assert.That(Trace("exit"), Is.EqualTo(new[] { "B:exit@1.75/1.25", "C:exit@1.75/0.25" }),
                "Only the pre-seek active nodes were exited (silently) before rebuilding to 0.25:\n" + JoinedLog());
            Assert.That(Trace("enter"), Is.EqualTo(new[] { "A:enter@0/0" }));

            // Forward again: exits A (pre-seek active at 0.25) then rebuilds from 0 with exactly one enter per node;
            // at t=2.0 B's end is half-open so only C remains active.
            ProbeLog.Clear();
            Assert.That(seeker.Seek(2.0f), Is.True);
            Assert.That(seeker.Time, Is.EqualTo(2f));
            Assert.That(seeker.ActiveCount, Is.EqualTo(1), "B ended at 2.0 (half-open), C active.");
            Assert.That(seeker.IsNodeActive(seeker.FindNodeSlot("C-id")), Is.True);
            Assert.That(Trace("enter"), Is.EqualTo(new[] { "A:enter@0/0", "B:enter@0.5/0", "C:enter@1.5/0" }));
            Assert.That(Trace("exit"), Is.EqualTo(new[] { "A:exit@0.25/0.25", "A:exit@1/1", "B:exit@2/1.5" }));

            // Clamping: beyond duration clamps to duration; negative clamps to 0; NaN treated as 0.
            Assert.That(seeker.Seek(duration + 10f), Is.True);
            Assert.That(seeker.Time, Is.EqualTo(duration).Within(1e-5f));
            Assert.That(seeker.ActiveCount, Is.Zero);
            Assert.That(seeker.Seek(-5f), Is.True);
            Assert.That(seeker.Time, Is.Zero);
            Assert.That(seeker.ActiveCount, Is.EqualTo(1), "At t=0, A [0,1) is active.");
            Assert.That(seeker.Seek(float.NaN), Is.True);
            Assert.That(seeker.Time, Is.Zero);
        }

        [Test]
        public void Seek_MidInterval_DoesNotReEnterAnAlreadyActiveNodeAndKeepsTickAtTargetOnly()
        {
            var a = Probe("A", 0f, 10f);
            TrackWith(a);
            using var playback = CompilePrepared(_asset);
            playback.Seek(2f);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.TickLocals, Is.EqualTo(new[] { 2f }), "One tick at the target; no synthetic tick at 0 for a node active since 0.");
            playback.Seek(4f);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(2), "Each seek rebuild re-enters from 0 once.");
            Assert.That(a.LastRuntime.TickCalls, Is.EqualTo(2), "One tick per seek rebuild.");
            Assert.That(a.LastRuntime.LastTickLocal, Is.EqualTo(4f));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1), "Exit of the previous active state before rebuild.");
        }

        [Test]
        public void Seek_DispatchEventsTrue_FiresInTimeOrder_DefaultSeekFiresNothing()
        {
            var enterNode = new ActEventKeyNode { id = "k-enter", key = "go", trigger = ActEventTrigger.Enter, start = 0.5f, length = 0.5f };
            var bothNode = new ActEventKeyNode { id = "k-both", key = "both", trigger = ActEventTrigger.Both, start = 0.25f, length = 1f };
            var exitNode = new ActEventKeyNode { id = "k-exit", key = "done", trigger = ActEventTrigger.Exit, start = 0f, length = 2f };
            TrackWith(enterNode);
            TrackWith(bothNode);
            TrackWith(exitNode);

            var recorded = new List<string>();
            var callback = new ActEventCallback((in ActEventContext c) => recorded.Add(c.Key + ":" + c.Phase + "@" + ProbeLog.Fmt(c.Time)));
            using var playback = CompilePrepared(_asset);
            playback.EventCallback = callback;

            Assert.That(playback.Seek(1.5f), Is.True, "Default seek is silent.");
            Assert.That(recorded, Is.Empty, "Default Seek must not dispatch events.");

            recorded.Clear();
            Assert.That(playback.Seek(1.5f, true), Is.True);
            // Seek(dispatchEvents:true) rebuilds from 0: exitNode enter(0), bothNode enter(0.25), enterNode enter(0.5), bothNode exit(1.25), enterNode exit(1.0).
            // Wait: enterNode [0.5,1.0) exits at 1.0; bothNode [0.25,1.25) exits at 1.25.
            Assert.That(recorded, Is.EqualTo(new[]
            {
                "both:Enter@0.25",
                "go:Enter@0.5",
                "both:Exit@1.25"
            }), "go is Enter-only so it emits only on enter; both emits enter and exit.");

            // Normal forward playback afterwards continues from 1.5 with no repeated dispatch for prior boundaries.
            recorded.Clear();
            playback.Advance(0.6f); // 1.5 -> 2.1: exitNode ends at 2.0
            Assert.That(recorded, Is.EqualTo(new[] { "done:Exit@2" }));
        }

        // ---------------------------------------------------------------- 循环回绕

        [Test]
        public void RewindRound_ResetsCursorTimeAndRoundState_ThenNextAdvanceReEntersAndRefires()
        {
            var a = Probe("A", 0f, 0.5f);
            var b = Probe("B", 2f, 1f);
            TrackWith(a);
            TrackWith(b);
            var asset = _asset;
            using var playback = CompilePrepared(asset);

            playback.Advance(playback.Duration);
            Assert.That(playback.Time, Is.EqualTo(3f));
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
            var ticksBefore = a.LastRuntime.TickCalls + b.LastRuntime.TickCalls;

            playback.RewindRound();
            Assert.That(playback.Time, Is.Zero);
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(playback.HasRuntimeError, Is.False);
            Assert.That(a.LastRuntime.RoundResetCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.RoundResetCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.DisposeCalls, Is.Zero, "Round reset must not dispose runtimes.");
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1), "First advance after rewind enters again exactly once.");

            playback.Advance(0.25f);
            Assert.That(playback.Time, Is.EqualTo(0.25f));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(2));
            Assert.That(a.LastRuntime.TickCalls + b.LastRuntime.TickCalls, Is.EqualTo(ticksBefore + 1),
                "Only A ticks in the new round; B is not touched.");
            Assert.That(a.LastRuntime.LastTickLocal, Is.EqualTo(0.25f));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1), "B's boundary at 2s is ahead of the cursor and must not fire early.");
        }

        // ---------------------------------------------------------------- OnTick deltaTime

        [Test]
        public void TickDelta_SteadyBoundaryAndMidStepEntry_SegmentsLocalAdvanceAndSumsToLocalTime()
        {
            var a = Probe("A", 0f, 2f);
            var b = Probe("B", 0.3f, 0.4f);
            var c = Probe("C", 0.3f, 1.2f);
            TrackWith(a);
            TrackWith(b);
            TrackWith(c);
            using var playback = CompilePrepared(_asset);

            playback.Advance(0f);
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0f }, "zero first local");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0f }, "zero first step");

            playback.Advance(0.25f);
            playback.Advance(0.75f); // 0.25 -> 1.0 crosses B/C entry at 0.3 and B exit at 0.7.
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0f, 0.25f, 0.3f, 0.7f, 1f }, "A locals after big step");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0f, 0.25f, 0.05f, 0.4f, 0.3f }, "A deltas after big step");
            AssertFloats(b.LastRuntime.TickLocals, new[] { 0.4f }, "B sampled at local length");
            AssertFloats(b.LastRuntime.TickDeltas, new[] { 0.4f }, "B delta is active time since entry, not the outer step");
            AssertFloats(c.LastRuntime.TickLocals, new[] { 0.4f, 0.7f }, "C locals after big step");
            AssertFloats(c.LastRuntime.TickDeltas, new[] { 0.4f, 0.3f }, "C deltas after big step");

            playback.AdvanceToEnd();
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0f, 0.25f, 0.3f, 0.7f, 1f, 1.5f, 2f }, "A locals to end");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0f, 0.25f, 0.05f, 0.4f, 0.3f, 0.5f, 0.5f }, "A deltas to end");
            AssertFloats(c.LastRuntime.TickDeltas, new[] { 0.4f, 0.3f, 0.5f }, "C deltas to exit");
            Assert.That(a.LastRuntime.TickDeltas.Sum(), Is.EqualTo(2f).Within(1e-5f));
            Assert.That(b.LastRuntime.TickDeltas.Sum(), Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(c.LastRuntime.TickDeltas.Sum(), Is.EqualTo(1.2f).Within(1e-5f));
            Assert.That(a.LastRuntime.TickDeltas.All(d => d >= 0f), Is.True);
        }

        [Test]
        public void TickDelta_OvershootClampsToRemainingLocalTime_AndRewindRestartsFromZero()
        {
            var a = Probe("A", 0f, 0.5f);
            TrackWith(a);
            using var playback = CompilePrepared(_asset);

            playback.Advance(0f);
            playback.Advance(5f);
            Assert.That(playback.Time, Is.EqualTo(0.5f));
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0f, 0.5f }, "overshoot local");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0f, 0.5f }, "overshoot is clamped to actual local advance");

            playback.RewindRound();
            playback.Advance(0f);
            playback.Advance(0.25f);
            playback.AdvanceToEnd();
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0f, 0.5f, 0f, 0.25f, 0.5f }, "rewind resets local baseline");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0f, 0.5f, 0f, 0.25f, 0.25f }, "rewind resets delta baseline");
        }

        [Test]
        public void TickDelta_AfterSeekRebuild_StartsFromEntryAndContinuesFromRebuiltLocal()
        {
            var a = Probe("A", 0f, 2f);
            var b = Probe("B", 0.3f, 1.2f);
            TrackWith(a);
            TrackWith(b);
            using var playback = CompilePrepared(_asset);

            Assert.That(playback.Seek(1f), Is.True);
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0.3f, 1f }, "A locals after seek");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0.3f, 0.7f }, "A deltas after seek");
            AssertFloats(b.LastRuntime.TickLocals, new[] { 0.7f }, "B locals after seek");
            AssertFloats(b.LastRuntime.TickDeltas, new[] { 0.7f }, "B deltas after seek");

            playback.Advance(0.5f);
            // 1.0 -> 1.5 lands exactly on B's end: B settles and exits at its length, then A settles at target.
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0.3f, 1f, 1.5f }, "A locals after advance");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0.3f, 0.7f, 0.5f }, "A deltas after advance");
            AssertFloats(b.LastRuntime.TickLocals, new[] { 0.7f, 1.2f }, "B locals after advance");
            AssertFloats(b.LastRuntime.TickDeltas, new[] { 0.7f, 0.5f }, "B deltas after advance");

            Assert.That(playback.Seek(0.5f), Is.True);
            AssertFloats(a.LastRuntime.TickLocals, new[] { 0.3f, 1f, 1.5f, 0.3f, 0.5f }, "A locals after backward seek");
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0.3f, 0.7f, 0.5f, 0.3f, 0.2f }, "A deltas after backward seek");
            AssertFloats(b.LastRuntime.TickLocals, new[] { 0.7f, 1.2f, 0.2f }, "B locals after backward seek");
            AssertFloats(b.LastRuntime.TickDeltas, new[] { 0.7f, 0.5f, 0.2f }, "B deltas after backward seek");
        }

        [Test]
        public void TickDelta_UsesSameRunnerSpeedScaledTimeBaseAsLocalTime()
        {
            var a = Probe("A", 0f, 2f);
            TrackWith(a);
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Speed = 2f;
            Runner.Tick(0.25f);
            Assert.That(a.LastRuntime.LastTickLocal, Is.EqualTo(0.5f).Within(1e-5f));
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0.5f }, "speed-scaled first delta");
            Runner.Tick(0.1f);
            Assert.That(a.LastRuntime.LastTickLocal, Is.EqualTo(0.7f).Within(1e-5f));
            AssertFloats(a.LastRuntime.TickDeltas, new[] { 0.5f, 0.2f }, "speed-scaled steady delta");
            Runner.Stop();
        }

        // ---------------------------------------------------------------- 异步 Prepare 门禁

        [Test]
        public void AsyncPrepare_BlocksEnterUntilAllReady_ThenPlaysFromZero()
        {
            var ready = Probe("R", 0f, 1f);
            var slow = Probe("S", 0f, 1f);
            slow.asyncPrepare = true;
            TrackWith(ready);
            TrackWith(slow);
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            var callbacks = 0;
            var completedSync = playback.Prepare(_ => callbacks++);
            Assert.That(completedSync, Is.False);
            Assert.That(playback.IsPreparing, Is.True);
            Assert.That(playback.IsPrepared, Is.False);
            Assert.That(callbacks, Is.Zero);
            Assert.That(ready.LastRuntime.EnterCalls, Is.Zero, "No node may enter before ALL nodes are ready.");
            Assert.That(slow.LastRuntime.EnterCalls, Is.Zero);

            playback.Advance(0.5f);
            Assert.That(playback.Time, Is.Zero, "Time must not advance while preparing.");
            Assert.That(ready.LastRuntime.EnterCalls, Is.Zero);

            // A late duplicate completion from an unrelated/old token must be ignored; the real one unblocks.
            slow.LastRuntime.CompletePrepare(true);
            Assert.That(playback.IsPrepared, Is.True);
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(callbacks, Is.EqualTo(1));
            Assert.That(ready.LastRuntime.EnterCalls, Is.Zero, "Preparing does not auto-enter; the first advance does.");

            playback.Advance(0f);
            Assert.That(ready.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(slow.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(playback.Time, Is.Zero);
        }

        [Test]
        public void AsyncPrepare_FailureDisablesThatNode_SessionStillPreparesAndPlaysTheRest_AndIgnoresLateSuccess()
        {
            var a = Probe("A", 0f, 1f);
            a.asyncPrepare = true;
            var b = Probe("B", 0f, 1f);
            TrackWith(a);
            TrackWith(b);
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            var callbacks = 0;
            playback.Prepare(_ => callbacks++);
            Assert.That(playback.IsPreparing, Is.True);
            var runtimeA = a.LastRuntime;
            runtimeA.CompletePrepare(false, "A 的资源加载失败");
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(playback.IsPrepared, Is.True, "B 已就绪：只禁用失败的 A，会话完成准备并继续播放。");
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("A-id")), Is.True);
            Assert.That(callbacks, Is.EqualTo(1));
            Assert.That(playback.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                  p.Message == "A 的资源加载失败" &&
                                                  p.TrackIndex == 0 && p.NodeIndex == 0 && p.NodeId == "A-id"), Is.True,
                DescribeProblems(playback));
            Assert.That(runtimeA.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.DisposeCalls, Is.Zero, "Sibling runtime stays alive: the session is still playable.");
            Assert.That(a.LastRuntime.EnterCalls + b.LastRuntime.EnterCalls, Is.Zero);

            // Late callback after the node was disabled: ignored, no state change, no exception.
            runtimeA.CompletePrepare(true);
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(playback.IsPrepared, Is.True);
            Assert.That(callbacks, Is.EqualTo(1));
            Assert.That(runtimeA.DisposeCalls, Is.EqualTo(1));
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.Problems.Count(p => p.IsError), Is.EqualTo(1));

            // The good sibling still plays; the disabled node never enters or ticks.
            playback.Advance(0.5f);
            Assert.That(playback.Time, Is.EqualTo(0.5f));
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("B-id")), Is.True);
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("A-id")), Is.False);
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(a.LastRuntime.EnterCalls, Is.Zero);
            playback.Advance(0.5f);
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1));
        }

        [Test]
        public void AsyncPrepare_ReportFalseWithoutError_AddsLocationError_AndErrorWithTrue_AlsoDisablesNode()
        {
            var a = Probe("A", 0f, 1f);
            a.asyncPrepare = true;
            TrackWith(a);
            using (var playback = ActPlayback.Compile(_asset, Target, Runner, null))
            {
                playback.Prepare(null);
                var runtime = a.LastRuntime;
                runtime.CompletePrepare(true, "带错误信息也视为失败");
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.HasBlockingErrors, Is.False);
                Assert.That(playback.IsPrepared, Is.True, "唯一节点被禁用后，空时间线仍算准备完成。");
                Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
                var problem = playback.Problems.Last(p => p.IsError);
                Assert.That(problem.Message, Is.EqualTo("带错误信息也视为失败"));
                Assert.That(problem.Scope, Is.EqualTo(ActProblemScope.Node));
                Assert.That(problem.BlocksPlayback, Is.False);
                Assert.That(problem.TrackIndex, Is.Zero);
                Assert.That(problem.NodeIndex, Is.Zero);
                Assert.That(problem.NodeId, Is.EqualTo("A-id"));
                Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            }

            ProbeLog.Clear();
            var b = Probe("B", 0f, 1f);
            b.asyncPrepare = true;
            _asset.tracks[0].nodes.Clear();
            _asset.tracks[0].nodes.Add(b);
            using (var playback = ActPlayback.Compile(_asset, Target, Runner, null))
            {
                playback.Prepare(null);
                b.LastRuntime.CompletePrepare(false);
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.HasBlockingErrors, Is.False);
                Assert.That(playback.IsPrepared, Is.True);
                var problem = playback.Problems.Last(p => p.IsError);
                Assert.That(problem.Message, Is.EqualTo("节点准备失败"));
                Assert.That(problem.Scope, Is.EqualTo(ActProblemScope.Node));
                Assert.That(problem.TrackIndex, Is.Zero);
                Assert.That(problem.NodeIndex, Is.Zero);
                Assert.That(problem.NodeId, Is.EqualTo("B-id"));
                Assert.That(b.LastRuntime.DisposeCalls, Is.EqualTo(1));
            }

            // Earlier success followed by later failure: only the failing node is disabled; the ready sibling keeps its
            // runtime and the session prepares normally; callbacks fire once.
            ProbeLog.Clear();
            var c = Probe("C", 0f, 1f);
            c.asyncPrepare = true;
            var d = Probe("D", 0f, 1f);
            d.asyncPrepare = true;
            _asset.tracks[0].nodes.Clear();
            _asset.tracks[0].nodes.Add(c);
            TrackWith(d);
            var callbackCount = 0;
            using (var playback = ActPlayback.Compile(_asset, Target, Runner, null))
            {
                playback.Prepare(_ => callbackCount++);
                ((KernelProbeRuntime)c.LastRuntime).CompletePrepare(true);
                Assert.That(playback.IsPrepared, Is.False, "Still waiting for D.");
                ((KernelProbeRuntime)d.LastRuntime).CompletePrepare(false, "D 失败");
                Assert.That(playback.IsPrepared, Is.True, "D 被禁用后其余节点已就绪。");
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.HasBlockingErrors, Is.False);
                Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
                Assert.That(callbackCount, Is.EqualTo(1));
                Assert.That(c.LastRuntime.DisposeCalls, Is.Zero, "Ready sibling runtime stays alive.");
                Assert.That(d.LastRuntime.DisposeCalls, Is.EqualTo(1));
            }
        }

        [Test]
        public void AsyncPrepare_StopDuringPreparation_DisposesOnceAndIgnoresLateCallbacks()
        {
            var a = Probe("A", 0f, 1f);
            a.asyncPrepare = true;
            TrackWith(a);
            var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            var callbacks = 0;
            playback.Prepare(_ => callbacks++);
            var runtime = a.LastRuntime;
            Assert.That(playback.IsPreparing, Is.True);

            playback.Dispose(); // stop/cancel while preparing
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(callbacks, Is.Zero, "Cancelled preparation must not invoke the completion callback.");

            runtime.CompletePrepare(true);
            runtime.CompletePrepare(false, "迟到失败");
            Assert.That(playback.IsPrepared, Is.False);
            Assert.That(playback.Time, Is.Zero);
            Assert.That(runtime.EnterCalls, Is.Zero);
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(playback.Problems.Any(p => p.Message.Contains("迟到")), Is.False);
        }

        // ---------------------------------------------------------------- 编译/校验错误路径

        [Test]
        public void Compile_NullAssetOrNullTarget_ReportsErrorWithoutThrowing()
        {
            var noAsset = ActPlayback.Compile(null, Target, Runner, null);
            Assert.That(noAsset.HasErrors, Is.True);
            Assert.That(noAsset.Problems.Any(p => p.IsError && p.Message.Contains("没有可编译的 Act")), Is.True);
            Assert.That(noAsset.Prepare(null), Is.True);
            Assert.That(noAsset.IsPrepared, Is.False);
            noAsset.Dispose();

            var asset = ActAsset.CreateNew();
            try
            {
                var noTarget = ActPlayback.Compile(asset, null, Runner, null);
                Assert.That(noTarget.HasErrors, Is.True);
                Assert.That(noTarget.Problems.Any(p => p.IsError && p.Message.Contains("没有目标")), Is.True);
                noTarget.Dispose();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void Compile_InvalidStructureBlocksBeforeCreatingAnyRuntime()
        {
            var good = Probe("A", 0f, 1f);
            var overlap = Probe("C", 0.5f, 1f);
            var badTime = Probe("B", 0.5f, 0.001f);
            TrackWith(good, overlap);
            TrackWith(badTime);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.IsPrepared, Is.False);
            Assert.That(good.CreateRuntimeCalls, Is.Zero, "Invalid structures must fail validation before any runtime is created.");
            Assert.That(badTime.CreateRuntimeCalls, Is.Zero);
            Assert.That(overlap.CreateRuntimeCalls, Is.Zero);
            Assert.That(playback.Problems.Any(p => p.IsError && p.TrackIndex == 1 && p.NodeIndex == 0 && p.NodeId == "B-id"), Is.True,
                "Time error must carry location.\n" + DescribeProblems(playback));
            Assert.That(playback.Problems.Any(p => p.IsError && p.TrackIndex == 0 && p.NodeIndex == 1 && p.NodeId == "C-id" && p.Message.Contains("重叠")), Is.True,
                "Overlap error must carry location.\n" + DescribeProblems(playback));
        }

        [Test]
        public void Compile_RuntimeFactoryFaults_DisableOnlyThoseNodes_GoodSiblingStillPlays()
        {
            var ok = Probe("A", 0f, 1f);
            var throwing = Probe("T", 0f, 1f);
            throwing.throwOnCreate = true;
            var nullReturn = Probe("N", 0f, 1f);
            nullReturn.returnNullRuntime = true;
            TrackWith(ok);
            TrackWith(throwing);
            TrackWith(nullReturn);

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasBlockingErrors, Is.False, "节点局部 CreateRuntime 失败不阻塞其余节点。\n" + DescribeProblems(playback));
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(2));
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("T-id")), Is.True);
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("N-id")), Is.True);
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("A-id")), Is.False);
            Assert.That(ok.LastRuntime.DisposeCalls, Is.Zero, "The good sibling runtime stays alive.");
            Assert.That(playback.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                  p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                                  p.NodeId == "T-id" && p.Message.Contains("probe create boom")), Is.True,
                DescribeProblems(playback));
            Assert.That(playback.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                  p.TrackIndex == 2 && p.NodeIndex == 0 &&
                                                  p.NodeId == "N-id" && p.Message.Contains("null")), Is.True,
                DescribeProblems(playback));
            Assert.That(playback.Problems.Any(p => p.IsError && p.NodeId == "A-id"), Is.False,
                "A valid sibling must not be blamed.\n" + DescribeProblems(playback));

            // The good sibling still prepares and plays; the disabled nodes never enter.
            Assert.That(playback.Prepare(null), Is.True);
            Assert.That(playback.IsPrepared, Is.True, DescribeProblems(playback));
            playback.Advance(0.5f);
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(playback.FindNodeSlot("A-id")), Is.True);
            Assert.That(ok.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.TickCalls, Is.EqualTo(1));
            playback.Advance(0.5f);
            Assert.That(ok.LastRuntime.ExitCalls, Is.EqualTo(1));
        }

        [Test]
        public void PrepareThrows_DisablesThatNode_RecordsLocatedNodeError_AndGoodSiblingStillPlays()
        {
            var throwing = Probe("T", 0f, 1f);
            throwing.throwOnPrepare = true;
            var other = Probe("O", 0f, 1f);
            TrackWith(throwing);
            TrackWith(other);
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            var completed = playback.Prepare(null);
            Assert.That(completed, Is.True, "A synchronously throwing Prepare settles the preparation in the same call.");
            Assert.That(playback.IsPreparing, Is.False);
            Assert.That(playback.IsPrepared, Is.True, "Only the throwing node is disabled; the sibling is ready.");
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.IsNodeDisabled(playback.FindNodeSlot("T-id")), Is.True);
            Assert.That(playback.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                  p.NodeId == "T-id" && p.Message.Contains("probe prepare boom") &&
                                                  p.TrackIndex == 0 && p.NodeIndex == 0), Is.True, DescribeProblems(playback));
            Assert.That(throwing.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(other.LastRuntime.DisposeCalls, Is.Zero, "The good sibling runtime stays alive.");

            playback.Advance(0.5f);
            Assert.That(playback.ActiveCount, Is.EqualTo(1));
            Assert.That(other.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(other.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(throwing.LastRuntime.EnterCalls, Is.Zero);

            playback.Dispose();
            Assert.That(other.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(throwing.LastRuntime.DisposeCalls, Is.EqualTo(1), "Already-disabled runtime is not disposed twice.");
        }

        [Test]
        public void RuntimeHookFaults_DisableOnlyTheFaultingNode_RecordLocatedNodeError_AndDisposeIsSafe()
        {
            var tickThrow = Probe("T", 0f, 1f);
            tickThrow.throwOnTick = true;
            TrackWith(tickThrow);
            using (var playback = CompilePrepared(_asset))
            {
                playback.Advance(0.5f);
                Assert.That(playback.HasRuntimeError, Is.False, "节点异常只禁用该节点，不是全局运行期错误。");
                Assert.That(playback.HasBlockingErrors, Is.False);
                Assert.That(playback.HasErrors, Is.True);
                Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
                Assert.That(playback.ActiveCount, Is.Zero);
                var problem = playback.Problems.Last(p => p.IsError);
                Assert.That(problem.Scope, Is.EqualTo(ActProblemScope.Node));
                Assert.That(problem.BlocksPlayback, Is.False);
                Assert.That(problem.TrackIndex, Is.Zero);
                Assert.That(problem.NodeIndex, Is.Zero);
                Assert.That(problem.NodeId, Is.EqualTo("T-id"));
                Assert.That(problem.Message, Contains.Substring("OnTick"));
                Assert.That(problem.Message, Contains.Substring("probe tick boom"));

                // The disabled node is not evaluated again; it was exited once and disposed once on the fault path.
                var tickCalls = tickThrow.LastRuntime.TickCalls;
                playback.Advance(1f);
                Assert.That(tickThrow.LastRuntime.TickCalls, Is.EqualTo(tickCalls));
                Assert.That(tickThrow.LastRuntime.ExitCalls, Is.EqualTo(1), "The faulted active node is still exited once.");
                Assert.That(tickThrow.LastRuntime.DisposeCalls, Is.EqualTo(1));
                playback.Dispose();
                Assert.That(tickThrow.LastRuntime.DisposeCalls, Is.EqualTo(1), "Dispose is idempotent for a disabled node.");
            }

            ProbeLog.Clear();
            var enterThrow = Probe("E", 0f, 1f);
            enterThrow.throwOnEnter = true;
            _asset.tracks[0].nodes.Clear();
            _asset.tracks[0].nodes.Add(enterThrow);
            using (var playback = CompilePrepared(_asset))
            {
                playback.Advance(0.5f);
                Assert.That(playback.HasRuntimeError, Is.False);
                Assert.That(playback.HasBlockingErrors, Is.False);
                Assert.That(playback.ActiveCount, Is.Zero);
                Assert.That(playback.Problems.Last(p => p.IsError).Message, Contains.Substring("OnEnter"));
                Assert.That(enterThrow.LastRuntime.EnterCalls, Is.EqualTo(1));
                Assert.That(enterThrow.LastRuntime.TickCalls, Is.Zero, "A throwing OnEnter must not be ticked afterwards.");
                Assert.That(enterThrow.LastRuntime.ExitCalls, Is.EqualTo(1));
                Assert.That(enterThrow.LastRuntime.DisposeCalls, Is.EqualTo(1));
                playback.Dispose();
                Assert.That(enterThrow.LastRuntime.DisposeCalls, Is.EqualTo(1));
            }
        }

        // ---------------------------------------------------------------- 通道与固定步钩子

        [Test]
        public void PlaybackPass_HooksRunInContractOrder_WithActiveTicks_ThenAfterEvaluate()
        {
            var a = new PassProbeNode { id = "pass-a", tag = "P-A", start = 0f, length = 1f };
            var b = new PassProbeNode { id = "pass-b", tag = "P-B", start = 0.5f, length = 0.5f };
            TrackWith(a);
            TrackWith(b);
            using var playback = CompilePrepared(_asset);
            Assert.That(PassLog.Entries, Is.Empty, "Nothing evaluates during compile/prepare.");

            playback.Advance(0.6f);
            Assert.That(ProbeLog.Entries, Is.EqualTo(new[]
            {
                "P-A:enter@0/0",
                "P-A:tick@0.5/0.5", "P-A:eval@0.5/0", "P-B:eval@0.5/0",
                "P-B:enter@0.5/0",
                "P-A:tick@0.6/0.6", "P-B:tick@0.6/0.1",
                "P-A:eval@0.6/0", "P-B:eval@0.6/0"
            }), "Boundary settle tick → boundary pass flush (all session passes) → boundary enter → target ticks (canonical) → passes in registration order.");

            // Physics step: active node hooks in canonical order first, then passes.
            ProbeLog.Clear();
            playback.PhysicsStep(0.02f);
            Assert.That(ProbeLog.Entries, Is.EqualTo(new[]
            {
                "P-A:fixed@0.6/0.02", "P-B:fixed@0.6/0.02", "P-A:pfixed@0.6/0.02", "P-B:pfixed@0.6/0.02"
            }));
            Assert.That(a.LastPass.FixedStepCalls, Is.EqualTo(1));
            Assert.That(b.LastPass.FixedStepCalls, Is.EqualTo(1));

            // Rewind round: silent exit, node round reset, pass round reset, then passes flush round-start baseline at 0.
            ProbeLog.Clear();
            playback.RewindRound();
            Assert.That(ProbeLog.Entries, Is.EqualTo(new[]
            {
                "P-A:exit@0.6/0.6", "P-B:exit@0.6/0.1",
                "P-A:reset@0/0", "P-B:reset@0/0",
                "P-A:preset@0/0", "P-B:preset@0/0",
                "P-A:eval@0/0", "P-B:eval@0/0"
            }));
            Assert.That(a.LastPass.RoundResetCalls, Is.EqualTo(1));
            Assert.That(b.LastPass.RoundResetCalls, Is.EqualTo(1));
            Assert.That(a.LastPass.EvaluateCalls, Is.EqualTo(3), "0.5, 0.6 and the round-start flush.");

            // New round at t=0.2: only P-A (start 0) is active; P-B starts at 0.5 and must not be entered early.
            ProbeLog.Clear();
            playback.Advance(0.2f);
            Assert.That(ProbeLog.Entries, Is.EqualTo(new[]
            {
                "P-A:enter@0/0",
                "P-A:tick@0.2/0.2",
                "P-A:eval@0.2/0", "P-B:eval@0.2/0"
            }));
            Assert.That(PassLog.Entries.Count(e => e == "P-B:reset"), Is.EqualTo(1), "P-B was reset exactly once at the rewind.");

            // Stop at t=0.2: exit active node P-A in canonical order, final evaluation for Keep/Restore finalisation,
            // then dispose runtimes, then passes.
            ProbeLog.Clear();
            playback.Dispose();
            Assert.That(ProbeLog.Entries, Is.EqualTo(new[]
            {
                "P-A:exit@0.2/0.2",
                "P-A:eval@0.2/0", "P-B:eval@0.2/0",
                "P-A:dispose@0.2/0", "P-B:dispose@0.2/0",
                "P-A:pdispose@0.2/0", "P-B:pdispose@0.2/0"
            }));
            Assert.That(a.LastPass.DisposeCalls, Is.EqualTo(1));
            Assert.That(b.LastPass.DisposeCalls, Is.EqualTo(1));
        }

        [Test]
        public void PlaybackPass_RegistrationRules_AreEnforcedAndIdempotent()
        {
            var asset = ActAsset.CreateNew();
            try
            {
                var node = new PassProbeNode { id = "p", start = 0f, length = 1f };
                asset.tracks[0].nodes.Add(node);
                using var playback = ActPlayback.Compile(asset, Target, Runner, null);
                Assert.That(node.LastPass, Is.Not.Null);
                Assert.Throws<ArgumentNullException>(() => playback.AddPass(null));
                var second = new RecordingPass("extra");
                playback.AddPass(second);
                playback.AddPass(second);
                Assert.That(playback.Prepare(null), Is.True);
                Assert.That(playback.IsPrepared, Is.True);

                playback.Advance(0.5f);
                Assert.That(second.EvaluateCalls, Is.EqualTo(1));
                Assert.That(node.LastPass.EvaluateCalls, Is.EqualTo(1));

                // Registration after preparation started is rejected.
                Assert.Throws<InvalidOperationException>(() => playback.AddPass(new RecordingPass("late")));
                playback.Dispose();
                Assert.That(second.DisposeCalls, Is.EqualTo(1));
                Assert.Throws<ObjectDisposedException>(() => playback.AddPass(new RecordingPass("dead")));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void PhysicsStep_OnlyActiveNodesReceiveIt_AndItNeverAdvancesTimeline()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 1f, 1f);
            var c = Probe("C", 2f, 1f);
            TrackWith(a);
            TrackWith(b);
            TrackWith(c);
            using var playback = CompilePrepared(_asset);
            playback.Advance(0.5f);
            playback.PhysicsStep(0.02f);
            Assert.That(playback.Time, Is.EqualTo(0.5f), "PhysicsStep must not advance the main timeline.");
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.FixedStepCalls, Is.Zero);
            Assert.That(c.LastRuntime.FixedStepCalls, Is.Zero);
            Assert.That(a.LastRuntime.FixedStepTotal, Is.EqualTo(0.02f).Within(1e-6f));

            playback.Advance(0.75f); // 1.25 → B active
            playback.PhysicsStep(0.02f);
            playback.PhysicsStep(0.02f);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1), "Left interval: no more force steps.");
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));
            Assert.That(c.LastRuntime.FixedStepCalls, Is.Zero);

            // Non-positive dt is ignored; after dispose no hooks run.
            playback.PhysicsStep(0f);
            playback.PhysicsStep(-1f);
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));
            playback.Dispose();
            playback.PhysicsStep(0.02f);
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));
        }

        [Test]
        public void Compile_IsolatedSessionsOfSameAsset_DoNotShareRuntimeStateOrMutateAsset()
        {
            var a = Probe("A", 0f, 2f);
            TrackWith(a);
            using var first = CompilePrepared(_asset);
            using var second = CompilePrepared(_asset);
            Assert.That(a.CreateRuntimeCalls, Is.EqualTo(2), "Each session creates its own runtime.");
            Assert.That(first.ActiveCount, Is.Zero);

            first.Advance(1.5f);
            second.Advance(0.25f);
            Assert.That(first.ActiveCount, Is.EqualTo(1));
            Assert.That(second.ActiveCount, Is.EqualTo(1));
            Assert.That(Trace("enter"), Is.EqualTo(new[] { "A:enter@0/0", "A:enter@0/0" }),
                "Both sessions enter independently.");
            first.Dispose();
            Assert.That(second.Time, Is.EqualTo(0.25f), "Disposing one session must not affect the other.");
            second.Advance(0.25f);
            Assert.That(second.ActiveCount, Is.EqualTo(1));

            // Playing never mutates the shared Act data.
            Assert.That(_asset.tracks.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[0].nodes[0], Is.SameAs(a));
            Assert.That(a.id, Is.EqualTo("A-id"));
            Assert.That(a.start, Is.EqualTo(0f));
            Assert.That(a.length, Is.EqualTo(2f));
            Assert.That(a.LastRuntime, Is.Not.Null);
        }

        private static void AssertFloats(IList<float> actual, float[] expected, string context)
        {
            Assert.That(actual.Count, Is.EqualTo(expected.Length), context + ": count");
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1e-5f), context + " at index " + i);
            }
        }
    }
}
