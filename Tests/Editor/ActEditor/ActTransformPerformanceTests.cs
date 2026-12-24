using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 06 Transform 节点性能 / 零分配接缝（EditMode，Unity Editor Mono；真实内置 ActTransformNode + ActTransformChannels 路径）：
    ///  - 整条 Transform 路径（进入/退出边界、Restore、Keep latch、循环回绕、Seek 重建、Stop 结算）稳态 0 B 托管分配；
    ///  - 1000 个活跃 Transform 节点/帧稳态 Tick ≤ 0.5 ms 且 0 B。由于同空间同通道的活动区间重叠是 Error，
    ///    单个目标上最多 5 个 Transform 通道并行（Local/World Position、Local/World Euler、Local Scale），
    ///    因此 1000 活跃 = 200 个目标（= 200 个 Runner 场景）× 每目标 5 个独立通道节点，每帧推进全部 200 个会话。
    /// 原始测量数据写入 .scratch/act-editor-rebuild/evidence/06-perf-*.txt。
    /// </summary>
    [Category("ActPerformance")]
    public class ActTransformPerformanceTests : ActRuntimeTestBase
    {
        private const float PerfThresholdMs = 0.5f;
        private const int PerfWarmupTicks = 300;
        private const int PerfMeasuredTicks = 2000;

        private ActAsset _asset;
        private Transform _transform;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _transform = Target.transform;
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localRotation = Quaternion.identity;
            _transform.localScale = new Vector3(2f, 3f, 4f);
            Runner.SetAssetLoader(new ControlledAssetLoader { index = 9607 });
            ActTransformChannels.DiagnosticChannelWrites = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            ActTransformChannels.DiagnosticChannelWrites = 0;
        }

        // ---------------------------------------------------------------- 统计与证据

        private struct TimingStats
        {
            public double MeanMs;
            public double MedianMs;
            public double P95Ms;
            public double MinMs;
            public double MaxMs;
            public double StdDevMs;

            public static TimingStats From(double[] samplesMs)
            {
                var n = samplesMs.Length;
                var sorted = (double[])samplesMs.Clone();
                Array.Sort(sorted);
                var sum = 0.0;
                for (var i = 0; i < n; i++)
                {
                    sum += samplesMs[i];
                }

                var mean = sum / n;
                var variance = 0.0;
                for (var i = 0; i < n; i++)
                {
                    var d = samplesMs[i] - mean;
                    variance += d * d;
                }

                return new TimingStats
                {
                    MeanMs = mean,
                    MedianMs = sorted[n / 2],
                    P95Ms = sorted[Math.Min(n - 1, (int)(n * 0.95))],
                    MinMs = sorted[0],
                    MaxMs = sorted[n - 1],
                    StdDevMs = Math.Sqrt(variance / n)
                };
            }
        }

        private static string F(double value)
        {
            return value.ToString("0.000000", CultureInfo.InvariantCulture);
        }

        private static string EnvironmentBlock()
        {
            var builder = new StringBuilder();
            builder.AppendLine("Act 06 Transform-node performance / zero-allocation benchmark (real built-in nodes)");
            builder.AppendLine("Run (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("Unity: " + Application.unityVersion + " (" + Application.platform + ")");
            builder.AppendLine("CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", RAM " + SystemInfo.systemMemorySize + " MB");
            builder.AppendLine("Runtime: " + Environment.Version + " (Unity Editor Mono, EditMode test runner)");
            builder.AppendLine("Timer: System.Diagnostics.Stopwatch, Frequency=" + Stopwatch.Frequency + " ticks/s");
            builder.AppendLine("GC meter: GC.GetAllocatedBytesForCurrentThread()");
            builder.AppendLine("Threshold: steady tick mean & median <= " + F(PerfThresholdMs) + " ms; allocated bytes delta == 0");
            builder.AppendLine("Node: PowerCellStudio.Act.ActTransformNode (built-in) + ActTransformChannels ActPlaybackPass");
            return builder.ToString();
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT06 PERF] " + fileName);
            TestContext.Progress.WriteLine(content);
            try
            {
                var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var dir = Path.Combine(projectRoot, ".scratch", "act-editor-rebuild", "evidence");
                if (Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, fileName), content);
                }
            }
            catch (Exception exception)
            {
                TestContext.Progress.WriteLine("[ACT06 PERF] evidence file write skipped: " + exception.Message);
            }
        }

        private ActTrack Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private static ActTransformNode Transform(
            string id,
            ActTransformChannel channel,
            ActTransformSpace space,
            Vector3 from,
            Vector3 to,
            float start,
            float length,
            ActTransformEndBehavior end = ActTransformEndBehavior.Restore)
        {
            return new ActTransformNode
            {
                id = id,
                channel = channel,
                space = space,
                fromValue = from,
                toValue = to,
                start = start,
                length = length,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = end
            };
        }

        // ---------------------------------------------------------------- 整条 Transform 路径 0 B

        [Test]
        public void ZeroAllocation_TransformPath_SteadyBoundariesKeepRestoreLoopSeekAndStop()
        {
            // Duration 1.5s. Four independent channels (no same-space same-channel overlap):
            //   Track 0 Local Position:  A [0, 0.4)  Keep    0 -> 10 ; B [0.4, 1.2) Restore 20 -> 40 (endpoint-adjacent)
            //   Track 1 Local Euler:     [0.2, 1.0) Keep    0 -> (90,0,0)
            //   Track 2 Local Scale:     [0.3, 0.8) Restore (1,1,1) -> (3,3,3)
            //   Track 3 World Position:  [0.5, 1.5) Keep    0 -> (50,0,0)
            Track(
                Transform("pos-a", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                    new Vector3(10f, 0f, 0f), 0f, 0.4f, ActTransformEndBehavior.Keep),
                Transform("pos-b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                    new Vector3(40f, 0f, 0f), 0.4f, 0.8f, ActTransformEndBehavior.Restore));
            Track(Transform("euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(90f, 0f, 0f), 0.2f, 0.8f, ActTransformEndBehavior.Keep));
            Track(Transform("scale", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(3f, 3f, 3f), 0.3f, 0.5f, ActTransformEndBehavior.Restore));
            Track(Transform("world-pos", ActTransformChannel.Position, ActTransformSpace.World, new Vector3(0f, 0f, 0f),
                new Vector3(50f, 0f, 0f), 0.5f, 1f, ActTransformEndBehavior.Keep));
            Assert.That(_asset.Duration, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(ActValidator.Validate(_asset, Target).FindAll(p => p.IsError).Count, Is.EqualTo(0),
                DescribeProblems(ActValidator.Validate(_asset, Target)));

            // Warm-up: 2 complete lifecycles including loop rewind, Seek rebuild, Keep/Restore settlement and Stop.
            for (var round = 0; round < 2; round++)
            {
                Runner.Loop = true;
                Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
                Runner.Tick(0.1f);
                Runner.Tick(0.9f);
                Runner.Seek(0.7f);
                Runner.Seek(0.15f);
                Runner.Tick(0.5f);
                Runner.Stop();
                _transform.localPosition = new Vector3(1f, 2f, 3f);
                _transform.localEulerAngles = Vector3.zero;
                _transform.localScale = new Vector3(2f, 3f, 4f);
            }

            // Measured phase: one Play, then every Transform hot-path activity without Play/compile overhead.
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0f); // enter the node starting at 0 (not measured)
            var writesBefore = ActTransformChannels.DiagnosticChannelWrites;
            var before = GC.GetAllocatedBytesForCurrentThread();
            Runner.Tick(0.1f);        // t=0.1 (LocalPosition A active)
            Runner.Tick(0.1f);        // t=0.2: enter Euler (Keep)
            Runner.Tick(0.1f);        // t=0.3: enter Scale (Restore)
            Runner.Tick(0.1f);        // t=0.4: A ends Keep latch at 10; B enters (Restore) at 20
            Runner.Tick(0.1f);        // t=0.5: enter World Position (Keep)
            Runner.Tick(0.5f);        // t=1.0: Scale ended at 0.8 (Restore -> baseline); Euler ends Keep (latched 90)
            Runner.Tick(0.1f);        // t=1.1
            Runner.Tick(0.2f);        // t=1.3: B ended at 1.2 (Restore -> baseline); World Position keeps 50
            Runner.Tick(0.2f);        // t=1.5: World Position ends Keep (50); round end -> RewindRound -> baselines
            Runner.Tick(0.25f);       // round 2 t=0.25: LocalPosition A active; Euler active
            Runner.Seek(1.1f);        // silent rebuild with Keep prefix
            Runner.Seek(0.35f);       // backward rebuild
            Runner.Seek(1.5f);        // seek to end (all Restore/Keep settle)
            Runner.Seek(0f);          // seek to 0: enters A (u=0)
            Runner.Tick(0.4f);        // cross A end inside round 2: A Keep latches 10, B enters at 0
            Runner.Tick(1.1f);        // 0.4 + 1.1 = 1.5 -> round end -> rewind to 0
            Runner.Tick(0.2f);        // round 3 t=0.2: A active u=0.5 -> 5; Euler entered at u=0 -> 0
            Runner.Stop();            // stop mid-round: active Keep nodes retain their current values; baseline untouched
            var after = GC.GetAllocatedBytesForCurrentThread();
            var allocated = after - before;
            var writes = ActTransformChannels.DiagnosticChannelWrites - writesBefore;
            var endState = Runner.State;
            var endPosition = _transform.localPosition;
            var endEuler = _transform.localEulerAngles;
            var endScale = _transform.localScale;

            Assert.That(endState, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(writes, Is.GreaterThan(0), "Transform channel writes must have happened during the measured window.");
            AssertVector(endPosition, new Vector3(5f, 0f, 0f), 1e-3f,
                "Stop at round 3 t=0.2: A (active Keep) holds its current u=0.5 value 5.");
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.x, 0f)), Is.LessThanOrEqualTo(0.1f),
                "Stop at round 3 t=0.2: Euler (active Keep, entered at 0.2) holds u=0 -> 0.");
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.y, 0f)), Is.LessThanOrEqualTo(0.1f));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.z, 0f)), Is.LessThanOrEqualTo(0.1f));
            AssertVector(endScale, new Vector3(2f, 3f, 4f), 1e-3f, "Scale was restored to its session baseline when it ended at 0.8.");

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: complete real Transform path through Runner: Play -> steady ticks -> enter/exit boundaries (Keep latch + Restore baseline on four independent channels)");
            report.AppendLine("  -> Loop rewind -> Seek rebuilds -> Stop settlement");
            report.AppendLine("Nodes: LocalPosition A [0,0.4) Keep 0->10 + B [0.4,1.2) Restore 20->40; LocalEuler [0.2,1.0) Keep 0->90; LocalScale [0.3,0.8) Restore 1->3; WorldPosition [0.5,1.5) Keep 0->50; duration 1.5s");
            report.AppendLine("Warm-up: 2 complete Play/Tick/Seek/loop/Stop lifecycles before measuring");
            report.AppendLine("Measured: 19 Runner.Tick calls crossing enters/ends, Keep latches, Restore baselines, loop rewinds; 4x Seek rebuild; Stop");
            report.AppendLine("Transform channel writes during measured window: " + writes);
            report.AppendLine("End state: " + endState + ", localPosition=" + endPosition.ToString("0.###", CultureInfo.InvariantCulture) +
                              ", localEuler=" + endEuler.ToString("0.###", CultureInfo.InvariantCulture) +
                              ", localScale=" + endScale.ToString("0.###", CultureInfo.InvariantCulture));
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("RESULT: " + (allocated == 0 ? "PASS" : "FAIL"));
            WriteEvidence("06-perf-zero-gc-transform-runner.txt", report.ToString());

            Assert.That(allocated, Is.EqualTo(0),
                "The real Transform path (ticks, boundaries, Restore/Keep, loop, Seek, Stop) must not allocate managed memory.");
        }

        private static void AssertVector(Vector3 actual, Vector3 expected, float tolerance, string context)
        {
            Assert.That(actual.x, Is.EqualTo(expected.x).Within(tolerance), context + ": x (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.y, Is.EqualTo(expected.y).Within(tolerance), context + ": y (actual " + actual + ", expected " + expected + ")");
            Assert.That(actual.z, Is.EqualTo(expected.z).Within(tolerance), context + ": z (actual " + actual + ", expected " + expected + ")");
        }

        // ---------------------------------------------------------------- 1000 活跃 Transform 节点

        [Test]
        public void Perf_1000ActiveTransformNodes_Across200Targets_UnderHalfMillisecond_ZeroAlloc()
        {
            const int targets = 200;
            const int nodesPerTarget = 5;
            const float duration = 1000f;

            // One node per independent Transform channel (same-space same-channel overlap is an Error, so 5 is the
            // maximum concurrent Transform node count on one target). 200 targets x 5 channels = 1000 active nodes.
            Track(Transform("lp", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(10f, 20f, 30f), 0f, duration));
            Track(Transform("wp", ActTransformChannel.Position, ActTransformSpace.World, new Vector3(100f, 0f, 0f),
                new Vector3(200f, 0f, 0f), 0f, duration));
            Track(Transform("le", ActTransformChannel.EulerRotation, ActTransformSpace.Local, new Vector3(0f, 0f, 0f),
                new Vector3(90f, 0f, 0f), 0f, duration));
            Track(Transform("we", ActTransformChannel.EulerRotation, ActTransformSpace.World, new Vector3(0f, 0f, 0f),
                new Vector3(0f, 180f, 0f), 0f, duration));
            Track(Transform("ls", ActTransformChannel.Scale, ActTransformSpace.Local, new Vector3(1f, 1f, 1f),
                new Vector3(3f, 3f, 3f), 0f, duration));
            Assert.That(ActValidator.Validate(_asset, Target).FindAll(p => p.IsError).Count, Is.EqualTo(0),
                DescribeProblems(ActValidator.Validate(_asset, Target)));

            var playbacks = new ActPlayback[targets];
            var targetObjects = new GameObject[targets];
            try
            {
                for (var i = 0; i < targets; i++)
                {
                    targetObjects[i] = NewGameObject("Act06_PerfTarget_" + i);
                    targetObjects[i].transform.localPosition = new Vector3(1f, 2f, 3f);
                    targetObjects[i].transform.localRotation = Quaternion.identity;
                    targetObjects[i].transform.localScale = new Vector3(2f, 3f, 4f);
                    playbacks[i] = ActPlayback.Compile(_asset, targetObjects[i], null, null);
                    Assert.That(playbacks[i].HasErrors, Is.False, "Target " + i + ": " + DescribeProblems(playbacks[i].Problems));
                    Assert.That(playbacks[i].Prepare(null), Is.True);
                }

                // Warm-up frames: advance every session once per frame (1000 active nodes per frame).
                for (var frame = 0; frame < PerfWarmupTicks; frame++)
                {
                    for (var i = 0; i < targets; i++)
                    {
                        playbacks[i].Advance(0.001f);
                    }
                }

                var activeNodes = 0;
                for (var i = 0; i < targets; i++)
                {
                    activeNodes += playbacks[i].ActiveCount;
                }

                Assert.That(activeNodes, Is.EqualTo(targets * nodesPerTarget), "All 1000 Transform nodes must be active.");
                var finalTime = playbacks[0].Time;
                Assert.That(finalTime, Is.EqualTo(PerfWarmupTicks * 0.001f).Within(1e-4f));

                var samples = new double[PerfMeasuredTicks];
                var writesBefore = ActTransformChannels.DiagnosticChannelWrites;
                var gcBefore = GC.GetAllocatedBytesForCurrentThread();
                var startTimestamp = Stopwatch.GetTimestamp();
                for (var frame = 0; frame < PerfMeasuredTicks; frame++)
                {
                    var a = Stopwatch.GetTimestamp();
                    for (var i = 0; i < targets; i++)
                    {
                        playbacks[i].Advance(0.001f);
                    }

                    var b = Stopwatch.GetTimestamp();
                    samples[frame] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var endTimestamp = Stopwatch.GetTimestamp();
                var gcAfter = GC.GetAllocatedBytesForCurrentThread();
                var writes = ActTransformChannels.DiagnosticChannelWrites - writesBefore;
                var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
                var stats = TimingStats.From(samples);
                var allocated = gcAfter - gcBefore;
                var time = playbacks[0].Time;

                // Independent hand calculation at the final time. Channel order: LocalPos -> WorldPos (wins), LocalEuler
                // -> WorldEuler (wins), LocalScale. All targets have their own baseline for Restore; values are absolute.
                var u = (double)time / duration;
                var expectedPosition = new Vector3(100f + 100f * (float)u, 0f, 0f);
                var expectedEulerY = 180f * (float)u;
                var expectedScale = 1f + 2f * (float)u;
                var maxPositionError = 0f;
                var maxEulerError = 0f;
                var maxScaleError = 0f;
                var activeAtEnd = 0;
                for (var i = 0; i < targets; i++)
                {
                    activeAtEnd += playbacks[i].ActiveCount;
                    var t = targetObjects[i].transform;
                    maxPositionError = Mathf.Max(maxPositionError, (t.position - expectedPosition).magnitude);
                    maxEulerError = Mathf.Max(maxEulerError, Mathf.Abs(Mathf.DeltaAngle(t.eulerAngles.y, expectedEulerY)));
                    maxScaleError = Mathf.Max(maxScaleError,
                        Mathf.Max(Mathf.Abs(t.localScale.x - expectedScale), Mathf.Abs(t.localScale.z - expectedScale)));
                }

                var report = new StringBuilder(EnvironmentBlock());
                report.AppendLine();
                report.AppendLine("Scenario: per-frame steady state over 200 independent Runner targets, each with 5 real ActTransformNode channels active => 1000 active Transform nodes/frame");
                report.AppendLine("Construction: 5 tracks x 1 node each on ActAsset: LocalPos 0->(10,20,30), WorldPos (100,0,0)->(200,0,0), LocalEuler 0->(90,0,0), WorldEuler 0->(0,180,0), LocalScale (1,1,1)->(3,3,3); all [0,1000)s Restore;");
                report.AppendLine("  200 target GameObjects (baseline pos (1,2,3), euler 0, scale (2,3,4)); 200 ActPlayback sessions compiled once and prepared; one frame = Advance(0.001s) on every session");
                report.AppendLine("Why 200 targets: same-space same-channel active intervals may not overlap (validation Error), so one target holds at most 5 concurrent Transform nodes (one per independent channel).");
                report.AppendLine("Engine path: ActPlayback.Advance(dt) -> 5 active runtimes (empty OnTick) -> ActTransformChannels.OnAfterEvaluate -> 5 channel writes (LocalPos, WorldPos, LocalEuler, WorldEuler, LocalScale)");
                report.AppendLine("Warm-up frames: " + PerfWarmupTicks + "; measured frames: " + PerfMeasuredTicks + ", dt=0.001s, final time " + F(time) + "s, active nodes=" + activeAtEnd);
                report.AppendLine("Transform channel writes in measured window: " + writes + " (expected 1000 nodes x " + PerfMeasuredTicks + " frames = " + (1000L * PerfMeasuredTicks) + ")");
                report.AppendLine("Independent hand-computed expected values at t=" + F(time) + "s: position=" + expectedPosition.ToString("0.###", CultureInfo.InvariantCulture) +
                                  ", eulerY=" + expectedEulerY.ToString("0.###", CultureInfo.InvariantCulture) + ", scale=" + expectedScale.ToString("0.###", CultureInfo.InvariantCulture));
                report.AppendLine("Max abs error across 200 targets: position=" + maxPositionError.ToString("0.000000", CultureInfo.InvariantCulture) +
                                  ", eulerY(deg)=" + maxEulerError.ToString("0.000000", CultureInfo.InvariantCulture) +
                                  ", scale=" + maxScaleError.ToString("0.000000", CultureInfo.InvariantCulture));
                report.AppendLine("GC allocated bytes delta: " + allocated + " B");
                report.AppendLine("Per-frame ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                                  " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
                report.AppendLine("Stopwatch wall total for measured loop: " + F(elapsedMs) + " ms (" + F(elapsedMs / PerfMeasuredTicks) + " ms/frame incl. timing overhead)");
                var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
                report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
                WriteEvidence("06-perf-1000-active-transform.txt", report.ToString());

                Assert.That(activeAtEnd, Is.EqualTo(1000));
                Assert.That(writes, Is.EqualTo(1000L * PerfMeasuredTicks),
                    "Each active Transform node writes its channel exactly once per frame (no duplicate writes; Restore nodes are still active).");
                Assert.That(maxPositionError, Is.LessThan(0.02f), "Position values must match the independent hand calculation (channel order: WorldPos wins).");
                Assert.That(maxEulerError, Is.LessThan(0.1f), "Euler values must match the independent hand calculation (channel order: WorldEuler wins).");
                Assert.That(maxScaleError, Is.LessThan(0.002f), "Scale values must match the independent hand calculation.");
                Assert.That(allocated, Is.EqualTo(0), "1000-active steady Transform Tick must not allocate managed memory.");
                Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "mean per-frame time must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
                Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "median per-frame time must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
            }
            finally
            {
                for (var i = 0; i < playbacks.Length; i++)
                {
                    playbacks[i]?.Dispose();
                }
            }
        }
    }
}
