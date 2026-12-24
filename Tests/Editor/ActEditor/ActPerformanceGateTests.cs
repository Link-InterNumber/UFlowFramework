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
    /// Ticket 11 统一性能硬门槛（EditMode，Unity Editor Mono；真实内置节点路径）：
    ///  - 1000 个活跃节点/帧的混合典型负载：800 个 ActNumericPropertyNode（32 通道 Add/Override/Multiply 混合）
    ///    + 200 个 ActTransformNode（40 个目标 × 5 个独立通道），稳态 Tick ≤ 0.5 ms 且 0 B；
    ///  - 混合代表路径（数值混合 + Transform 通道 + 事件键）的进入/退出/Keep/Restore/循环/Seek/Stop 全程 0 B；
    ///  - 稀疏性与纯内核数字由既有 04/05/06/07 基准在同一次 ActPerformance 运行中重测并汇总到 11-performance.txt。
    /// 原始数据写入 .scratch/act-editor-rebuild/evidence/11-perf-gate-*.txt。
    /// 口径（ticket 11 人类裁决）：「引擎 Evaluate 成本不计入 0.5 ms 指标」——纯内核/数值/Transform 路径按本文件严格门禁；
    /// 动画节点只按 0 B + 正确性 + Act/纯引擎基线比 ≤ 2× 报告（见 ActAnimationPerformanceTests）。
    /// </summary>
    [Category("ActPerformance")]
    public class ActPerformanceGateTests : ActRuntimeTestBase
    {
        private const float PerfThresholdMs = 0.5f;
        private const int PerfWarmupFrames = 300;
        private const int PerfMeasuredFrames = 2000;
        private const int MixedNumericNodes = 800;
        private const int MixedNumericChannels = 32;
        private const int MixedTransformTargets = 40; // 1 main target + 39 extra targets, 5 channels each => 200 Transform nodes
        private const int MixedTransformChannels = 5;
        private const float PerfDuration = 1000f;

        private ActAsset _asset;
        private ActNumericPerfTarget _perfTarget;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _perfTarget = Target.AddComponent<ActNumericPerfTarget>();
            _perfTarget.SetAll(5f);
            Runner.SetAssetLoader(new ControlledAssetLoader { index = 11110 });
            ActNumericMixer.DiagnosticTargetWrites = 0;
            ActTransformChannels.DiagnosticChannelWrites = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            ActNumericMixer.DiagnosticTargetWrites = 0;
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
            builder.AppendLine("Act 11 unified performance gate (EditMode, Unity Editor Mono, real built-in nodes)");
            builder.AppendLine("Run (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("MachineName: " + Environment.MachineName);
            builder.AppendLine("Unity: " + Application.unityVersion + " (" + Application.platform + ")");
            builder.AppendLine("CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", RAM " + SystemInfo.systemMemorySize + " MB");
            builder.AppendLine("Runtime: " + Environment.Version + " (Unity Editor Mono, EditMode test runner)");
            builder.AppendLine("Timer: System.Diagnostics.Stopwatch, Frequency=" + Stopwatch.Frequency + " ticks/s");
            builder.AppendLine("GC meter: GC.GetAllocatedBytesForCurrentThread()");
            builder.AppendLine("Threshold: steady tick mean & median <= " + F(PerfThresholdMs) + " ms; allocated bytes delta == 0");
            builder.AppendLine("Ruling (ticket 11): Unity Animator/Playables engine Evaluate cost is excluded from the pure-kernel 0.5 ms budget;");
            builder.AppendLine("  this gate covers the pure-kernel numeric/Transform/event paths only. Animation is gated separately on 0 B + correctness + act/raw <= 2.0x.");
            return builder.ToString();
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT11 PERF] " + fileName);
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
                TestContext.Progress.WriteLine("[ACT11 PERF] evidence file write skipped: " + exception.Message);
            }
        }

        // ---------------------------------------------------------------- 构造

        private static ActTrack AddGateTrack(ActAsset asset, params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            asset.tracks.Add(track);
            return track;
        }

        private static ActNumericPropertyNode Numeric(string id, string field, double from, double to, float start,
            float length, ActNumericBlendMode blend, ActNumericEndBehavior end, string componentType)
        {
            return new ActNumericPropertyNode
            {
                id = id,
                componentTypeName = componentType,
                fieldName = field,
                fromValue = from,
                toValue = to,
                start = start,
                length = length,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                blendMode = blend,
                endBehavior = end
            };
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

        private static void ResetTransform(Transform transform, bool baseline)
        {
            transform.localPosition = baseline ? new Vector3(1f, 2f, 3f) : Vector3.zero;
            transform.localRotation = Quaternion.identity;
            transform.localScale = baseline ? new Vector3(2f, 3f, 4f) : Vector3.one;
        }

        private static void AddFiveChannels(ActAsset asset, string prefix)
        {
            // One node per independent Transform channel (same-space same-channel overlap is a validation Error, so
            // 5 concurrent Transform nodes is the maximum on one target).
            AddGateTrack(asset, Transform(prefix + "-lp", ActTransformChannel.Position, ActTransformSpace.Local,
                new Vector3(0f, 0f, 0f), new Vector3(10f, 20f, 30f), 0f, PerfDuration));
            AddGateTrack(asset, Transform(prefix + "-wp", ActTransformChannel.Position, ActTransformSpace.World,
                new Vector3(100f, 0f, 0f), new Vector3(200f, 0f, 0f), 0f, PerfDuration));
            AddGateTrack(asset, Transform(prefix + "-le", ActTransformChannel.EulerRotation, ActTransformSpace.Local,
                new Vector3(0f, 0f, 0f), new Vector3(90f, 0f, 0f), 0f, PerfDuration));
            AddGateTrack(asset, Transform(prefix + "-we", ActTransformChannel.EulerRotation, ActTransformSpace.World,
                new Vector3(0f, 0f, 0f), new Vector3(0f, 180f, 0f), 0f, PerfDuration));
            AddGateTrack(asset, Transform(prefix + "-ls", ActTransformChannel.Scale, ActTransformSpace.Local,
                new Vector3(1f, 1f, 1f), new Vector3(3f, 3f, 3f), 0f, PerfDuration));
        }

        private static double MixedNumericExpected(int channel, double u)
        {
            // Independent hand calculation for one channel: baseline 5.0, then 800 blends in canonical track order.
            var expected = 5.0;
            for (var i = 0; i < MixedNumericNodes; i++)
            {
                if (i % MixedNumericChannels != channel)
                {
                    continue;
                }

                var blend = i % 3 == 0
                    ? ActNumericBlendMode.Add
                    : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
                double from, to;
                if (blend == ActNumericBlendMode.Add)
                {
                    from = 0.0;
                    to = 1.0;
                }
                else if (blend == ActNumericBlendMode.Override)
                {
                    from = 0.0;
                    to = 10.0;
                }
                else
                {
                    from = 1.0;
                    to = 1.01;
                }

                var value = from + (to - from) * u;
                if (blend == ActNumericBlendMode.Add)
                {
                    expected += value;
                }
                else if (blend == ActNumericBlendMode.Override)
                {
                    expected = value;
                }
                else
                {
                    expected *= value;
                }
            }

            return expected;
        }

        // ---------------------------------------------------------------- 1000 活跃混合典型负载

        [Test]
        public void Gate_1000ActiveMixedNumericAndTransform_SteadyTick_UnderHalfMillisecond_ZeroAlloc()
        {
            // 800 numeric property nodes across 32 float channels (Add/Override/Multiply, all Restore, [0,1000)s).
            for (var i = 0; i < MixedNumericNodes; i++)
            {
                var channel = i % MixedNumericChannels;
                var blend = i % 3 == 0
                    ? ActNumericBlendMode.Add
                    : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
                double from, to;
                if (blend == ActNumericBlendMode.Add)
                {
                    from = 0.0;
                    to = 1.0;
                }
                else if (blend == ActNumericBlendMode.Override)
                {
                    from = 0.0;
                    to = 10.0;
                }
                else
                {
                    from = 1.0;
                    to = 1.01;
                }

                AddGateTrack(_asset, Numeric("n-" + i, ActNumericPerfTarget.FieldNames[channel], from, to, 0f,
                    PerfDuration, blend, ActNumericEndBehavior.Restore, typeof(ActNumericPerfTarget).AssemblyQualifiedName));
            }

            // 5 real Transform channels on the same main target/session => the main session mixes both evaluation paths.
            AddFiveChannels(_asset, "main");
            Assert.That(_asset.tracks.Count, Is.EqualTo(MixedNumericNodes + MixedTransformChannels));
            Assert.That(ActValidator.Validate(_asset, Target).FindAll(p => p.IsError).Count, Is.EqualTo(0),
                DescribeProblems(ActValidator.Validate(_asset, Target)));

            // A second asset with only the 5 Transform channels is compiled for 39 extra targets (5 nodes each).
            var transformOnly = ActAsset.CreateNew();
            transformOnly.tracks.Clear();
            AddFiveChannels(transformOnly, "extra");

            ResetTransform(Target.transform, true);
            _perfTarget.SetAll(5f);

            var extraCount = MixedTransformTargets - 1;
            var extraTargets = new GameObject[extraCount];
            var extraPlaybacks = new ActPlayback[extraCount];
            ActPlayback main = null;
            try
            {
                main = ActPlayback.Compile(_asset, Target, Runner, null);
                Assert.That(main.HasErrors, Is.False, DescribeProblems(main));
                Assert.That(main.Prepare(null), Is.True);
                Assert.That(main.NodeCount, Is.EqualTo(MixedNumericNodes + MixedTransformChannels));

                for (var i = 0; i < extraCount; i++)
                {
                    extraTargets[i] = NewGameObject("Act11_MixedTarget_" + (i + 1));
                    ResetTransform(extraTargets[i].transform, true);
                    extraPlaybacks[i] = ActPlayback.Compile(transformOnly, extraTargets[i], null, null);
                    Assert.That(extraPlaybacks[i].HasErrors, Is.False, "Extra target " + i + ": " + DescribeProblems(extraPlaybacks[i]));
                    Assert.That(extraPlaybacks[i].Prepare(null), Is.True);
                }

                // Warm-up: 300 frames of the whole 1000-node mix (enters everything at t=0, then steady).
                for (var frame = 0; frame < PerfWarmupFrames; frame++)
                {
                    main.Advance(0.001f);
                    for (var i = 0; i < extraCount; i++)
                    {
                        extraPlaybacks[i].Advance(0.001f);
                    }
                }

                var activeNodes = main.ActiveCount;
                for (var i = 0; i < extraCount; i++)
                {
                    activeNodes += extraPlaybacks[i].ActiveCount;
                }

                Assert.That(activeNodes, Is.EqualTo(MixedNumericNodes + MixedTransformTargets * MixedTransformChannels),
                    "800 numeric + 200 Transform nodes must all be active during the measured window.");
                Assert.That(main.ActiveCount, Is.EqualTo(MixedNumericNodes + MixedTransformChannels));

                // Measured: 2000 frames, one Stopwatch sample per whole frame across all 41 sessions.
                var samples = new double[PerfMeasuredFrames];
                var numericWritesBefore = ActNumericMixer.DiagnosticTargetWrites;
                var transformWritesBefore = ActTransformChannels.DiagnosticChannelWrites;
                var gcBefore = GC.GetAllocatedBytesForCurrentThread();
                var startTimestamp = Stopwatch.GetTimestamp();
                for (var frame = 0; frame < PerfMeasuredFrames; frame++)
                {
                    var a = Stopwatch.GetTimestamp();
                    main.Advance(0.001f);
                    for (var i = 0; i < extraCount; i++)
                    {
                        extraPlaybacks[i].Advance(0.001f);
                    }

                    var b = Stopwatch.GetTimestamp();
                    samples[frame] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var endTimestamp = Stopwatch.GetTimestamp();
                var gcAfter = GC.GetAllocatedBytesForCurrentThread();
                var numericWrites = ActNumericMixer.DiagnosticTargetWrites - numericWritesBefore;
                var transformWrites = ActTransformChannels.DiagnosticChannelWrites - transformWritesBefore;
                var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
                var stats = TimingStats.From(samples);
                var allocated = gcAfter - gcBefore;
                var finalTime = main.Time;

                // Independent hand calculation at the final time.
                var u = (double)finalTime / PerfDuration;
                var maxNumericError = 0.0;
                var worstChannel = -1;
                for (var c = 0; c < MixedNumericChannels; c++)
                {
                    var error = Math.Abs(_perfTarget.Get(c) - MixedNumericExpected(c, u));
                    if (error > maxNumericError)
                    {
                        maxNumericError = error;
                        worstChannel = c;
                    }
                }

                var expectedPosition = new Vector3(100f + 100f * (float)u, 0f, 0f);
                var expectedEulerY = 180f * (float)u;
                var expectedScale = 1f + 2f * (float)u;
                var maxPositionError = 0f;
                var maxEulerError = 0f;
                var maxScaleError = 0f;
                for (var i = -1; i < extraCount; i++)
                {
                    var t = i < 0 ? Target.transform : extraTargets[i].transform;
                    maxPositionError = Mathf.Max(maxPositionError, (t.position - expectedPosition).magnitude);
                    maxEulerError = Mathf.Max(maxEulerError, Mathf.Abs(Mathf.DeltaAngle(t.eulerAngles.y, expectedEulerY)));
                    maxScaleError = Mathf.Max(maxScaleError,
                        Mathf.Max(Mathf.Abs(t.localScale.x - expectedScale), Mathf.Abs(t.localScale.z - expectedScale)));
                }

                var report = new StringBuilder(EnvironmentBlock());
                report.AppendLine();
                report.AppendLine("Scenario: unified gate — one frame advances 41 ActPlayback sessions totalling 1000 active real built-in nodes");
                report.AppendLine("Composition: 800 x ActNumericPropertyNode on ActNumericPerfTarget f0..f31 (25 nodes/channel; Add(0->1) / Override(0->10) / Multiply(1->1.01) cycling in track order; all Restore, [0,1000)s)");
                report.AppendLine("           + 200 x ActTransformNode = 40 targets x 5 independent channels (LocalPos 0->(10,20,30), WorldPos (100,0,0)->(200,0,0), LocalEuler 0->(90,0,0), WorldEuler 0->(0,180,0), LocalScale (1,1,1)->(3,3,3); all [0,1000)s Restore)");
                report.AppendLine("           main session (Target) = 800 numeric + 5 Transform = 805 active; 39 extra sessions x 5 Transform = 195 active.");
                report.AppendLine("Engine path: ActPlayback.Advance(dt) -> active runtimes -> ActNumericMixer / ActTransformChannels OnAfterEvaluate -> composed field/channel writes (compiled accessors, linear curves)");
                report.AppendLine("Warm-up frames: " + PerfWarmupFrames + "; measured frames: " + PerfMeasuredFrames + "; dt=0.001s; final time=" + F(finalTime) + "s; active nodes/frame=" + activeNodes);
                report.AppendLine("Numeric target writes in measured window: " + numericWrites + " (expected " + ((long)MixedNumericChannels * PerfMeasuredFrames) + " = 32 channels x 2000 frames)");
                report.AppendLine("Transform channel writes in measured window: " + transformWrites + " (expected " + ((long)(MixedTransformTargets * MixedTransformChannels) * PerfMeasuredFrames) + " = 200 nodes x 2000 frames)");
                report.AppendLine("Independent hand-computed numeric values at t=" + F(finalTime) + ": max abs error=" + maxNumericError.ToString("0.000000", CultureInfo.InvariantCulture) + " (channel " + worstChannel + ")");
                report.AppendLine("Max abs error across 40 transform targets: position=" + maxPositionError.ToString("0.000000", CultureInfo.InvariantCulture) +
                                  ", eulerY(deg)=" + maxEulerError.ToString("0.000000", CultureInfo.InvariantCulture) +
                                  ", scale=" + maxScaleError.ToString("0.000000", CultureInfo.InvariantCulture));
                report.AppendLine("GC allocated bytes delta: " + allocated + " B");
                report.AppendLine("Per-frame ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                                  " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
                report.AppendLine("Stopwatch wall total for measured loop: " + F(elapsedMs) + " ms (" + F(elapsedMs / PerfMeasuredFrames) + " ms/frame incl. timing overhead)");
                var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
                report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
                WriteEvidence("11-perf-gate-mixed-1000.txt", report.ToString());

                Assert.That(activeNodes, Is.EqualTo(1000));
                Assert.That(numericWrites, Is.EqualTo((long)MixedNumericChannels * PerfMeasuredFrames),
                    "Each tick writes every touched numeric channel exactly once.");
                Assert.That(transformWrites, Is.EqualTo((long)(MixedTransformTargets * MixedTransformChannels) * PerfMeasuredFrames),
                    "Each active Transform node writes its channel once per frame (no duplicate writes).");
                Assert.That(maxNumericError, Is.LessThan(1e-2), "Composed numeric values must match the independent hand calculation (channel " + worstChannel + ").");
                Assert.That(maxPositionError, Is.LessThan(0.02f), "World-position value must match the hand calculation (WorldPos wins).");
                Assert.That(maxEulerError, Is.LessThan(0.1f), "World Euler Y must match the hand calculation.");
                Assert.That(maxScaleError, Is.LessThan(0.002f), "Local scale must match the hand calculation.");
                Assert.That(allocated, Is.EqualTo(0), "1000-active mixed numeric+Transform steady frame must not allocate managed memory.");
                Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "mean mixed frame must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
                Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "median mixed frame must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
            }
            finally
            {
                main?.Dispose();
                for (var i = 0; i < extraPlaybacks.Length; i++)
                {
                    extraPlaybacks[i]?.Dispose();
                }

                UnityEngine.Object.DestroyImmediate(transformOnly);
            }
        }

        // ---------------------------------------------------------------- 混合代表路径 0 B

        [Test]
        public void Gate_MixedNumericTransformAndEvents_SteadyBoundariesKeepRestoreLoopSeekAndStop_ZeroAllocation()
        {
            var numericTarget = Target.AddComponent<ActNumericTestTarget>();
            numericTarget.ResetValues();
            ResetTransform(Target.transform, true);

            // Transform: 4 independent tracks; LocalPosition has endpoint-adjacent Keep -> Restore hand-over at 0.4.
            AddGateTrack(_asset,
                Transform("pos-a", ActTransformChannel.Position, ActTransformSpace.Local, Vector3.zero,
                    new Vector3(10f, 0f, 0f), 0f, 0.4f, ActTransformEndBehavior.Keep),
                Transform("pos-b", ActTransformChannel.Position, ActTransformSpace.Local, new Vector3(20f, 0f, 0f),
                    new Vector3(40f, 0f, 0f), 0.4f, 0.8f, ActTransformEndBehavior.Restore));
            AddGateTrack(_asset, Transform("euler", ActTransformChannel.EulerRotation, ActTransformSpace.Local, Vector3.zero,
                new Vector3(0f, 90f, 0f), 0.2f, 0.8f, ActTransformEndBehavior.Keep));
            AddGateTrack(_asset, Transform("scale", ActTransformChannel.Scale, ActTransformSpace.Local, Vector3.one,
                new Vector3(3f, 3f, 3f), 0.3f, 0.5f, ActTransformEndBehavior.Restore));
            AddGateTrack(_asset, Transform("world-pos", ActTransformChannel.Position, ActTransformSpace.World, Vector3.zero,
                new Vector3(50f, 0f, 0f), 0.5f, 1f, ActTransformEndBehavior.Keep));

            // Numeric: 4 nodes on the same field (Add/Override/Multiply/Add; Keep/Restore mix).
            var numericType = typeof(ActNumericTestTarget).AssemblyQualifiedName;
            AddGateTrack(_asset, Numeric("num-a", "speed", 0, 10, 0f, 0.4f, ActNumericBlendMode.Add, ActNumericEndBehavior.Keep, numericType));
            AddGateTrack(_asset, Numeric("num-b", "speed", 0, 20, 0.2f, 1.0f, ActNumericBlendMode.Override, ActNumericEndBehavior.Restore, numericType));
            AddGateTrack(_asset, Numeric("num-c", "speed", 1, 2, 0.3f, 0.7f, ActNumericBlendMode.Multiply, ActNumericEndBehavior.Restore, numericType));
            AddGateTrack(_asset, Numeric("num-d", "speed", 0, 5, 0.5f, 1.0f, ActNumericBlendMode.Add, ActNumericEndBehavior.Keep, numericType));

            // Events: Both on one key, so an enter and an exit are dispatched in every round.
            AddGateTrack(_asset, new ActEventKeyNode
            {
                id = "gate-event",
                key = "gate",
                trigger = ActEventTrigger.Both,
                start = 0.1f,
                length = 0.15f
            });

            Assert.That(_asset.Duration, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(ActValidator.Validate(_asset, Target).FindAll(p => p.IsError).Count, Is.EqualTo(0),
                DescribeProblems(ActValidator.Validate(_asset, Target)));

            var callbacks = 0;
            Action<ActEventContext> sink = c => callbacks++;
            Runner.EventRaised += sink;

            // Warm-up: 2 complete lifecycles (Play/steady/boundaries/Keep+Restore/loop/Seek/Stop) so JIT and caches settle.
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
                numericTarget.ResetValues();
                ResetTransform(Target.transform, true);
            }

            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0f); // enter nodes starting at 0 (not measured)

            var callbacksBefore = callbacks;
            var numericWritesBefore = ActNumericMixer.DiagnosticTargetWrites;
            var transformWritesBefore = ActTransformChannels.DiagnosticChannelWrites;
            var before = GC.GetAllocatedBytesForCurrentThread();

            Runner.Tick(0.1f); // t=0.1: Enter event@0.1
            Runner.Tick(0.1f); // t=0.2: Euler starts
            Runner.Tick(0.1f); // t=0.3: Scale + Multiply start
            Runner.Tick(0.1f); // t=0.4: Exit event@0.25; pos-a Keep latches 10; pos-b enters at 20
            Runner.Tick(0.1f); // t=0.5: WorldPos + num-d start
            Runner.Tick(0.5f); // t=1.0: Scale restores@0.8; Euler Keep@1.0; Multiply restores@1.0
            Runner.Tick(0.1f); // t=1.1
            Runner.Tick(0.2f); // t=1.3: pos-b + num-b restore@1.2
            Runner.Tick(0.2f); // t=1.5: round end -> rewind -> round 2 @0
            Runner.Tick(0.25f); // round 2 t=0.25: Enter@0.1, Exit@0.25
            var seekOk = Runner.Seek(1.1f) && Runner.Seek(0.35f) && Runner.Seek(1.5f) && Runner.Seek(0f);
            Runner.Tick(0.4f); // round 2 t=0.4: crosses Enter@0.1 + Exit@0.25; pos-a Keep@0.4; pos-b enters@0.4
            Runner.Tick(1.1f); // round 2 t=1.5 -> round end -> rewind @0
            Runner.Tick(0.2f); // round 3 t=0.2: Enter@0.1
            Runner.Stop(); // silent settlement of active Keep nodes

            var after = GC.GetAllocatedBytesForCurrentThread();
            var allocated = after - before;
            var transformWrites = ActTransformChannels.DiagnosticChannelWrites - transformWritesBefore;
            var numericWrites = ActNumericMixer.DiagnosticTargetWrites - numericWritesBefore;
            var events = callbacks - callbacksBefore;
            var endState = Runner.State;
            var endSpeed = numericTarget.speed;
            var endPosition = Target.transform.localPosition;
            var endEuler = Target.transform.localEulerAngles;
            var endScale = Target.transform.localScale;

            Runner.EventRaised -= sink;

            Assert.That(seekOk, Is.True, "All four silent Seek rebuilds must succeed.");
            Assert.That(endState, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(transformWrites, Is.GreaterThan(0), "Transform channel writes must happen in the measured window.");
            Assert.That(numericWrites, Is.GreaterThan(0), "Numeric target writes must happen in the measured window.");
            Assert.That(events, Is.EqualTo(7),
                "Enter/Exit pairs in round 1 and round 2 (2+2 after the rewind tick and the post-seek tick) plus round 3 Enter; Seek/Stop are silent.");
            Assert.That(endSpeed, Is.EqualTo(6f).Within(1e-3f),
                "Stop at round 3 t=0.2: baseline 1 + A (active Keep Add, u=0.5 -> +5) = 6; restores removed and latches cleared.");
            Assert.That(endPosition.x, Is.EqualTo(5f).Within(1e-3f), "pos-a Keep at u=0.5 -> 5 (restore of pos-b excluded).");
            Assert.That(endPosition.y, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(endPosition.z, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.x, 0f)), Is.LessThanOrEqualTo(0.1f));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.y, 0f)), Is.LessThanOrEqualTo(0.1f));
            Assert.That(Mathf.Abs(Mathf.DeltaAngle(endEuler.z, 0f)), Is.LessThanOrEqualTo(0.1f));
            Assert.That(endScale.x, Is.EqualTo(2f).Within(1e-3f), "Scale was restored to its session baseline when it ended at 0.8.");
            Assert.That(endScale.y, Is.EqualTo(3f).Within(1e-3f));
            Assert.That(endScale.z, Is.EqualTo(4f).Within(1e-3f));

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: unified mixed representative path through Runner: numeric mixing + Transform channels + event keys in ONE session");
            report.AppendLine("Transform: LocalPosition A [0,0.4) Keep 0->10; B [0.4,1.2) Restore 20->40; LocalEuler [0.2,1.0) Keep 0->(0,90,0); LocalScale [0.3,0.8) Restore 1->3; WorldPosition [0.5,1.5) Keep 0->50");
            report.AppendLine("Numeric: speed: A [0,0.4) Keep Add 0->10; B [0.2,1.2) Restore Override 0->20; C [0.3,1.0) Restore Multiply 1->2; D [0.5,1.5) Keep Add 0->5 (baseline 1)");
            report.AppendLine("Event: key 'gate' Both [0.1,0.25)");
            report.AppendLine("Warm-up: 2 complete Play/Tick/Seek/loop/Stop lifecycles before measuring");
            report.AppendLine("Measured: Play + Tick(0) + 15 ticks crossing all enters/exits, Keep/Restore settlements, loop rewind at 1.5s; 4x Seek rebuild (1.1, 0.35, 1.5, 0); round 3 tick; Stop settlement");
            report.AppendLine("Event callbacks observed: " + events + " (expected 7; Seek/Stop silent); transform writes=" + transformWrites + ", numeric writes=" + numericWrites);
            report.AppendLine("End state: " + endState + ", speed=" + endSpeed.ToString("0.###", CultureInfo.InvariantCulture) +
                              ", localPosition=" + endPosition.ToString("0.###", CultureInfo.InvariantCulture) +
                              ", localEuler=" + endEuler.ToString("0.###", CultureInfo.InvariantCulture) +
                              ", localScale=" + endScale.ToString("0.###", CultureInfo.InvariantCulture));
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("RESULT: " + (allocated == 0 ? "PASS" : "FAIL"));
            WriteEvidence("11-perf-gate-zero-gc-mixed.txt", report.ToString());

            Assert.That(allocated, Is.EqualTo(0),
                "The mixed numeric + Transform + event path (steady ticks, boundaries, Keep/Restore, loop, Seek, Stop) must not allocate managed memory.");
        }
    }
}
