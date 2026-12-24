using System.Collections;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>
    /// 08 稳态求值开销实测（PlayMode，真实活跃的音效 + 特效实例）：
    ///  - 进入区间（OnEnter 的实例化/播放）与退出区间的清理不可避免；
    ///  - 稳态 OnTick 不得分配托管内存：活跃区间内重复 Runner.Tick（音效播放中、特效实例存活、倍率不变）应 0 B。
    /// 结果写入 `.scratch/act-editor-rebuild/evidence/08-steady-tick-alloc-playmode.txt`。
    /// </summary>
    public class ActAudioVfxSteadyTickPlayModeTests : PlayModeAudioVfxTestBase
    {
        [UnityTest]
        public IEnumerator SteadyTicks_WithActiveAudioAndVfx_AllocateZeroManagedBytes()
        {
            if (Object.FindFirstObjectByType<AudioListener>() == null)
            {
                Target.AddComponent<AudioListener>();
            }

            var clip = NewClip(2.0f, "Act08PM_SteadyAudio");
            var prefab = NewVfxPrefab("Act08PM_SteadyVfx", new PlayModeParticleSpec(2f, 0.25f), new PlayModeParticleSpec(1f));
            var audio = Audio("audio", "audio/steady.wav", 0f, 5.0f, volume: 0.5f, loop: true);
            var vfx = Vfx("vfx", "fx/steady.prefab", 0f, 5.0f, 1f);
            AddTrack(audio);
            AddTrack(vfx);
            Loader.AutoComplete = true;
            Loader.DefaultClip = clip;
            Loader.DefaultPrefab = prefab;

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0f); // OnEnter：创建 AudioSource + 实例化特效（一次性分配不在此指标内）
            Assert.That(AudioSources().Length, Is.GreaterThan(0), "音效已开始播放。");
            Assert.That(VfxInstances().Count, Is.EqualTo(1), "特效实例存活。");
            var audioSource = AudioSources()[0];
            Assert.That(audioSource.isPlaying, Is.True);
            var instance = VfxInstances()[0];
            var ps = instance.GetComponentsInChildren<ParticleSystem>(true)[0];

            // 预热若干帧（首次访问 ParticleSystem 可能触发引擎初始化）。
            for (var i = 0; i < 20; i++)
            {
                Runner.Tick(0.001f);
            }

            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            var before = System.GC.GetAllocatedBytesForCurrentThread();
            const int iterations = 200;
            for (var i = 0; i < iterations; i++)
            {
                Runner.Tick(0.001f);
            }

            var allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            var activeAudio = audioSource != null && audioSource.isPlaying;
            var expectedRate = ActNodeCompileContext.ComputePlaybackRate(2.25f, vfx.length, vfx.speedMultiplier);
            var actualRate = ps != null ? ps.main.simulationSpeed : -1f;

            var report = "Act 08 稳态 OnTick 分配实测（PlayMode，活跃音效 + 活跃特效实例，真实 Runner.Tick）\n" +
                         "Unity " + Application.unityVersion + " (" + Application.platform + "), Editor Mono, CPU " + SystemInfo.processorType + " x" + SystemInfo.processorCount + "\n" +
                         "构造：ActAudioNode [0,5) loop=true volume=0.5；ActVfxPrefabNode [0,5) speed=1，Prefab D=2.25（2+0.25 与 1）→ simulationSpeed=" + F(expectedRate) + "\n" +
                         "预热 20 次 Tick(0.001) 后，连续 " + iterations + " 次 Runner.Tick(0.001) 的 GC.GetAllocatedBytesForCurrentThread() 差值 = " + allocated + " B\n" +
                         "区间内校验：isPlaying=" + activeAudio + "，实例数=" + VfxInstances().Count + "，simulationSpeed=" + F(actualRate) + "，State=" + Runner.State + "\n" +
                         "测试：PowerCellStudio.Tests.PlayMode.ActAudioVfxSteadyTickPlayModeTests.SteadyTicks_WithActiveAudioAndVfx_AllocateZeroManagedBytes\n";
            WriteEvidence("08-steady-tick-alloc-playmode.txt", report);

            Assert.That(allocated, Is.EqualTo(0L), "稳态 OnTick（音效 OnTick 空实现 + 特效只比较 live 倍率）不得产生托管分配。");
            Assert.That(activeAudio, Is.True, "整个稳态窗口内音效持续播放。");
            Assert.That(VfxInstances().Count, Is.EqualTo(1), "稳态窗口内实例始终存活、不重复实例化。");
            Assert.That(actualRate, Is.EqualTo(expectedRate).Within(1e-4f));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1), "音效只进入一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1), "特效只实例化一次。");

            Runner.Stop();
            Assert.That(AudioSources().Length, Is.Zero);
            Assert.That(VfxInstances().Count, Is.Zero);
            yield return null;
        }
    }
}
