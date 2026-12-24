using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 07 同地址共享加载的“后注册 waiter 也必须结算”回归（返工第 2 次，§A）：
    ///  同一会话内多个动画节点共享同一 clip 地址时，账本只发起一次 <c>LoadAsync&lt;AnimationClip&gt;</c>；但加载器可能在
    ///  <c>LoadAsync</c> 内**同步**回调 onSuccess（缓存命中/已完成的 handle，如真实 <c>ResourceAssetLoader</c>/<c>AddressableAssetLoader</c>），
    ///  此时第 1 个 waiter 在发起加载时就被结算，第 2 个节点稍后登记 waiter 必须立刻拿到同一结果并继续 Prepare 计数，
    ///  否则会话永久停在 Preparing（既不 Playing 也不 Error）。
    ///  - fake loader：<see cref="RecordingAssetLoader.AutoComplete"/> 同步完成；<see cref="RecordingAssetLoader.SyncCompleteWhen"/>
    ///    只让共享地址同步完成而另一地址保持 pending（验证仍等待未完成项）；
    ///  - 真实 UFlow loader：<c>ResourceAssetLoader</c> 的缓存命中（同步 onSuccess）与“取消后迟到完成写入缓存 → 下一次命中”的真实路径。
    /// </summary>
    public class ActAnimationSharedAddressTests : ActAnimationTestBase
    {
        private const string SharedAddress = "shared.anim";
        private const string ResourceClipName = "Act07ResCacheClip";
        private const int WaitFrames = 600;

        private static string F(float value)
        {
            return value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static IEnumerator WaitUntil(Func<bool> condition, string what)
        {
            var frames = 0;
            while (!condition() && frames++ < WaitFrames)
            {
                yield return null;
            }

            Assert.That(condition(), Is.True, "Timed out after " + WaitFrames + " editor frames waiting for: " + what);
        }

        private string CreateResourceClip(string resourceName)
        {
            var folder = "Assets/__Act07Res_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(folder));
            AssetDatabase.CreateFolder(folder, "Resources");
            var path = folder + "/Resources/" + resourceName + ".anim";
            var clip = AnimationTestClips.LinearPositionX(1f, 10f, resourceName);
            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
            Assert.That(Resources.Load<AnimationClip>(resourceName), Is.Not.Null, "Temp Resources clip must be visible to Resources.Load.");
            return folder;
        }

        private void AddSharedAdjacentNodes(string address)
        {
            // [0, 0.5) and [0.5, 1.0): endpoint-adjacent on the same target (allowed), either [0,1) via one shared load.
            // D = 1s, loop=false, speedMultiplier=1 -> rate = 1/0.5 = 2; local=0.25 -> source 0.5 -> x=5.
            AddTrack(Animation("a", address, 0f, 0.5f));
            AddTrack(Animation("b", address, 0.5f, 0.5f));
        }

        // ---------------------------------------------------------------- fake loader: synchronous completion

        [Test]
        public void SharedAddress_SyncCompletingLoader_AdjacentNodes_PlaysImmediately_HandsOff_AndReleasesOnce()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            Loader.AutoComplete = true; // simulates cache hit / already-completed handle: onSuccess runs inside LoadAsync
            Loader.DefaultClip = clip;
            AddSharedAdjacentNodes(SharedAddress);

            Assert.That(ActValidator.Validate(Asset, Target).Any(p => p.IsError), Is.False, Describe(ActValidator.Validate(Asset, Target)));

            // RED before the ledger fix: the 2nd waiter registers after the entry settled synchronously -> never called -> Preparing forever.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "With a synchronously completing loader both shared-address nodes must be ready when Play returns (not stuck in Preparing).");
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { SharedAddress }), "One shared address -> exactly one LoadAsync.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Assert.That(Loader.Loads[0].Completed, Is.True);
            Assert.That(Loader.PendingCount, Is.Zero);
            Assert.That(Runner.Problems.Any(p => p.IsError), Is.False, Describe(Runner.Problems));
            Assert.That(Runner.CurrentTime, Is.Zero);
            AssertAnimatorOriginal("Playing, before first Tick: the Animator is untouched");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            Runner.Tick(0.25f); // t=0.25 -> a local 0.25 -> source 0.5 -> x=5
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(5f, "a t=0.25 (rate 2 -> source 0.5)");
            AssertAnimatorTakenOver("a active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Tick(0.25f); // t=0.5: a settles u=1 (x=10), exits + restores; b enters at local 0 -> x=0, takes over again
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-5f));
            AssertX(0f, "hand-off at t=0.5: a exits, b enters at local 0 -> x=0");
            AssertAnimatorTakenOver("b active after hand-off");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2), "b creates its own graph on enter.");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1), "a's graph was destroyed on exit.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Tick(0.25f); // t=0.75 -> b local 0.25 -> source 0.5 -> x=5
            AssertX(5f, "b t=0.75 (local 0.25 -> x=5)");
            Runner.Tick(0.2f); // t=0.95 -> b local 0.45 -> source 0.9 -> x=9
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(9f, "b t=0.95 (local 0.45 -> x=9)");

            Runner.Tick(0.05f); // t=1.0 -> b u=1 settles then exits; natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after natural completion the original controller/enabled/rootMotion/culling are restored");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { SharedAddress }),
                "The shared address is released exactly once when the session ends (not once per node).");
            Assert.That(Loader.ReleaseSuccesses, Is.EqualTo(new[] { SharedAddress }));
        }

        [Test]
        public void SharedAddress_SyncCompletingLoader_StopMidSession_ReleasesOnce_AndReplayPlaysImmediately()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            Loader.AutoComplete = true;
            Loader.DefaultClip = clip;
            AddSharedAdjacentNodes(SharedAddress);

            // Session 1: Play -> Playing synchronously; Stop mid first node.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "First sync session plays immediately.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Runner.Tick(0.1f); // a local 0.1 -> source 0.2 -> x=2
            AssertX(2f, "session 1 a t=0.1");
            AssertAnimatorTakenOver("session 1 active");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after Stop");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(ActAnimationNode.DiagnosticGraphsDestroyed));
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { SharedAddress }), "Stop releases the shared address exactly once.");
            Assert.That(Loader.ReleaseSuccesses, Is.EqualTo(new[] { SharedAddress }));
            Assert.That(Runner.Problems, Is.Empty);
            Runner.Stop();
            Assert.That(Loader.ReleaseCalls.Count, Is.EqualTo(1), "Repeated Stop never releases twice.");

            // Session 2 (the regression path repeats on every Play): still synchronous, must be Playing immediately again.
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "Replay with a synchronously completing loader must play immediately too.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(2), "Replay asks the loader again (fresh session ledger).");
            Assert.That(Loader.ReleaseCalls.Count, Is.EqualTo(1), "No release occurred when the new session prepared.");

            Runner.Tick(0.3f); // t=0.3 -> a local 0.3 -> source 0.6 -> x=6
            AssertX(6f, "session 2 a t=0.3");
            AssertAnimatorTakenOver("session 2 a active");
            Runner.Tick(0.3f); // t=0.6 -> b active: local 0.1 -> source 0.2 -> x=2 (hand-off again)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(2f, "session 2 b t=0.6 -> x=2");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(3),
                "Session 1 entered only a (1 graph, destroyed on Stop); session 2 entered a then b (2 more) = 3.");
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2),
                "Session 1's a graph + session 2's a graph were destroyed on exit/Stop; b's graph is active.");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after session 2 Stop");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { SharedAddress, SharedAddress }), "One release per session.");
            Assert.That(Loader.ReleaseSuccesses.Count, Is.EqualTo(2));
        }

        [Test]
        public void SharedAddress_SyncCompletingLoader_ThreeNodesShareOneAddress_AllWaitersSettle_AndChainHandOff()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            Loader.AutoComplete = true;
            Loader.DefaultClip = clip;
            // Three endpoint-adjacent nodes all sharing one address; each length 0.25s -> rate 4 -> x = 40 * (t - start).
            AddTrack(Animation("a", SharedAddress, 0f, 0.25f));
            AddTrack(Animation("b", SharedAddress, 0.25f, 0.25f));
            AddTrack(Animation("c", SharedAddress, 0.5f, 0.25f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "All three waiters on the settled shared entry must be called synchronously (2nd and 3rd node included).");
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { SharedAddress }), "One load for three nodes.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));

            Runner.Tick(0.125f); // a local 0.125 -> source 0.5 -> x=5
            AssertX(5f, "3-node a t=0.125");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));

            Runner.Tick(0.125f); // t=0.25: a exits, b enters local 0 -> x=0
            AssertX(0f, "3-node hand-off a->b at t=0.25");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            AssertAnimatorTakenOver("3-node b active");

            Runner.Tick(0.125f); // t=0.375: b local 0.125 -> x=5
            AssertX(5f, "3-node b t=0.375");

            Runner.Tick(0.125f); // t=0.5: b exits, c enters local 0 -> x=0
            AssertX(0f, "3-node hand-off b->c at t=0.5");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(3));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            AssertAnimatorTakenOver("3-node c active");

            Runner.Tick(0.125f); // t=0.625: c local 0.125 -> x=5
            AssertX(5f, "3-node c t=0.625");

            Runner.Tick(0.125f); // t=0.75: c end -> natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after 3-node shared natural completion");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(3));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(3));
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { SharedAddress }), "One release for three nodes sharing the address.");
            Assert.That(Loader.ReleaseSuccesses, Is.EqualTo(new[] { SharedAddress }));
        }

        [Test]
        public void SharedAddress_SyncCompletingAddress_WithPendingOtherAddress_StillGatesOnThePendingLoad()
        {
            var clip = AnimationTestClips.LinearPositionX(1f, 10f);
            // Only the shared address completes synchronously; "other.anim" stays pending.
            Loader.SyncCompleteWhen = address => string.Equals(address, SharedAddress, StringComparison.Ordinal);
            Loader.DefaultClip = clip;
            AddTrack(Animation("a", SharedAddress, 0f, 0.5f));
            AddTrack(Animation("b", SharedAddress, 0.5f, 1.0f));
            AddTrack(Animation("c", "other.anim", 1.5f, 0.5f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing),
                "Shared sync address is ready, but the pending third address must still gate Playing.");
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { SharedAddress, "other.anim" }));
            Assert.That(Loader.Loads.Count, Is.EqualTo(2));
            Assert.That(Loader.Loads[0].Completed, Is.True, "The shared-address load completed synchronously.");
            Assert.That(Loader.Loads[1].Completed, Is.False, "The other address is still pending.");
            Assert.That(Loader.PendingCount, Is.EqualTo(1));
            AssertAnimatorOriginal("while Preparing");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);

            Runner.Tick(0.2f); // ignored while Preparing
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticEvaluates, Is.Zero);

            Loader.Loads[1].Complete(clip); // pending address ready -> all ready -> Playing (from the callback)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.Zero);

            Runner.Tick(0.25f); // t=0.25 -> a local 0.25 rate 2 -> source 0.5 -> x=5
            AssertX(5f, "a t=0.25");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));
            Runner.Tick(0.25f); // t=0.5 -> a settles, b enters at local 0 -> x=0
            AssertX(0f, "b hand-off at t=0.5");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));
            Runner.Tick(0.5f); // t=1.0 -> b local 0.5; b is [0.5,1.5) length 1.0 -> rate 1 -> source 0.5 -> x=5 (still active)
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(5f, "b t=1.0 -> rate 1, source 0.5 -> x=5");
            Runner.Tick(0.5f); // t=1.5 -> b end boundary settles then exits; c enters at local 0 -> x=0
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            AssertX(0f, "c hand-off at t=1.5 -> x=0");
            AssertAnimatorTakenOver("c active");
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(3));
            Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
            Runner.Tick(0.25f); // t=1.75 -> c local 0.25 -> rate 2 -> source 0.5 -> x=5
            AssertX(5f, "c t=1.75 -> x=5");
            Runner.Tick(0.25f); // t=2.0 -> c end -> natural completion
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            AssertAnimatorOriginal("after natural completion");
            Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            Assert.That(Loader.ReleaseCalls, Is.EquivalentTo(new[] { SharedAddress, "other.anim" }),
                "Shared address released once (not per node) + the other address once.");
            Assert.That(Loader.ReleaseSuccesses, Is.EquivalentTo(new[] { SharedAddress, "other.anim" }));
            Assert.That(Loader.ReleaseCalls.Count, Is.EqualTo(2));
        }

        [Test]
        public void SharedAddress_SyncFailingLoader_TwoNodes_ReportsLocatedError_DoesNotHang_AndDoesNotRelease()
        {
            Loader.AutoFail = true; // failure callback invoked synchronously inside LoadAsync
            AddSharedAdjacentNodes(SharedAddress);
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.False, "A synchronous shared-address failure settles inside Play: Play returns false.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error), "Must enter Error, never stay Preparing.");
            Assert.That(failed, Is.EqualTo(1));
            Assert.That(started, Is.Zero);
            Assert.That(Loader.LoadAddresses, Is.EqualTo(new[] { SharedAddress }), "One failing shared load for both nodes.");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Assert.That(Loader.Loads[0].Failed, Is.True);
            var errors = Runner.Problems.Where(p => p.IsError).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), "Only the node whose Prepare observed the failure reports it: " + Describe(Runner.Problems));
            Assert.That(errors[0].NodeId, Is.EqualTo("a"));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].Message, Does.Contain("动画片段加载失败").And.Contain(SharedAddress));
            Assert.That(Runner.LastError, Does.Contain("轨道 1").And.Contain("节点 1").And.Contain(SharedAddress), Runner.LastError);
            Assert.That(Loader.ReleaseCalls, Is.Empty, "A failed (never accepted) address is not released.");
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
            AssertAnimatorOriginal("after synchronous shared failure");

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.Problems, Is.Empty);
            Assert.That(Loader.ReleaseCalls, Is.Empty);
        }

        // ---------------------------------------------------------------- real UFlow ResourceAssetLoader: cache hit

        [UnityTest]
        public IEnumerator ResourceAssetLoader_CacheHit_TwoSharedAddressAdjacentNodes_PlaysSynchronously_HandsOff_ReleasesOnce()
        {
            var loader = new ResourceAssetLoader();
            var folder = CreateResourceClip(ResourceClipName);
            try
            {
                loader.Init();
                Runner.SetAssetLoader(loader);
                AddSharedAdjacentNodes(ResourceClipName);

                // Warm the real loader's cache the way another consumer of the same injected loader would.
                var warmed = false;
                loader.LoadAsync<AnimationClip>(ResourceClipName, _ => warmed = true);
                yield return WaitUntil(() => warmed, "warm-up Resources.LoadAsync callback");
                Assert.That(loader.IsAnyLoading(), Is.False);
                Assert.That(loader.GetAllLoadedAssets(), Does.Contain(ResourceClipName), "The real loader caches the address after the first load.");

                // Session 1: LoadAsync hits the cache -> onSuccess is invoked synchronously for the shared address.
                // RED before the ledger fix: the 2nd node's waiter never settles -> Preparing forever.
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                    "Real ResourceAssetLoader cache hit for a shared address must settle both nodes synchronously (no Preparing hang).");
                Assert.That(Runner.Problems.Any(p => p.IsError), Is.False, Describe(Runner.Problems));
                Assert.That(loader.IsAnyLoading(), Is.False);
                AssertAnimatorOriginal("Playing before first Tick");

                Runner.Tick(0.25f); // a local 0.25 -> source 0.5 -> x=5
                AssertX(5f, "cache-hit session a t=0.25");
                AssertAnimatorTakenOver("cache-hit session a active");
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));

                Runner.Tick(0.25f); // t=0.5 -> a exits/restores, b enters at local 0 -> x=0
                AssertX(0f, "cache-hit session hand-off at t=0.5 -> x=0");
                AssertAnimatorTakenOver("cache-hit session b active");
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
                Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));

                Runner.Tick(0.25f); // t=0.75 -> b local 0.25 -> x=5
                AssertX(5f, "cache-hit session b t=0.75");
                Runner.Tick(0.2f); // t=0.95 -> b local 0.45 -> x=9
                AssertX(9f, "cache-hit session b t=0.95");
                Runner.Tick(0.05f); // t=1.0 -> b ends -> natural completion
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                AssertAnimatorOriginal("cache-hit session natural completion");
                Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
                Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
                Assert.That(loader.GetAllLoadedAssets(), Does.Not.Contain(ResourceClipName),
                    "The shared address is released exactly once (cache entry removed) when the session ends.");

                // Session 2: cache was released -> real async cache miss -> Preparing until Resources.LoadAsync completes.
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing), "After Release the real loader has no cached entry: the next session is a cache miss.");
                yield return WaitUntil(() => Runner.State == ActRunnerState.Playing, "real Resources.LoadAsync completion for the second session");
                Assert.That(Runner.Problems.Any(p => p.IsError), Is.False, Describe(Runner.Problems));
                Runner.Tick(0.25f);
                AssertX(5f, "async session a t=0.25");
                Runner.Stop();
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                AssertAnimatorOriginal("after async session Stop");
                Assert.That(loader.GetAllLoadedAssets(), Does.Not.Contain(ResourceClipName));
                Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
            }
            finally
            {
                if (Runner != null)
                {
                    Runner.Stop();
                    Runner.SetAssetLoader(Loader);
                }

                loader.Deinit();
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }

                AssetDatabase.Refresh();
            }
        }

        [UnityTest]
        public IEnumerator ResourceAssetLoader_CancelWhilePreparing_LateCompletionCaches_NextSessionTakesSyncCacheHit()
        {
            var loader = new ResourceAssetLoader();
            var folder = CreateResourceClip(ResourceClipName);
            try
            {
                loader.Init();
                Runner.SetAssetLoader(loader);
                AddSharedAdjacentNodes(ResourceClipName);

                // Session 1: real cache miss -> Loading via Resources.LoadAsync in flight.
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing), "First session is a real cache miss.");
                Assert.That(loader.IsAnyLoading(), Is.True);

                // Cancel while Preparing: no Release for the never-accepted address; the late completion is ignored by the ledger.
                Runner.Stop();
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(Runner.CurrentTime, Is.Zero);
                Assert.That(Runner.Problems, Is.Empty);
                Assert.That(loader.IsAnyLoading(), Is.True, "The real request is still in flight after the cancelled session.");

                // Let the cancelled request complete: ResourceAssetLoader writes its own _assets cache (late onSuccess ignored by the old ledger generation).
                yield return WaitUntil(() => !loader.IsAnyLoading(), "late completion of the cancelled Resources.LoadAsync request");
                Assert.That(loader.GetAllLoadedAssets(), Does.Contain(ResourceClipName),
                    "The real ResourceAssetLoader caches the late-completed address (its own behavior).");
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "Late completion must not mutate the stopped session.");
                Assert.That(Runner.Problems, Is.Empty);
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.Zero);
                AssertAnimatorOriginal("after cancelled session + late completion");

                // Session 2: the same injected loader now has the address cached -> both shared-address nodes are ready synchronously inside Play.
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                    "Next session must take the real synchronous cache hit for the shared address and start Playing (no Preparing hang).");
                Assert.That(Runner.Problems.Any(p => p.IsError), Is.False, Describe(Runner.Problems));
                AssertAnimatorOriginal("Playing before first Tick of the cache-hit session");

                Runner.Tick(0.25f); // a local 0.25 -> source 0.5 -> x=5
                AssertX(5f, "cache-hit session a t=0.25");
                AssertAnimatorTakenOver("cache-hit session a active");
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(1));

                Runner.Tick(0.25f); // t=0.5 -> a exits, b enters at local 0 -> x=0
                AssertX(0f, "cache-hit session hand-off at t=0.5");
                AssertAnimatorTakenOver("cache-hit session b active");
                Assert.That(ActAnimationNode.DiagnosticGraphsCreated, Is.EqualTo(2));
                Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(1));

                Runner.Tick(0.25f); // t=0.75 -> b local 0.25 -> x=5
                AssertX(5f, "cache-hit session b t=0.75");
                Runner.Stop();
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
                AssertAnimatorOriginal("after cache-hit session Stop");
                Assert.That(ActAnimationNode.DiagnosticActiveGraphs, Is.Zero);
                Assert.That(ActAnimationNode.DiagnosticGraphsDestroyed, Is.EqualTo(2));
                Assert.That(loader.GetAllLoadedAssets(), Does.Not.Contain(ResourceClipName),
                    "The shared address is released exactly once on Stop (cache entry removed).");
            }
            finally
            {
                if (Runner != null)
                {
                    Runner.Stop();
                    Runner.SetAssetLoader(Loader);
                }

                loader.Deinit();
                if (AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }

                AssetDatabase.Refresh();
            }
        }
    }
}
