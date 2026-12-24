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
    /// 04 性能/稀疏/零分配接缝（EditMode，Unity Editor Mono）。所有数据均为本机真实测量：
    ///  - 稳态 0 B：Runner.Tick（稳态 + 进入/退出边界 + 事件派发）与 Seek 的
    ///    <c>GC.GetAllocatedBytesForCurrentThread()</c> 差值断言 0；
    ///  - 1000 活跃节点/帧 ≤ 0.5 ms（纯计数探针内核开销 + 代表性写入/通道合成负载）；
    ///  - 稀疏性：10 000 排期/100 活跃 与 100 排期/100 活跃同量级，且每帧只 Tick 活跃节点（结构计数证明）。
    /// 原始测量数据同时写入 .scratch/act-editor-rebuild/evidence/04-perf-*.txt。
    /// </summary>
    [Category("ActPerformance")]
    public class ActPlaybackPerformanceTests : ActRuntimeTestBase
    {
        private const float PerfThresholdMs = 0.5f;
        private const int PerfWarmupTicks = 300;
        private const int PerfMeasuredTicks = 2000;
        private const int SparseMeasuredTicks = 1000;
        private const int SparseWarmupTicks = 400;
        private const float SparseDt = 0.0005f;

        private ActAsset _asset;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            CountingProbeRuntime.ResetTotals();
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            CountingProbeRuntime.ResetTotals();
        }

        // ---------------------------------------------------------------- 统计与证据工具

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
            builder.AppendLine("Act 04 performance / sparsity / zero-allocation benchmark");
            builder.AppendLine("Run (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("Unity: " + Application.unityVersion + " (" + Application.platform + ")");
            builder.AppendLine("CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", RAM " + SystemInfo.systemMemorySize + " MB");
            builder.AppendLine("Runtime: " + Environment.Version + " (Unity Editor Mono, EditMode test runner)");
            builder.AppendLine("Timer: System.Diagnostics.Stopwatch, Frequency=" + Stopwatch.Frequency + " ticks/s");
            builder.AppendLine("GC meter: GC.GetAllocatedBytesForCurrentThread()");
            builder.AppendLine("Threshold: steady tick mean & median <= " + F(PerfThresholdMs) + " ms; allocated bytes delta == 0");
            return builder.ToString();
        }

        private static string EvidenceDir()
        {
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.Combine(projectRoot, ".scratch", "act-editor-rebuild", "evidence");
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT04 PERF] " + fileName);
            TestContext.Progress.WriteLine(content);
            try
            {
                var dir = EvidenceDir();
                if (Directory.Exists(dir))
                {
                    File.WriteAllText(Path.Combine(dir, fileName), content);
                }
            }
            catch (Exception exception)
            {
                TestContext.Progress.WriteLine("[ACT04 PERF] evidence file write skipped: " + exception.Message);
            }
        }

        private void Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
        }

        /// <summary>一条轨道一个节点、start=0、length=1000：全部同时活跃且 duration 足够长。</summary>
        private void BuildFullActiveCounting(int count)
        {
            _asset.tracks.Clear();
            for (var i = 0; i < count; i++)
            {
                Track(new CountingProbeNode { id = "p-" + i, start = 0f, length = 1000f });
            }
        }

        // ---------------------------------------------------------------- 0 B 托管分配

        [Test]
        public void ZeroAllocation_RunnerSteadyTick_BoundariesEventsAndSeek()
        {
            var keyBoth = new ActEventKeyNode { id = "key-both", key = "ping", trigger = ActEventTrigger.Both, start = 0.2f, length = 0.4f };
            var keyEnter = new ActEventKeyNode { id = "key-enter", key = "ping", trigger = ActEventTrigger.Enter, start = 0f, length = 0.15f };
            var counterA = new CountingProbeNode { id = "count-a", start = 0f, length = 1f };
            var counterB = new CountingProbeNode { id = "count-b", start = 0.3f, length = 0.4f };
            Track(keyEnter);
            Track(keyBoth);
            Track(counterA);
            Track(counterB);

            Runner.SetAssetLoader(new ControlledAssetLoader { index = 9801 });
            var keyedCalls = 0;
            var raisedCalls = 0;
            var lastPhase = ActEventPhase.Enter;
            Runner.Subscribe("ping", c =>
            {
                keyedCalls++;
                lastPhase = c.Phase;
            });
            Runner.EventRaised += c => raisedCalls++;

            // Warm-up: run the complete lifecycle twice (tick/enter/exit/events/Seek/complete/Play/Stop) so JIT,
            // loader pooling and any first-use caches are settled before measuring.
            for (var round = 0; round < 2; round++)
            {
                Assert.That(Runner.Play(_asset), Is.True);
                Runner.Tick(0.6f);
                Runner.Seek(0.35f);
                Runner.Seek(0.9f);
                Runner.Tick(1f);
                Runner.Stop();
            }

            // Phase A: steady ticks + entering boundaries + exit boundaries + event dispatch through Runner.Tick.
            Assert.That(Runner.Play(_asset), Is.True);
            var keyedBefore = keyedCalls;
            var raisedBefore = raisedCalls;
            var before = GC.GetAllocatedBytesForCurrentThread();
            Runner.Tick(0.05f); // t=0.05: enter keyEnter@0, counterA@0
            Runner.Tick(0.10f); // t=0.15: inside
            Runner.Tick(0.05f); // t=0.20: enter keyBoth@0.2
            Runner.Tick(0.10f); // t=0.30: enter counterB@0.3
            Runner.Tick(0.10f); // t=0.40: steady
            Runner.Tick(0.20f); // t=0.60: exit keyBoth@0.6, keyEnter@0.15 already exited
            Runner.Tick(0.10f); // t=0.70: exit counterB@0.7
            Runner.Tick(0.05f); // t=0.75: steady
            Runner.Tick(0.25f); // t=1.00: exit counterA@1.0 and complete
            var afterTick = GC.GetAllocatedBytesForCurrentThread();
            var tickAllocated = afterTick - before;
            var tickState = Runner.State;
            var tickTime = Runner.CurrentTime;
            Assert.That(tickState, Is.EqualTo(ActRunnerState.Idle), "Phase A should naturally complete at t=1.0.");
            Assert.That(tickTime, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(keyedCalls - keyedBefore, Is.EqualTo(3),
                "Phase A must fire keyEnter Enter@0, keyBoth Enter@0.2 and keyBoth Exit@0.6.");
            Assert.That(raisedCalls - raisedBefore, Is.EqualTo(3));

            // Phase B: Seek (silent rebuild) — forward, backward, mid-interval, then to the end.
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.05f); // enter 0-start nodes
            before = GC.GetAllocatedBytesForCurrentThread();
            Assert.That(Runner.Seek(0.75f), Is.True);
            Assert.That(Runner.Seek(0.1f), Is.True);
            Assert.That(Runner.Seek(0.35f), Is.True);
            Assert.That(Runner.Seek(1.0f), Is.True);
            Assert.That(Runner.Seek(0.0f), Is.True);
            var afterSeek = GC.GetAllocatedBytesForCurrentThread();
            var seekAllocated = afterSeek - before;

            // Phase C: explicit dispatch-on-seek + zero-dt tick at t=0 (enters 0-start nodes) are also allocation-free.
            Assert.That(Runner.Seek(0.65f, true), Is.True);
            before = GC.GetAllocatedBytesForCurrentThread();
            Runner.Tick(0f);
            Runner.Seek(0.45f, true);
            Runner.Tick(0f);
            var afterExtra = GC.GetAllocatedBytesForCurrentThread();
            var extraAllocated = afterExtra - before;

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: Runner.Tick steady + enter/exit boundaries + event dispatch + Seek + explicit dispatch");
            report.AppendLine("Nodes: 2x ActEventKeyNode (Both & Enter on key 'ping'), 2x CountingProbeNode; 4 tracks; duration 1.0s");
            report.AppendLine("Warm-up: 2 full Play/Seek/Tick/Stop lifecycles before measuring");
            report.AppendLine("A) Runner.Tick sequence: 9 ticks crossing enter@0, enter@0.2, enter@0.3, exit@0.6, exit@0.7, exit@1.0 (completion)");
            report.AppendLine("   allocated bytes delta = " + tickAllocated + " B; end time=" + F(tickTime) + " state=" + tickState + " keyedCallbacks=" + keyedCalls + " eventRaisedCallbacks=" + raisedCalls);
            report.AppendLine("B) Runner.Seek silent rebuild x5 (0.75, 0.1, 0.35, 1.0, 0.0)");
            report.AppendLine("   allocated bytes delta = " + seekAllocated + " B");
            report.AppendLine("C) Runner.Seek(dispatchEvents:true) x2 (0.65, 0.45) + Runner.Tick(0) x2");
            report.AppendLine("   allocated bytes delta = " + extraAllocated + " B");
            report.AppendLine("RESULT: " + ((tickAllocated == 0 && seekAllocated == 0 && extraAllocated == 0) ? "PASS" : "FAIL"));
            WriteEvidence("04-perf-zero-gc-runner.txt", report.ToString());

            Assert.That(tickAllocated, Is.EqualTo(0), "Runner.Tick steady/boundary/event path must not allocate managed memory.");
            Assert.That(seekAllocated, Is.EqualTo(0), "Runner.Seek must not allocate managed memory.");
            Assert.That(extraAllocated, Is.EqualTo(0), "Explicit event dispatch on seek and zero-dt ticks must not allocate.");
        }

        [Test]
        public void ZeroAllocation_KernelSteadyTick_BoundaryCrossingsAndSeek()
        {
            // 200 active counter nodes + 50 event-key nodes that enter/exit inside the measured window.
            for (var i = 0; i < 200; i++)
            {
                Track(new CountingProbeNode { id = "k-" + i, start = 0f, length = 10f });
            }

            for (var i = 0; i < 50; i++)
            {
                Track(new ActEventKeyNode
                {
                    id = "ev-" + i,
                    key = "k",
                    trigger = ActEventTrigger.Both,
                    start = 1f + i * 0.001f,
                    length = 0.5f
                });
            }

            var callbacks = 0;
            ActEventCallback sink = (in ActEventContext context) => callbacks++;
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            playback.EventCallback = sink;
            Assert.That(playback.Prepare(null), Is.True);

            // Warm-up.
            playback.Advance(0.5f);
            playback.Seek(1.2f);
            playback.Seek(0.25f);
            playback.Seek(5f);
            playback.Seek(0f);

            playback.Advance(0.9f); // t=0.9: all 200 counters active; event nodes not yet entered

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                playback.Advance(0.001f); // 0.901..1.000
            }

            playback.Advance(0.5f); // t=1.5: all 50 event nodes entered (1.0..1.049) and still active? ends at 1.5..1.549
            playback.Advance(0.5f); // t=2.0: all 50 exited; counter nodes still active
            playback.Advance(1.0f); // t=3.0: steady, no boundary
            playback.Seek(0.4f);
            playback.Seek(1.75f);
            playback.Seek(9.5f);
            playback.Seek(2.5f);
            var after = GC.GetAllocatedBytesForCurrentThread();
            var allocated = after - before;

            Assert.That(callbacks, Is.EqualTo(100),
                "The measured window must cross 50 enter + 50 exit boundaries (Seek is silent); got " + callbacks + " callbacks.");
            Assert.That(playback.ActiveCount, Is.EqualTo(200), "At t=2.5 only the 200 full-length counter nodes are active.");

            playback.Dispose();

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: raw ActPlayback.Advance steady ticks + enter/exit boundaries + silent Seek rebuilds (no Runner)");
            report.AppendLine("Nodes: 200x CountingProbeNode [0,10) + 50x ActEventKeyNode Both [1.0+i*0.001, +0.5); 250 tracks; duration 10s");
            report.AppendLine("Warm-up: Advance(0.5), Seek(1.2), Seek(0.25), Seek(5), Seek(0), Advance(0.9)");
            report.AppendLine("Measured: 100x Advance(0.001) + Advance(0.5) x2 + Advance(1.0) (all boundary crossings & steady ticks) + Seek(0.4), Seek(1.75), Seek(9.5), Seek(2.5)");
            report.AppendLine("Event callbacks observed in measured window: " + callbacks + " (expected 100 = 50 enters at 1.0..1.049 + 50 exits at 1.5..1.549; Seek rebuilds are silent)");
            report.AppendLine("allocated bytes delta = " + allocated + " B");
            report.AppendLine("RESULT: " + (allocated == 0 ? "PASS" : "FAIL"));
            WriteEvidence("04-perf-zero-gc-kernel.txt", report.ToString());

            Assert.That(allocated, Is.EqualTo(0), "Kernel Advance/Seek/boundary/event path must not allocate managed memory.");
        }

        // ---------------------------------------------------------------- 1000 活跃节点/帧 ≤ 0.5 ms

        [Test]
        public void Perf_1000ActiveNodes_SteadyStateTick_UnderHalfMillisecond()
        {
            BuildFullActiveCounting(1000);
            Assert.That(_asset.Duration, Is.EqualTo(1000f));
            Runner.SetAssetLoader(new ControlledAssetLoader { index = 9802 });

            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));

            // Warm-up: enters all 1000 at t=0 on the first tick, then 300 steady ticks.
            for (var i = 0; i < PerfWarmupTicks; i++)
            {
                Runner.Tick(0.001f);
            }

            Assert.That(Runner.CurrentTime, Is.GreaterThan(0.2f));
            var active = Runner.State == ActRunnerState.Playing;
            var samples = new double[PerfMeasuredTicks];
            var ticksBefore = CountingProbeRuntime.TotalTicks;
            var gcBefore = GC.GetAllocatedBytesForCurrentThread();
            var startTimestamp = Stopwatch.GetTimestamp();
            for (var i = 0; i < PerfMeasuredTicks; i++)
            {
                var a = Stopwatch.GetTimestamp();
                Runner.Tick(0.001f); // 1000 tracks x 1 active node, no boundary inside 0.3..2.3s
                var b = Stopwatch.GetTimestamp();
                samples[i] = (b - a) * 1000.0 / Stopwatch.Frequency;
            }

            var endTimestamp = Stopwatch.GetTimestamp();
            var gcAfter = GC.GetAllocatedBytesForCurrentThread();
            var ticksAfter = CountingProbeRuntime.TotalTicks;
            var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
            var stats = TimingStats.From(samples);
            var allocated = gcAfter - gcBefore;
            var tickDelta = ticksAfter - ticksBefore;
            var finalTime = Runner.CurrentTime;
            Runner.Stop();

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: Runner.Tick steady state, 1000 active nodes/frame (pure kernel overhead, zero-alloc counting probes)");
            report.AppendLine("Construction: 1000 tracks x 1 CountingProbeNode each (id p-0..p-999), start=0, length=1000s, all active throughout");
            report.AppendLine("Engine path: Runner.Play(asset) -> Runner.Tick(dt) -> ActPlayback.Advance -> boundary/active loop -> CountingProbeRuntime.OnTick; AutoUpdate=false, Loop=false, Speed=1");
            report.AppendLine("Warm-up ticks: " + PerfWarmupTicks + " (includes entering all 1000 nodes at t=0)");
            report.AppendLine("Measured ticks: " + PerfMeasuredTicks + ", dt=0.001s, time " + F(0.3) + "s -> " + F(finalTime) + "s, active nodes/tick=1000");
            report.AppendLine("Node OnTick invocations during measurement: " + tickDelta + " (expected " + (1000L * PerfMeasuredTicks) + ")");
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("Per-tick ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                              " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
            report.AppendLine("Stopwatch wall total for measured loop: " + F(elapsedMs) + " ms (" + F(elapsedMs / PerfMeasuredTicks) + " ms/tick incl. timing overhead)");
            var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
            WriteEvidence("04-perf-1000-active-counting.txt", report.ToString());

            Assert.That(active, Is.True, "Runner must still be Playing during measurement.");
            Assert.That(tickDelta, Is.EqualTo(1000L * PerfMeasuredTicks), "Every active node ticks exactly once per tick; no inactive nodes exist here.");
            Assert.That(allocated, Is.EqualTo(0), "1000-active steady Tick must not allocate managed memory.");
            Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "1000 active nodes: mean tick must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
            Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "1000 active nodes: median tick must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
        }

        [Test]
        public void Perf_1000ActiveNodes_WorkWritesAndComposePass_Kernel_UnderHalfMillisecond()
        {
            // Representative evaluation workload for 04: 1000 active nodes each do a smoothstep interpolation and write a
            // target value array slot; one session pass composes 1000 channels after each evaluation. The real numeric
            // property / Transform built-ins arrive in tickets 05/06 and must be re-benchmarked there (and in 11).
            var bench = Target.AddComponent<ActBenchTarget>();
            for (var i = 0; i < 1000; i++)
            {
                Track(new WorkProbeNode
                {
                    id = "w-" + i,
                    channel = i,
                    from = 0f,
                    to = 100f,
                    start = 0f,
                    length = 1000f
                });
            }

            for (var i = 0; i < 1000; i++)
            {
                bench.buffer[i] = i * 0.25f;
            }

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            playback.AddPass(new ComposePass(bench, 1000));
            Assert.That(playback.Prepare(null), Is.True);

            for (var i = 0; i < PerfWarmupTicks; i++)
            {
                playback.Advance(0.001f);
            }

            var samples = new double[PerfMeasuredTicks];
            var gcBefore = GC.GetAllocatedBytesForCurrentThread();
            var startTimestamp = Stopwatch.GetTimestamp();
            for (var i = 0; i < PerfMeasuredTicks; i++)
            {
                var a = Stopwatch.GetTimestamp();
                playback.Advance(0.001f);
                var b = Stopwatch.GetTimestamp();
                samples[i] = (b - a) * 1000.0 / Stopwatch.Frequency;
            }

            var endTimestamp = Stopwatch.GetTimestamp();
            var gcAfter = GC.GetAllocatedBytesForCurrentThread();
            var stats = TimingStats.From(samples);
            var allocated = gcAfter - gcBefore;
            var active = playback.ActiveCount;
            var time = playback.Time;
            var valueSample = bench.values[999];
            var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
            var expectedValue = 0f + 100f * (time / 1000f);
            playback.Dispose();

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: kernel steady Advance, 1000 active nodes with per-node interpolation+field write + 1000-channel compose pass");
            report.AppendLine("Construction: 1000 tracks x 1 WorkProbeNode (channel i, from 0, to 100, start 0, length 1000s) + 1 ComposePass over 1000 channels");
            report.AppendLine("NOTE: 04 has no numeric/Transform built-in nodes yet; WorkProbeNode/ComposePass are a zero-allocation stand-in for that per-node write+compose cost. Tickets 05/06/11 must re-run with the real built-ins.");
            report.AppendLine("Engine path: ActPlayback.Compile -> AddPass -> Prepare -> Advance(dt) -> active ticks -> pass OnAfterEvaluate");
            report.AppendLine("Warm-up ticks: " + PerfWarmupTicks + "; measured ticks: " + PerfMeasuredTicks + ", dt=0.001s, final time=" + F(time) + "s, active=" + active);
            report.AppendLine("Sample written value (channel 999) = " + valueSample.ToString("0.###", CultureInfo.InvariantCulture) + " (expected approx " + expectedValue.ToString("0.###", CultureInfo.InvariantCulture) + " before compose overwrite)");
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("Per-tick ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                              " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
            report.AppendLine("Stopwatch wall total: " + F(elapsedMs) + " ms");
            var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
            WriteEvidence("04-perf-1000-active-workpass.txt", report.ToString());

            Assert.That(active, Is.EqualTo(1000));
            Assert.That(allocated, Is.EqualTo(0), "1000-active work + compose pass must not allocate managed memory.");
            Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "mean tick must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
            Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "median tick must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
        }

        // ---------------------------------------------------------------- 稀疏性：10 000 排期 / 100 活跃

        private sealed class SparseGroup
        {
            public string Name;
            public int Tracks;
            public int Scheduled;
            public int ActivePerTick;
            public double[] Samples;
            public TimingStats Stats;
            public long TickDelta;
            public int ActiveAtEnd;
            public long AllocatedBytes;
        }

        // Sparse construction modes.
        private const int ModeAllLong = 0;          // every track: one node [0,1000) -> all scheduled nodes are active
        private const int ModeSequentialFromZero = 1; // every track: nodes [2k,2k+1) -> one active per track in [0.2,0.7)
        private const int ModeOneLongRestFromTwo = 2; // track 0: [0,1000); other tracks: nodes [2+2k,3+2k) -> only 1 active

        private SparseGroup MeasureSparseGroup(string name, int tracks, int nodesPerTrack, int activePerTick, int mode)
        {
            // Build a fresh asset per group so compile/prepare cost never overlaps the measured tick window.
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var scheduled = 0;
            for (var t = 0; t < tracks; t++)
            {
                var track = ActTrack.CreateDefault(t + 1);
                if (mode == ModeAllLong)
                {
                    track.nodes.Add(new CountingProbeNode { id = "long-" + t, start = 0f, length = 1000f });
                    scheduled++;
                }
                else if (mode == ModeOneLongRestFromTwo && t == 0)
                {
                    track.nodes.Add(new CountingProbeNode { id = "long-0", start = 0f, length = 1000f });
                    scheduled++;
                }
                else
                {
                    var baseStart = mode == ModeOneLongRestFromTwo ? 2f : 0f;
                    for (var k = 0; k < nodesPerTrack; k++)
                    {
                        // [base+2k, base+2k+1): exactly one active node per track at t in [0.2, 0.7]; next boundary at 1.0.
                        track.nodes.Add(new CountingProbeNode { id = "t" + t + "-n" + k, start = baseStart + k * 2f, length = 1f });
                        scheduled++;
                    }
                }

                asset.tracks.Add(track);
            }

            var runnerGo = new GameObject("Act04_Sparse_" + name);
            var runner = runnerGo.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            runner.SetAssetLoader(new ControlledAssetLoader { index = 9810 });
            CountingProbeRuntime.ResetTotals();
            try
            {
                var expectedScheduled = mode == ModeOneLongRestFromTwo ? 1 + (tracks - 1) * nodesPerTrack : tracks * nodesPerTrack;
                Assert.That(scheduled, Is.EqualTo(expectedScheduled));
                Assert.That(runner.Play(asset), Is.True, "Sparse group " + name + " must compile: " + DescribeProblems(runner.Problems));
                Assert.That(runner.Duration, Is.GreaterThan(1f));

                // Warm up to t ~ 0.2s (enters the k=0 nodes of every track that starts at 0).
                for (var i = 0; i < SparseWarmupTicks; i++)
                {
                    runner.Tick(SparseDt);
                }

                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing));
                Assert.That(runner.CurrentTime, Is.EqualTo(SparseWarmupTicks * SparseDt).Within(1e-4f));
                var activeAtStart = CountActive(asset, runner.CurrentTime);
                Assert.That(activeAtStart, Is.EqualTo(activePerTick), "Sparse group " + name + " active count at measured window start.");

                // Confirm no boundary lies inside the measured window (0.2..0.7 is inside [0,1) and before 2.0).
                var samples = new double[SparseMeasuredTicks];
                var ticksBefore = CountingProbeRuntime.TotalTicks;
                var gcBefore = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < SparseMeasuredTicks; i++)
                {
                    var a = Stopwatch.GetTimestamp();
                    runner.Tick(SparseDt);
                    var b = Stopwatch.GetTimestamp();
                    samples[i] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var gcAfter = GC.GetAllocatedBytesForCurrentThread();
                var ticksAfter = CountingProbeRuntime.TotalTicks;
                var group = new SparseGroup
                {
                    Name = name,
                    Tracks = tracks,
                    Scheduled = scheduled,
                    ActivePerTick = activePerTick,
                    Samples = samples,
                    Stats = TimingStats.From(samples),
                    TickDelta = ticksAfter - ticksBefore,
                    ActiveAtEnd = CountActive(asset, runner.CurrentTime),
                    AllocatedBytes = gcAfter - gcBefore
                };
                runner.Stop();
                return group;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(runnerGo);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        private static int CountActive(ActAsset asset, float time)
        {
            var active = 0;
            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                for (var n = 0; n < track.nodes.Count; n++)
                {
                    var node = track.nodes[n];
                    if (node != null && node.start <= time && time < node.start + node.length)
                    {
                        active++;
                    }
                }
            }

            return active;
        }

        [Test]
        public void Sparsity_10kScheduledWith100Active_IsSameOrderAs_100ScheduledWith100Active_AndTicksOnlyActiveNodes()
        {
            // Group A: 100 tracks x 1 long node => 100 scheduled, all 100 active.
            var dense = MeasureSparseGroup("100sched-100active", 100, 1, 100, ModeAllLong);
            // Group B: 100 tracks x 100 sequential nodes [2k,2k+1) => 10 000 scheduled, 100 active at t in [0.2,0.7].
            var sparse = MeasureSparseGroup("10000sched-100active", 100, 100, 100, ModeSequentialFromZero);
            // Group C: 10 000 scheduled, only 1 active (track 0 long node; other 99 tracks x 101 nodes start at 2s+).
            var oneActive = MeasureSparseGroup("10000sched-1active", 100, 101, 1, ModeOneLongRestFromTwo);

            Assert.That(dense.Scheduled, Is.EqualTo(100));
            Assert.That(sparse.Scheduled, Is.EqualTo(10000));
            Assert.That(oneActive.Scheduled, Is.EqualTo(1 + 99 * 101));

            // Structural no-scan proof: over all measured ticks, the number of OnTick calls equals activePerTick * ticks.
            Assert.That(dense.TickDelta, Is.EqualTo((long)dense.ActivePerTick * SparseMeasuredTicks));
            Assert.That(sparse.TickDelta, Is.EqualTo((long)sparse.ActivePerTick * SparseMeasuredTicks),
                "10k/100: only the 100 active nodes may be ticked each frame, never the 9 900 inactive ones.");
            Assert.That(oneActive.TickDelta, Is.EqualTo((long)oneActive.ActivePerTick * SparseMeasuredTicks),
                "10k/1: only the single active node may be ticked each frame.");
            Assert.That(dense.ActiveAtEnd, Is.EqualTo(100));
            Assert.That(sparse.ActiveAtEnd, Is.EqualTo(100));
            Assert.That(oneActive.ActiveAtEnd, Is.EqualTo(1));

            // Allocation: sparse steady ticks also allocate 0 B.
            Assert.That(dense.AllocatedBytes, Is.EqualTo(0));
            Assert.That(sparse.AllocatedBytes, Is.EqualTo(0));
            Assert.That(oneActive.AllocatedBytes, Is.EqualTo(0));

            var ratioMean = sparse.Stats.MeanMs / Math.Max(1e-9, dense.Stats.MeanMs);
            var ratioMedian = sparse.Stats.MedianMs / Math.Max(1e-9, dense.Stats.MedianMs);

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: sparsity — steady Runner.Tick(dt=0.0005s) after warm-up to t=0.2s; measured t=0.2s..0.7s (no boundary inside window)");
            report.AppendLine("Active set computed independently from the asset; 'Node OnTick invocations' is the sum of all probe runtimes' OnTick calls (global counter delta).");
            report.AppendLine("Group A: 100 tracks x 1 CountingProbeNode [0,1000) => 100 scheduled / 100 active");
            report.AppendLine("Group B: 100 tracks x 100 CountingProbeNode [2k,2k+1) => 10000 scheduled / 100 active at t in [0.2,0.7) (next boundary at 1.0)");
            report.AppendLine("Group C: 1 long node [0,1000) + 99 tracks x 101 nodes [2+2k,3+2k) => 10000 scheduled / 1 active");
            report.AppendLine("Warm-up ticks: " + SparseWarmupTicks + "; measured ticks per group: " + SparseMeasuredTicks);
            report.AppendLine();
            foreach (var group in new[] { dense, sparse, oneActive })
            {
                var s = group.Stats;
                report.AppendLine("Group " + group.Name + ": tracks=" + group.Tracks + " scheduled=" + group.Scheduled + " active/tick=" + group.ActivePerTick + " active@windowStart=verified");
                report.AppendLine("  node OnTick invocations=" + group.TickDelta + " (expected " + ((long)group.ActivePerTick * SparseMeasuredTicks) + ")");
                report.AppendLine("  GC allocated bytes delta=" + group.AllocatedBytes + " B");
                report.AppendLine("  per-tick ms: mean=" + F(s.MeanMs) + " median=" + F(s.MedianMs) + " p95=" + F(s.P95Ms) + " min=" + F(s.MinMs) + " max=" + F(s.MaxMs) + " stddev=" + F(s.StdDevMs));
            }

            report.AppendLine();
            report.AppendLine("10k/100 vs 100/100: mean ratio=" + ratioMean.ToString("0.000", CultureInfo.InvariantCulture) + ", median ratio=" + ratioMedian.ToString("0.000", CultureInfo.InvariantCulture) + " (a per-frame full scan of 10 000 nodes would be ~100x)");
            report.AppendLine("10k/1 mean=" + F(oneActive.Stats.MeanMs) + " ms vs 10k/100 mean=" + F(sparse.Stats.MeanMs) + " ms");
            var pass = ratioMean <= 3.0 && sparse.Stats.MeanMs <= PerfThresholdMs && sparse.Stats.MedianMs <= PerfThresholdMs;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (same order: mean ratio <= 3.0; 10k/100 mean & median <= " + F(PerfThresholdMs) + " ms; 0 B)");
            WriteEvidence("04-perf-sparse.txt", report.ToString());

            Assert.That(ratioMean, Is.LessThanOrEqualTo(3.0),
                "10 000 scheduled / 100 active must cost the same order as 100 scheduled / 100 active (mean ratio " +
                ratioMean.ToString("0.00", CultureInfo.InvariantCulture) + ", dense=" + F(dense.Stats.MeanMs) + " ms, sparse=" + F(sparse.Stats.MeanMs) + " ms).");
            Assert.That(sparse.Stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs),
                "10k/100 sparse steady tick mean must be <= 0.5 ms, was " + F(sparse.Stats.MeanMs) + " ms");
            Assert.That(sparse.Stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs),
                "10k/100 sparse steady tick median must be <= 0.5 ms, was " + F(sparse.Stats.MedianMs) + " ms");
        }

        [Test]
        public void Sparsity_InactiveGapTicks_TouchNoNodes_AndAllocateNothing()
        {
            // 10000 scheduled nodes; seek into a gap where none are active, then let 1000 ticks run.
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            for (var t = 0; t < 100; t++)
            {
                var track = ActTrack.CreateDefault(t + 1);
                for (var k = 0; k < 100; k++)
                {
                    track.nodes.Add(new CountingProbeNode { id = "g" + t + "-" + k, start = k * 2f, length = 1f });
                }

                asset.tracks.Add(track);
            }

            var go = new GameObject("Act04_SparseGap");
            var runner = go.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            runner.SetAssetLoader(new ControlledAssetLoader { index = 9820 });
            CountingProbeRuntime.ResetTotals();
            try
            {
                Assert.That(runner.Play(asset), Is.True, DescribeProblems(runner.Problems));
                runner.Tick(0.25f); // in [0,1): 100 active
                Assert.That(CountingProbeRuntime.TotalTicks, Is.EqualTo(100L));

                // t=1.5 lies in the gap [1,2): no node is active.
                Assert.That(runner.Seek(1.5f), Is.True);
                Assert.That(runner.CurrentTime, Is.EqualTo(1.5f));
                CountingProbeRuntime.ResetTotals();
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < 800; i++)
                {
                    runner.Tick(0.0005f); // 1.5 -> ~1.9, entirely inside the gap
                }

                var after = GC.GetAllocatedBytesForCurrentThread();
                var allocated = after - before;
                var gapTicks = CountingProbeRuntime.TotalTicks;
                var gapEnters = CountingProbeRuntime.TotalEnters;
                var gapTime = runner.CurrentTime;
                Assert.That(gapTime, Is.LessThan(2f));

                // One bigger tick crosses 2.0: only the 100 k=1 nodes enter, then tick at the target.
                CountingProbeRuntime.ResetTotals();
                runner.Tick(0.2f);
                var crossTicks = CountingProbeRuntime.TotalTicks;
                var crossEnters = CountingProbeRuntime.TotalEnters;
                var time = runner.CurrentTime;
                runner.Stop();

                var report = new StringBuilder(EnvironmentBlock());
                report.AppendLine();
                report.AppendLine("Scenario: sparse gap — 10 000 scheduled nodes (100 tracks x 100 nodes [2k,2k+1)); Seek(1.5) into empty gap; 800 x Tick(0.0005) inside the gap; then 1 x Tick(0.2) crossing t=2.0");
                report.AppendLine("Gap phase: OnTick invocations=" + gapTicks + " (expected 0: no node active in [1.5,~1.9)); OnEnter invocations=" + gapEnters + " (expected 0); time=" + F(gapTime));
                report.AppendLine("Cross phase (1.9 -> 2.1): OnTick invocations=" + crossTicks + " (expected 100: the 100 k=1 nodes active at target); OnEnter invocations=" + crossEnters + " (expected 100: entering exactly at t=2.0)");
                report.AppendLine("GC allocated bytes delta during gap phase=" + allocated + " B");
                var pass = gapTicks == 0 && gapEnters == 0 && allocated == 0 && crossEnters == 100 && crossTicks == 100;
                report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL"));
                WriteEvidence("04-perf-sparse-gap.txt", report.ToString());

                Assert.That(gapTicks, Is.Zero, "No inactive node may be ticked while the playhead is in a gap.");
                Assert.That(gapEnters, Is.Zero);
                Assert.That(allocated, Is.EqualTo(0), "Ticking through an inactive gap must not allocate.");
                Assert.That(crossEnters, Is.EqualTo(100), "Nodes starting exactly at t=2.0 enter on the tick that crosses 2.0.");
                Assert.That(crossTicks, Is.EqualTo(100), "Only the 100 nodes active at the target are ticked.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(asset);
                CountingProbeRuntime.ResetTotals();
            }
        }
    }
}
