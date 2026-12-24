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
    /// 05 数值属性性能/稀疏/零分配接缝（EditMode，Unity Editor Mono；真实内置 ActNumericPropertyNode 路径）：
    ///  - 1000 活跃数值节点/帧（跨 32 通道与单通道最坏链）稳态 Tick ≤ 0.5 ms、稳态 0 B 托管分配；
    ///  - 含进入/退出边界、Keep latch、Restore 重算、Seek 重建、Loop 回绕、Stop 结算的整条数值路径 0 B；
    ///  - 稀疏：10 000 排期数值节点中仅 100 活跃时每帧只处理活跃贡献者（与 100/100 同量级、0 B）。
    /// 原始测量数据写入 .scratch/act-editor-rebuild/evidence/05-perf-*.txt。
    /// </summary>
    [Category("ActPerformance")]
    public class ActNumericPerformanceTests : ActRuntimeTestBase
    {
        private const float PerfThresholdMs = 0.5f;
        private const int PerfWarmupTicks = 300;
        private const int PerfMeasuredTicks = 2000;
        private const int SparseWarmupTicks = 400;
        private const int SparseMeasuredTicks = 1000;
        private const float SparseDt = 0.0005f;

        private ActAsset _asset;
        private ActNumericTestTarget _numericTarget;
        private ActNumericPerfTarget _perfTarget;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _numericTarget = Target.AddComponent<ActNumericTestTarget>();
            _numericTarget.ResetValues();
            _perfTarget = Target.AddComponent<ActNumericPerfTarget>();
            _perfTarget.SetAll(5f);
            Runner.SetAssetLoader(new ControlledAssetLoader { index = 9506 });
            ActNumericMixer.DiagnosticTargetWrites = 0;
        }

        [TearDown]
        public void TearDown()
        {
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            ActNumericMixer.DiagnosticTargetWrites = 0;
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
            builder.AppendLine("Act 05 numeric-property node performance / sparsity / zero-allocation benchmark (real built-in nodes)");
            builder.AppendLine("Run (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("Unity: " + Application.unityVersion + " (" + Application.platform + ")");
            builder.AppendLine("CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", RAM " + SystemInfo.systemMemorySize + " MB");
            builder.AppendLine("Runtime: " + Environment.Version + " (Unity Editor Mono, EditMode test runner)");
            builder.AppendLine("Timer: System.Diagnostics.Stopwatch, Frequency=" + Stopwatch.Frequency + " ticks/s");
            builder.AppendLine("GC meter: GC.GetAllocatedBytesForCurrentThread()");
            builder.AppendLine("Threshold: steady tick mean & median <= " + F(PerfThresholdMs) + " ms; allocated bytes delta == 0");
            builder.AppendLine("Node: PowerCellStudio.Act.ActNumericPropertyNode (built-in) + ActNumericMixer ActPlaybackPass (compiled Expression field accessors)");
            return builder.ToString();
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT05 PERF] " + fileName);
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
                TestContext.Progress.WriteLine("[ACT05 PERF] evidence file write skipped: " + exception.Message);
            }
        }

        private ActTrack Track(params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            _asset.tracks.Add(track);
            return track;
        }

        private static ActNumericPropertyNode Numeric(string id, string field, double from, double to, float start,
            float length, ActNumericBlendMode blend, ActNumericEndBehavior end, string componentType = null)
        {
            return new ActNumericPropertyNode
            {
                id = id,
                componentTypeName = componentType ?? typeof(ActNumericPerfTarget).AssemblyQualifiedName,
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

        // ---------------------------------------------------------------- 整条数值路径 0 B

        [Test]
        public void ZeroAllocation_NumericPath_SteadyBoundariesKeepRestoreLoopSeekAndStop()
        {
            // Baseline speed = 1. 4 tracks on the same channel:
            //   A [0,0.4) Keep  Add 0→10
            //   B [0.2,1.2) Restore Override 0→20
            //   C [0.3,1.0) Restore Multiply 1→2
            //   D [0.5,1.5) Keep  Add 0→5
            Track(Numeric("a", "speed", 0, 10, 0f, 0.4f, ActNumericBlendMode.Add, ActNumericEndBehavior.Keep, typeof(ActNumericTestTarget).AssemblyQualifiedName));
            Track(Numeric("b", "speed", 0, 20, 0.2f, 1.0f, ActNumericBlendMode.Override, ActNumericEndBehavior.Restore, typeof(ActNumericTestTarget).AssemblyQualifiedName));
            Track(Numeric("c", "speed", 1, 2, 0.3f, 0.7f, ActNumericBlendMode.Multiply, ActNumericEndBehavior.Restore, typeof(ActNumericTestTarget).AssemblyQualifiedName));
            Track(Numeric("d", "speed", 0, 5, 0.5f, 1.0f, ActNumericBlendMode.Add, ActNumericEndBehavior.Keep, typeof(ActNumericTestTarget).AssemblyQualifiedName));

            _numericTarget.speed = 1f;

            // Warm-up: 2 complete lifecycles including loop rewind, Seek rebuild, natural completion and Stop.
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
                _numericTarget.speed = 1f;
            }

            // Measured phase: one Play, then every numeric hot-path activity without Play/compile overhead.
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True, DescribeProblems(Runner.Problems));
            Runner.Tick(0f); // enter nodes starting at 0 (not measured)
            var writesBefore = ActNumericMixer.DiagnosticTargetWrites;
            var before = GC.GetAllocatedBytesForCurrentThread();
            Runner.Tick(0.1f);        // steady A active
            Runner.Tick(0.1f);        // t=0.2: enter B (Override)
            Runner.Tick(0.1f);        // t=0.3: enter C (Multiply)
            Runner.Tick(0.1f);        // t=0.4: A ends Keep latch
            Runner.Tick(0.1f);        // t=0.5: enter D
            Runner.Tick(0.5f);        // t=1.0: C ends Restore → recompute
            Runner.Tick(0.2f);        // t=1.2: B ends Restore → recompute
            Runner.Tick(0.3f);        // t=1.5: D ends Keep; round end → RewindRound → baseline
            Runner.Tick(0.25f);       // round 2 steady
            Runner.Seek(1.1f);        // silent rebuild with Keep prefix (A latch + D active)
            Runner.Seek(0.35f);       // backward rebuild
            Runner.Seek(1.5f);        // seek to end (all K/R settle, latch)
            Runner.Seek(0f);          // seek to 0: enters A, baseline composition
            Runner.Tick(0.4f);        // cross A end inside round 2
            Runner.Tick(1.1f);        // crosses round end → rewind, then round 3 t=0.0? (0.4+1.1=1.5 → rewind to 0)
            Runner.Tick(0.2f);        // round 3 t=0.2
            Runner.Stop();            // stop mid-round: active Keep retained, Restore removed, latch cleared
            var after = GC.GetAllocatedBytesForCurrentThread();
            var allocated = after - before;
            var writes = ActNumericMixer.DiagnosticTargetWrites - writesBefore;
            var endState = Runner.State;
            var endSpeed = _numericTarget.speed;

            Assert.That(endState, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(endSpeed, Is.EqualTo(6f).Within(1e-3f),
                "Stop at round 3 t=0.2: baseline 1 + A (active Keep Add, u=0.5 → +5) = 6; B (Restore, entered at 0.2) removed.");
            Assert.That(writes, Is.GreaterThan(0), "Numeric writes must have happened during the measured window.");

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: complete real numeric-property path through Runner: Play → steady ticks → enter/exit boundaries (Restore recompute + Keep latch) → Loop rewind → Seek rebuilds → Stop settlement");
            report.AppendLine("Nodes: 4x ActNumericPropertyNode on target field ActNumericTestTarget.speed (Add/Override/Multiply; Keep/Restore); tracks 0..3; duration 1.5s");
            report.AppendLine("Warm-up: 2 complete Play/Tick/Seek/loop/Stop lifecycles before measuring");
            report.AppendLine("Measured: 15 Runner.Tick calls crossing enter@0.2/0.3/0.5, Keep latches@0.4/1.5, Restore@1.0/1.2, loop rewind, second-round boundaries; 4x Seek rebuild; Stop");
            report.AppendLine("Target field writes during measured window: " + writes);
            report.AppendLine("End state: " + endState + ", final speed=" + endSpeed.ToString("0.###", CultureInfo.InvariantCulture) + " (session latch cleared after Stop)");
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("RESULT: " + (allocated == 0 ? "PASS" : "FAIL"));
            WriteEvidence("05-perf-zero-gc-numeric-runner.txt", report.ToString());

            Assert.That(allocated, Is.EqualTo(0), "The real numeric-property path (ticks, boundaries, Keep/Restore, loop, Seek, Stop) must not allocate managed memory.");
        }

        // ---------------------------------------------------------------- 1000 活跃数值节点

        [Test]
        public void Perf_1000ActiveNumericNodes_Across32Channels_UnderHalfMillisecond_ZeroAlloc()
        {
            const int channels = 32;
            _perfTarget.SetAll(5f);
            for (var i = 0; i < 1000; i++)
            {
                var channel = i % channels;
                var blend = i % 3 == 0 ? ActNumericBlendMode.Add : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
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

                Track(Numeric("n-" + i, ActNumericPerfTarget.FieldNames[channel], from, to, 0f, 1000f, blend,
                    ActNumericEndBehavior.Restore));
            }

            Assert.That(_asset.Duration, Is.EqualTo(1000f));
            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.Prepare(null), Is.True);

            for (var i = 0; i < PerfWarmupTicks; i++)
            {
                playback.Advance(0.001f);
            }

            var active = playback.ActiveCount;
            var samples = new double[PerfMeasuredTicks];
            var writesBefore = ActNumericMixer.DiagnosticTargetWrites;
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
            var writes = ActNumericMixer.DiagnosticTargetWrites - writesBefore;
            var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
            var stats = TimingStats.From(samples);
            var allocated = gcAfter - gcBefore;
            var finalTime = playback.Time;

            // Independent hand calculation of the composed result at the final time (in track order).
            var expected = new double[channels];
            for (var c = 0; c < channels; c++)
            {
                expected[c] = 5.0;
            }

            var u = (double)finalTime / 1000.0;
            for (var i = 0; i < 1000; i++)
            {
                var channel = i % channels;
                var blend = i % 3 == 0 ? ActNumericBlendMode.Add : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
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
                    expected[channel] += value;
                }
                else if (blend == ActNumericBlendMode.Override)
                {
                    expected[channel] = value;
                }
                else
                {
                    expected[channel] *= value;
                }
            }

            var maxError = 0.0;
            var worstChannel = -1;
            for (var c = 0; c < channels; c++)
            {
                var error = Math.Abs(_perfTarget.Get(c) - expected[c]);
                if (error > maxError)
                {
                    maxError = error;
                    worstChannel = c;
                }
            }

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: Runner.Tick steady state, 1000 active real ActNumericPropertyNode/frame across 32 target float channels");
            report.AppendLine("Construction: 1000 tracks x 1 numeric node (id n-0..n-999), start=0, length=1000s, all active; field f[i%32] on ActNumericPerfTarget (baseline 5.0);");
            report.AppendLine("  blends cycle Add(0→1) / Override(0→10) / Multiply(1→1.01) in canonical track order; all Restore (no boundary inside measured window)");
            report.AppendLine("Engine path: ActPlayback.Compile -> Prepare -> Advance(dt) -> active ticks -> ActNumericMixer.OnAfterEvaluate (compiled accessors, linear AnimationCurve) -> one write per touched channel");
            report.AppendLine("Warm-up ticks: " + PerfWarmupTicks + "; measured ticks: " + PerfMeasuredTicks + ", dt=0.001s, time " + F(0.3) + "s -> " + F(finalTime) + "s, active=" + active);
            report.AppendLine("Target field writes in measured window: " + writes + " (expected 32 channels x " + PerfMeasuredTicks + " ticks = " + (32L * PerfMeasuredTicks) + ")");
            report.AppendLine("Independent hand-computed expected values checked for 32 channels at t=" + F(finalTime) + "s; max abs error=" + maxError.ToString("0.000000", CultureInfo.InvariantCulture) + " (channel " + worstChannel + ")");
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("Per-tick ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                              " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
            report.AppendLine("Stopwatch wall total for measured loop: " + F(elapsedMs) + " ms (" + F(elapsedMs / PerfMeasuredTicks) + " ms/tick incl. timing overhead)");
            var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
            WriteEvidence("05-perf-1000-active-numeric-32channels.txt", report.ToString());

            Assert.That(active, Is.EqualTo(1000));
            Assert.That(writes, Is.EqualTo(32L * PerfMeasuredTicks), "Each tick writes every touched channel exactly once.");
            Assert.That(maxError, Is.LessThan(1e-2), "Composed values match the independent hand calculation on channel " + worstChannel);
            Assert.That(allocated, Is.EqualTo(0), "1000-active steady numeric Tick must not allocate managed memory.");
            Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "mean tick must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
            Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "median tick must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
        }

        [Test]
        public void Perf_1000ActiveNumericNodes_SingleChannel_UnderHalfMillisecond_ZeroAlloc()
        {
            // Worst-case chain: all 1000 active nodes compose into ONE target field; one write per tick.
            _numericTarget.speed = 1f;
            for (var i = 0; i < 1000; i++)
            {
                var blend = i % 3 == 0 ? ActNumericBlendMode.Add : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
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

                Track(Numeric("s-" + i, "speed", from, to, 0f, 1000f, blend, ActNumericEndBehavior.Restore,
                    typeof(ActNumericTestTarget).AssemblyQualifiedName));
            }

            using var playback = ActPlayback.Compile(_asset, Target, Runner, null);
            Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
            Assert.That(playback.Prepare(null), Is.True);
            for (var i = 0; i < PerfWarmupTicks; i++)
            {
                playback.Advance(0.001f);
            }

            var active = playback.ActiveCount;
            var samples = new double[PerfMeasuredTicks];
            var writesBefore = ActNumericMixer.DiagnosticTargetWrites;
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
            var writes = ActNumericMixer.DiagnosticTargetWrites - writesBefore;
            var elapsedMs = (endTimestamp - startTimestamp) * 1000.0 / Stopwatch.Frequency;
            var stats = TimingStats.From(samples);
            var allocated = gcAfter - gcBefore;
            var finalTime = playback.Time;
            var value = _numericTarget.speed;

            // Independent hand calculation at the final time: baseline 1.0 → 1000 blends in canonical order.
            var expected = 1.0;
            var u = (double)finalTime / 1000.0;
            for (var i = 0; i < 1000; i++)
            {
                var blend = i % 3 == 0 ? ActNumericBlendMode.Add : (i % 3 == 1 ? ActNumericBlendMode.Override : ActNumericBlendMode.Multiply);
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

                var contribution = from + (to - from) * u;
                if (blend == ActNumericBlendMode.Add)
                {
                    expected += contribution;
                }
                else if (blend == ActNumericBlendMode.Override)
                {
                    expected = contribution;
                }
                else
                {
                    expected *= contribution;
                }
            }

            var error = Math.Abs(value - expected);
            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: Runner.Tick steady state, 1000 active real ActNumericPropertyNode/frame composed into a SINGLE target field (worst-case channel chain)");
            report.AppendLine("Construction: 1000 tracks x 1 numeric node (id s-0..s-999) on ActNumericTestTarget.speed (baseline 1.0), start=0, length=1000s, all active;");
            report.AppendLine("  blends cycle Add(0→1) / Override(0→10) / Multiply(1→1.01) in canonical track order; all Restore");
            report.AppendLine("Engine path: ActPlayback.Compile -> Prepare -> Advance(dt) -> active ticks -> ActNumericMixer.OnAfterEvaluate (1000 contributions, 1 final target write)");
            report.AppendLine("Warm-up ticks: " + PerfWarmupTicks + "; measured ticks: " + PerfMeasuredTicks + ", dt=0.001s, final time=" + F(finalTime) + "s, active=" + active);
            report.AppendLine("Target field writes in measured window: " + writes + " (expected 1 channel x " + PerfMeasuredTicks + " ticks = " + PerfMeasuredTicks + ")");
            report.AppendLine("Final composed speed=" + value.ToString("0.######", CultureInfo.InvariantCulture) + " vs independent hand-computed expected=" +
                              expected.ToString("0.######", CultureInfo.InvariantCulture) + " (abs error=" + error.ToString("0.00000000", CultureInfo.InvariantCulture) + ")");
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("Per-tick ms: mean=" + F(stats.MeanMs) + " median=" + F(stats.MedianMs) + " p95=" + F(stats.P95Ms) +
                              " min=" + F(stats.MinMs) + " max=" + F(stats.MaxMs) + " stddev=" + F(stats.StdDevMs));
            report.AppendLine("Stopwatch wall total: " + F(elapsedMs) + " ms (" + F(elapsedMs / PerfMeasuredTicks) + " ms/tick incl. timing overhead)");
            var pass = stats.MeanMs <= PerfThresholdMs && stats.MedianMs <= PerfThresholdMs && allocated == 0;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (mean & median <= " + F(PerfThresholdMs) + " ms and 0 B)");
            WriteEvidence("05-perf-1000-active-numeric-single-channel.txt", report.ToString());

            Assert.That(active, Is.EqualTo(1000));
            Assert.That(writes, Is.EqualTo((long)PerfMeasuredTicks), "One channel → exactly one target write per tick (not 1000).");
            Assert.That(error, Is.LessThan(1e-2), "Composed single-channel value must match the hand calculation.");
            Assert.That(allocated, Is.EqualTo(0), "1000-active single-channel numeric Tick must not allocate managed memory.");
            Assert.That(stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "mean tick must be <= 0.5 ms, was " + F(stats.MeanMs) + " ms");
            Assert.That(stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "median tick must be <= 0.5 ms, was " + F(stats.MedianMs) + " ms");
        }

        // ---------------------------------------------------------------- 稀疏：10 000 排期数值节点 / 100 活跃

        private sealed class SparseGroup
        {
            public string Name;
            public int Scheduled;
            public int ActivePerTick;
            public TimingStats Stats;
            public long ActiveAtEnd;
            public long WritesDelta;
            public long AllocatedBytes;
        }

        private SparseGroup MeasureNumericSparseGroup(string name, int tracks, int nodesPerTrack)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var scheduled = 0;
            for (var t = 0; t < tracks; t++)
            {
                var track = ActTrack.CreateDefault(t + 1);
                for (var k = 0; k < nodesPerTrack; k++)
                {
                    // [2k, 2k+1): exactly one active node per track at t in [0.2, 0.7); next boundary at 1.0.
                    track.nodes.Add(Numeric("t" + t + "-n" + k, "speed", 2, 4, k * 2f, 1f, ActNumericBlendMode.Add,
                        ActNumericEndBehavior.Restore, typeof(ActNumericTestTarget).AssemblyQualifiedName));
                    scheduled++;
                }

                asset.tracks.Add(track);
            }

            _numericTarget.ResetValues();
            _numericTarget.speed = 0f;
            var runnerGo = new GameObject("Act05_Sparse_" + name);
            var runner = runnerGo.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            var playback = ActPlayback.Compile(asset, Target, runner, null);
            try
            {
                Assert.That(playback.HasErrors, Is.False, DescribeProblems(playback));
                Assert.That(playback.Prepare(null), Is.True);
                Assert.That(playback.Duration, Is.GreaterThanOrEqualTo(1f));

                for (var i = 0; i < SparseWarmupTicks; i++)
                {
                    playback.Advance(SparseDt);
                }

                Assert.That(playback.Time, Is.EqualTo(SparseWarmupTicks * SparseDt).Within(1e-4f));
                var activeAtStart = playback.ActiveCount;
                Assert.That(activeAtStart, Is.EqualTo(tracks), "Sparse numeric group active count at measured window start.");

                var samples = new double[SparseMeasuredTicks];
                var writesBefore = ActNumericMixer.DiagnosticTargetWrites;
                var gcBefore = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < SparseMeasuredTicks; i++)
                {
                    var a = Stopwatch.GetTimestamp();
                    playback.Advance(SparseDt);
                    var b = Stopwatch.GetTimestamp();
                    samples[i] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var gcAfter = GC.GetAllocatedBytesForCurrentThread();
                var writes = ActNumericMixer.DiagnosticTargetWrites - writesBefore;
                var group = new SparseGroup
                {
                    Name = name,
                    Scheduled = scheduled,
                    ActivePerTick = activeAtStart,
                    Stats = TimingStats.From(samples),
                    ActiveAtEnd = playback.ActiveCount,
                    WritesDelta = writes,
                    AllocatedBytes = gcAfter - gcBefore
                };

                // Verify the composed value at the end: baseline 0 + 100 active Add(2 + 2*u), u = (time mod 1).
                var time = playback.Time;
                var u = time - Mathf.Floor(time);
                var expected = tracks * (2.0 + 2.0 * u);
                var actual = _numericTarget.speed;
                Assert.That(actual, Is.EqualTo((float)expected).Within(5e-2f),
                    "Sparse numeric group " + name + " composed value at t=" + time + ": expected " + expected + ", actual " + actual);
                return group;
            }
            finally
            {
                playback.Dispose();
                UnityEngine.Object.DestroyImmediate(runnerGo);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void Sparsity_10kNumericNodesScheduled_100Active_OnlyProcessesActiveContributors()
        {
            // Group A: 100 tracks x 1 long numeric node => 100 scheduled, 100 active.
            var dense = MeasureNumericSparseGroup("100sched-100active", 100, 1);
            // Group B: 100 tracks x 100 sequential numeric nodes [2k,2k+1) => 10 000 scheduled, 100 active at t in [0.2,0.7).
            var sparse = MeasureNumericSparseGroup("10000sched-100active", 100, 100);

            Assert.That(dense.Scheduled, Is.EqualTo(100));
            Assert.That(sparse.Scheduled, Is.EqualTo(10000));
            Assert.That(dense.ActiveAtEnd, Is.EqualTo(100));
            Assert.That(sparse.ActiveAtEnd, Is.EqualTo(100));
            Assert.That(dense.AllocatedBytes, Is.EqualTo(0));
            Assert.That(sparse.AllocatedBytes, Is.EqualTo(0));
            Assert.That(dense.WritesDelta, Is.EqualTo((long)SparseMeasuredTicks), "100 active numeric nodes on one channel → exactly one write per tick.");
            Assert.That(sparse.WritesDelta, Is.EqualTo((long)SparseMeasuredTicks), "10k scheduled / 100 active → still exactly one write per tick.");

            var ratioMean = sparse.Stats.MeanMs / Math.Max(1e-9, dense.Stats.MeanMs);
            var ratioMedian = sparse.Stats.MedianMs / Math.Max(1e-9, dense.Stats.MedianMs);

            var report = new StringBuilder(EnvironmentBlock());
            report.AppendLine();
            report.AppendLine("Scenario: numeric sparsity — steady ActPlayback.Advance(dt=0.0005s) after warm-up to t=0.2s; measured t=0.2..0.7s (no boundary inside window)");
            report.AppendLine("Group A: 100 tracks x 1 ActNumericPropertyNode [0,1000) on ActNumericTestTarget.speed => 100 scheduled / 100 active");
            report.AppendLine("Group B: 100 tracks x 100 ActNumericPropertyNode [2k,2k+1) on speed => 10000 scheduled / 100 active at t in [0.2,0.7) (next boundary at 1.0)");
            report.AppendLine("All nodes: Add(2→4) Restore on the same channel; baseline 0; compiled accessor + linear curve; mixer only iterates active/Keep contributors + touched channels");
            report.AppendLine("Warm-up ticks: " + SparseWarmupTicks + "; measured ticks per group: " + SparseMeasuredTicks);
            report.AppendLine();
            foreach (var group in new[] { dense, sparse })
            {
                var s = group.Stats;
                report.AppendLine("Group " + group.Name + ": scheduled=" + group.Scheduled + " active/tick=" + group.ActivePerTick + " active@end=" + group.ActiveAtEnd);
                report.AppendLine("  target writes in measured window=" + group.WritesDelta + " (expected " + SparseMeasuredTicks + ": one channel → one final write per tick)");
                report.AppendLine("  GC allocated bytes delta=" + group.AllocatedBytes + " B");
                report.AppendLine("  per-tick ms: mean=" + F(s.MeanMs) + " median=" + F(s.MedianMs) + " p95=" + F(s.P95Ms) + " min=" + F(s.MinMs) + " max=" + F(s.MaxMs) + " stddev=" + F(s.StdDevMs));
            }

            report.AppendLine();
            report.AppendLine("10k/100 vs 100/100: mean ratio=" + ratioMean.ToString("0.000", CultureInfo.InvariantCulture) + ", median ratio=" + ratioMedian.ToString("0.000", CultureInfo.InvariantCulture));
            var pass = ratioMean <= 3.0 && sparse.Stats.MeanMs <= PerfThresholdMs && sparse.Stats.MedianMs <= PerfThresholdMs;
            report.AppendLine("RESULT: " + (pass ? "PASS" : "FAIL") + " (same order: mean ratio <= 3.0; 10k/100 mean & median <= " + F(PerfThresholdMs) + " ms; 0 B)");
            WriteEvidence("05-perf-sparse-numeric.txt", report.ToString());

            Assert.That(ratioMean, Is.LessThanOrEqualTo(3.0),
                "10 000 scheduled / 100 active numeric nodes must cost the same order as 100 scheduled / 100 active (mean ratio " +
                ratioMean.ToString("0.00", CultureInfo.InvariantCulture) + ", dense=" + F(dense.Stats.MeanMs) + " ms, sparse=" + F(sparse.Stats.MeanMs) + " ms).");
            Assert.That(sparse.Stats.MeanMs, Is.LessThanOrEqualTo(PerfThresholdMs), "10k/100 sparse numeric steady tick mean must be <= 0.5 ms, was " + F(sparse.Stats.MeanMs) + " ms");
            Assert.That(sparse.Stats.MedianMs, Is.LessThanOrEqualTo(PerfThresholdMs), "10k/100 sparse numeric steady tick median must be <= 0.5 ms, was " + F(sparse.Stats.MedianMs) + " ms");
        }
    }
}
