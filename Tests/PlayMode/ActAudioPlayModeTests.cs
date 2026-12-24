using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
#if UNITY_EDITOR
    /// <summary>
    /// 08「音频 / 音效」节点 PlayMode 实测（真实 Unity AudioSource/AudioClip 生命周期，不依赖真实音频硬件）：
    ///  - 节点地址是真实 Assets/Res/Audio 资产路径，经 AssetUtils.SpawnLoader()（Editor PlayMode 下为 EditorFallbackLoader）
    ///    从 AssetDatabase 同步加载；加载登记与 Release 后用加载器 GetAllLoadedAssets() 与节点诊断计数观察；
    ///  - 进入区间：在目标处开始播放（AudioSource.isPlaying）、音量（含越界钳制）、循环（loop）；
    ///  - 退出区间 / Stop / 自然播完：停止、清理 AudioSource、不残留声音、归还已接受地址一次；
    ///  - 借用目标已有空闲 AudioSource 时退出恢复原状态；目标已有正在播放的 AudioSource 时用专用子播放器且不打断原声音；
    ///  - 缺失 clip 资产（同步加载失败）/空路径只禁用该节点并记 Node 范围 Error，其余节点照常播放；
    ///  - EditMode 不播放（见 ActAudioNodeTests），PlayMode 才播放；不改变 pitch（不做时长拉伸/不变调）；
    ///  - 重播、首次 Tick 前 Stop、OnDestroy 清理；Attach 在测试目标上的 ActRunner Play 到结束状态正确。
    /// </summary>
    public class ActAudioPlayModeTests : PlayModeAudioVfxTestBase
    {
        private void EnsureAudioListener()
        {
            if (Object.FindFirstObjectByType<AudioListener>() == null)
            {
                Target.AddComponent<AudioListener>();
            }
        }

        [UnityTest]
        public IEnumerator Enter_PlaysAtTarget_WithVolumeLoopAndPitchOne_ExitStopsAndCleansUp()
        {
            EnsureAudioListener();
            var node = Audio("audio", AudioAssetPath, 0.5f, 1.0f, volume: 0.6f, loop: true);
            AddTrack(node);

            Assert.That(Application.isPlaying, Is.True, "本测试必须在 PlayMode 运行。");
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下立即 Playing。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "Prepare 按真实资产路径加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }), "加载完成后加载器登记该地址。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero, "Prepare 完成不自动进入，首次 Tick 才进入区间。");
            Assert.That(AudioSources().Length, Is.Zero, "进入前不创建/播放 AudioSource。");

            Runner.Tick(0f); // t=0：节点 [0.5,1.5) 未进入
            Assert.That(AudioSources().Length, Is.Zero);

            Runner.Tick(0.5f); // t=0.5：进入区间
            var sources = AudioSources();
            Assert.That(sources.Length, Is.EqualTo(1), "进入区间时在目标处创建/使用一个 AudioSource。");
            var source = sources[0];
            Assert.That(source.isPlaying, Is.True, "进入区间后 AudioSource 正在播放。");
            Assert.That(source.clip, Is.SameAs(AudioAsset));
            Assert.That(source.volume, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(source.loop, Is.True);
            Assert.That(source.pitch, Is.EqualTo(1f).Within(1e-4f), "音效不变调/不做时长拉伸：pitch 固定 1。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(1));

            // 再前进一小步：不重复创建播放器、不触发第二次播放；仍在区间 [0.5,1.5) 内，声音继续播放。
            yield return null;
            Runner.Tick(0.25f); // t=0.75
            Assert.That(AudioSources().Length, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1));
            Assert.That(source.isPlaying, Is.True, "节点活跃期间声音继续播放（loop=true）。");

            Runner.Tick(0.5f); // t=1.25：仍在 [0.5,1.5) 内
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(AudioSources().Length, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1));

            // 离开区间（t=1.5 是结束边界，半开区间 [0.5,1.5)）：自然播完、退出区间 → 停止并清理，不残留声音，资源归还一次。
            Runner.Tick(0.25f); // t=1.5
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(AudioSources().Length, Is.Zero, "离开区间后不残留 AudioSource（动态专用播放器已销毁）。");
            Assert.That(ActAudioNode.DiagnosticPlaysStopped, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticActiveDedicatedSources, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "退出区间归还已接受地址一次。");
            Assert.That(LoadedAddresses(), Is.Empty, "Release 后加载器不再登记该地址。");
            yield return null;
            Assert.That(AudioSources().Length, Is.Zero);
        }

        [UnityTest]
        public IEnumerator StopMidInterval_StopsImmediately_CleansSource_AndReleasesOnce()
        {
            EnsureAudioListener();
            AddTrack(Audio("audio", AudioAssetPath, 0f, 2.0f, volume: 0.5f, loop: true));

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            var sources = AudioSources();
            Assert.That(sources.Length, Is.EqualTo(1));
            Assert.That(sources[0].isPlaying, Is.True);
            Assert.That(sources[0].clip, Is.SameAs(AudioAsset));
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(AudioSources().Length, Is.Zero, "Stop 后不残留声音/AudioSource。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticPlaysStopped, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "Stop 归还已接受地址一次。");
            Assert.That(LoadedAddresses(), Is.Empty);

            Runner.Stop();
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "重复 Stop 幂等，不重复归还。");
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
            Assert.That(AudioSources().Length, Is.Zero);
        }

        [UnityTest]
        public IEnumerator VolumeOutOfRange_IsClampedToZeroOne_AtPlayback()
        {
            EnsureAudioListener();
            var high = Audio("high", AudioAssetPath, 0f, 1.0f, volume: 1.8f);
            var low = Audio("low", AudioAssetPath, 0f, 1.0f, volume: -0.5f);
            AddTrack(high);
            AddTrack(low);

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "同址两节点共享一次加载。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }));
            Runner.Tick(0f);
            var sources = new List<AudioSource>(AudioSources());
            Assert.That(sources.Count, Is.EqualTo(2), "两个音效节点叠加：同一空闲 AudioSource 只能被第一个借用，第二个用专用播放器。");
            var volumes = new List<float>();
            for (var i = 0; i < sources.Count; i++)
            {
                volumes.Add(sources[i].volume);
                Assert.That(sources[i].isPlaying, Is.True);
                Assert.That(sources[i].clip, Is.SameAs(AudioAsset));
            }

            volumes.Sort();
            Assert.That(volumes[0], Is.EqualTo(0f).Within(1e-4f), "负值音量钳制为 0。");
            Assert.That(volumes[1], Is.EqualTo(1f).Within(1e-4f), "超过 1 的音量钳制为 1。");
            var warnings = Runner.Problems.FindAll(p => !p.IsError);
            Assert.That(warnings.Count, Is.EqualTo(2), "两个越界音量各有一条 Warning（不阻塞）。");

            Runner.Stop();
            Assert.That(AudioSources().Length, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "共享地址只归还一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
        }

        [UnityTest]
        public IEnumerator LoopTrue_KeepsPlayingPastClipLength_LoopFalse_StopsByItself_ButNodeActive()
        {
            EnsureAudioListener();
            var loopNode = Audio("loop", AudioAssetPath, 0f, 3.0f, volume: 0.8f, loop: true);
            AddTrack(loopNode);
            Assert.That(AudioAsset.length, Is.LessThan(0.7f), "测试使用真实短 clip，0.7s 真实等待足以越过其自然时长。");

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            var source = AudioSources()[0];
            Assert.That(source.isPlaying, Is.True);
            Assert.That(source.loop, Is.True);
            Assert.That(source.clip, Is.SameAs(AudioAsset));

            // 真实等待超过 clip 自然时长：loop=true 时仍在播放、仍在同一区间。
            yield return new WaitForSeconds(0.7f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(source != null, Is.True);
            Assert.That(source.isPlaying, Is.True, "loop=true 时短 clip 播完后继续循环播放。");
            Assert.That(source.loop, Is.True);
            Assert.That(source.pitch, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1), "循环由 AudioSource.loop 完成，不重复进入节点。");

            Runner.Stop();
            Assert.That(AudioSources().Length, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);

            // loop=false：同一短 clip 自然播完自行停止，但节点区间仍在播放（音效不拉伸节点，也不重复播放）。
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(2), "新会话重新加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }));
            loopNode.loop = false;
            Runner.Tick(0f);
            var source2 = AudioSources()[0];
            Assert.That(source2.loop, Is.False);
            Assert.That(source2.isPlaying, Is.True);
            Assert.That(source2.clip, Is.SameAs(AudioAsset));
            yield return new WaitForSeconds(0.7f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "节点仍在区间内。");
            Assert.That(source2.isPlaying, Is.False, "loop=false 时 clip 自然播完即停止，不重复播放。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(2), "loop=false 不会自动重播。");

            Runner.Tick(3.0f); // 到节点末尾（t=3.0）自然结束
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(AudioSources().Length, Is.Zero, "退出区间清理 AudioSource。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(2), "两次会话各归还一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator ExistingIdleAudioSource_IsBorrowed_AndRestoredOnExit()
        {
            EnsureAudioListener();
            var userSource = Target.AddComponent<AudioSource>();
            var originalClip = NewClip(5.0f, "Act08PM_UserMusic");
            userSource.clip = originalClip;
            userSource.volume = 0.33f;
            userSource.loop = true;
            userSource.pitch = 1.2f;
            userSource.playOnAwake = false;
            userSource.Stop();

            AddTrack(Audio("audio", AudioAssetPath, 0f, 1.0f, volume: 0.9f, loop: false));

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            Assert.That(AudioSources().Length, Is.EqualTo(1), "借用目标已有 AudioSource，不新增组件。");
            Assert.That(userSource.isPlaying, Is.True, "借用的 AudioSource 正在播放音效 clip。");
            Assert.That(userSource.clip, Is.SameAs(AudioAsset));
            Assert.That(userSource.volume, Is.EqualTo(0.9f).Within(1e-4f));
            Assert.That(userSource.loop, Is.False);
            Assert.That(userSource.pitch, Is.EqualTo(1f).Within(1e-4f), "音效期间 pitch 固定 1。");
            Assert.That(Target.transform.childCount, Is.Zero, "借用现有 AudioSource 不创建子对象。");

            Runner.Stop();
            Assert.That(AudioSources().Length, Is.EqualTo(1), "退出不销毁借用的用户 AudioSource。");
            Assert.That(userSource.isPlaying, Is.False, "退出后停止播放，不残留声音。");
            Assert.That(userSource.clip, Is.SameAs(originalClip), "退出恢复原 clip。");
            Assert.That(userSource.volume, Is.EqualTo(0.33f).Within(1e-4f), "退出恢复原 volume。");
            Assert.That(userSource.loop, Is.True, "退出恢复原 loop。");
            Assert.That(userSource.pitch, Is.EqualTo(1.2f).Within(1e-4f), "退出恢复原 pitch。");
            Assert.That(userSource.playOnAwake, Is.False);
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
            Assert.That(userSource.isPlaying, Is.False);
        }

        [UnityTest]
        public IEnumerator ExistingPlayingAudioSource_IsNotInterrupted_DedicatedChildPlayerIsUsedAndDestroyed()
        {
            EnsureAudioListener();
            var userSource = Target.AddComponent<AudioSource>();
            var userClip = NewClip(5.0f, "Act08PM_UserPlaying");
            userSource.clip = userClip;
            userSource.volume = 0.42f;
            userSource.loop = true;
            userSource.Play();
            yield return null;
            Assert.That(userSource.isPlaying, Is.True);

            AddTrack(Audio("audio", AudioAssetPath, 0f, 1.0f, volume: 0.7f, loop: true));

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            Assert.That(AudioSources().Length, Is.EqualTo(2), "目标已有正在播放的声音：额外创建专用子播放器叠加播放，不抢占。");
            Assert.That(userSource.isPlaying, Is.True, "用户原有声音不被打断。");
            Assert.That(userSource.clip, Is.SameAs(userClip), "用户原有 clip 未被改写。");
            Assert.That(userSource.volume, Is.EqualTo(0.42f).Within(1e-4f));
            Assert.That(Target.transform.childCount, Is.EqualTo(1), "专用播放器挂在一个可辨识的子对象上。");

            AudioSource dedicated = null;
            var sources = AudioSources();
            for (var i = 0; i < sources.Length; i++)
            {
                if (!ReferenceEquals(sources[i], userSource))
                {
                    dedicated = sources[i];
                }
            }

            Assert.That(dedicated, Is.Not.Null);
            Assert.That(dedicated.isPlaying, Is.True);
            Assert.That(dedicated.clip, Is.SameAs(AudioAsset));
            Assert.That(dedicated.volume, Is.EqualTo(0.7f).Within(1e-4f));
            Assert.That(dedicated.loop, Is.True);
            Assert.That(dedicated.gameObject.name, Does.StartWith("ActAudio_"));
            Assert.That(dedicated.transform.parent, Is.EqualTo(Target.transform));

            Runner.Stop();
            Assert.That(AudioSources().Length, Is.EqualTo(1), "退出销毁专用子播放器，只保留用户原有 AudioSource。");
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(userSource.isPlaying, Is.True, "用户原有声音保持播放。");
            Assert.That(userSource.clip, Is.SameAs(userClip));
            Assert.That(userSource.volume, Is.EqualTo(0.42f).Within(1e-4f));
            Assert.That(LoadedAddresses(), Is.Empty);
            userSource.Stop();
            yield return null;
        }

        [UnityTest]
        public IEnumerator SharedAddress_WithAutoUpdateRunner_PlaysToEnd_StateIdle_CompletedOnce_NoLeftovers()
        {
            EnsureAudioListener();
            var a = Audio("a", AudioAssetPath, 0f, 0.25f, volume: 0.5f, loop: true);
            var b = Audio("b", AudioAssetPath, 0.25f, 0.25f, volume: 0.8f, loop: true);
            AddTrack(a, b);

            var completed = 0;
            Runner.Completed += r => completed++;
            Runner.AutoUpdate = true;

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader + 同址共享：立即 Playing。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "同址共享只加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }), "同址在加载器只登记一个地址。");

            // 等第一段进入（首次 Update 推 0→进入 a）。
            var waited = 0f;
            while (waited < 0.08f && Runner.State == ActRunnerState.Playing)
            {
                waited += Time.deltaTime;
                yield return null;
            }

            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var sources = AudioSources();
            Assert.That(sources.Length, Is.EqualTo(1), "a 活跃期间有一个正在播放的 AudioSource。");
            Assert.That(sources[0].isPlaying, Is.True);
            Assert.That(sources[0].clip, Is.SameAs(AudioAsset));

            // 等到整个 Act 自然结束（总时长 0.5s）。
            var timeout = Time.realtimeSinceStartup + 5f;
            while (Runner.State != ActRunnerState.Idle && Time.realtimeSinceStartup < timeout)
            {
                yield return null;
            }

            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "自动播完回到 Idle。");
            Assert.That(completed, Is.EqualTo(1), "Completed 只触发一次。");
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(AudioSources().Length, Is.Zero, "结束后无残留 AudioSource/声音。");
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "共享地址只 Release 一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "两次进入共享同一次加载。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(2), "a、b 两段各自进入播放一次。");
            Assert.That(ActAudioNode.DiagnosticPlaysStopped, Is.EqualTo(2));
        }

        [UnityTest]
        public IEnumerator StopBeforeFirstTick_ReleasesLoadedClip_AndReplayLoadsFreshSession()
        {
            EnsureAudioListener();
            AddTrack(Audio("audio", AudioAssetPath, 0f, 1.0f, volume: 0.6f));
            var completed = 0;
            Runner.Completed += r => completed++;

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下 Play 返回即 Playing。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }));

            // 在首次 Tick 进入区间前停止：没有播放，也没有遗留 AudioSource；已接受地址仍要归还一次。
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.Zero);
            Assert.That(AudioSources().Length, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "未进入区间也归还已接受地址。");
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty);
            Assert.That(completed, Is.Zero);
            yield return null;
            Assert.That(AudioSources().Length, Is.Zero);

            // 重播：新会话重新向加载器加载并真实播放（不复用已归还的地址）。
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(2), "新会话重新加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }));
            Runner.Tick(0f);
            Assert.That(AudioSources().Length, Is.EqualTo(1));
            Assert.That(AudioSources()[0].isPlaying, Is.True);
            Assert.That(AudioSources()[0].clip, Is.SameAs(AudioAsset));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1));

            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(LoadedAddresses(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator MissingClipAsset_DisablesNode_ReportsLocatedLoadError_AndHostStillPlays()
        {
            EnsureAudioListener();
            var missingPath = TempFolder + "/missing_clip_" + System.Guid.NewGuid().ToString("N") + ".wav";
            AddTrack(Audio("missing", missingPath, 0f, 1.0f, volume: 0.6f));
            var started = 0;
            var failed = 0;
            var completed = 0;
            Runner.Started += _ => started++;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, "单节点同步加载失败不阻止整条 Act 播放。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing),
                "只含坏节点的会话：该节点被禁用，空时间线照常开始播放。");
            Assert.That(started, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1));
            Assert.That(Runner.Problems[0].Message, Does.Contain("音效加载失败").And.Contain(missingPath));
            Assert.That(Runner.Problems[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(Runner.Problems[0].BlocksPlayback, Is.False);
            Assert.That(Runner.Problems[0].NodeId, Is.EqualTo("missing"));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.Zero, "未接受的失败加载不计入成功加载。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.Zero, "未接受的地址不归还。");
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(AudioSources().Length, Is.Zero);
            Assert.That(completed, Is.Zero);

            Runner.Tick(0f);
            Assert.That(AudioSources().Length, Is.Zero, "被禁用的节点永不进入播放。");
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.Zero);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));

            Runner.Tick(1.0f); // 到 Duration → 自然完成
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1));
            yield return null;
            Assert.That(AudioSources().Length, Is.Zero);
        }

        [UnityTest]
        public IEnumerator BadNodeIsSkipped_HostStillPlaysTheGoodAudioNode()
        {
            EnsureAudioListener();
            var bad = Audio("bad", "   ", 0f, 1.5f); // 空路径 → 节点局部校验 Error，只禁用该节点
            var good = Audio("good", AudioAssetPath, 0f, 0.5f, volume: 0.7f);
            AddTrack(bad);
            AddTrack(good);
            var started = 0;
            var failed = 0;
            var completed = 0;
            Runner.Started += _ => started++;
            Runner.Failed += _ => failed++;
            Runner.Completed += _ => completed++;

            Assert.That(Runner.Play(Asset), Is.True, "单个坏节点不阻止整条 Act 播放。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.LastError, Is.Null);
            Assert.That(started, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1), "只报坏节点那一条 Error。");
            Assert.That(Runner.Problems[0].Scope, Is.EqualTo(ActProblemScope.Node));
            Assert.That(Runner.Problems[0].BlocksPlayback, Is.False);
            Assert.That(Runner.Problems[0].NodeId, Is.EqualTo("bad"));
            Assert.That(Runner.Problems[0].Message, Does.Contain("音效资源路径为空"));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }),
                "被禁用的坏节点不发起加载；只有好节点按真实路径加载。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(Runner.Duration, Is.EqualTo(1.5f).Within(1e-4f), "Duration 仍覆盖被禁用坏节点的 end。");

            Runner.Tick(0f); // 好节点在 [0, 0.5) 进入；坏节点永不进入
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var sources = AudioSources();
            Assert.That(sources.Length, Is.EqualTo(1), "好节点真实创建 AudioSource 并播放。");
            Assert.That(sources[0].isPlaying, Is.True);
            Assert.That(sources[0].clip, Is.SameAs(AudioAsset));
            Assert.That(sources[0].volume, Is.EqualTo(0.7f).Within(1e-4f));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1), "只有好节点进入播放一次。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(1));

            Runner.Tick(0.5f); // t=0.5：好节点退出并清理；坏节点把 Duration 撑到 1.5，会话仍 Playing
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(AudioSources().Length, Is.Zero, "好节点退出后不残留声音。");
            Assert.That(ActAudioNode.DiagnosticPlaysStopped, Is.EqualTo(1));
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1), "被禁用的坏节点运行期不再报错。");

            Runner.Tick(1.0f); // t=1.5：到 Duration，自然完成
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(failed, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError).Count, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "已接受地址在会话结束时 Release 一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1), "坏节点从未播放。");
            yield return null;
            Assert.That(AudioSources().Length, Is.Zero);
        }

        [UnityTest]
        public IEnumerator DestroyingRunner_OnDestroyStopsAudioAndCleansDedicatedSources()
        {
            EnsureAudioListener();
            AddTrack(Audio("audio", AudioAssetPath, 0f, 2.0f, volume: 0.5f, loop: true));

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            var source = AudioSources()[0];
            Assert.That(source.isPlaying, Is.True);
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { AudioAssetPath }));

            // 销毁 Runner 组件（目标仍在）：OnDestroy → Dispose → OnExit 停止并清理专用播放器。
            Object.Destroy(Runner);
            yield return null;
            yield return null;

            Assert.That(Target != null, Is.True);
            Assert.That(Target.GetComponent<ActRunner>(), Is.Null);
            Assert.That(AudioSources().Length, Is.Zero, "OnDestroy 清理后无残留 AudioSource。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticActiveDedicatedSources, Is.Zero);
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "OnDestroy 归还已接受地址一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
        }
    }
#endif
}
