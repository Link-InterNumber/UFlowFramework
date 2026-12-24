using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 08「音频 / 音效」节点 EditMode 接缝：
    ///  - 发现与默认值（[ActNode("音频","音效", PlayModeOnly=true)]、AssetPath&lt;AudioClip&gt; clip、volume=1、loop=false）；
    ///  - 结构校验：空/空白/null 路径 → Error；volume 有限越界 → Warning（播放时钳制）、NaN → Error；不要求目标有 AudioSource；
    ///    音效节点允许跨轨道重叠，不占动画/Transform 通道；
    ///  - 资源准备：走 ActPlayback/Runner + IAssetLoader 注入；全部就绪才 Playing；失败带节点/路径定位且不挂起；
    ///    Stop/重播/迟到回调安全；已接受地址只 Release 一次；同址共享 + 同步完成 loader 时所有 waiter 立即结算（07 §A 教训）；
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
            var node = Audio("a", "clipA.wav", 0f, 1f, volume, loop: true);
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
            var node = Audio("a", "clipA.wav", 0f, 1f, float.NaN);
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
            var audioA = Audio("a", "a.wav", 0f, 2f);
            var audioB = Audio("b", "b.wav", 0.5f, 2f);
            var vfx = Vfx("v", "fx.prefab", 0f, 2f);
            var anim = new ActAnimationNode
            {
                id = "anim",
                clip = new AssetPath<AnimationClip> { assetPath = "clip.anim" },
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
        public void Play_GatesOnLoad_EditModeNeverPlays_AndReleasesOnce()
        {
            var clip = NewClip(1.0f, "Act08_AudioA");
            var node = Audio("a", "audio/a.wav", 0f, 1f, volume: 0.5f, loop: true);
            AddTrack(node);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
            Assert.That(Loader.Loads[0].AssetType, Is.EqualTo(typeof(AudioClip)), "音效节点必须按 AudioClip 类型加载。");
            Assert.That(Loader.Loads[0].Address, Is.EqualTo("audio/a.wav"));
            Assert.That(Loader.PendingCount, Is.EqualTo(1));
            Assert.That(Loader.ReleaseCalls, Is.Empty);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null, "资源未就绪不得进入区间、不得创建播放器。");

            Runner.Tick(0.5f);
            Assert.That(Runner.CurrentTime, Is.Zero, "Preparing 期间 Tick 不推进时间。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);

            Loader.Loads[0].Complete(clip);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Tick(0f); // 进入 [0,1)：EditMode 只校验不播放
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null, "EditMode 下音效不得创建 AudioSource 或播放。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero, "EditMode 下 OnEnter 不得开始播放。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(Target.GetComponent<AudioSource>(), Is.Null);

            Runner.Tick(0.4f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);

            Runner.Tick(0.6f); // t=1.0 → 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(1f).Within(1e-4f), "自然播完后 CurrentTime 停在 Duration；Stop 才归零。");
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "audio/a.wav" }), "会话结束只 Release 已接受地址一次。");
            Assert.That(Loader.ReleaseSuccesses.Count, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
            Runner.Stop();
            Assert.That(Runner.CurrentTime, Is.Zero, "Stop 后 CurrentTime 归零。");
        }

        [Test]
        public void Play_LoadFailure_IsLocatedError_DoesNotHang_AndDoesNotRelease()
        {
            AddTrack(Audio("a", "audio/missing.wav", 0f, 1f));
            var failed = 0;
            Runner.Failed += _ => failed++;

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Loader.Loads[0].Fail();

            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain("audio/missing.wav"));
            Assert.That(errors[0].TrackIndex, Is.Zero);
            Assert.That(errors[0].NodeIndex, Is.Zero);
            Assert.That(errors[0].NodeId, Is.EqualTo("a"));
            Assert.That(Runner.LastError, Does.Contain("音效加载失败"));
            Assert.That(Loader.ReleaseCalls, Is.Empty, "失败地址从未被受理，不 Release。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Loader.ReleaseCalls, Is.Empty);
        }

        [Test]
        public void Play_NullClip_IsLocatedError_AndLoaderException_IsLocatedError()
        {
            AddTrack(Audio("a", "audio/null.wav", 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.True);
            Loader.Loads[0].Complete(null);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain("audio/null.wav").And.Contain("空资源"));
            Assert.That(Loader.ReleaseCalls, Is.Empty, "空资源不算已接受，不 Release。");

            Runner.Stop();
            Loader.Loads.Clear();
            Loader.ThrowOnLoad = new InvalidOperationException("audio loader boom");
            Assert.That(Runner.Play(Asset), Is.False, "加载器同步抛异常 → 准备失败，Play 返回 false。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain("audio loader boom").And.Contain("audio/null.wav"));
            Assert.That(Loader.ReleaseCalls, Is.Empty);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Play_StopDuringPreparing_IgnoresLateCallbacks_AndReplayUsesFreshSession()
        {
            var clipA = NewClip(1f, "Act08_LateA");
            var clipB = NewClip(1f, "Act08_LateB");
            AddTrack(Audio("a", "audio/a.wav", 0f, 1f));
            var states = new List<ActRunnerState>();
            Runner.StateChanged += r => states.Add(r.State);

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            var firstSessionLoad = Loader.Loads[0];
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Loader.ReleaseCalls, Is.Empty, "未完成的请求不 Release（由归还加载器一方清理）。");

            firstSessionLoad.Complete(clipA); // 迟到成功
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "旧会话迟到成功不得把已停止的会话变成 Playing。");
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, "旧会话迟到回调不得写入问题。");
            firstSessionLoad.Fail(); // 已完成的请求再失败是 no-op
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Loader.ReleaseCalls, Is.Empty, "旧会话迟到成功不触碰已归还/复用的加载器。");
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);

            // 重播：新会话重新加载（不缓存旧结果），并用自己的结果完成。
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Preparing));
            Assert.That(Loader.Loads.Count, Is.EqualTo(2), "新会话重新向加载器请求。");
            Loader.Loads[1].Complete(clipB);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "audio/a.wav" }), "新会话已接受地址恰好归还一次。");
            Assert.That(Loader.ReleaseSuccesses.Count, Is.EqualTo(1));
            Assert.That(states, Does.Contain(ActRunnerState.Playing));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Play_SharedAddress_SynchronousLoader_AllWaitersSettle_PlaysImmediately_AndReleasesOnce()
        {
            var clip = NewClip(1f, "Act08_SharedSync");
            UseSyncClip(clip);
            var a = Audio("a", "audio/shared.wav", 0f, 0.5f, loop: true);
            var b = Audio("b", "audio/shared.wav", 0.5f, 0.5f, loop: true);
            AddTrack(a, b);

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "同址共享 + 同步完成 loader：第二个 waiter 必须立即结算，不能永久停在 Preparing。");
            Assert.That(Loader.Loads.Count, Is.EqualTo(1), "同一地址只加载一次。");

            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-4f));
            Runner.Tick(0.25f); // 交接 t=0.5
            Runner.Tick(0.25f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f); // t=1.0 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "audio/shared.wav" }), "共享地址只在会话结束时 Release 一次。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, Describe(Runner.Problems));
        }

        [Test]
        public void Playback_DirectKernel_SharedSyncAddress_ActiveSetHandsOff_BetweenAdjacentNodes()
        {
            var clip = NewClip(1f, "Act08_KernelShared");
            UseSyncClip(clip);
            AddTrack(Audio("a", "audio/same.wav", 0f, 0.5f), Audio("b", "audio/same.wav", 0.5f, 0.5f));

            var playback = ActPlayback.Compile(Asset, Target, Runner, Loader);
            Assert.That(playback.HasErrors, Is.False, Describe(playback.Problems));
            var completed = playback.Prepare(null);
            Assert.That(completed, Is.True, "同步 loader 下同址两个 waiter 都必须同步结算。");
            Assert.That(playback.IsPrepared, Is.True, Describe(playback.Problems));
            Assert.That(Loader.Loads.Count, Is.EqualTo(1));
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
            Assert.That(Loader.ReleaseCalls, Is.Empty, "直接内核模式须 Dispose 才释放会话资源（与 Runner 自然结束的 Dispose 一致）。");
            playback.Dispose();
            Assert.That(Loader.ReleaseCalls, Is.EqualTo(new[] { "audio/same.wav" }), "会话 Dispose 对共享地址只 Release 一次。");
            playback.Dispose();
            Assert.That(Loader.ReleaseCalls.Count, Is.EqualTo(1), "Dispose 幂等，不重复 Release。");
        }

        [Test]
        public void Play_SharedAddress_SyncFailingLoader_TwoNodes_ReportsLocatedError_DoesNotHang_NoRelease()
        {
            Loader.AutoFail = true;
            AddTrack(Audio("a", "audio/bad.wav", 0f, 0.5f));
            AddTrack(Audio("b", "audio/bad.wav", 0f, 0.5f));
            var failed = 0;
            Runner.Failed += _ => failed++;

            var started = Runner.Play(Asset);
            Assert.That(started, Is.False, "同步失败：Play 返回 false，不挂起。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(failed, Is.EqualTo(1));
            var errors = Runner.Problems.FindAll(p => p.IsError);
            Assert.That(errors.Count, Is.EqualTo(1), "只有第一个失败节点报告阻塞 Error：" + Describe(Runner.Problems));
            Assert.That(errors[0].Message, Does.Contain("音效加载失败").And.Contain("audio/bad.wav"));
            Assert.That(errors[0].NodeId, Is.EqualTo("a"));
            Assert.That(Loader.ReleaseCalls, Is.Empty);
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Play_OwnedLoaderFactory_IsCreatedPerSession_AndReturnedOnceOnStopAndCompletion()
        {
            Runner.SetAssetLoader(null);
            var created = new List<RecordingMediaAssetLoader>();
            var released = new List<RecordingMediaAssetLoader>();
            Runner.SetLoaderFactory(() =>
            {
                var loader = new RecordingMediaAssetLoader
                {
                    index = 9900 + created.Count,
                    AutoComplete = true,
                    DefaultClip = DefaultClip
                };
                created.Add(loader);
                return loader;
            }, loader => released.Add((RecordingMediaAssetLoader)loader));
            AddTrack(Audio("a", "audio/a.wav", 0f, 1f));

            Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下立即 Playing。");
            Assert.That(created.Count, Is.EqualTo(1));
            Assert.That(released, Is.Empty, "会话进行中不归还加载器。");
            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(1), "Stop 归还自有加载器恰好一次。");
            Assert.That(created[0].ReleaseCalls, Is.EqualTo(new[] { "audio/a.wav" }), "已接受地址在会话释放时 Release 一次。");
            Runner.Stop();
            Assert.That(released.Count, Is.EqualTo(1), "重复 Stop 不重复归还。");

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(created.Count, Is.EqualTo(2), "新会话创建新的自有加载器。");
            Runner.Tick(0f);
            Runner.Tick(0.5f);
            Runner.Tick(0.6f); // 自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(released.Count, Is.EqualTo(2), "自然结束归还第二个加载器一次。");
            Assert.That(created[1].ReleaseCalls, Is.EqualTo(new[] { "audio/a.wav" }));
            Assert.That(Target.GetComponentInChildren<AudioSource>(true), Is.Null);
        }

        [Test]
        public void Compile_InvalidConfiguration_ReportsLocatedErrors_WithoutHanging()
        {
            // 空路径：校验阶段即 Error（不会进入加载）。
            AddTrack(Audio("empty", "   ", 0f, 1f));
            Assert.That(Runner.Play(Asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Loader.Loads.Count, Is.Zero, "空路径不会发起加载。");
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1), Describe(Runner.Problems));
            Assert.That(Runner.Problems[0].NodeId, Is.EqualTo("empty"));

            // NaN volume：编译期 Error。
            Asset.tracks.Clear();
            AddTrack(Audio("nan", "audio/a.wav", 0f, 1f, float.NaN));
            Assert.That(Runner.Play(Asset), Is.False);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Error));
            Assert.That(Loader.Loads.Count, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("NaN")), Is.True, Describe(Runner.Problems));

            // 无加载器：编译期 Error。
            Asset.tracks.Clear();
            AddTrack(Audio("noloader", "audio/a.wav", 0f, 1f));
            var playback = ActPlayback.Compile(Asset, Target, null, null);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.Problems.FindAll(p => p.IsError).Any(p => p.Message.Contains("没有可用的资源加载器")), Is.True,
                Describe(playback.Problems));
            playback.Dispose();

            // 无目标：编译期 Error。
            playback = ActPlayback.Compile(Asset, null, null, Loader);
            Assert.That(playback.HasErrors, Is.True);
            Assert.That(playback.Problems.Any(p => p.Message.Contains("没有目标 GameObject")), Is.True, Describe(playback.Problems));
            playback.Dispose();
            Assert.That(Loader.Loads.Count, Is.Zero);
        }
    }
}
