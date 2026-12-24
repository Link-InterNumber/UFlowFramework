using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 动画片段节点性能 / 零分配接缝（EditMode，Unity Editor Mono；真实 ActAnimationNode + Animator + Manual PlayableGraph）：
    ///  - 整条动画路径（进入接管/建图、稳态 SetTime+Evaluate(0)、Seek 重建、Loop 回绕重建图、Stop 恢复/销毁）稳态 0 B 托管分配；
    ///  - 1000 个活跃动画节点/帧：**真实 PlayableGraph + Animator**。动画节点的稳态求值包含 Unity 引擎
    ///    Animator/Playables 的 Evaluate；这部分是引擎子系统成本（不计入内核 0 B 指标，但会主导纯耗时）。
    ///    因此本基准同时测“同数量纯引擎 SetTime+Evaluate 基线”与“经 ActPlayback 的真实节点路径”，
    ///    报告引擎成本、Act 侧额外开销与 0 B 分配；不把引擎成本伪装成 ≤0.5 ms 的内核指标。
    ///    口径（ticket 11 人类裁决）：「引擎 Evaluate 成本不计入 0.5 ms 指标」——动画节点按 0 B + 正确性 +
    ///    引擎成本报告（Act 额外开销与纯引擎基线之比 ≤ 2×）验收，不要求 ≤0.5 ms；纯内核/数值/Transform 路径仍严格 ≤0.5 ms。
    /// 原始测量数据写入 .scratch/act-editor-rebuild/evidence/07-perf-*.txt。
    /// </summary>
    [Category("ActPerformance")]
    public class ActAnimationPerformanceTests : ActAnimationTestBase
    {
        private const int ActiveTargets = 1000;
        private const int PerfWarmupFrames = 30;
        private const int PerfMeasuredFrames = 100;
        private const float PerfDt = 0.001f;
        private const float PerfDuration = 1000f;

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

        private static string EnvironmentBlock(string title)
        {
            var builder = new StringBuilder();
            builder.AppendLine(title);
            builder.AppendLine("Run (UTC): " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("MachineName: " + Environment.MachineName);
            builder.AppendLine("Unity: " + Application.unityVersion + " (" + Application.platform + ")");
            builder.AppendLine("CPU: " + SystemInfo.processorType + " x" + SystemInfo.processorCount + ", RAM " + SystemInfo.systemMemorySize + " MB");
            builder.AppendLine("Runtime: " + Environment.Version + " (Unity Editor Mono, EditMode test runner)");
            builder.AppendLine("Timer: System.Diagnostics.Stopwatch, Frequency=" + Stopwatch.Frequency + " ticks/s");
            builder.AppendLine("GC meter: GC.GetAllocatedBytesForCurrentThread()");
            return builder.ToString();
        }

        private static void WriteEvidence(string fileName, string content)
        {
            TestContext.Progress.WriteLine("[ACT07 PERF] " + fileName);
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
                TestContext.Progress.WriteLine("[ACT07 PERF] evidence file write skipped: " + exception.Message);
            }
        }

        // ---------------------------------------------------------------- 整条动画路径 0 B

        [Test]
        public void ZeroAllocation_AnimationPath_EnterSteadyTicksSeekLoopAndStop()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 1.5f, loop: true)); // rate = 1/1.5

            // Warm-up: two full lifecycles including loop rewind, Seek rebuilds and Stop settlement.
            for (var round = 0; round < 2; round++)
            {
                Runner.Loop = true;
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Runner.Tick(0.1f);
                Runner.Tick(0.75f);
                Runner.Seek(1.0f);
                Runner.Seek(0.2f);
                Runner.Tick(1.4f);
                Runner.Stop();
                AssertAnimatorOriginal("warm-up stop");
            }

            // Measured phase: one Play (compile excluded), then enter/steady ticks/Seek in/out/loop rewind/Stop.
            Runner.Loop = true;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            var graphsBefore = ActAnimationNode.DiagnosticGraphsCreated;
            var destroyedBefore = ActAnimationNode.DiagnosticGraphsDestroyed;
            var evaluatesBefore = ActAnimationNode.DiagnosticEvaluates;
            var before = GC.GetAllocatedBytesForCurrentThread();

            Runner.Tick(0f);          // t=0 enter: takeover + graph create + sample x=0
            Runner.Tick(0.15f);       // t=0.15 -> source 0.1 -> x 1
            Runner.Tick(0.15f);       // t=0.30 -> source 0.2 -> x 2
            Runner.Tick(0.45f);       // t=0.75 -> source 0.5 -> x 5
            Runner.Seek(1.2f);        // Seek inside: exit (destroy) + rebuild (new graph) -> local 1.2 -> source 0.8 -> x 8
            Runner.Seek(0.3f);        // Seek back inside -> local 0.3 -> source 0.2 -> x 2
            Runner.Seek(1.5f);        // Seek to end boundary: enter then exit -> restored, graph destroyed (x resets to original 0)
            Runner.Seek(0f);          // Seek to 0: enter at local 0 -> x 0
            Runner.Tick(0.6f);        // t=0.6 -> source 0.4 -> x 4
            Runner.Tick(0.9f);        // t=1.5 -> end boundary, loop rewind -> exits (restore) and rewind to 0
            Runner.Tick(0.3f);        // round 2 t=0.3 -> enter re-creates graph -> local 0.3 -> x 2
            Runner.Tick(0.3f);        // t=0.6 -> x 4
            Runner.Stop();            // stop mid-round: exit/restore/destroy graph

            var after = GC.GetAllocatedBytesForCurrentThread();
            var allocated = after - before;
            var graphsCreated = ActAnimationNode.DiagnosticGraphsCreated - graphsBefore;
            var graphsDestroyed = ActAnimationNode.DiagnosticGraphsDestroyed - destroyedBefore;
            var evaluates = ActAnimationNode.DiagnosticEvaluates - evaluatesBefore;
            var endState = Runner.State;
            var endX = Target.transform.localPosition.x;
            var activeGraphs = ActAnimationNode.DiagnosticActiveGraphs;

            Assert.That(endState, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after Stop");
            Assert.That(activeGraphs, Is.Zero, "No PlayableGraph may survive Stop.");
            Assert.That(graphsCreated, Is.GreaterThan(0));
            Assert.That(graphsDestroyed, Is.EqualTo(graphsCreated), "Every graph created during the measured window was destroyed.");
            Assert.That(evaluates, Is.GreaterThan(0));
            Assert.That(endX, Is.EqualTo(0f).Within(1e-3f), "After the final Stop the original controller owns the animated property again.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(3),
                "Warm-up (2 sessions) + measured session each loaded the real clip once.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(3),
                "Every session (warm-up x2 + measured) released its accepted clip exactly once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "The measured Stop released the accepted clip from the loader.");

            var report = new StringBuilder(EnvironmentBlock("Act 07 animation-node steady-path zero-allocation benchmark (real ActAnimationNode + Animator + Manual PlayableGraph, EditMode)"));
            report.AppendLine("Threshold: GC allocated bytes delta over the measured window == 0 B");
            report.AppendLine("Node: PowerCellStudio.Act.ActAnimationNode (built-in): PlayableGraph(Manual) + AnimationClipPlayable + AnimationPlayableOutput(Animator); OnTick = SetTime(source) + Evaluate(0)");
            report.AppendLine("Scene: single target + Animator (original controller asset), node [0,1.5) loop=true, clip D=1.0s linear localPosition.x 0->10, Runner.Loop=true");
            report.AppendLine("Warm-up: 2 complete Play/Tick/Seek/loop/Stop lifecycles");
            report.AppendLine("Measured window (Play/compile excluded): Tick(0) enter -> 3 steady ticks -> Seek(1.2) inside -> Seek(0.3) -> Seek(1.5) end boundary -> Seek(0) -> Tick(0.6) -> Tick(0.9) end+loop rewind -> Tick(0.3) re-enter -> Tick(0.3) -> Stop");
            report.AppendLine("Graphs created during measured window: " + graphsCreated + " (destroyed " + graphsDestroyed + ", still active " + activeGraphs + ")");
            report.AppendLine("Evaluate(0) samples in measured window: " + evaluates);
            report.AppendLine("End state: " + endState + ", localPosition.x=" + endX.ToString("0.###", CultureInfo.InvariantCulture));
            report.AppendLine("GC allocated bytes delta: " + allocated + " B");
            report.AppendLine("RESULT: " + (allocated == 0 ? "PASS" : "FAIL"));
            WriteEvidence("07-perf-zero-gc-animation-runner.txt", report.ToString());

            Assert.That(allocated, Is.EqualTo(0),
                "The real animation path (enter graph creation, steady SetTime+Evaluate, Seek rebuild, loop rewind, Stop restore/destroy) must not allocate managed memory.");
        }

        // ---------------------------------------------------------------- 1000 活跃（真实 PlayableGraph）

        private ActAsset BuildPerfAsset(string clipPath)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var track = ActTrack.CreateDefault(1);
            track.nodes.Add(Animation("anim", clipPath, 0f, PerfDuration));
            asset.tracks.Add(track);
            return asset;
        }

        [Test]
        public void Perf_1000ActiveAnimationNodes_RealPlayableGraphs_EngineBoundCost_AndActOverhead_Reported()
        {
            var clipPath = CreateTempClipPath("perf.anim", 1f, 10f, clipName: "Act07_PerfClip");
            var clip = LoadTempClip(clipPath);
            var perfAsset = BuildPerfAsset(clipPath);
            var targets = new GameObject[ActiveTargets];
            var playbacks = new ActPlayback[ActiveTargets];
            var loaders = new IAssetLoader[ActiveTargets];
            var rawTargets = new GameObject[ActiveTargets];
            var rawGraphs = new PlayableGraph[ActiveTargets];
            var rawPlayables = new AnimationClipPlayable[ActiveTargets];

            try
            {
                // ---- Real Act path: 1000 independent targets, each with its own Animator + animation node active [0,1000).
                // (Same-target animation nodes may not overlap, so 1000 active nodes = 1000 targets, exactly as the validation contract requires.)
                for (var i = 0; i < ActiveTargets; i++)
                {
                    var go = new GameObject("Act07_PerfTarget_" + i);
                    targets[i] = go;
                    var animator = go.AddComponent<Animator>();
                    animator.runtimeAnimatorController = null;
                    animator.applyRootMotion = false;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    var loader = AssetUtils.SpawnLoader();
                    loaders[i] = loader;
                    playbacks[i] = ActPlayback.Compile(perfAsset, go, null, loader);
                    Assert.That(playbacks[i].HasErrors, Is.False, "Target " + i + ": " + Describe(playbacks[i].Problems));
                    Assert.That(playbacks[i].Prepare(null), Is.True);
                    Assert.That(playbacks[i].IsPrepared, Is.True);
                    AssertAnimatorState(animator, "after Prepare of target " + i);
                }

                // Warm-up frames (enter on the first Advance, then steady ticks).
                for (var frame = 0; frame < PerfWarmupFrames; frame++)
                {
                    for (var i = 0; i < ActiveTargets; i++)
                    {
                        playbacks[i].Advance(PerfDt);
                    }
                }

                var activeAtStart = 0;
                for (var i = 0; i < ActiveTargets; i++)
                {
                    activeAtStart += playbacks[i].ActiveCount;
                }

                Assert.That(activeAtStart, Is.EqualTo(ActiveTargets), "All 1000 animation nodes must be active.");
                Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(ActiveTargets), "One live PlayableGraph per active animation node.");

                var actSamples = new double[PerfMeasuredFrames];
                var gcBeforeAct = GC.GetAllocatedBytesForCurrentThread();
                var evalBeforeAct = ActAnimationNode.DiagnosticEvaluates;
                var timestampAct = Stopwatch.GetTimestamp();
                for (var frame = 0; frame < PerfMeasuredFrames; frame++)
                {
                    var a = Stopwatch.GetTimestamp();
                    for (var i = 0; i < ActiveTargets; i++)
                    {
                        playbacks[i].Advance(PerfDt);
                    }

                    var b = Stopwatch.GetTimestamp();
                    actSamples[frame] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var endTimestampAct = Stopwatch.GetTimestamp();
                var gcAfterAct = GC.GetAllocatedBytesForCurrentThread();
                var actEvaluates = ActAnimationNode.DiagnosticEvaluates - evalBeforeAct;
                var actElapsedMs = (endTimestampAct - timestampAct) * 1000.0 / Stopwatch.Frequency;
                var actStats = TimingStats.From(actSamples);
                var actAllocated = gcAfterAct - gcBeforeAct;
                var actTime = playbacks[0].Time;
                var actActiveAtEnd = 0;
                for (var i = 0; i < ActiveTargets; i++)
                {
                    actActiveAtEnd += playbacks[i].ActiveCount;
                }

                // Independent hand calculation: source = t * speedMultiplier * D / L = t * 1 * 1 / 1000; x = 10 * source.
                var expectedX = 10f * (float)(actTime / PerfDuration);
                var maxActError = 0f;
                var finite = true;
                for (var i = 0; i < ActiveTargets; i++)
                {
                    var x = targets[i].transform.localPosition.x;
                    finite &= !float.IsNaN(x) && !float.IsInfinity(x);
                    maxActError = Mathf.Max(maxActError, Mathf.Abs(x - expectedX));
                }

                // ---- Pure engine baseline: the same 1000 Animator + Manual PlayableGraph setting the same clip time and calling Evaluate(0),
                //      with no Act kernel at all. This isolates Unity's Animator/Playables cost from the Act-side overhead.
                for (var i = 0; i < ActiveTargets; i++)
                {
                    var go = new GameObject("Act07_RawPerfTarget_" + i);
                    rawTargets[i] = go;
                    var animator = go.AddComponent<Animator>();
                    animator.runtimeAnimatorController = null;
                    animator.applyRootMotion = false;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    var graph = PlayableGraph.Create("Act07RawPerfGraph");
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var cp = AnimationClipPlayable.Create(graph, clip);
                    var output = AnimationPlayableOutput.Create(graph, "out", animator);
                    output.SetSourcePlayable(cp);
                    graph.Play();
                    rawGraphs[i] = graph;
                    rawPlayables[i] = cp;
                }

                var rawTime = PerfWarmupFrames * PerfDt;
                for (var frame = 0; frame < PerfWarmupFrames; frame++)
                {
                    rawTime = (frame + 1) * PerfDt;
                    var source = rawTime / PerfDuration;
                    for (var i = 0; i < ActiveTargets; i++)
                    {
                        rawPlayables[i].SetTime(source);
                        rawGraphs[i].Evaluate(0f);
                    }
                }

                rawTime = PerfWarmupFrames * PerfDt;
                var rawSamples = new double[PerfMeasuredFrames];
                var gcBeforeRaw = GC.GetAllocatedBytesForCurrentThread();
                var timestampRaw = Stopwatch.GetTimestamp();
                for (var frame = 0; frame < PerfMeasuredFrames; frame++)
                {
                    rawTime += PerfDt;
                    var source = rawTime / PerfDuration;
                    var a = Stopwatch.GetTimestamp();
                    for (var i = 0; i < ActiveTargets; i++)
                    {
                        rawPlayables[i].SetTime(source);
                        rawGraphs[i].Evaluate(0f);
                    }

                    var b = Stopwatch.GetTimestamp();
                    rawSamples[frame] = (b - a) * 1000.0 / Stopwatch.Frequency;
                }

                var endTimestampRaw = Stopwatch.GetTimestamp();
                var gcAfterRaw = GC.GetAllocatedBytesForCurrentThread();
                var rawElapsedMs = (endTimestampRaw - timestampRaw) * 1000.0 / Stopwatch.Frequency;
                var rawStats = TimingStats.From(rawSamples);
                var rawAllocated = gcAfterRaw - gcBeforeRaw;
                var maxRawError = 0f;
                for (var i = 0; i < ActiveTargets; i++)
                {
                    maxRawError = Mathf.Max(maxRawError, Mathf.Abs(rawTargets[i].transform.localPosition.x - expectedX));
                }

                // ---- Alternating blocks (raw then Act / Act then raw) with both paths fully warmed: editor timing noise is large,
                //      so block means are reported individually and no precise "Act overhead" claim is derived from one difference.
                const int altBlocks = 6;
                const int altFramesPerBlock = 25;
                var rawBlockMeans = new double[altBlocks];
                var actBlockMeans = new double[altBlocks];
                var altReport = new StringBuilder();
                var rawAllocatedAlt = 0L;
                var actAllocatedAlt = 0L;
                var actEvaluatesAlt = 0L;
                for (var block = 0; block < altBlocks; block++)
                {
                    var rawFirst = block % 2 == 0;
                    for (var order = 0; order < 2; order++)
                    {
                        var doRaw = (order == 0) == rawFirst;
                        if (doRaw)
                        {
                            var gc0 = GC.GetAllocatedBytesForCurrentThread();
                            var a = Stopwatch.GetTimestamp();
                            for (var frame = 0; frame < altFramesPerBlock; frame++)
                            {
                                rawTime += PerfDt;
                                var source = rawTime / PerfDuration;
                                for (var i = 0; i < ActiveTargets; i++)
                                {
                                    rawPlayables[i].SetTime(source);
                                    rawGraphs[i].Evaluate(0f);
                                }
                            }

                            var b = Stopwatch.GetTimestamp();
                            var gc1 = GC.GetAllocatedBytesForCurrentThread();
                            rawAllocatedAlt += gc1 - gc0;
                            rawBlockMeans[block] = (b - a) * 1000.0 / Stopwatch.Frequency / altFramesPerBlock;
                        }
                        else
                        {
                            var gc0 = GC.GetAllocatedBytesForCurrentThread();
                            var eval0 = ActAnimationNode.DiagnosticEvaluates;
                            var a = Stopwatch.GetTimestamp();
                            for (var frame = 0; frame < altFramesPerBlock; frame++)
                            {
                                for (var i = 0; i < ActiveTargets; i++)
                                {
                                    playbacks[i].Advance(PerfDt);
                                }
                            }

                            var b = Stopwatch.GetTimestamp();
                            var gc1 = GC.GetAllocatedBytesForCurrentThread();
                            actAllocatedAlt += gc1 - gc0;
                            actEvaluatesAlt += ActAnimationNode.DiagnosticEvaluates - eval0;
                            actBlockMeans[block] = (b - a) * 1000.0 / Stopwatch.Frequency / altFramesPerBlock;
                        }
                    }

                    altReport.AppendLine("  block " + block + " (" + (rawFirst ? "raw->act" : "act->raw") + "): raw mean=" + F(rawBlockMeans[block]) + " ms/frame, act mean=" + F(actBlockMeans[block]) +
                                         " ms/frame, diff=" + F(actBlockMeans[block] - rawBlockMeans[block]) + " ms");
                }

                double rawAltMean = 0, actAltMean = 0, rawAltMin = double.MaxValue, rawAltMax = 0, actAltMin = double.MaxValue, actAltMax = 0;
                for (var block = 0; block < altBlocks; block++)
                {
                    rawAltMean += rawBlockMeans[block];
                    actAltMean += actBlockMeans[block];
                    rawAltMin = Math.Min(rawAltMin, rawBlockMeans[block]);
                    rawAltMax = Math.Max(rawAltMax, rawBlockMeans[block]);
                    actAltMin = Math.Min(actAltMin, actBlockMeans[block]);
                    actAltMax = Math.Max(actAltMax, actBlockMeans[block]);
                }

                rawAltMean /= altBlocks;
                actAltMean /= altBlocks;
                var actTime2 = playbacks[0].Time;
                var expectedX2 = 10f * (float)(actTime2 / PerfDuration);
                var maxActError2 = 0f;
                var maxRawError2 = 0f;
                for (var i = 0; i < ActiveTargets; i++)
                {
                    maxActError2 = Mathf.Max(maxActError2, Mathf.Abs(targets[i].transform.localPosition.x - expectedX2));
                    maxRawError2 = Mathf.Max(maxRawError2, Mathf.Abs(rawTargets[i].transform.localPosition.x - expectedX2));
                }

                var actOverheadMean2 = actAltMean - rawAltMean;
                var ratioAlt = actAltMean / rawAltMean;

                var report = new StringBuilder(EnvironmentBlock("Act 07 animation-node 1000-active benchmark (real built-in ActAnimationNode + Animator + Manual PlayableGraphs, EditMode)"));
                report.AppendLine("NOTE: animation nodes drive Unity Animator/Playables. The steady tick's SetTime+Evaluate(0) cost is engine work (not managed allocation, not Act kernel).");
                report.AppendLine("      This benchmark measures BOTH the real Act path and a pure-engine baseline doing exactly the same SetTime+Evaluate(0) on 1000 Animator+graph pairs,");
                report.AppendLine("      then reports the engine cost, managed allocations and sampled correctness. Editor timing noise between blocks is several ms.");
                report.AppendLine("Ruling (ticket 11, human decision 修订口径): engine Evaluate cost is excluded from the 0.5 ms/1000-active budget, analogous to the");
                report.AppendLine("           spec's exclusion of engine hidden allocations. Animation nodes are gated on: steady 0 B managed allocation, sampled");
                report.AppendLine("           correctness, duration-stretch/speed correctness (07 tests), and the engine cost report with Act/raw baseline ratio <= 2.0x.");
                report.AppendLine("           The pure-kernel numeric/Transform/event 0.5 ms gate is measured separately in ActPerformanceGateTests (11-perf-gate-*).");
                report.AppendLine();
                report.AppendLine("Construction: 1 ActAsset with 1 ActAnimationNode (start=0, length=1000s, loop=false, speedMultiplier=1, clip D=1s linear localPosition.x 0->10)");
                report.AppendLine("  Act path: 1000 target GameObjects each with its own Animator (applyRootMotion=false, cullingMode=AlwaysAnimate, controller null) and its own ActPlayback session");
                report.AppendLine("            (same-target animation intervals may not overlap, so 1000 active nodes = 1000 targets); each session borrows a pooled EditorFallbackLoader (AssetUtils.SpawnLoader) that loads the real temp clip asset synchronously in Prepare (load cost excluded from the measured steady window).");
                report.AppendLine("  Raw baseline: another 1000 target GameObjects each with Animator + Manual PlayableGraph + AnimationClipPlayable, driven directly by SetTime(source)+Evaluate(0); no Act code.");
                report.AppendLine("Warm-up: " + PerfWarmupFrames + " frames both paths; Pass 1 = " + PerfMeasuredFrames + " frames Act then " + PerfMeasuredFrames + " frames raw; Pass 2 = " + altBlocks + " alternating blocks x " + altFramesPerBlock + " frames each.");
                report.AppendLine("dt=0.001s; expected source = t/1000; expected x = 10*source");
                report.AppendLine();
                report.AppendLine("[Pass 1 Act path] active nodes: " + actActiveAtEnd + " (expected 1000); final time t=" + F(actTime) + "s; expected x=" + F(expectedX));
                report.AppendLine("[Pass 1 Act path] Evaluate(0) samples: " + actEvaluates + " (expected " + (ActiveTargets * PerfMeasuredFrames) + "); max abs error vs hand-computed x: " + F(maxActError) + "; finite=" + finite);
                report.AppendLine("[Pass 1 Act path] GC allocated bytes delta: " + actAllocated + " B");
                report.AppendLine("[Pass 1 Act path] per-frame ms: mean=" + F(actStats.MeanMs) + " median=" + F(actStats.MedianMs) + " p95=" + F(actStats.P95Ms) + " min=" + F(actStats.MinMs) + " max=" + F(actStats.MaxMs) + " stddev=" + F(actStats.StdDevMs));
                report.AppendLine("[Pass 1 Act path] Stopwatch wall total: " + F(actElapsedMs) + " ms (" + F(actElapsedMs / PerfMeasuredFrames) + " ms/frame incl. timing overhead)");
                report.AppendLine();
                report.AppendLine("[Pass 1 Raw engine baseline] 1000 Animator+Manual graph pairs, SetTime+Evaluate(0) only; final time t=" + F(rawTime) + "s; max abs error vs expected x=" + F(maxRawError));
                report.AppendLine("[Pass 1 Raw engine baseline] GC allocated bytes delta: " + rawAllocated + " B");
                report.AppendLine("[Pass 1 Raw engine baseline] per-frame ms: mean=" + F(rawStats.MeanMs) + " median=" + F(rawStats.MedianMs) + " p95=" + F(rawStats.P95Ms) + " min=" + F(rawStats.MinMs) + " max=" + F(rawStats.MaxMs) + " stddev=" + F(rawStats.StdDevMs));
                report.AppendLine("[Pass 1 Raw engine baseline] Stopwatch wall total: " + F(rawElapsedMs) + " ms (" + F(rawElapsedMs / PerfMeasuredFrames) + " ms/frame incl. timing overhead)");
                report.AppendLine();
                report.AppendLine("[Pass 2 alternating blocks, " + altBlocks + " blocks x " + altFramesPerBlock + " frames each, both paths warmed]");
                report.Append(altReport.ToString());
                report.AppendLine("  block means: raw mean=" + F(rawAltMean) + " ms (range " + F(rawAltMin) + ".." + F(rawAltMax) + "), act mean=" + F(actAltMean) + " ms (range " + F(actAltMin) + ".." + F(actAltMax) + ")");
                report.AppendLine("  act/raw ratio of block means: " + F(ratioAlt) + "x; mean of per-block differences (act - raw): " + F(actOverheadMean2) + " ms/frame");
                report.AppendLine("  Pass 2 Act Evaluate(0) samples: " + actEvaluatesAlt + " (expected " + ((long)ActiveTargets * altBlocks * altFramesPerBlock) + "); expected x=" + F(expectedX2) + "; max abs error Act=" + F(maxActError2) + ", raw=" + F(maxRawError2));
                report.AppendLine("  Pass 2 GC allocated bytes delta: Act=" + actAllocatedAlt + " B, raw=" + rawAllocatedAlt + " B");
                report.AppendLine();
                report.AppendLine("Summary (per the ticket 11 ruling, engine Evaluate is reported as engine cost, not charged against the 0.5 ms kernel budget):");
                report.AppendLine("         Raw Unity Animator evaluation of 1000 manual graphs alone costs ~" + F(rawAltMean) + " ms/frame (block means " + F(rawAltMin) + ".." + F(rawAltMax) + ");");
                report.AppendLine("         the real Act path costs ~" + F(actAltMean) + " ms/frame (block means " + F(actAltMin) + ".." + F(actAltMax) + "); ratio of block means " + F(ratioAlt) + "x.");
                var minDiff = double.MaxValue;
                var maxDiff = double.MinValue;
                for (var block = 0; block < altBlocks; block++)
                {
                    var diff = actBlockMeans[block] - rawBlockMeans[block];
                    minDiff = Math.Min(minDiff, diff);
                    maxDiff = Math.Max(maxDiff, diff);
                }

                report.AppendLine("         Per-block differences (act - raw) are +" + F(minDiff) + "..+" + F(maxDiff) + " ms (mean +" + F(actOverheadMean2) + " ms, about " + F((ratioAlt - 1.0) * 100.0) + "% over the engine baseline); this extra is not broken down further.");
                report.AppendLine("         Steady Act path allocates 0 B; kernel-only paths (04/05/06) remain within their own budgets.");
                var pass2Ok = actAllocatedAlt == 0 && rawAllocatedAlt == 0 && maxActError2 <= 0.01f && maxRawError2 <= 0.01f &&
                              actEvaluatesAlt == (long)ActiveTargets * altBlocks * altFramesPerBlock;
                report.AppendLine("RESULT (animation gate, engine cost excluded from the 0.5 ms kernel budget): " + (pass2Ok && actAllocated == 0 && rawAllocated == 0 ? "PASS" : "FAIL") +
                                  " for 0 B managed allocation + correctness + engine cost report; act/raw ratio " + F(ratioAlt) + "x (threshold <= 2.0x; engine evaluate cost is NOT charged against 0.5 ms)");
                WriteEvidence("07-perf-1000-active-animation.txt", report.ToString());

                Assert.That(actActiveAtEnd, Is.EqualTo(ActiveTargets));
                Assert.That(actEvaluates, Is.EqualTo((long)ActiveTargets * PerfMeasuredFrames), "Each active animation node is evaluated (SetTime+Evaluate(0)) exactly once per frame.");
                Assert.That(actEvaluatesAlt, Is.EqualTo((long)ActiveTargets * altBlocks * altFramesPerBlock), "Alternating blocks also evaluate every active animation node exactly once per frame.");
                Assert.That(finite, Is.True, "No NaN/Inf sampled values.");
                Assert.That(maxActError, Is.LessThan(0.01f), "Sampled x values on all 1000 real Animators must match the independent hand calculation.");
                Assert.That(maxActError2, Is.LessThan(0.01f), "Alternating-block sampled x values on all 1000 real Animators must match the hand calculation.");
                Assert.That(rawAllocated, Is.EqualTo(0), "Pure engine baseline must not allocate managed memory in steady state.");
                Assert.That(actAllocated, Is.EqualTo(0), "1000-active steady animation Act path must not allocate managed memory.");
                Assert.That(actAllocatedAlt, Is.EqualTo(0), "Alternating blocks: 1000-active steady animation Act path must not allocate managed memory.");
                Assert.That(rawAllocatedAlt, Is.EqualTo(0), "Alternating blocks: pure engine baseline must not allocate managed memory.");
                Assert.That(actStats.MeanMs, Is.LessThan(500.0), "Sanity bound only: a 1000-graph Animator frame must not blow up to absurd time.");
                Assert.That(ratioAlt, Is.LessThanOrEqualTo(2.0),
                    "Real Act path must be in the same order as the pure-engine baseline (act/raw block-mean ratio <= 2.0x; engine Evaluate cost excluded from the 0.5 ms gate); ratio was " + F(ratioAlt) +
                    " (act " + F(actAltMean) + " ms vs raw " + F(rawAltMean) + " ms).");
            }
            finally
            {
                for (var i = 0; i < ActiveTargets; i++)
                {
                    if (playbacks[i] != null)
                    {
                        playbacks[i].Dispose();
                    }

                    if (loaders[i] != null)
                    {
                        AssetUtils.DeSpawnLoader(loaders[i]);
                    }

                    if (rawGraphs[i].IsValid())
                    {
                        rawGraphs[i].Destroy();
                    }

                    if (targets[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(targets[i]);
                    }

                    if (rawTargets[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(rawTargets[i]);
                    }
                }

                if (perfAsset != null)
                {
                    UnityEngine.Object.DestroyImmediate(perfAsset);
                }
            }

            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero, "All 1000 graphs must be destroyed after the session teardown.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(ActiveTargets),
                "Each of the 1000 per-target sessions loaded the real clip once.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(ActiveTargets),
                "Each of the 1000 per-target sessions released its accepted clip exactly once on Dispose.");
        }

        private static void AssertAnimatorState(Animator animator, string context)
        {
            // After Prepare nothing has entered yet: the Animator is untouched.
            Assert.That(animator.runtimeAnimatorController, Is.Null, context);
            Assert.That(animator.enabled, Is.True, context);
            Assert.That(animator.applyRootMotion, Is.False, context);
            Assert.That(animator.cullingMode, Is.EqualTo(AnimatorCullingMode.AlwaysAnimate), context);
        }
    }
}
