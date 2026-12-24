using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 动画节点资源准备接缝（真实池化 <c>EditorFallbackLoader</c>，经 <see cref="AssetUtils.SpawnLoader"/> 借入/归还）：
    ///  - Prepare 阶段同步加载所有不同地址的真实临时 clip 资产；全部就绪后才进入 Playing（其他异步节点仍可把会话门禁在 Preparing）；
    ///  - 缺失/错误类型地址同步失败 → 只禁用该节点（带节点/完整路径定位、不挂起、不阻塞其余节点，时间线照常到 Duration）；
    ///    失败地址从未被接受：不 Release、不留在加载器已加载集合中；已接受地址在会话结束时 Release 一次；
    ///  - Stop/Dispose/重播打断 Preparing 时已接受的 clip 与自有加载器恰好归还一次，迟到回调被忽略；
    ///  - 加载器工厂每会话创建/归还一次（真实池化加载器）、注入加载器不归还；共享地址只加载/释放一次；Replay/再 Play。
    /// </summary>
    public class ActAnimationAsyncTests : ActAnimationTestBase
    {
        private static void AssertNodeError(ActRunner runner, string nodeId, int trackIndex, int nodeIndex,
            params string[] fragments)
        {
            var matches = runner.Problems.Where(p => p.IsError && p.NodeId == nodeId).ToList();
            Assert.That(matches.Count, Is.EqualTo(1),
                "Expected exactly one error for node " + nodeId + ": " + Describe(runner.Problems));
            var error = matches[0];
            Assert.That(error.Scope, Is.EqualTo(ActProblemScope.Node), "node-local scope");
            Assert.That(error.BlocksPlayback, Is.False, "node-local error must not block the Act");
            Assert.That(error.TrackIndex, Is.EqualTo(trackIndex));
            Assert.That(error.NodeIndex, Is.EqualTo(nodeIndex));
            for (var i = 0; i < fragments.Length; i++)
            {
                Assert.That(error.Message, Does.Contain(fragments[i]), error.Message);
            }
        }

        [Test]
        public void Prepare_DistinctClips_LoadSynchronously_PlayStartsReady_AndBothNodesPlay()
        {
            var pathA = CreateTempClipPath("a.anim", 1f, 10f, clipName: "clipA");
            var pathB = CreateTempClipPath("b.anim", 1f, 20f, clipName: "clipB");
            AddTrack(Animation("a", pathA, 0f, 0.5f)); // rate = 1/0.5 = 2
            AddTrack(Animation("b", pathB, 0.5f, 0.5f)); // rate = 2

            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "EditorFallbackLoader settles both loads synchronously inside Play.");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }),
                "Synchronous fallback loads never leave Play in Preparing.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Prepare loads each distinct clip address once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { pathA, pathB }),
                "Both accepted clip paths are held by the loader while the session is alive.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero, "Nothing is released while the session is alive.");
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertAnimatorOriginal("before the first Tick; all clips ready");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero,
                "Entering is driven by the first Tick, not by Prepare completion.");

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
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2),
                "Each accepted clip is released exactly once at session end.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void Prepare_GateAlsoWaitsForOtherAsyncNodes()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var probe = new KernelProbeNode { id = "probe", tag = "p", start = 0f, length = 1f, asyncPrepare = true, log = false };
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            AddTrack(probe);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "The async probe keeps the session preparing after the clip loaded synchronously.");
            var runtime = probe.LastRuntime;
            Assert.That(runtime, Is.Not.Null);
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "The animation clip already loaded synchronously.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "The accepted clip is held while the probe is still preparing.");
            Assert.That(started, Is.Zero, "Started fires only after every node is ready.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.Zero);
            Assert.That(runtime.EnterCalls, Is.Zero);
            AssertAnimatorOriginal("while preparing on the probe");

            // While preparing: ticks / seek / physics steps are ignored; no node enters or evaluates.
            Runner.Tick(0.5f);
            Runner.PhysicsStep(0.02f);
            Assert.That(Runner.Seek(0.25f), Is.False, "Seek is rejected while Preparing.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(runtime.EnterCalls, Is.Zero);

            runtime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertAnimatorOriginal("Playing but before first Tick");
            Runner.Tick(0.25f);
            AssertAnimatorTakenOver("after both the sync clip load and the async probe are ready");
            AssertX(2.5f, "t=0.25");
            Assert.That(runtime.EnterCalls, Is.EqualTo(1));
            Runner.Stop();
            AssertAnimatorOriginal("after Stop");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "First part created exactly one graph.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.EqualTo(2), "Enter + t=0 settle on the first part.");

            // Reverse node order: the probe is prepared first and stays pending; the animation clip (prepared second)
            // still loads synchronously and is accepted, but must not start playback until the probe completes.
            Asset.tracks.Clear();
            var probe2 = new KernelProbeNode { id = "probe2", tag = "p2", start = 0f, length = 1f, asyncPrepare = true, log = false };
            AddTrack(probe2);
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "Probe first: the sync clip load must still wait for the pending probe.");
            var runtime2 = probe2.LastRuntime;
            Assert.That(runtime2, Is.Not.Null);
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "The second session loads the clip synchronously.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Assert.That(runtime2.EnterCalls, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "No graph while the probe is still pending.");
            runtime2.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.5f);
            AssertX(5f, "t=0.5 after reverse-order readiness");
            AssertAnimatorTakenOver("reverse-order readiness");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Runner.Stop();
            AssertAnimatorOriginal("after final Stop");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void Prepare_Failure_DisablesOnlyFailingNode_ShowsNodeAndPath_ReadySiblingStillPlays_ReleasesAtEnd()
        {
            var clipAPath = CreateTempClipPath("a.anim", 1f, 10f, clipName: "clipA");
            var missingPath = MissingClipPath("b.anim");
            var created = UseOwnedLoaderFactory(out var released);
            AddTrack(Animation("a", clipAPath, 0f, 0.5f));
            AddTrack(Animation("b", missingPath, 0.5f, 0.5f));
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "Only B is disabled; A loaded synchronously, so the session starts Playing.");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Playing }));
            Assert.That(created.Count, Is.EqualTo(1));
            var loader = created[0];
            Assert.That(Runner.AssetLoader, Is.SameAs(loader));
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipAPath }),
                "The ready sibling is accepted; the missing address is never loaded.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(failed, Is.Zero, "A node-local failure does not fire Failed.");
            Assert.That(started, Is.EqualTo(1));
            Assert.That(completed, Is.Zero);
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertNodeError(Runner, "b", 1, 0, "动画片段加载失败", missingPath);
            Assert.That(Runner.Problems.Any(p => p.NodeId == "a"), Is.False, "The ready sibling did not fail.");
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(Runner.LastError, Is.Null, "A node-local failure does not set LastError.");
            Assert.That(released.Count, Is.Zero, "The owned loader is still borrowed while the session plays.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertAnimatorOriginal("after prepare failure");

            // The ready sibling A still plays for real; B never enters.
            Runner.Tick(0.25f); // A active: local 0.25 -> source 0.5 -> x 5
            AssertX(5f, "A t=0.25 after sibling B was disabled");
            AssertAnimatorTakenOver("A active after B disabled");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Runner.Tick(0.25f); // t=0.5 -> A exits and restores; B (disabled, [0.5,1.0)) never enters
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "B's end still stretches the timeline to 1.0s.");
            AssertAnimatorOriginal("after A exited");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Runner.Tick(0.5f); // t=1.0 -> natural completion (B's boundary is skipped)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "The accepted sibling clip is released once at session end; the failed address was never accepted.");
            Assert.That(released.Count, Is.EqualTo(1), "The owned loader is returned exactly once at natural end.");
            Assert.That(released[0], Is.SameAs(loader));
            Assert.That(loader.spawned, Is.False, "The returned owned loader was despawned back to the pool.");
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "B never created a graph.");

            // Stop after completion: no double release; problems cleared.
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Runner.LastError, Is.Null);
        }

        [Test]
        public void Prepare_Failure_WithSiblingAtLaterInterval_DisablesOnlyFailingNode_SiblingStillPlays_AndOnlyAcceptedClipReleased()
        {
            var missingPath = MissingClipPath("a.anim");
            var clipBPath = CreateTempClipPath("b.anim", 1f, 20f, clipName: "clipB");
            AddTrack(Animation("a", missingPath, 0f, 0.5f));
            AddTrack(Animation("b", clipBPath, 0.5f, 0.5f));
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "A's missing asset only disables A; B is accepted synchronously and the session starts.");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(completed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertNodeError(Runner, "a", 0, 0, "动画片段加载失败", missingPath);
            Assert.That(Runner.Problems.Count(p => p.IsError), Is.EqualTo(1),
                "Only the failing node reports an error: " + Describe(Runner.Problems));
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "Only B's address was accepted.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipBPath }),
                "Only the accepted sibling is held by the loader.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("before the first Tick");

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero,
                "B has not entered yet at t=0.25; A's interval is skipped.");
            Runner.Tick(0.25f); // t=0.5 -> B enters (local 0 -> x=0)
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            AssertX(0f, "B at t=0.5 entry");
            AssertAnimatorTakenOver("B active");
            Runner.Tick(0.25f); // t=0.75 -> local 0.25 -> source 0.5 -> clipB (20) x = 10
            AssertX(10f, "B at t=0.75");
            Runner.Tick(0.25f); // t=1.0 -> B exits, natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            AssertAnimatorOriginal("after B completed");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Only the accepted clip is released once.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Stop after completion never releases again.");
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void SyncLoaderFailure_DisablesOnlyThatNode_PlayStillStarts_ReportsLocation_AndReturnsLoaderAtEnd()
        {
            var missingPath = MissingClipPath("missing.anim");
            var created = UseOwnedLoaderFactory(out var released);
            AddTrack(Animation("anim", missingPath, 0f, 1f));
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, "A missing asset disables only that node; Play still starts.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(released.Count, Is.Zero, "The session is alive: the owned loader is still borrowed.");
            Assert.That(Runner.AssetLoader, Is.SameAs(created[0]));
            Assert.That(created[0].GetAllLoadedAssets(), Is.Empty, "A missing asset is never accepted into the loader.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            AssertNodeError(Runner, "anim", 0, 0, "动画片段加载失败", missingPath);
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after synchronous load failure");

            // The all-disabled timeline still runs to its Duration and completes safely.
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(released.Count, Is.EqualTo(1), "The owned loader is returned once at natural end.");
            Assert.That(released[0], Is.SameAs(created[0]));
            Assert.That(created[0].spawned, Is.False, "The returned owned loader was despawned back to the pool.");
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero, "Nothing was accepted, so nothing is released.");
            AssertAnimatorOriginal("after the disabled-only timeline completed");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Repeated cleanup never returns the loader twice.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
        }

        [Test]
        public void Prepare_WrongTypeAsset_DisablesOnlyThatNode_NotAccepted_AndSessionCompletesSafely()
        {
            // The fixture's AnimatorController asset has a real Assets/... path but is not an AnimationClip: wrong-type load.
            var wrongTypePath = TempFolder + "/Original.controller";
            Assert.That(AssetDatabase.LoadAssetAtPath<AnimationClip>(wrongTypePath), Is.Null,
                "The fixture's AnimatorController asset must not load as an AnimationClip.");
            AddTrack(Animation("anim", wrongTypePath, 0f, 1f));
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "A wrong-type asset disables only that node; the empty timeline starts.");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            AssertNodeError(Runner, "anim", 0, 0, "动画片段加载失败", wrongTypePath);
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "A wrong-type load is not accepted.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after wrong-type load failure");

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after the disabled-only timeline completed");
        }

        [Test]
        public void Stop_DuringPreparing_ReleasesOwnedLoaderOnce_IgnoresLateCallbacks()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var probe = new KernelProbeNode { id = "probe", tag = "p", start = 0f, length = 1f, asyncPrepare = true, log = false };
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            AddTrack(probe);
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
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "The async probe keeps the session preparing after the clip loaded synchronously.");
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing }));
            Assert.That(created.Count, Is.EqualTo(1));
            var firstLoader = created[0];
            Assert.That(firstLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "The accepted clip is held by the owned loader during Preparing.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            var firstRuntime = probe.LastRuntime;
            Assert.That(firstRuntime, Is.Not.Null);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Duration, Is.Zero);
            Assert.That(states, Is.EqualTo(new[] { ActRunnerState.Preparing, ActRunnerState.Idle }));
            Assert.That(released.Count, Is.EqualTo(1), "Stopping while preparing returns the owned loader exactly once.");
            Assert.That(released[0], Is.SameAs(firstLoader));
            Assert.That(firstLoader.spawned, Is.False, "The owned loader was despawned back to the pool.");
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "Stopping the session releases the clip accepted before the probe became pending.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            // Late completion for the cancelled session: ignored completely.
            firstRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty, "Late completion must not mutate the stopped session's problems.");
            Assert.That(started + failed + completed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            AssertAnimatorOriginal("late completion after Stop");

            // A fresh Play after the cancellation works normally with its own owned loader and probe runtime.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(2));
            var secondLoader = created[1];
            Assert.That(secondLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            var secondRuntime = probe.LastRuntime;
            Assert.That(secondRuntime, Is.Not.SameAs(firstRuntime), "A fresh session creates a fresh probe runtime.");
            secondRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            AssertX(2.5f, "fresh session after cancellation");
            AssertAnimatorTakenOver("fresh session after cancellation");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(secondLoader));
            Assert.That(secondLoader.spawned, Is.False);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2), "The fresh session's accepted clip is released once.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertAnimatorOriginal("after fresh session Stop");
        }

        [Test]
        public void Replay_WhilePreparing_IgnoresOldSessionCallbacks_NewSessionPlaysItsOwnClip()
        {
            var oldPath = CreateTempClipPath("old.anim", 1f, 10f, clipName: "oldClip");
            var newPath = CreateTempClipPath("new.anim", 1f, 20f, clipName: "newClip");
            var probe = new KernelProbeNode { id = "probe", tag = "p", start = 0f, length = 1f, asyncPrepare = true, log = false };
            var node = Animation("anim", oldPath, 0f, 1f);
            AddTrack(node);
            AddTrack(probe);
            var started = 0;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "Session 1 is held by the async probe after the old clip loaded synchronously.");
            var oldRuntime = probe.LastRuntime;
            Assert.That(oldRuntime, Is.Not.Null);
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { oldPath }));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);
            Assert.That(started, Is.Zero);

            // Re-Play while still Preparing: the old session is torn down (its accepted clip released once), and the
            // new session compiles the node's new clip path and loads it synchronously while waiting on the new probe.
            node.clip.assetPath = newPath;
            Assert.That(Runner.Play(Asset), Is.True, "Re-Play while preparing cleans the old pending session and starts a new one.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "The old session's accepted clip is released once before the new session prepares.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { newPath }),
                "Only the new session's clip is held; the old address was released.");
            Assert.That(started, Is.Zero);
            var newRuntime = probe.LastRuntime;
            Assert.That(newRuntime, Is.Not.SameAs(oldRuntime));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("old session's late probe completion must not touch the Animator");

            // Old session's late completion must not complete the new session or touch its state.
            oldRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "Old session's late completion must not start the new session.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(started, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { newPath }));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));

            // New session completes with its own clip (different curve end 20) -> samples the new clip.
            newRuntime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(started, Is.EqualTo(1));
            Runner.Tick(0.5f); // L=1, D=1 -> source 0.5 -> new clip x = 20*0.5 = 10 (old would be 5)
            AssertX(10f, "new session must play the new clip (endValue 20), not the old clip (endValue 10)");
            AssertAnimatorTakenOver("new session active");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertAnimatorOriginal("after new session Stop");
        }

        [Test]
        public void InjectedLoader_IsBorrowedNeverReturned_NodeReleasesAcceptedAddressOnStop_ReplayReusesIt()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            Assert.That(Loader.spawned, Is.True, "Base SetUp injects a spawned pooled EditorFallbackLoader.");
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader), "Base SetUp injects that loader.");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "EditorFallbackLoader completes synchronously.");
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader), "The injected loader is borrowed for the session.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Runner.Tick(0.5f);
            AssertX(5f, "t=0.5");
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "The node releases its accepted address through IAssetLoader.Release exactly once on Stop.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty,
                "The accepted address was removed from the borrowed loader.");
            Assert.That(Loader.spawned, Is.True, "Runner must not despawn/Deinit a borrowed injected loader.");
            Assert.That(Runner.AssetLoader, Is.SameAs(Loader));
            Runner.Stop();
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1), "Repeated Stop never releases the accepted address twice.");

            // Replay reuses the same injected loader: a new load is issued and released once on Stop.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2), "Replay loads again through the same injected loader.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));
            Runner.Tick(0.25f);
            AssertX(2.5f, "replay t=0.25");
            Runner.Stop();
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(Loader.spawned, Is.True);
            AssertAnimatorOriginal("after replay Stop");
        }

        [Test]
        public void Replay_AfterNaturalCompletion_ReloadsClip_AndReleasesOncePerSession()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            var created = UseOwnedLoaderFactory(out var released);
            var completed = 0;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "EditorFallbackLoader settles the load synchronously inside Play.");
            Assert.That(created.Count, Is.EqualTo(1));
            var first = created[0];
            Assert.That(Runner.AssetLoader, Is.SameAs(first));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(first.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }));

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(first));
            Assert.That(first.spawned, Is.False);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            AssertAnimatorOriginal("after natural completion");

            // Replay after natural completion: fresh owned loader, fresh load, samples at 0 again, restores again.
            var graphsBeforeReplay = ActAnimationNode.DiagnosticGraphsCreated;
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(created.Count, Is.EqualTo(2), "Replay borrows a fresh owned loader.");
            var second = created[1];
            Assert.That(Runner.AssetLoader, Is.SameAs(second));
            Assert.That(second.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "Replay asks the (new) loader again: clips are per-session state.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(graphsBeforeReplay),
                "Entering is driven by the first Tick, not by Play.");
            Runner.Tick(0.25f);
            AssertX(2.5f, "replay t=0.25");
            AssertAnimatorTakenOver("replay active");
            Assert.That(completed, Is.EqualTo(1));
            Runner.Tick(0.75f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(2));
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released[1], Is.SameAs(second));
            Assert.That(second.spawned, Is.False);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            AssertAnimatorOriginal("after replay completion");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
        }

        [Test]
        public void TwoSequentialNodes_SharingOneClipAddress_LoadOnceAndReleaseOncePerSession()
        {
            var sharedPath = CreateTempClipPath("shared.anim", 1f, 10f);
            AddTrack(Animation("a", sharedPath, 0f, 0.5f));
            AddTrack(Animation("b", sharedPath, 0.5f, 0.5f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "Both shared-address nodes become ready from the single synchronous load.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1),
                "A shared address is loaded once per session (one entry for both nodes).");
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { sharedPath }),
                "The shared address appears once in the loader's loaded keys.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero);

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
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "A shared address is released exactly once per session, not once per node.");
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);

            // Replay loads once again and releases once again.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { sharedPath }));
            Runner.Tick(0.1f);
            Runner.Stop();
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(Loader.GetAllLoadedAssets(), Is.Empty);
            AssertAnimatorOriginal("after replay Stop");
        }

        [Test]
        public void Dispose_WhilePreparing_ReleasesOwnedLoaderOnce_AndIgnoresLateCallbacks()
        {
            var clipPath = CreateTempClipPath("clip.anim", 1f, 10f);
            var probe = new KernelProbeNode { id = "probe", tag = "p", start = 0f, length = 1f, asyncPrepare = true, log = false };
            AddTrack(Animation("anim", clipPath, 0f, 1f));
            AddTrack(probe);
            var created = UseOwnedLoaderFactory(out var released);
            var started = 0;
            var failed = 0;
            Runner.Started += _ => started++;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(created.Count, Is.EqualTo(1));
            var loader = created[0];
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { clipPath }),
                "The synchronously accepted clip is held while the probe keeps the session preparing.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1));
            var runtime = probe.LastRuntime;
            Assert.That(runtime, Is.Not.Null);

            Runner.Dispose();
            Runner.Dispose();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Dispose during Preparing returns the owned loader once.");
            Assert.That(released[0], Is.SameAs(loader));
            Assert.That(loader.spawned, Is.False, "The owned loader was despawned back to the pool.");
            Assert.That(Runner.AssetLoader, Is.Null);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1),
                "Dispose releases the clip that was accepted before the probe became pending.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            runtime.CompletePrepare(true);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(started + failed, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(1));
            AssertAnimatorOriginal("after dispose while preparing + late probe completion");
            Assert.That(released.Count, Is.EqualTo(1));
        }

        [Test]
        public void Failure_InSessionWithThreeNodes_DisablesOnlyFailingNode_ReadyClipsStillPlay_AndReleaseAtEnd()
        {
            var pathA = CreateTempClipPath("a.anim", 1f, 10f, clipName: "clipA");
            var missingB = MissingClipPath("b.anim");
            var pathC = CreateTempClipPath("c.anim", 1f, 30f, clipName: "clipC");
            AddTrack(Animation("a", pathA, 0f, 0.3f));
            AddTrack(Animation("b", missingB, 0.3f, 0.3f));
            AddTrack(Animation("c", pathC, 0.6f, 0.3f));
            var created = UseOwnedLoaderFactory(out var released);
            var failed = 0;
            var started = 0;
            var completed = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "只有 B 失败 → 只禁用 B；A 与 C 同步就绪 → 正常进入 Playing。");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(completed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.Any(p => p.BlocksPlayback), Is.False);
            var errors = Runner.Problems.Where(p => p.IsError).ToList();
            Assert.That(errors.Count, Is.EqualTo(1),
                "Only the failing node reports the node-local error: " + Describe(Runner.Problems));
            Assert.That(errors[0].NodeId, Is.EqualTo("b"));
            Assert.That(errors[0].TrackIndex, Is.EqualTo(1));
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(errors[0].BlocksPlayback, Is.False);
            Assert.That(errors[0].Message, Does.Contain(missingB).And.Contain("动画片段加载失败"));
            Assert.That(created.Count, Is.EqualTo(1));
            var loader = created[0];
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { pathA, pathC }),
                "Only the accepted A and C clips are held; the missing B address was never loaded.");
            Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.Zero,
                "The session is still alive: accepted clips are held until it ends.");
            Assert.That(released.Count, Is.Zero, "The owned loader is still borrowed.");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after one of three loads failed");

            // A and C still really play (B's interval is skipped); the timeline ends at 0.9s.
            Runner.Tick(0.15f); // t=0.15: A active (local 0.15, rate 1/0.3 -> source 0.5 -> x=5)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "A entered and created its graph.");
            AssertX(5f, "A at t=0.15 (rate 1/0.3, source 0.5)");
            Runner.Tick(0.15f); // t=0.3: A exits; B's boundary is skipped
            AssertX(0f, "A restored at t=0.3; B (disabled) must not take over the Animator");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1), "B never created a graph.");
            Runner.Tick(0.3f); // t=0.6: C enters at local 0 -> x=0
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            AssertX(0f, "C enters at t=0.6");
            Runner.Tick(0.15f); // t=0.75: C local 0.15 -> source 0.5 -> x=15 (clipC end 30)
            AssertX(15f, "C at t=0.75");
            Runner.Tick(0.15f); // t=0.9: C exits, natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            AssertAnimatorOriginal("after the two ready clips completed");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2),
                "Both accepted sibling clips are released once at end; the failed address is not released.");
            Assert.That(released.Count, Is.EqualTo(1));
            Assert.That(released[0], Is.SameAs(loader));
            Assert.That(loader.spawned, Is.False);
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(1), "Repeated cleanup never returns the owned loader twice.");
            Assert.That(ActAnimationNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(Runner.Problems, Is.Empty);
        }
    }
}
