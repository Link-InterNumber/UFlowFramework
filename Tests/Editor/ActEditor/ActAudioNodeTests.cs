using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 08「音频 / 音效」节点 EditMode 接缝（真实工程 AudioClip 资产 + AssetUtils.SpawnLoader 的池化 EditorFallbackLoader）：
    ///  - 发现与默认值（[ActNode("音频","音效", PlayModeOnly=true)]、AssetPath&lt;AudioClip&gt; clip、volume=1、loop=false）；
    ///  - 结构校验：空/空白/null 路径 → Error；volume 有限越界 → Warning（播放时钳制）、NaN → Error；不要求目标有 AudioSource；
    ///    音效节点允许跨轨道重叠，不占动画/Transform 通道；
    ///  - 资源准备：走 ActPlayback/Runner + 真实 Assets/... 路径同步加载；失败带节点/路径定位且只禁用该节点、不挂起；
    ///    Stop/重播释放并重新加载；已接受地址只 Release 一次；同址共享只加载/归还一次且所有 waiter 立即结算（07 §A 教训）；
    ///  - EditMode 门控：Application.isPlaying=false 时即使进入区间也不创建 AudioSource、不播放（DiagnosticPlaysStarted=0）。
    /// PlayMode 的真实播放（isPlaying/volume/loop/停止/清理）见 UFlow.Tests.PlayMode。
    /// </summary>
    public class ActAudioNodeTests : ActAudioVfxTestBase
    {
        // ---------------------------------------------------------------- 发现 / 默认值 / 纯逻辑

        [Test]
        public void Discovery_AudioNode_IsBuiltInPlayModeOnlyNode_WithSpecDefaults()
        {
            var descriptor = ActNodeRegistry.Find<ActAudioNode>();
            Assert.That(descriptor, Is.Not.Null, "音效节点必须被节点库发现。");
            Assert.That(descriptor.Category, Is.EqualTo("音频"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("音效"));
            Assert.That(descriptor.PlayModeOnly, Is.True, "音效只在 Play 模式执行，EditMode 只校验并标记。");
            Assert.That(descriptor.PlayModePreviewMarker, Is.EqualTo(ActNodeDescriptor.PlayModePreviewText));
            Assert.That(ActNodeDescriptor.PlayModePreviewText, Is.EqualTo("需 Play 模式预览"));
            Assert.That(ActNodeRegistry.Categories, Does.Contain("音频"));

            var listed = new List<ActNodeDescriptor>(ActNodeRegistry.Search("音频", "音效"));
            Assert.That(listed.Exists(d => d.NodeType == typeof(ActAudioNode)), Is.True, "「音频」分类/搜索应列出音效节点。");
            Assert.That(new List<ActNodeDescriptor>(ActNodeRegistry.Search("音频", "不存在关键词")).Exists(d => d.NodeType == typeof(ActAudioNode)),
                Is.False);

            var node = new ActAudioNode();
            Assert.That(node.clip, Is.Not.Null, "clip 默认非 null 的 AssetPath<AudioClip>（空路径，校验 Error）。");
            Assert.That(node.clip.assetPath, Is.Empty);
            Assert.That(node.volume, Is.EqualTo(1f));
            Assert.That(node.loop, Is.False);
            Assert.That(node.length, Is.EqualTo(ActNode.DefaultLength));
            Assert.That(node.start, Is.Zero);
            Assert.That(node.id, Is.Not.Null.And.Not.Empty);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(node), Is.EqualTo("需 Play 模式预览"));
            Assert.That(ActNodeRegistry.IsPlayModeOnly(node), Is.True);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(new ActAnimationNode()), Is.Null, "可执行节点不带 Play 模式标记。");
        }

        [TestCase(-1f, 0f)]
        [TestCase(-0.001f, 0f)]
        [TestCase(0f, 0f)]
        [TestCase(0.25f, 0.25f)]
        [TestCase(0.5f, 0.5f)]
        [TestCase(1f, 1f)]
        [TestCase(1.001f, 1f)]
        [TestCase(2f, 1f)]
        [TestCase(float.NaN, 0f)]
        [TestCase(float.PositiveInfinity, 1f)]
        [TestCase(float.NegativeInfinity, 0f)]
        public void ClampVolume_ClampsToZeroOne_AndNeverWritesOutOfRange(float input, float expected)
        {
            Assert.That(ActAudioNode.ClampVolume(input), Is.EqualTo(expected));
        }

        // ---------------------------------------------------------------- 结构校验

        [Test]
        public void Validation_EmptyOrMissingClipPath_IsLocatedError()
        {
            var node = Audio("a", string.Empty, 0f, 1f);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset);
            Assert.That(Describe(problems), Does.Contain("音效资源路径为空"));
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);
            Assert.That(problems[0].TrackIndex, Is.Zero);
            Assert.That(problems[0].NodeIndex, Is.Zero);
            Assert.That(problems[0].NodeId, Is.EqualTo("a"));

            node.clip.assetPath = "   ";
            problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);

            node.clip = null;
            problems = ActValidator.Validate(Asset);
            Assert.That(problems.Count, Is.EqualTo(1));
            Assert.That(problems[0].IsError, Is.True);
        }

        [TestCase(-0.01f, 1)]
        [TestCase(1.01f, 1)]
        [TestCase(2f, 1)]
        [TestCase(-5f, 1)]
        [TestCase(0f, 0)]
        [TestCase(0.5f, 0)]
        [TestCase(1f, 0)]
        public void Validation_VolumeOutOfRange_IsWarning_NotError(float volume, int expectedWarnings)
        {
            var node = Audio("a", ExistingClipPath, 0f, 1f, volume, loop: true);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset);
            Assert.That(problems.FindAll(p => p.IsError), Is.Empty, Describe(problems));
            var warnings = problems.FindAll(p => !p.IsError);
            Assert.That(warnings.Count, Is.EqualTo(expectedWarnings), Describe(problems));
            if (expectedWarnings > 0)
            {
                Assert.That(warnings[0].Message, Does.Contain("volume 超出 0..1").And.Contain("钳制"));
                Assert.That(warnings[0].NodeId, Is.EqualTo("a"));
            }
        }

        [Test]
        public void Validation_NaNVolume_IsError_AndMissingAudioSourceIsNotAnError()
        {
            var node = Audio("a", ExistingClipPath, 0f, 1f, float.NaN);
            AddTrack(node);
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems.FindAll(p => p.IsError).Count, Is.EqualTo(1), Describe(problems));
            Assert.That(problems[0].Message, Does.Contain("NaN"));
            Assert.That(Target.GetComponent<AudioSource>(), Is.Null, "目标本来就没有 AudioSource。");

            // 缺 AudioSource 不是错误：节点会动态挂专用播放器（EditMode 校验无目标组件要求）。
            node.volume = 0.75f;
            problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems, Is.Empty, Describe(problems));
        }

        [Test]
        public void Validation_AudioNodesMayOverlap_AndDoNotConflictWithAnimationOrVfx()
        {
            var audioA = Audio("a", ExistingClipPath, 0f, 2f);
            var audioB = Audio("b", ExistingClipPath, 0.5f, 2f);
            var vfx = Vfx("v", MissingVfxAssetPath, 0f, 2f);
            var anim = new ActAnimationNode
            {
                id = "anim",
                clip = new AssetPath<AnimationClip> { assetPath = "Assets/Res/empty.anim" },
                start = 0f,
                length = 2f
            };
            // 同轨道不得重叠是通用规则；音效可跨轨道重叠，且不占动画/Transform 通道。
            AddTrack(audioA);
            AddTrack(audioB);
            AddTrack(vfx);
            AddTrack(anim);
            Target.AddComponent<Animator>();
            var problems = ActValidator.Validate(Asset, Target);
            Assert.That(problems.FindAll(p => p.IsError), Is.Empty, Describe(problems));
            Assert.That(problems.FindAll(p => p.Message.Contains("动画冲突")), Is.Empty);
            Assert.That(problems.FindAll(p => p.Message.Contains("变换通道冲突")), Is.Empty);
        }

        // ---------------------------------------------------------------- 资源准备 / 失败 / 取消

        [Test]
        public void Play_RealClip_InEditModeNeverPlays_AndReleasesOnce()
        {
            var node = Audio("a", ExistingClipPath, 0f, 1f, volume: 0.5f, loop: true);
            AddTrack(node);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "EditorFallbackLoader 同步加载真实 AudioClip；Play 返回时已就绪。");
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }), "音效节点按 AudioClip 类型加载真实工程路径。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null, "资源就绪后 EditMode 也不得创建播放器。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(Target.GetComponent<AudioSource>(), Is.Null);

            Runner.Tick(0f); // 进入 [0,1)：EditMode 只校验不播放
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null, "EditMode 下音效不得创建 AudioSource 或播放。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero, "EditMode 下 OnEnter 不得开始播放。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(Target.GetComponent<AudioSource>(), Is.Null);

            Runner.Tick(0.4f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }), "会话进行中地址仍处于已加载状态。");

            Runner.Tick(0.6f); // t=1.0 → 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-4f), "自然播完后 CurrentTime 停在 Duration；Stop 才归零。");
            Assert.That(LoadedAddresses(), Is.Empty, "会话结束释放后加载器不再持有该地址。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
            Runner.Stop();
            Assert.That(Runner.CurrentTime, Is.Zero, "Stop 后 CurrentTime 归零。");
        }

        [Test]
        public void Play_LoadFailure_DisablesOnlyThatNode_WithLocatedNodeError_DoesNotHang_AndDoesNotRelease()
        {
            AddTrack(Audio("bad", MissingAudioAssetPath, 0f, 1f));
            AddTrack(Audio("good", ExistingClipPath, 0f, 1f));
            var failed = 0;
            var completed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "单节点加载失败只禁用该节点；其余节点照常就绪并开始，既不挂起也不进入 Error。");
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(errors[0].BlocksPlayback, Is.False);
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain(MissingAudioAssetPath));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].NodeId, Is.EqualTo("bad"));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }),
                "只接受好节点的地址；失败地址从未受理、不在已加载集合。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1),
                "只归还已接受的好地址一次；失败地址从未被受理，不产生 Release。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
        }

        [Test]
        public void Play_WrongAssetType_DisablesOnlyThatNode_WithLocatedNodeError()
        {
            // 路径真实存在且可加载，但不是 AudioClip：验证节点按 AudioClip 类型加载，类型不符时只禁用该节点。
            var prefabPath = CreateVfxPrefabAsset("Act08_AudioWrongType.prefab", new ParticleSpec(1f));
            AddTrack(Audio("a", prefabPath, 0f, 1f));
            var failed = 0;
            var completed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;
            Runner.Started += _ => started++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "类型不匹配的加载失败只禁用该节点。");
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(errors[0].BlocksPlayback, Is.False);
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain(prefabPath));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].NodeId, Is.EqualTo("a"));
            Assert.That(LoadedAddresses(), Is.Empty, "类型不匹配的加载从未被受理。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "全坏会话仍按 Duration 安全播完。");
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
        }

        [Test]
        public void Play_StopImmediately_ReleasesOnce_AndReplayLoadsFreshSession()
        {
            AddTrack(Audio("a", ExistingClipPath, 0f, 1f));
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty, "尚未进入任何区间的会话停止也必须释放已接受地址。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "已接受地址恰好归还一次。");
            Runner.Stop();
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 幂等，不重复归还。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);

            // 重播：新会话重新加载（不缓存旧结果），并在新会话结束时再次归还。
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }), "重播重新从加载器取得地址。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(2), "新会话重新向加载器请求。");
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(2), "新会话已接受地址恰好归还一次。");
            Assert.That(states, Does.Contain(ActRunnerState.Playing));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Play_SharedAddress_SynchronousLoader_AllWaitersSettle_PlaysImmediately_AndReleasesOnce()
        {
            var a = Audio("a", ExistingClipPath, 0f, 0.5f, loop: true);
            var b = Audio("b", ExistingClipPath, 0.5f, 0.5f, loop: true);
            AddTrack(a, b);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "同址共享 + 同步完成 loader：第二个 waiter 必须立即结算，不能永久停在 Preparing。");
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }), "同一地址只加载一次并只登记一个已加载键。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "同一地址只向加载器受理一次。");

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-4f));
            Runner.Tick(0.25f); // 交接 t=0.5
            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }), "会话进行中共享地址仍只加载一次。");
            Runner.Tick(0.25f); // t=1.0 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty, "共享地址只在会话结束时释放一次。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
        }

        [Test]
        public void Playback_DirectKernel_SharedSyncAddress_ActiveSetHandsOff_BetweenAdjacentNodes()
        {
            AddTrack(Audio("a", ExistingClipPath, 0f, 0.5f), Audio("b", ExistingClipPath, 0.5f, 0.5f));

            var playback = ActPlayback.Compile(Asset, Target, Runner, Loader);
            Assert.That(playback.HasErrors, Is.False, Describe(playback.Problems));
            var completed = playback.Prepare(null);
            Assert.That(completed, Is.True, "同步 loader 下同址两个 waiter 都必须同步结算。");
            Assert.That(playback.IsPrepared, Is.True, Describe(playback.Problems));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(playback.IsNodeActive(0), Is.False);

            playback.Advance(0.25f);
            Assert.That(playback.IsNodeActive(0), Is.True, "a 活跃 [0,0.5)。");
            Assert.That(playback.IsNodeActive(1), Is.False);
            playback.Advance(0.25f); // t=0.5：a 退出、b 进入
            Assert.That(playback.IsNodeActive(0), Is.False);
            Assert.That(playback.IsNodeActive(1), Is.True, "b 在 t=0.5 进入 [0.5,1.0)。");
            playback.Advance(0.5f); // t=1.0 结束
            Assert.That(playback.ActiveCount, Is.Zero);
            Assert.That(playback.HasErrors, Is.False, Describe(playback.Problems));
            Assert.That(LoadedAddresses(), Is.EqualTo(new[] { ExistingClipPath }),
                "直接内核模式须 Dispose 才释放会话资源（与 Runner 自然结束的 Dispose 一致）。");
            playback.Dispose();
            Assert.That(LoadedAddresses(), Is.Empty, "会话 Dispose 对共享地址只 Release 一次。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            playback.Dispose();
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "Dispose 幂等，不重复 Release。");
        }

        [Test]
        public void Play_SharedAddress_SyncFailingLoader_TwoNodes_DisablesBothWithLocatedErrors_DoesNotHang_NoRelease()
        {
            AddTrack(Audio("a", MissingAudioAssetPath, 0f, 0.5f));
            AddTrack(Audio("b", MissingAudioAssetPath, 0f, 0.5f));
            var failed = 0;
            var started = 0;
            Runner.Failed += _ => failed++;
            Runner.Started += _ => started++;

            var played = Runner.Play(Asset);
            Assert.That(played, Is.True, "同步失败只禁用坏节点；Play 仍成功，不挂起。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(failed, Is.Zero);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(Runner.LastError, Is.Null);
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(2), "共享地址的两个 waiter 都应报告节点局部 Error：" + Describe(Runner.Problems));
            Assert.That(errors.All(p => p.Scope == ActProblemScope.Node && !p.BlocksPlayback), Is.True, Describe(Runner.Problems));
            Assert.That(errors.FindAll(p => p.Message.Contains("音效加载失败") && p.Message.Contains(MissingAudioAssetPath)).Count,
                Is.EqualTo(2), Describe(Runner.Problems));
            Assert.That(errors.FindAll(p => p.NodeId == "a" && p.TrackIndex == 0 && p.NodeIndex == 0).Count, Is.EqualTo(1));
            Assert.That(errors.FindAll(p => p.NodeId == "b" && p.TrackIndex == 1 && p.NodeIndex == 0).Count, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty, "失败地址从未被受理。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);

            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "全坏会话仍按 Duration 安全播完。");
            Assert.That(failed, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero, "失败地址未受理，不产生 Release。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Play_RunnerOwnedLoader_IsSpawnedFromFrameworkPool_AndReturnedOnStopAndCompletion()
        {
            Runner.SetAssetLoader(null);
            AddTrack(Audio("a", ExistingClipPath, 0f, 1f));
            Assert.That(Runner.AssetLoader, Is.Null, "清空注入后、尚未 Play 时没有加载器。");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下立即 Playing。");
            var firstOwned = Runner.AssetLoader;
            Assert.That(firstOwned, Is.Not.Null, "Runner 通过 AssetUtils.SpawnLoader 自行取得加载器。");
            Assert.That(firstOwned, Is.Not.SameAs(Loader), "清空注入后不再借用测试基类加载器。");
            Assert.That(firstOwned.spawned, Is.True);
            Assert.That(LoadedAddressesOf(firstOwned), Is.EqualTo(new[] { ExistingClipPath }));
            Assert.That(LoadedAddresses(), Is.Empty, "基类注入的加载器未被触碰。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.AssetLoader, Is.Null, "Stop 归还 Runner 自有加载器。");
            Assert.That(firstOwned.spawned, Is.False, "归还后加载器回到池中（Deinit）。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "已接受地址在会话释放时 Release 一次。");
            Runner.Stop();
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 不重复归还/释放。");

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var secondOwned = Runner.AssetLoader;
            Assert.That(secondOwned, Is.Not.Null, "新会话重新从框架池取得自有加载器。");
            Assert.That(secondOwned.spawned, Is.True, "池化加载器复用时已重新 Init。");
            Assert.That(LoadedAddressesOf(secondOwned), Is.EqualTo(new[] { ExistingClipPath }));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(2));
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Runner.Tick(0.6f); // 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.AssetLoader, Is.Null, "自然结束归还自有加载器。");
            Assert.That(secondOwned.spawned, Is.False);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Compile_InvalidConfiguration_DisablesOnlyTheInvalidNode_WithLocatedErrors_WithoutHanging()
        {
            // 空路径：校验阶段即节点局部 Error（不会进入加载）；只禁用该节点，播放仍成功。
            AddTrack(Audio("empty", "   ", 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(LoadedAddresses(), Is.Empty, "空路径不会发起加载。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero);
            var emptyErrors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(emptyErrors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(emptyErrors[0].NodeId, Is.EqualTo("empty"));
            Assert.That(emptyErrors[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(emptyErrors[0].BlocksPlayback, Is.False);
            Runner.Tick(1f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));

            // NaN volume：编译期节点局部 Error，只禁用该节点。
            Asset.tracks.Clear();
            AddTrack(Audio("nan", ExistingClipPath, 0f, 1f, float.NaN));
            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(LoadedAddresses(), Is.Empty, "NaN volume 节点在加载前被禁用，不会加载真实路径。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("NaN") &&
                                                                        p.Scope == ActProblemScope.Node && !p.BlocksPlayback), Is.True,
                Describe(Runner.Problems));
            Runner.Stop();

            // 无加载器：编译期节点局部 Error（只禁用该节点，HasBlockingErrors 为 false）。
            Asset.tracks.Clear();
            AddTrack(Audio("noloader", ExistingClipPath, 0f, 1f));
            var playback = ActPlayback.Compile(Asset, Target, null, null);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.HasBlockingErrors, Is.False);
            Assert.That(playback.DisabledNodeCount, Is.EqualTo(1));
            Assert.That(playback.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("没有可用的资源加载器") &&
                                                                        p.Scope == ActProblemScope.Node), Is.True,
                Describe(playback.Problems));
            playback.Dispose();

            // 无目标：全局错误（Act 范围）仍阻塞。
            playback = ActPlayback.Compile(Asset, null, null, Loader);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.HasBlockingErrors, Is.True);
            Assert.That(playback.Problems.Any(p => p.Message.Contains("没有目标 GameObject")), Is.True, Describe(playback.Problems));
            playback.Dispose();
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero);
        }
    }
}
