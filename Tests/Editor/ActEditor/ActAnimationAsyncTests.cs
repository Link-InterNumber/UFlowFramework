using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 动画节点异步资源准备接缝（fake IAssetLoader + Runner 注入/工厂）：
    ///  - Prepare 阶段一次发起全部（不同地址）动画加载；全部成功后才进入 Playing（含与其他异步节点共同门禁）；
    ///  - 加载失败 → State=Error（带节点/路径定位、不挂起、已接受资源释放、loader 归还一次）；
    ///  - Stop/重播/Dispose 中断 Preparing 后迟到成功/失败回调被忽略（token/session 间隔），不改新会话或已释放状态；
    ///  - 加载器工厂每会话创建/归还一次、注入加载器不归还；节点在 Dispose 时对已接受地址 Release 一次（不重复/不泄漏）；
    ///  - 同步成功/同步失败、null 资源、加载器抛异常、共享地址只加载/释放一次、Replay/再 Play。
    /// </summary>
    public class ActAnimationAsyncTests : ActAnimationTestBase
    {
        private static readonly AnimationClip ClipA = AnimationTestClips.LinearPositionX(1f, 10f, "clipA");
        private static readonly AnimationClip ClipB = AnimationTestClips.LinearPositionX(1f, 20f, "clipB");

        [Test]
        public void Prepare_AllLoadsStartTogether_PlayOnlyAfterEveryClipReady()
        {
            AddTrack(Animation("a", "a.anim", 0f, 0.5f)); // rate = 1/0.5 = 2
            AddTrack(Animation("b", "b.anim", 0.5f, 0.5f)); // rate = 2
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing }));
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { "a.anim", "b.anim" }),
                "Prepare initiates every animation clip load at once.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(2));
            Assert.That(Loader.PendingCount, Is.EqualTo(2));
            Assert.That(started, Is.Zero, "Started fires only after all clips are ready.");
            Assert.That(Loader.ReleaseCalls, Is.Empty);
            AssertAnimatorOriginal("while preparing");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            // While preparing: ticks / seek / physics steps are ignored; no node enters or evaluates.
            Runner.Tick(0.5f);
            Runner.PhysicsStep(0.02f);
            Assert.That(Runner.Seek(0.25f), Is.False, "Seek is rejected while Preparing.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(Loader.PendingCount, Is.EqualTo(2));
            Assert.That(Loader.Loads[0].Completed, Is.False);
            Assert.That(Loader.Loads[1].Completed, Is.False);

            // Out-of-order completion: B ready first, A still pending -> still Preparing, nothing enters.
            Loader.Loads[1].Complete(ClipB);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "One ready clip must not start playback before every load is ready.");
            Assert.That(started, Is.Zero);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("B ready but A pending");

            // A ready -> all ready -> Playing (outside Tick, from the async callback).
            Loader.Loads[0].Complete(ClipA);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Playing }));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero,
                "Entering is driven by the first Tick, not by Prepare completion.");
            AssertAnimatorOriginal("Playing but before first Tick");

            Runner.Tick(0.25f); // A active: local 0.25 -> source 0.5 -> x 5
            AssertX(5f, "A t=0.25");
            AssertAnimatorTakenOver("A active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Runner.Tick(0.3f); // t=0.55 -> B active: local 0.05 -> source 0.1 -> x 2
            AssertX(2f, "B t=0.55");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Runner.Tick(0.4f); // t=0.95 -> B local 0.45 -> source 0.9 -> x 18 (still active)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(18f, "B t=0.95 -> clipB source 0.9 -> x 18");
            Runner.Tick(0.05f); // t=1.0 -> B local 0.5 -> u=1 settles then exits; end, restored
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after completion");
            Assert.That(Loader.ReleaseCalls, Is.EquivalentTo(new[] { "a.anim", "b.anim" }),
                "Each accepted clip is released exactly once at session end.");
            Assert.That(Loader.ReleaseSuccesses, Is.EquivalentTo(new[] { "a.anim", "b.anim" }));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void Prepare_GateAlsoWaitsForOtherAsyncNodes()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            var probe = new KernelProbeNode { id = "probe", tag = "p", start = 0f, length = 1f, asyncPrepare = true, log = false };
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            AddTrack(probe);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var runtime = probe.LastRuntime;
            Assert.That(runtime, Is.Not.Null);

            // Animation clip ready first; the kernel probe is still preparing -> still Preparing, nothing enters.
            Loader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "A ready clip must not start playback while another node is still preparing.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(runtime.EnterCalls, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.Zero);

            runtime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            AssertAnimatorTakenOver("after both async nodes are ready");
            AssertX(2.5f, "t=0.25");
            Assert.That(runtime.EnterCalls, Is.EqualTo(1));
            Runner.Stop();
            AssertAnimatorOriginal("after Stop");
            var graphsAfterFirstPart = ActAnimationNode.DiagnosticGraphsCreated;
            Assert.That(graphsAfterFirstPart, Is.EqualTo(1), "First part created exactly one graph.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);

            // Reverse order: probe ready first; the clip is still loading -> still Preparing.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            var runtime2 = probe.LastRuntime;
            Assert.That(runtime2, Is.Not.SameAs(runtime));
            runtime2.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "A ready kernel probe must not start playback while the animation clip is still loading.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(graphsAfterFirstPart),
                "No graph is created while the animation clip is still loading.");
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(2),
                "Only the first part's 2 evaluations (enter + t=0 settle) have happened.");
            Assert.That(runtime2.EnterCalls, Is.Zero);
            Loader.Loads[1].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f);
            AssertX(5f, "t=0.5 after reverse-order readiness");
            AssertAnimatorTakenOver("reverse-order readiness");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(graphsAfterFirstPart + 1));
            Runner.Stop();
            AssertAnimatorOriginal("after final Stop");
        }

        [Test]
        public void Prepare_Failure_ReportsNodeAndPath_EntersError_ReleasesReadySiblingClipAndOwnedLoaderOnce()
        {
            var created = UseOwnedLoaderFactory(out var released);
            AddTrack(Animation("a", "a.anim", 0f, 0.5f));
            AddTrack(Animation("b", "b.anim", 0.5f, 0.5f));
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            var loader = created[0];
            Assert.That(Runner.AssetLoader, Is.SameAs(loader));
            Assert.That(loader.LoadAddresses, Is.EqualTo(new[] { "a.anim", "b.anim" }));

            // A's clip arrives and is accepted; B is still pending.
            loader.Loads[0].Complete(ClipA);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            // B fails -> Error (synchronous decision inside the async callback, outside Tick).
            loader.Loads[1].Fail();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Error }));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(started, Is.Zero);
            Assert.That(completed, Is.Zero);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "b" && p.TrackIndex == 1 && p.NodeIndex == 0 &&
                                                p.Message.Contains("动画片段加载失败") && p.Message.Contains("b.anim")), Is.True,
                Describe(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "a"), Is.False, "The ready sibling did not fail.");
            Assert.That(Runner.LastError, Does.Contain("轨道 2").And.Contain("节点 1").And.Contain("b.anim"), Runner.LastError);
            Assert.That(loader.ReleaseCalls, Is.EqualTo(new[] { "a.anim" }),
                "The accepted sibling clip is released once; the failed address was never accepted.");
            Assert.That(loader.ReleaseSuccesses, Is.EqualTo(new[] { "a.anim" }));
            Assert.That(released.Count, Is.EqualTo(1), "The owned loader is returned exactly once on prepare failure.");
            Assert.That(released[0], Is.SameAs(loader));
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertAnimatorOriginal("after prepare failure");

            // Stop after the failure: no double release; problems cleared.
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(loader.ReleaseCalls.Count, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);
        }

        [Test]
        public void Prepare_Failure_WithPendingSibling_LateSuccessIgnored_NoReleaseForUnacceptedClip()
        {
            var created = UseOwnedLoaderFactory(out var released);
            AddTrack(Animation("a", "a.anim", 0f, 0.5f));
            AddTrack(Animation("b", "b.anim", 0.5f, 0.5f));
            var failed = 0;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            var loader = created[0];
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));

            // A fails first while B is still pending -> session fails immediately.
            loader.Loads[0].Fail();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            var problemCount = Runner.Problems.Count;
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "a" && p.Message.Contains("a.anim")), Is.True,
                Describe(Runner.Problems));
            Assert.That(loader.PendingCount, Is.EqualTo(1), "B's request was still in flight when the session failed.");
            Assert.That(released.Count, Is.EqualTo(1));

            // Late success for the cancelled sibling request: ignored completely.
            loader.Loads[1].Complete(ClipB);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems.Count, Is.EqualTo(problemCount), "Late success must not add problems to the failed session.");
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(loader.ReleaseCalls, Is.Empty, "The cancelled pending clip was never accepted, so no Release(address) is issued.");
            Assert.That(loader.ReleaseSuccesses, Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after late success on the failed session");
            Assert.That(released.Count, Is.EqualTo(1));

            // Further late callbacks are still ignored.
            loader.Loads[1].Fail();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Runner.Problems.Count, Is.EqualTo(problemCount));
            Assert.That(loader.ReleaseCalls, Is.Empty);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Stop after failure never returns the loader again.");
            Assert.That(Runner.Problems, Is.Empty);
        }

        [Test]
        public void SyncLoaderFailure_PlayReturnsFalse_EntersError_ReportsLocation_AndReturnsLoaderOnce()
        {
            var created = UseOwnedLoaderFactory(out var released, autoFail: true);
            AddTrack(Animation("anim", "missing.anim", 0f, 1f));
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.False, "A synchronous load failure settles during Play: Play returns false.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(started, Is.Zero);
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1), "The owned loader is returned once after a synchronous prepare failure.");
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(created[0].LoadAddresses, Is.EqualTo(new[] { "missing.anim" }));
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "anim" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                p.Message.Contains("动画片段加载失败") && p.Message.Contains("missing.anim")), Is.True,
                Describe(Runner.Problems));
            Assert.That(Runner.LastError, Does.Contain("missing.anim").And.Contain("轨道 1").And.Contain("节点 1"), Runner.LastError);
            Assert.That(created[0].ReleaseCalls, Is.Empty, "Nothing was accepted, so no Release(address) is issued.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after synchronous load failure");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Repeated cleanup never returns the loader twice.");
        }

        [Test]
        public void Prepare_LoaderThrows_ReportedAsLocatedErrorWithPath_NotHung()
        {
            Runner.SetAssetLoader(null);
            var created = new List<RecordingAssetLoader>();
            var released = new List<RecordingAssetLoader>();
            Runner.SetLoaderFactory(() =>
            {
                var loader = new RecordingAssetLoader { index = 9950, ThrowOnLoad = new InvalidOperationException("boom-loader") };
                created.Add(loader);
                return loader;
            }, loader => released.Add((RecordingAssetLoader)loader));
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.False, "A loader exception during Prepare must fail the session, not escape or hang.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(started, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "anim" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                                p.Message.Contains("动画片段加载失败") && p.Message.Contains("clip.anim") &&
                                                p.Message.Contains("boom-loader")), Is.True, Describe(Runner.Problems));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after loader exception");
        }

        [Test]
        public void CompleteWithNullClip_TreatedAsLoadFailure_NotReady()
        {
            var created = UseOwnedLoaderFactory(out var released);
            AddTrack(Animation("anim", "null.anim", 0f, 1f));
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            created[0].Loads[0].Complete(null);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(started, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError && p.NodeId == "anim" && p.Message.Contains("动画片段加载失败") &&
                                                p.Message.Contains("null.anim")), Is.True, Describe(Runner.Problems));
            Assert.That(created[0].ReleaseCalls, Is.Empty, "A null asset is not accepted, so no Release(address) is issued.");
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after null-clip failure");
        }

        [Test]
        public void Stop_DuringPreparing_ReleasesOwnedLoaderOnce_IgnoresLateSuccessAndFailure()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            var created = UseOwnedLoaderFactory(out var released);
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            var started = 0;
            var failed = 0;
            var completed = 0;
            Runner.Started += _ => started++;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var firstLoader = created[0];

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Idle }));
            Assert.That(released.Count, Is.EqualTo(1), "Stopping while preparing returns the owned loader exactly once.");
            Assert.That(released[0], Is.SameAs(firstLoader));
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(firstLoader.ReleaseCalls, Is.Empty,
                "Pending loads are cancelled by disposal; no Release(address) is issued for an unaccepted clip.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            // Late success for the cancelled session: ignored completely.
            firstLoader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty, "Late success must not mutate the stopped session's problems.");
            Assert.That(started + failed + completed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("late success after Stop");
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(firstLoader.ReleaseCalls, Is.Empty);

            // Late failure for another cancelled session: also ignored, no Error.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var secondLoader = created[1];
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(secondLoader));
            secondLoader.Loads[0].Fail();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty, "Late failure must not mutate the stopped session's problems.");
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(failed, Is.Zero);
            Assert.That(released.Count, Is.EqualTo(2));

            // A fresh Play after the cancellations works normally with its own loader.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var thirdLoader = created[2];
            Assert.That(thirdLoader, Is.Not.SameAs(firstLoader));
            Assert.That(thirdLoader.Loads.Count, Is.EqualTo(1), "Old callbacks never attach to the new session's loader.");
            thirdLoader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            AssertX(2.5f, "fresh session after cancellations");
            AssertAnimatorTakenOver("fresh session after cancellations");
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(3));
            Assert.That(thirdLoader.ReleaseCalls, Is.EqualTo(new[] { "clip.anim" }), "The fresh session's accepted clip is released once.");
            Assert.That(firstLoader.ReleaseCalls.Concat(secondLoader.ReleaseCalls), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void Replay_WhilePreparing_IgnoresOldSessionCallbacks_NewSessionPlaysItsOwnClip()
        {
            var clipOld = AnimationTestClips.LinearPositionX(1f, 10f, "oldClip");
            var clipNew = AnimationTestClips.LinearPositionX(1f, 20f, "newClip");
            AddTrack(Animation("anim", "shared.anim", 0f, 1f));
            var created = UseOwnedLoaderFactory(out var released);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var oldLoader = created[0];

            Assert.That(Runner.Play(Asset), Is.True, "Re-Play while preparing cleans the old pending session and starts a new one.");
            Assert.That(released.Count, Is.EqualTo(1), "Old owned loader is returned once before the new session borrows another.");
            Assert.That(released[0], Is.SameAs(oldLoader));
            Assert.That(created.Count, Is.EqualTo(2));
            var newLoader = created[1];
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.AssetLoader, Is.SameAs(newLoader));

            // Old session's late success must not complete the new session or touch its state.
            oldLoader.Loads[0].Complete(clipOld);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "Old session's late completion must not start the new session.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("old late success must not touch the Animator");
            Assert.That(oldLoader.ReleaseCalls, Is.Empty, "The old cancelled request's clip is not released through the new session's loader.");
            Assert.That(released.Count, Is.EqualTo(1));

            // New session completes with its own clip (different curve end 20) -> samples clipNew.
            newLoader.Loads[0].Complete(clipNew);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f); // L=1, D=1 -> source 0.5 -> clipNew x = 20*0.5 = 10 (clipOld would be 5)
            AssertX(10f, "new session must play clipNew (endValue 20), not the old clip (endValue 10)");
            AssertAnimatorTakenOver("new session active");
            Assert.That(oldLoader.ReleaseCalls, Is.Empty);
            Assert.That(newLoader.ReleaseCalls, Is.Empty, "No release before session end.");
            Runner.Stop();
            Assert.That(newLoader.ReleaseCalls, Is.EqualTo(new[] { "shared.anim" }));
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(newLoader));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after new session Stop");
        }

        [Test]
        public void InjectedLoader_IsBorrowedNeverReturned_NodeReleasesAcceptedAddressOnStop_ReplayReusesIt()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            var ownedCreated = 0;
            var ownedReleased = 0;
            Runner.SetLoaderFactory(() =>
            {
                ownedCreated++;
                return new RecordingAssetLoader();
            }, _ => ownedReleased++);
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader), "Base SetUp injects the fake loader.");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader), "The injected loader is borrowed for the session.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Loader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f);
            AssertX(5f, "t=0.5");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ownedCreated, Is.Zero, "An injected loader takes precedence over the owned factory.");
            Assert.That(ownedReleased, Is.Zero);
            Assert.That(Loader.DeinitCalls, Is.Zero, "Runner must not Deinit a borrowed loader.");
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader));
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "clip.anim" }),
                "The node releases its accepted address through IAssetLoader.Release exactly once.");
            Assert.That(Loader.ReleaseSuccesses, Is.EqualTo(new[] { "clip.anim" }));
            Runner.Stop();
            Assert.That(Loader.ReleaseCalls.Count, Is.EqualTo(1), "Repeated Stop never releases the accepted address twice.");

            // Replay reuses the same injected loader: a new LoadAsync request is issued and released once on Stop.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Loader.Loads.Count, Is.EqualTo(2));
            Loader.Loads[1].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            AssertX(2.5f, "replay t=0.25");
            Runner.Stop();
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "clip.anim", "clip.anim" }));
            Assert.That(Loader.ReleaseSuccesses.Count, Is.EqualTo(2));
            Assert.That(ownedCreated, Is.Zero);
            Assert.That(ownedReleased, Is.Zero);
            AssertAnimatorOriginal("after replay Stop");
        }

        [Test]
        public void Replay_AfterNaturalCompletion_ReloadsClip_AndReleasesOncePerSession()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            var created = UseOwnedLoaderFactory(out var released, autoComplete: true, defaultClip: clip);
            var completed = 0;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "A synchronous fake load settles inside Play.");
            Assert.That(created.Count, Is.EqualTo(1));
            var first = created[0];
            Assert.That(first.Loads.Count, Is.EqualTo(1));
            Assert.That(first.Loads[0].Completed, Is.True);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(first));
            Assert.That(first.ReleaseCalls, Is.EqualTo(new[] { "clip.anim" }));
            Assert.That(first.ReleaseSuccesses, Is.EqualTo(new[] { "clip.anim" }));
            AssertAnimatorOriginal("after natural completion");

            // Replay after natural completion: fresh loader, fresh load, samples at 0 again, restores again.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(created.Count, Is.EqualTo(2));
            var second = created[1];
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second.Loads.Count, Is.EqualTo(1), "Replay asks the (new) loader again: clips are per-session state.");
            Runner.Tick(0.25f);
            AssertX(2.5f, "replay t=0.25");
            AssertAnimatorTakenOver("replay active");
            Assert.That(completed, Is.EqualTo(1));
            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(2));
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(second));
            Assert.That(second.ReleaseCalls, Is.EqualTo(new[] { "clip.anim" }));
            AssertAnimatorOriginal("after replay completion");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void TwoSequentialNodes_SharingOneClipAddress_LoadOnceAndReleaseOncePerSession()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            AddTrack(Animation("a", "shared.anim", 0f, 0.5f));
            AddTrack(Animation("b", "shared.anim", 0.5f, 0.5f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { "shared.anim" }),
                "A shared address is loaded once per session (one in-flight request for both nodes).");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Loader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "Both nodes become ready from the single shared load.");

            Runner.Tick(0.25f); // A: local 0.25, rate=2 -> source 0.5 -> x 5
            AssertX(5f, "A t=0.25");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Runner.Tick(0.25f); // t=0.5 boundary: A settles u=1 (x 10), exits; B enters at local 0 (x 0)
            AssertX(0f, "hand-off to B at t=0.5");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Runner.Tick(0.25f); // t=0.75 -> B local 0.25 -> source 0.5 -> x 5
            AssertX(5f, "B t=0.75");
            Runner.Tick(0.2f); // t=0.95 -> B local 0.45 -> source 0.9 -> x 9 (still active)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(9f, "B t=0.95 -> source 0.9 -> x 9");
            Runner.Tick(0.05f); // t=1.0 -> B u=1 settles then exits; end, restored
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after shared-clip session");
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "shared.anim" }),
                "A shared address is released exactly once per session, not once per node.");
            Assert.That(Loader.ReleaseSuccesses, Is.EqualTo(new[] { "shared.anim" }));

            // Replay loads once again and releases once again.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Loader.Loads.Count, Is.EqualTo(2));
            Loader.Loads[1].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.1f);
            Runner.Stop();
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "shared.anim", "shared.anim" }));
            Assert.That(Loader.ReleaseSuccesses.Count, Is.EqualTo(2));
            AssertAnimatorOriginal("after replay Stop");
        }

        [Test]
        public void Dispose_WhilePreparing_ReleasesOwnedLoaderOnce_AndIgnoresLateCallbacks()
        {
            AddTrack(Animation("anim", "clip.anim", 0f, 1f));
            var created = UseOwnedLoaderFactory(out var released);
            var started = 0;
            var failed = 0;
            Runner.Started += _ => started++;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var loader = created[0];

            Runner.Dispose();
            Runner.Dispose();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Dispose during Preparing returns the owned loader once.");
            Assert.That(released[0], Is.SameAs(loader));
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(loader.ReleaseCalls, Is.Empty);

            loader.Loads[0].Complete(AnimationTestClips.LinearPositionX(1f, 10f));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(started + failed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after dispose while preparing + late success");
            Assert.That(released.Count, Is.EqualTo(1));
        }

        [Test]
        public void Failure_InSessionWithThreeNodes_OnlyFirstFailureDecidesError_OtherClipsNotReleased()
        {
            var clipC = AnimationTestClips.LinearPositionX(1f, 30f, "clipC");
            AddTrack(Animation("a", "a.anim", 0f, 0.3f));
            AddTrack(Animation("b", "b.anim", 0.3f, 0.3f));
            AddTrack(Animation("c", "c.anim", 0.6f, 0.3f));
            var created = UseOwnedLoaderFactory(out var released);
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            var loader = created[0];
            Assert.That(loader.Loads.Count, Is.EqualTo(3));
            loader.Loads[0].Complete(ClipA);
            loader.Loads[2].Complete(clipC);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing), "A and C ready, B still pending.");
            loader.Loads[1].Fail();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            var errors = Runner.Problems.Where(p => p.IsError).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), "Only the failing node reports the blocking error: " + Describe(Runner.Problems));
            Assert.That(errors[0].NodeId, Is.EqualTo("b"));
            Assert.That(errors[0].TrackIndex, Is.EqualTo(1));
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].Message, Does.Contain("b.anim").And.Contain("动画片段加载失败"));
            Assert.That(loader.ReleaseCalls, Is.EquivalentTo(new[] { "a.anim", "c.anim" }),
                "Both accepted sibling clips are released once; the failed address is not released.");
            Assert.That(loader.ReleaseSuccesses, Is.EquivalentTo(new[] { "a.anim", "c.anim" }));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after one of three loads failed");
        }
    }
}
