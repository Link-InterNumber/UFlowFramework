using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.EditorLoader;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 04 ActRunner 状态机接缝：手动 Tick 的 Play→Playing→Paused→Playing→自然完成/Stop、重复 Play 清理、
    /// Pause/Resume/Stop 幂等、Loop、Speed、空 Act、异步 Preparing 门禁与失败、加载器所有权、OnDestroy 清理、
    /// 双 Runner 隔离、异常进入 Error。全部通过公共 Runner API + 探针节点观察；关闭 AutoUpdate 手动驱动。
    /// </summary>
    public class ActRunnerTests : ActRuntimeTestBase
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
            if (Runner != null)
            {
                Runner.Dispose();
            }

            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        private ActTrack Track(params ActNode[] nodes)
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

        private static List<ActRunnerState> RecordStates(ActRunner runner)
        {
            var states = new List<ActRunnerState>();
            runner.StateChanged += r => states.Add(r.State);
            return states;
        }

        /// <summary>
        /// 用真实池化加载器（<see cref="AssetUtils.SpawnLoader"/> / <see cref="AssetUtils.DeSpawnLoader"/>）包裹
        /// <see cref="ActRunner.SetLoaderFactory"/>，记录创建/归还的实例，供加载器所有权测试断言。
        /// </summary>
        private sealed class LoaderOwnership
        {
            public readonly List<IAssetLoader> Created = new List<IAssetLoader>();
            public readonly List<IAssetLoader> Released = new List<IAssetLoader>();

            public LoaderOwnership(ActRunner runner, string tag = "ActRunnerTests")
            {
                runner.SetLoaderFactory(() =>
                {
                    var loader = AssetUtils.SpawnLoader(tag);
                    Created.Add(loader);
                    return loader;
                }, loader =>
                {
                    Released.Add(loader);
                    AssetUtils.DeSpawnLoader(loader);
                });
            }
        }

        // ---------------------------------------------------------------- 默认值与基本流

        [Test]
        public void NewRunner_Defaults_AndPropertyClamping()
        {
            var go = NewGameObject("Act04_Defaults");
            var runner = go.AddComponent<ActRunner>();
            Assert.That(runner.AutoUpdate, Is.True, "AutoUpdate defaults to true for game usage.");
            Assert.That(runner.Loop, Is.False);
            Assert.That(runner.Speed, Is.EqualTo(1f));
            Assert.That(runner.IgnoreTimeScale, Is.False);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runner.CurrentTime, Is.Zero);
            Assert.That(runner.Duration, Is.Zero);
            Assert.That(runner.Problems, Is.Empty);
            Assert.That(runner.LastError, Is.Null);
            Assert.That(runner.AssetLoader, Is.Null);

            runner.Loop = true;
            runner.IgnoreTimeScale = true;
            runner.AutoUpdate = false;
            runner.Speed = 2.5f;
            Assert.That(runner.Loop, Is.True);
            Assert.That(runner.IgnoreTimeScale, Is.True);
            Assert.That(runner.AutoUpdate, Is.False);
            Assert.That(runner.Speed, Is.EqualTo(2.5f));

            // Non-positive / non-finite speeds are clamped to zero (pause the clock without changing state).
            foreach (var bad in new[] { -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                runner.Speed = bad;
                Assert.That(runner.Speed, Is.Zero, "Speed " + bad);
            }

            runner.Speed = 0f;
            Assert.That(runner.Speed, Is.Zero);
            Assert.That(typeof(ActRunner).GetCustomAttributes(typeof(DisallowMultipleComponent), false), Has.Length.EqualTo(1));
        }

        [Test]
        public void Play_Tick_PlaysTimeline_AndCompletesNaturallyIntoIdle()
        {
            var node = Probe("A", 0.5f, 1f);
            Track(node);
            var states = RecordStates(Runner);
            var started = 0;
            var completed = 0;
            var failed = 0;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.EqualTo(1.5f));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }));
            Assert.That(node.LastRuntime.EnterCalls, Is.Zero, "Play does not evaluate until the first Tick.");

            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(node.LastRuntime.EnterCalls, Is.Zero);

            Runner.Tick(0.25f); // t = 0.5 -> enter at boundary
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));

            Runner.Tick(0.5f); // t = 1.0 -> tick local 0.5
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.5f));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Tick(0.25f); // t = 1.25 -> local 0.75
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.75f));

            Runner.Tick(0.25f); // t = 1.5 -> end boundary: u=1 settlement then exit; natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f));
            Assert.That(Runner.Duration, Is.EqualTo(1.5f));
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(1f));
            Assert.That(node.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Idle }));

            // Further manual ticks after completion are no-ops; Stop after natural completion resets to 0.
            var ticksBefore = node.LastRuntime.TickCalls;
            Runner.Tick(1f);
            Runner.Pause();
            Runner.Resume();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f));
            Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(ticksBefore));
            Assert.That(completed, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(completed, Is.EqualTo(1), "Stop must not invoke Completed.");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Idle }),
                "Idle -> Idle Stop is not a state change.");
        }

        [Test]
        public void Pause_Resume_Stop_AreIdempotent_AndTickIgnoredWhenNotPlaying()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            var states = RecordStates(Runner);
            var completed = 0;
            Runner.Completed += _ => completed++;

            // Calls before Play are safe no-ops.
            Runner.Pause();
            Runner.Resume();
            Runner.Stop();
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(states, Is.Empty);
            Assert.That(node.LastRuntime, Is.Null);

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.25f);
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.25f));

            Runner.Pause();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Runner.Pause();
            Runner.Pause();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Paused }));

            var ticks = node.LastRuntime.TickCalls;
            Runner.Tick(0.5f);
            Runner.Tick(0f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f), "Paused: time does not advance.");
            Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(ticks), "Paused: no node ticks.");
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));

            Runner.Resume();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Resume();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Paused, ActRunnerState.Playing }));

            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.5f));

            // Stop: exits at the current local time, disposes once, resets time and duration.
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 0.5f }));
            Assert.That(node.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(states.Last(), Is.EqualTo(ActRunnerState.Idle));

            var count = states.Count;
            Runner.Stop();
            Runner.Pause();
            Runner.Resume();
            Runner.Tick(0.5f);
            Assert.That(states.Count, Is.EqualTo(count), "Repeated Stop/Pause/Resume in Idle are silent no-ops.");
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1), "Stop is idempotent: exit/dispose happen once.");
            Assert.That(node.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(completed, Is.Zero);
        }

        [Test]
        public void RepeatedPlay_CleansPreviousSessionFirst_ThenStartsFreshAtZero()
        {
            var a = Probe("A", 0f, 2f);
            Track(a);
            var states = RecordStates(Runner);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.5f);
            var first = a.LastRuntime;
            Assert.That(first.EnterCalls, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));

            // Playing again while active: old session exits at its current local time and is disposed once.
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(first.ExitCalls, Is.EqualTo(1));
            Assert.That(first.ExitLocals, Is.EqualTo(new[] { 0.5f }));
            Assert.That(first.DisposeCalls, Is.EqualTo(1));
            Assert.That(a.CreateRuntimeCalls, Is.EqualTo(2));
            var second = a.LastRuntime;
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second.EnterCalls, Is.Zero);
            Assert.That(second.DisposeCalls, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.EqualTo(2f));
            Assert.That(started, Is.EqualTo(2), "Each Play starts a new session.");

            Runner.Tick(0.25f);
            Assert.That(second.LastTickLocal, Is.EqualTo(0.25f));
            Assert.That(first.TickCalls, Is.EqualTo(1), "Old runtime is never ticked again.");

            // Play while paused also cleans the old session first.
            Runner.Pause();
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(second.ExitCalls, Is.EqualTo(1));
            Assert.That(second.ExitLocals, Is.EqualTo(new[] { 0.25f }));
            Assert.That(second.DisposeCalls, Is.EqualTo(1));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(a.CreateRuntimeCalls, Is.EqualTo(3));

            // Play after natural completion also starts clean.
            Runner.Tick(2f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(a.CreateRuntimeCalls, Is.EqualTo(4));
            Assert.That(states.Count(s => s == ActRunnerState.Playing), Is.EqualTo(4));
        }

        [Test]
        public void Stop_MidInterval_IsSilentForEvents_ExitsAndDisposesOnce_AndAllowsReplay()
        {
            var keyNode = new ActEventKeyNode { id = "key", key = "both", trigger = ActEventTrigger.Both, start = 0.25f, length = 1f };
            var probe = Probe("P", 0f, 2f);
            Track(keyNode);
            Track(probe);
            var events = new List<ActEventContext>();
            Runner.Subscribe("both", events.Add);
            var completed = 0;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.5f);
            Assert.That(events.Count, Is.EqualTo(1), "Enter event fired before stop.");
            Assert.That(events[0].Phase, Is.EqualTo(ActEventPhase.Enter));

            Runner.Stop();
            Assert.That(events.Count, Is.EqualTo(1), "Stop exits nodes for cleanup but does not dispatch event-key callbacks.");
            Assert.That(probe.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(probe.LastRuntime.ExitLocals, Is.EqualTo(new[] { 0.5f }));
            Assert.That(probe.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(completed, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);

            // Replay works with a fresh runtime and fresh events; no leaked old subscription/state.
            events.Clear();
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.25f);
            Assert.That(events.Count, Is.EqualTo(1));
            Runner.Tick(1f);
            Assert.That(events.Count, Is.EqualTo(2));
            Assert.That(events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(events[1].Time, Is.EqualTo(1.25f));
            Assert.That(probe.CreateRuntimeCalls, Is.EqualTo(2));
        }

        [Test]
        public void Tick_ZeroNegativeOrNaN_EntersZeroStartOnce_AndDoesNotReenter()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            Assert.That(Runner.Play(_asset), Is.True);

            Runner.Tick(-1f);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.EnterLocals, Is.EqualTo(new[] { 0f }));
            Assert.That(node.LastRuntime.TickLocals, Is.EqualTo(new[] { 0f }));

            Runner.Tick(float.NaN);
            Runner.Tick(0f);
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1), "Repeated zero ticks must not re-enter.");
            Assert.That(node.LastRuntime.TickCalls, Is.EqualTo(1), "Zero-length advance at the same time does not re-tick.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Tick(0.25f);
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.25f));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
        }

        [Test]
        public void Speed_ScalesTimeStepOnly_NotDurationOrLocalMapping_AndZeroFreezes()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.Duration, Is.EqualTo(1f));

            Runner.Speed = 2f;
            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.5f));
            Assert.That(Runner.Duration, Is.EqualTo(1f), "Speed must not change timeline duration or node stretch mapping.");

            Runner.Speed = 0.5f;
            Runner.Tick(0.2f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(node.LastRuntime.LastTickLocal, Is.EqualTo(0.6f).Within(1e-5f));

            Runner.Speed = 0f;
            Runner.Tick(5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.6f).Within(1e-5f), "Speed 0 freezes time but keeps Playing.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Speed = 1f;
            Runner.Tick(0.4f); // 0.6 + 0.4 = 1.0 -> completes
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 1f }));
        }

        [Test]
        public void EmptyAct_CompletesImmediately_WithStartedAndCompletedOnce()
        {
            var empty = ActAsset.CreateNew();
            try
            {
                Assert.That(empty.Duration, Is.Zero);
                var states = RecordStates(Runner);
                var started = 0;
                var completed = 0;
                var failed = 0;
                Runner.Started += _ => started++;
                Runner.Completed += _ => completed++;
                Runner.Failed += _ => failed++;

                Assert.That(Runner.Play(empty), Is.True);
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(Runner.CurrentTime, Is.Zero);
                Assert.That(Runner.Duration, Is.Zero);
                Assert.That(started, Is.EqualTo(1), "Started fires when playback enters Playing, even for an empty Act.");
                Assert.That(completed, Is.EqualTo(1), "Duration <= 0 completes synchronously in Play.");
                Assert.That(failed, Is.Zero);
                Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing, ActRunnerState.Idle }));

                Runner.Tick(1f);
                Runner.Pause();
                Runner.Resume();
                Assert.That(completed, Is.EqualTo(1));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(Runner.CurrentTime, Is.Zero);

                // Empty Act can be replayed.
                Assert.That(Runner.Play(empty), Is.True);
                Assert.That(completed, Is.EqualTo(2));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(empty);
            }
        }

        // ---------------------------------------------------------------- Loop

        [Test]
        public void Loop_WrapsAtDuration_ResetsRoundState_AndRefiresEntersEachRound()
        {
            var node = Probe("A", 0.25f, 0.5f);
            Track(node);
            Runner.Loop = true;
            var states = RecordStates(Runner);
            var completed = 0;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.Duration, Is.EqualTo(0.75f));

            Runner.Tick(0.25f); // t=0.25 enter
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(ProbeLog.Entries.Count(e => e.StartsWith("A:enter", StringComparison.Ordinal)), Is.EqualTo(1));

            Runner.Tick(0.75f); // cross end at 0.75, then 0.25 into round 2 -> enter at 0.25
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(2), "Loop re-enters the node in the next round.");
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(1), "Round 1 exit happened exactly once at its end.");
            Assert.That(node.LastRuntime.ExitLocals, Is.EqualTo(new[] { 0.5f }));
            Assert.That(node.LastRuntime.RoundResetCalls, Is.EqualTo(1), "Round reset hook fires once at the wrap.");
            Assert.That(node.LastRuntime.DisposeCalls, Is.Zero, "Loop never disposes runtimes.");
            Assert.That(completed, Is.Zero, "Loop never completes naturally.");
            Assert.That(ProbeLog.Entries.Count(e => e.StartsWith("A:enter", StringComparison.Ordinal)), Is.EqualTo(2));

            // Exact landing on Duration: the same Tick rewinds to 0 and stays Playing; the 0.25-start node is not
            // entered until the advance actually reaches 0.25 in the new round.
            Runner.Tick(0.5f); // .25 -> .75 exactly: end boundary, rewind, remaining = 0
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(node.LastRuntime.RoundResetCalls, Is.EqualTo(2));
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(2));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(2), "No premature enter at t=0 for a node starting at 0.25.");

            Runner.Tick(0f); // zero tick at t=0 of the new round: still no entry
            Assert.That(Runner.CurrentTime, Is.EqualTo(0f));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(2));
            Runner.Tick(0.25f);
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(3));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(node.LastRuntime.RoundResetCalls, Is.EqualTo(2));
            Assert.That(node.LastRuntime.DisposeCalls, Is.Zero);

            // Speed composes with Loop: from t=0.25 a scaled 1.0s tick (Speed 4) wraps once and ends at t=0.5 in the next round.
            Runner.Speed = 4f;
            Runner.Tick(0.25f); // scaled 1.0s: 0.25 -> 0.75 (end, rewind) -> 0.5 in the next round
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(node.LastRuntime.RoundResetCalls, Is.EqualTo(3));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(4));
            Assert.That(node.LastRuntime.ExitCalls, Is.EqualTo(3));
            Assert.That(completed, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }), "Looping never changes state.");
        }

        [Test]
        public void Loop_NodeAtZeroStart_ReentersEveryRound_AndKeepLikeRoundStateIsReset()
        {
            var probe = new PassProbeNode { id = "runner-pass", tag = "RP", start = 0f, length = 0.5f };
            Track(probe);
            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.25f);
            Assert.That(ProbeLog.Entries.Count(e => e == "RP:enter@0/0"), Is.EqualTo(1));
            Runner.Tick(0.5f); // 0.25 -> 0.5 end, rewind, then 0.25 into round 2 -> enter at 0
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(ProbeLog.Entries.Count(e => e == "RP:enter@0/0"), Is.EqualTo(2));
            Assert.That(ProbeLog.Entries.Count(e => e.StartsWith("RP:exit@0.5/0.5", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(probe.LastPass.RoundResetCalls, Is.EqualTo(1));
            Assert.That(probe.LastPass.DisposeCalls, Is.Zero);
        }

        // ---------------------------------------------------------------- 错误路径

        [Test]
        public void Play_NullAsset_FailsWithReason_EntersError_AndStopRecovers()
        {
            var states = RecordStates(Runner);
            var failed = 0;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(null), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.LastError, Does.Contain("没有可播放的 Act"));
            Assert.That(Runner.Problems.Any(p => p.IsError), Is.True);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Error }));

            // Error is stable; ticks do nothing; Pause/Resume are no-ops.
            Runner.Tick(1f);
            Runner.Pause();
            Runner.Resume();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Error, ActRunnerState.Idle }));
        }

        [Test]
        public void Play_InvalidStructure_FailsWithLocatedErrors_WithoutEnteringOrCreatingRuntimes()
        {
            var first = Probe("A", 0f, 1f);
            var overlap = Probe("B", 0.5f, 1f);
            var badKey = new ActEventKeyNode { id = "event-1", key = " ", start = 0f, length = 0.5f };
            Track(first, overlap);
            Track(badKey);
            var states = RecordStates(Runner);
            var failed = 0;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Error }));
            Assert.That(first.CreateRuntimeCalls + overlap.CreateRuntimeCalls, Is.Zero, "Invalid Act must not create runtimes.");
            Assert.That(overlap.CreateRuntimeCalls, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "B-id" && p.Message.Contains("重叠") && p.TrackIndex == 0), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "event-1" && p.Message.Contains("key") && p.TrackIndex == 1), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.LastError, Does.Contain("Error").Or.Contain("轨道").Or.Contain("重叠").Or.Contain("key"),
                "LastError summarises the located reason: " + Runner.LastError);
            Assert.That(Runner.LastError, Is.Not.Null.And.Not.Empty);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
        }

        [Test]
        public void AsyncPrepare_PlaysOnlyWhenReady_AndStaysPreparingUntilThen()
        {
            var ready = Probe("R", 0f, 1f);
            var slow = Probe("S", 0.5f, 0.5f);
            slow.asyncPrepare = true;
            Track(ready);
            Track(slow);
            var states = RecordStates(Runner);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing }));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.EqualTo(1f));
            Assert.That(started, Is.Zero, "Started fires only after all resources are ready.");
            Assert.That(ready.LastRuntime.PrepareCalls, Is.EqualTo(1));
            Assert.That(slow.LastRuntime.PrepareCalls, Is.EqualTo(1));

            // Ticks while preparing are ignored; no node enters before every node is ready.
            Runner.Tick(0.5f);
            Runner.PhysicsStep(0.02f);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ready.LastRuntime.EnterCalls + slow.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(ready.LastRuntime.FixedStepCalls + slow.LastRuntime.FixedStepCalls, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));

            // Completion happens from an async callback (outside Tick): runner transitions to Playing itself.
            slow.LastRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Playing }));
            Assert.That(ready.LastRuntime.EnterCalls, Is.Zero, "Entering is still driven by Tick, not by Prepare completion.");

            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(ready.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(slow.LastRuntime.EnterCalls, Is.Zero);
            Runner.Tick(0.5f); // t = 0.75 -> slow entered at 0.5
            Assert.That(slow.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(ready.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
        }

        [Test]
        public void AsyncPrepare_Failure_DisablesOnlyFailingNode_PlaysReadySibling_ReleasesLoaderOnceAtEnd()
        {
            var ok = Probe("OK", 0f, 1f);
            var slow = Probe("FAIL", 0.5f, 0.5f);
            slow.asyncPrepare = true;
            Track(ok);
            Track(slow);

            var ownership = new LoaderOwnership(Runner);
            var created = ownership.Created;
            var released = ownership.Released;

            var states = RecordStates(Runner);
            var failed = 0;
            Runner.Failed += _ => failed++;
            var completed = 0;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0], Is.InstanceOf<EditorFallbackLoader>(), "The factory seam borrows a real pooled fallback loader.");
            Assert.That(created[0].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.True);

            slow.LastRuntime.CompletePrepare(false, "资源加载失败：missing.clip");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "单节点 prepare 失败只禁用该节点；OK 已就绪 → 正常进入 Playing。");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(failed, Is.Zero, "节点局部失败不触发 Failed。");
            Assert.That(completed, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Playing }));
            Assert.That(ok.LastRuntime.DisposeCalls, Is.Zero, "A ready sibling runtime stays alive.");
            Assert.That(slow.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.EnterCalls + slow.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(released, Is.Empty, "The session is still alive, so the owned loader is still borrowed.");
            Assert.That(created[0].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                                p.NodeId == "FAIL-id" && p.Message == "资源加载失败：missing.clip"), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.LastError, Is.Null, "节点局部失败不设置 LastError。");
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);

            // The ready sibling plays normally through the end; the disabled node never enters.
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ok.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.TickCalls, Is.EqualTo(1));
            Assert.That(slow.LastRuntime.EnterCalls, Is.Zero);
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "Only the good sibling's timeline ends; natural completion.");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(released.Count, Is.EqualTo(1), "Owned loader is returned exactly once at natural end.");
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created[0].spawned, Is.False, "DeSpawnLoader deinitialises the real loader and returns it to the pool.");
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.False);
            Assert.That(Runner.AssetLoader, Is.Null);

            // Late success from the already-disabled node must be ignored entirely.
            slow.LastRuntime.CompletePrepare(true);
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f), "自然播完后 CurrentTime 停在 Duration（Stop 才归零）。");
            Assert.That(failed, Is.Zero);
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(slow.LastRuntime.EnterCalls, Is.Zero);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(released.Count, Is.EqualTo(1), "Stop after failure must not release the loader again.");
            Assert.That(ok.LastRuntime.DisposeCalls, Is.EqualTo(1));
        }

        [Test]
        public void SyncPrepareFailure_DisablesOnlyFailingNode_PlayStillReturnsTrue_AndReportsNodeError()
        {
            var ok = Probe("OK", 0f, 1f);
            var failing = Probe("BAD", 0f, 1f);
            failing.prepareError = "准备阶段失败：字段缺失";
            Track(ok);
            Track(failing);
            var events = new List<string>();
            Runner.Started += _ => events.Add("started");
            Runner.Failed += _ => events.Add("failed");
            Runner.Completed += _ => events.Add("completed");

            Assert.That(Runner.Play(_asset), Is.True, "单节点 prepare 失败只禁用该节点，不使 Play 失败。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(events, Is.EqualTo(new[] { "started" }));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "BAD-id" && p.TrackIndex == 1 &&
                                                p.NodeIndex == 0 && p.Message == "准备阶段失败：字段缺失"), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(ok.LastRuntime.DisposeCalls, Is.Zero, "The good sibling runtime stays alive.");
            Assert.That(failing.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(ok.LastRuntime.EnterCalls, Is.Zero);
            Assert.That(Runner.CurrentTime, Is.Zero);

            // The good sibling plays; the disabled node is skipped.
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ok.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(failing.LastRuntime.EnterCalls, Is.Zero);
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(events, Is.EqualTo(new[] { "started", "completed" }));
        }

        [Test]
        public void Stop_DuringPreparing_CancelsSession_ReleasesLoaderOnce_AndIgnoresLateCallbacks()
        {
            var slow = Probe("S", 0f, 1f);
            slow.asyncPrepare = true;
            Track(slow);
            var ownership = new LoaderOwnership(Runner);
            var created = ownership.Created;
            var released = ownership.Released;
            var states = RecordStates(Runner);
            var started = 0;
            var completed = 0;
            var failed = 0;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));
            var runtime = slow.LastRuntime;

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1), "Cancellation during Prepare disposes the pending runtime.");
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created[0].spawned, Is.False);
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.False);
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Idle }));
            Assert.That(started + completed + failed, Is.Zero);

            // Late success/failure callbacks from the cancelled session are ignored.
            runtime.CompletePrepare(true);
            runtime.CompletePrepare(false, "迟到的失败");
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(runtime.EnterCalls + runtime.TickCalls, Is.Zero);
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Idle }));
            Assert.That(started + completed + failed, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty, "Late callbacks must not mutate the stopped session's problems.");

            // A fresh Play after cancellation works normally and does not receive the old callback.
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(2));
            Assert.That(created[1].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[1]));
            Assert.That(released.Count, Is.EqualTo(1), "Borrowing a fresh loader does not release again.");
            Assert.That(slow.CreateRuntimeCalls, Is.EqualTo(2));
            var fresh = slow.LastRuntime;
            Assert.That(fresh, Is.Not.SameAs(runtime));
            fresh.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(fresh.EnterCalls, Is.EqualTo(1));
        }

        [Test]
        public void RepeatedPlay_WhilePreparing_CleansOldPendingSession_AndIgnoresItsLateCompletion()
        {
            var slow = Probe("S", 0f, 1f);
            slow.asyncPrepare = true;
            Track(slow);
            var ownership = new LoaderOwnership(Runner);
            var created = ownership.Created;
            var released = ownership.Released;

            Assert.That(Runner.Play(_asset), Is.True);
            var firstRuntime = slow.LastRuntime;
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(firstRuntime.DisposeCalls, Is.EqualTo(1), "Re-Play cleans up the old pending session first.");
            Assert.That(released.Count, Is.EqualTo(1), "Old owned loader is returned before the new session borrows another.");
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created.Count, Is.EqualTo(2));
            Assert.That(created[1].spawned, Is.True, "The pooled loader is initialised again for the new session.");
            Assert.That(Runner.AssetLoader, Is.SameAs(created[1]));
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[1]), Is.True);
            Assert.That(slow.CreateRuntimeCalls, Is.EqualTo(2));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            var secondRuntime = slow.LastRuntime;

            firstRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing), "Old session's late completion must not start the new session.");
            firstRuntime.CompletePrepare(false, "旧会话迟到失败");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Runner.Problems, Is.Empty);

            secondRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(secondRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(firstRuntime.EnterCalls, Is.Zero);
        }

        [Test]
        public void NodeFaultDuringTick_DisablesOnlyThatNode_KeepsPlaying_UpdatesProblems_AndCompletesNormally()
        {
            var bad = Probe("BAD", 0f, 1f);
            bad.throwOnTick = true;
            var other = Probe("OTHER", 0f, 1f);
            Track(bad);
            Track(other);
            var states = RecordStates(Runner);
            var failed = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "节点 Tick 异常不再让 Runner 进入 Error。");
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(Runner.Duration, Is.EqualTo(1f));
            Assert.That(failed, Is.Zero);
            Assert.That(completed, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                p.NodeId == "BAD-id" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                p.Message.Contains("OnTick") && p.Message.Contains("probe tick boom")), Is.True,
                DescribeProblems(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(bad.LastRuntime.ExitCalls, Is.EqualTo(1), "Faulted active node is still exited during cleanup.");
            Assert.That(bad.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(other.LastRuntime.DisposeCalls, Is.Zero, "The good sibling runtime stays alive and playing.");
            Assert.That(other.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(other.LastRuntime.TickCalls, Is.EqualTo(1));

            var badTicks = bad.LastRuntime.TickCalls;
            var otherTicks = other.LastRuntime.TickCalls;
            Runner.Tick(0.5f);
            Assert.That(bad.LastRuntime.TickCalls, Is.EqualTo(badTicks));
            Assert.That(other.LastRuntime.TickCalls, Is.GreaterThan(otherTicks), "The good sibling keeps ticking after the bad one is disabled.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "The remaining sibling completes naturally at the end.");
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(other.LastRuntime.ExitCalls, Is.EqualTo(1));
            Assert.That(other.LastRuntime.DisposeCalls, Is.EqualTo(1));
            Assert.That(bad.LastRuntime.ExitCalls, Is.EqualTo(1), "No duplicate exit for the disabled node.");
            Assert.That(bad.LastRuntime.DisposeCalls, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);

            // Recoverable: fixing the node data and playing again works.
            bad.throwOnTick = false;
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(bad.CreateRuntimeCalls, Is.EqualTo(2));
        }

        // ---------------------------------------------------------------- 加载器所有权

        [Test]
        public void OwnedLoader_IsCreatedAndReturnedExactlyOncePerSession_OnStopCompletionReplayAndDestroy()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            var ownership = new LoaderOwnership(Runner);
            var created = ownership.Created;
            var released = ownership.Released;

            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0], Is.InstanceOf<EditorFallbackLoader>(), "SpawnLoader returns the real pooled editor fallback loader.");
            Assert.That(created[0].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.True);
            var firstLoader = created[0];

            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(firstLoader));
            Assert.That(firstLoader.spawned, Is.False, "DeSpawnLoader deinitialises the real loader before returning it to the pool.");
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(firstLoader), Is.False);
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(1), "Repeated Stop never double-returns the loader.");

            // Natural completion returns the owned loader exactly once.
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(created.Count, Is.EqualTo(2));
            Assert.That(created[1].spawned, Is.True, "The pooled loader is initialised for the new session.");
            Assert.That(Runner.AssetLoader, Is.SameAs(created[1]));
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(created[1]));
            Assert.That(created[1].spawned, Is.False);
            Assert.That(Runner.AssetLoader, Is.Null);
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(2));

            // Play then re-Play returns the first owned loader before borrowing the next.
            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.25f);
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(created.Count, Is.EqualTo(4));
            Assert.That(released.Count, Is.EqualTo(3));
            Assert.That(released[2], Is.SameAs(created[2]));
            Assert.That(created[3].spawned, Is.True);
            Assert.That(Runner.AssetLoader, Is.SameAs(created[3]));
        }

        [Test]
        public void InjectedLoader_IsBorrowedNeverReturned_AndTakesPrecedenceOverOwnedFactory()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            var injected = AssetUtils.SpawnLoader("injected");
            var ownership = new LoaderOwnership(Runner, "owned");
            var ownedCreated = ownership.Created;
            var ownedReleased = ownership.Released;
            try
            {
                Assert.That(injected, Is.InstanceOf<EditorFallbackLoader>());
                Assert.That(injected.spawned, Is.True);

                Runner.SetAssetLoader(injected);
                Assert.That(Runner.AssetLoader, Is.SameAs(injected));
                Assert.That(Runner.Play(_asset), Is.True);
                Assert.That(Runner.AssetLoader, Is.SameAs(injected));
                Assert.That(ownedCreated, Is.Empty, "An injected loader takes precedence over the owned factory.");
                Assert.That(node.LastCompileContext, Is.Not.Null);
                Assert.That(node.LastCompileContext.Loader, Is.SameAs(injected), "Compile context exposes the borrowed loader to nodes.");
                Runner.Tick(0.5f);
                Runner.Stop();
                Assert.That(Runner.AssetLoader, Is.SameAs(injected), "Injected loader ownership stays with the caller after Stop.");
                Assert.That(ownedReleased, Is.Empty);
                Assert.That(injected.spawned, Is.True, "Runner must not Deinit a borrowed loader.");
                Assert.That(AssetUtils.GetAllActiveLoaders().Contains(injected), Is.True);

                // Replay reuses the same injected loader.
                Assert.That(Runner.Play(_asset), Is.True);
                Runner.Tick(1f);
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(ownedCreated, Is.Empty);
                Assert.That(ownedReleased, Is.Empty);
                Assert.That(injected.spawned, Is.True);

                // Clearing the injection falls back to the owned factory path.
                Runner.SetAssetLoader(null);
                Assert.That(Runner.AssetLoader, Is.Null);
                Assert.That(Runner.Play(_asset), Is.True);
                Assert.That(ownedCreated.Count, Is.EqualTo(1));
                Assert.That(ownedCreated[0], Is.Not.SameAs(injected), "The pool hands out another loader while the injected one is still held.");
                Assert.That(ownedCreated[0].spawned, Is.True);
                Assert.That(Runner.AssetLoader, Is.SameAs(ownedCreated[0]));
                Runner.Stop();
                Assert.That(ownedReleased.Count, Is.EqualTo(1));
                Assert.That(ownedReleased[0], Is.SameAs(ownedCreated[0]));
                Assert.That(ownedCreated[0].spawned, Is.False);
                Assert.That(Runner.AssetLoader, Is.Null);
                Assert.That(injected.spawned, Is.True, "The caller-owned injected loader is still alive after the owned one is returned.");
            }
            finally
            {
                Runner.Dispose();
                if (injected.spawned)
                {
                    AssetUtils.DeSpawnLoader(injected);
                }
            }
        }

        [Test]
        public void LoaderFactory_NullRestoresDefault_AndNullCreationFailsPlayCleanly()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            var released = 0;
            Runner.SetLoaderFactory(() => null, _ => released++);
            var failed = 0;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(_asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.LastError, Does.Contain("加载器"));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(released, Is.Zero);
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(node.CreateRuntimeCalls, Is.Zero, "No compile/runtimes happen when no loader can be obtained.");
            Assert.That(Runner.Problems.Any(p => p.IsError && p.Message.Contains("加载器")), Is.True);

            // Clearing both callbacks restores the default AssetUtils spawn path (pooled EditorFallbackLoader).
            Runner.SetLoaderFactory(null, null);
            Runner.Stop();
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.AssetLoader, Is.Not.Null);
            Assert.That(Runner.AssetLoader, Is.InstanceOf<EditorFallbackLoader>());
            Assert.That(Runner.AssetLoader.spawned, Is.True);
            Assert.That(Runner.AssetLoader.tag, Is.EqualTo(nameof(ActRunner)));
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(Runner.AssetLoader), Is.True);

            var defaultLoader = Runner.AssetLoader;
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(defaultLoader.spawned, Is.False, "Stop returns the default owned loader to the pool.");
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(defaultLoader), Is.False);
        }

        // ---------------------------------------------------------------- OnDestroy 与多 Runner

        [Test]
        public void OnDestroyCleanupPath_ExitsActiveDisposesAndReleasesLoader_WithoutCompleted()
        {
            var node = Probe("A", 0f, 2f);
            Track(node);
            var runner = NewRunner("Act04_ToDestroy", out var go);
            var ownership = new LoaderOwnership(runner);
            var created = ownership.Created;
            var released = ownership.Released;
            var completed = 0;
            var failed = 0;
            runner.Completed += _ => completed++;
            runner.Failed += _ => failed++;

            Assert.That(runner.Play(_asset), Is.True);
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0].spawned, Is.True);
            Assert.That(runner.AssetLoader, Is.SameAs(created[0]));
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.True);
            runner.Tick(0.5f);
            var runtime = node.LastRuntime;
            Assert.That(runtime.EnterCalls, Is.EqualTo(1));

            // Unity does not send OnDestroy messages for non-scene objects during EditMode tests (SendMessage trips
            // the engine "ShouldRunBehaviour" assert), so exercise the same cleanup path that OnDestroy calls.
            // OnDestroy() itself is a single delegating call to Dispose().
            runner.Dispose();
            Assert.That(node.LastRuntime, Is.SameAs(runtime));
            Assert.That(runtime.ExitCalls, Is.EqualTo(1), "Destroy cleanup exits the active node at the current local time.");
            Assert.That(runtime.ExitLocals, Is.EqualTo(new[] { 0.5f }));
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1), "Destroy cleanup disposes each runtime exactly once.");
            Assert.That(released.Count, Is.EqualTo(1), "Destroy cleanup returns the owned loader once.");
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created[0].spawned, Is.False);
            Assert.That(runner.AssetLoader, Is.Null);
            Assert.That(AssetUtils.GetAllActiveLoaders().Contains(created[0]), Is.False);
            Assert.That(completed, Is.Zero);
            Assert.That(failed, Is.Zero);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runner.CurrentTime, Is.Zero);

            // Calling public APIs / cleanup again is safe and does not double-dispose.
            runner.Dispose();
            runner.Stop();
            runner.Tick(1f);
            Assert.That(runtime.ExitCalls, Is.EqualTo(1));
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));

            UnityEngine.Object.DestroyImmediate(go);
        }

        [Test]
        public void OnDestroy_WhilePreparing_DisposesPendingRuntime_AndIgnoresLateCallback()
        {
            var slow = Probe("S", 0f, 1f);
            slow.asyncPrepare = true;
            Track(slow);
            var runner = NewRunner("Act04_PreparingDestroy", out var go);
            var ownership = new LoaderOwnership(runner);
            var created = ownership.Created;
            var released = ownership.Released;
            Assert.That(runner.Play(_asset), Is.True);
            var runtime = slow.LastRuntime;
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(created[0].spawned, Is.True);
            Assert.That(runner.AssetLoader, Is.SameAs(created[0]));

            // Direct cleanup path (what OnDestroy calls) is callable in EditMode; Dispose is idempotent.
            runner.Dispose();
            runner.Dispose();
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created[0].spawned, Is.False);
            Assert.That(runner.AssetLoader, Is.Null);
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));

            runtime.CompletePrepare(true);
            Assert.That(runtime.EnterCalls, Is.Zero);
            Assert.That(runtime.DisposeCalls, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            UnityEngine.Object.DestroyImmediate(go);
        }

        [Test]
        public void TwoRunners_SameAsset_KeepIndependentSessionsEventsAndCleanup()
        {
            var keyNode = new ActEventKeyNode { id = "key", key = "ping", trigger = ActEventTrigger.Both, start = 0f, length = 1f };
            var probe = Probe("P", 0f, 1f);
            Track(keyNode);
            Track(probe);
            var runner2 = NewRunner("Act04_SecondRunner", out var go2);
            var events1 = new List<ActEventContext>();
            var events2 = new List<ActEventContext>();
            Runner.Subscribe("ping", events1.Add);
            runner2.Subscribe("ping", events2.Add);

            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(runner2.Play(_asset), Is.True);
            Assert.That(probe.CreateRuntimeCalls, Is.EqualTo(2), "Each runner compiles its own runtime state for the same asset.");

            Runner.Tick(0.25f);
            runner2.Tick(0.75f);
            Assert.That(events1.Count, Is.EqualTo(1));
            Assert.That(events2.Count, Is.EqualTo(1));
            Assert.That(events1[0].Runner, Is.SameAs(Runner));
            Assert.That(events2[0].Runner, Is.SameAs(runner2));
            Assert.That(events1[0].Target, Is.SameAs(Target));
            Assert.That(events2[0].Target, Is.SameAs(go2));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(runner2.CurrentTime, Is.EqualTo(0.75f));

            Runner.Stop();
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runner2.State, Is.EqualTo(ActRunnerState.Playing), "Stopping one runner does not affect the other.");
            runner2.Tick(0.25f); // 1.0 -> exit + complete
            Assert.That(events2.Count, Is.EqualTo(2));
            Assert.That(events2[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(runner2.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            // Asset node data untouched by either session.
            Assert.That(keyNode.key, Is.EqualTo("ping"));
            Assert.That(keyNode.start, Is.EqualTo(0f));
            Assert.That(keyNode.length, Is.EqualTo(1f));
            Assert.That(_asset.tracks[0].nodes[0], Is.SameAs(keyNode));
            Assert.That(_asset.tracks[1].nodes[0], Is.SameAs(probe));
        }

        // ---------------------------------------------------------------- Seek / PhysicsStep 入口

        [Test]
        public void Seek_RequiresLiveSession_AndRebuildsActiveNodesSilently()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 0.5f, 1f);
            Track(a);
            Track(b);
            Assert.That(Runner.Seek(0.5f), Is.False, "Seek before Play is rejected.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            Assert.That(Runner.Play(_asset), Is.True);
            Runner.Tick(0.25f);
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.Zero);

            Assert.That(Runner.Seek(1.25f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.25f));
            Assert.That(a.LastRuntime.ExitCalls, Is.EqualTo(2),
                "Once to leave the pre-seek active state at local 0.25, once when the rebuild crosses A's end at 1.0.");
            Assert.That(a.LastRuntime.ExitLocals.Last(), Is.EqualTo(1f));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.LastTickLocal, Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(Runner.Problems, Is.Empty);

            Runner.Seek(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f));
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(3), "A re-entered on each rebuild from 0.");
            Assert.That(b.LastRuntime.ExitCalls, Is.EqualTo(1), "B was active at 1.25 and exited silently when rebuilding to 0.25.");

            // Paused + Seek stays Paused; Tick does not advance; Resume continues from the seek target.
            Runner.Pause();
            Assert.That(Runner.Seek(0.75f), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.75f));
            Runner.Tick(1f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.75f));
            Runner.Resume();
            Runner.Tick(0.25f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-5f));

            // Clamped seek to duration: still Playing (does not auto-complete until a Tick reaches the end).
            Assert.That(Runner.Seek(50f), Is.True);
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f));
            Runner.Tick(0.1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1.5f));

            // Seek after completion is rejected.
            Assert.That(Runner.Seek(0.5f), Is.False);
        }

        [Test]
        public void PhysicsStep_Manual_OnlyAppliesWhilePlaying_AndNotWhilePausedOrPreparing()
        {
            var a = Probe("A", 0f, 1f);
            var b = Probe("B", 0.5f, 1f);
            Track(a);
            Track(b);

            Assert.That(Runner.PhysicsStep(0.02f), Is.False, "Idle: ignored.");
            Assert.That(Runner.Play(_asset), Is.True);
            Assert.That(Runner.PhysicsStep(0.02f), Is.True, "Playing but before first Tick: no active node yet, still a valid step.");
            Assert.That(a.LastRuntime.FixedStepCalls, Is.Zero);

            Runner.Tick(0f); // enters A at 0
            Assert.That(Runner.PhysicsStep(0.02f), Is.True);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.FixedStepCalls, Is.Zero);
            Assert.That(Runner.CurrentTime, Is.Zero, "PhysicsStep never advances the timeline.");

            Runner.Pause();
            Assert.That(Runner.PhysicsStep(0.02f), Is.False, "Paused: no force steps.");
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(1));
            Runner.Resume();

            Runner.Tick(0.75f); // t = 0.75: both active
            Assert.That(a.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(b.LastRuntime.EnterCalls, Is.EqualTo(1));
            Assert.That(Runner.PhysicsStep(0.02f), Is.True);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(2));
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(1));

            Runner.Tick(0.25f); // t = 1.0: A ended; B active (until 1.5); natural? duration 1.5 so still playing
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.PhysicsStep(0.02f), Is.True);
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(2), "A ended: no more force steps.");
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));

            Runner.Stop();
            Assert.That(Runner.PhysicsStep(0.02f), Is.False);
            Assert.That(b.LastRuntime.FixedStepCalls, Is.EqualTo(2));
            Assert.That(a.LastRuntime.FixedStepCalls, Is.EqualTo(2));
        }

        [Test]
        public void AutoUpdateFalse_MeansNoImplicitTicks_AndUpdateIsNotRequiredForManualPlayback()
        {
            var node = Probe("A", 0f, 1f);
            Track(node);
            Assert.That(Runner.AutoUpdate, Is.False);
            Assert.That(Runner.Play(_asset), Is.True);
            // No Tick call: even if an editor frame passes, time must remain 0 because autoUpdate is off.
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(node.LastRuntime.EnterCalls, Is.Zero);
            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f));
            Assert.That(node.LastRuntime.EnterCalls, Is.EqualTo(1));
        }
    }
}
