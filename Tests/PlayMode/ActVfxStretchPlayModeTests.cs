using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
#if UNITY_EDITOR
    /// <summary>
    /// 08 时长拉伸实测证据（PlayMode，真实 ParticleSystem）：
    ///  - 同一特效节点 length 2s vs 4s（同一 Prefab D=2.0s、speedMultiplier=1、新会话）：
    ///    simulationSpeed 分别为 1.0 与 0.5（2:1）；真实等待 ~0.8s 后粒子系统 `ParticleSystem.time` 的推进量也按 2:1 变化
    ///    （length=2s 的粒子跑得更快、length=4s 的跑一半速度）；
    ///  - live 改 length 2s → 4s：同一实例内模拟速度减半，后半段真实时间推进量约为前半段一半；
    ///  - Prefab 为临时真实 .prefab 资产，节点经 AssetUtils.SpawnLoader()（EditorFallbackLoader）按 Assets/... 路径同步加载；
    ///  - 所有原始读数写入 `.scratch/act-editor-rebuild/evidence/08-stretch-playmode.txt`。
    /// </summary>
    public class ActVfxStretchPlayModeTests : PlayModeAudioVfxTestBase
    {
        private const float NaturalDuration = 2.0f;

        private static string EnvironmentLine()
        {
            return "Unity " + Application.unityVersion + " (" + Application.platform + "), Editor Mono, CPU " +
                   SystemInfo.processorType + " x" + SystemInfo.processorCount +
                   ", run(UTC) " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static float FindRate(GameObject instance)
        {
            return instance.GetComponentsInChildren<ParticleSystem>(true)[0].main.simulationSpeed;
        }

        private static ParticleSystem FindPs(GameObject instance)
        {
            return instance.GetComponentsInChildren<ParticleSystem>(true)[0];
        }

        private GameObject SingleInstance()
        {
            var instances = VfxInstances();
            Assert.That(instances.Count, Is.EqualTo(1), "同一时刻应恰有一个本节点创建的特效实例。");
            return instances[0];
        }

        /// <summary>创建一个带单个 ParticleSystem 的拉伸测试 Prefab（高发射率/寿命以便粒子数差异可见）。</summary>
        private static GameObject NewStretchPrefab(string name, float duration, float rateOverTime, float startLifetime)
        {
            var root = new GameObject(name);
            var child = new GameObject("StretchParticles");
            child.transform.SetParent(root.transform, false);
            var ps = child.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            main.duration = duration;
            main.startDelay = 0f;
            main.loop = false;
            main.startLifetime = startLifetime;
            main.startSpeed = 0.2f;
            main.maxParticles = 256;
            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = rateOverTime;
            main.playOnAwake = true; // 随保存的 Prefab 资产生效：克隆实例激活时自行开始播放（源对象不播放）。
            return root;
        }

        [UnityTest]
        public IEnumerator SameVfxNode_Length2sVs4s_SimulationSpeedIs2To1_AndActualParticleTimeProgresses2To1()
        {
            // 一个 ParticleSystem：main.duration=2.0、startDelay=0 → D=2.0s；speedMultiplier=1。
            // 发射频率 40/s、寿命 0.5s：稳态粒子数 ≈ 20×simulationSpeed（长度 2s 约 20 个、4s 约 10 个），可同时观察粒子数量差异。
            var prefabPath = SaveVfxPrefab(Track(NewStretchPrefab("Act08PM_Stretch", NaturalDuration, 40f, 0.5f)), "Act08PM_Stretch");
            var node = Vfx("stretch", prefabPath, 0f, 2f, 1f);
            AddTrack(node);

            var evidence = new StringBuilder();
            evidence.AppendLine("Act 08 时长拉伸 PlayMode 实测证据（真实 Unity ParticleSystem，非模拟）");
            evidence.AppendLine("环境：" + EnvironmentLine());
            evidence.AppendLine("节点：ActVfxPrefabNode；Prefab 1 个 ParticleSystem，main.duration=2.000 s，startDelay=0 → 自然时长 D=2.000 s；speedMultiplier=1.000");
            evidence.AppendLine("公式：simulationSpeed = speedMultiplier × D / length；节点 length 2s → 1.0，length 4s → 0.5（2:1）");
            evidence.AppendLine();
            evidence.AppendLine("== 1) 同一节点、同一 Prefab，仅改 length，新会话各自实测 ==");
            evidence.AppendLine("会话 length(s)\tsimulationSpeed\tspeed(L=2)/speed(L=4)\t粒子真实等待(s)\tParticleSystem.time 增量(s)\t粒子时间增量比(L=2/L=4)\tparticleCount\t备注");

            // ---- 会话 A：length = 2s → rate 1.0
            Assert.That(Runner.Play(Asset), Is.True, "session L=2 Play");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0f);
            var instanceA = SingleInstance();
            var psA = FindPs(instanceA);
            var rateA = FindRate(instanceA);
            Assert.That(rateA, Is.EqualTo(1.0f).Within(1e-4f), "length=2s、D=2s、speed=1 → simulationSpeed=1。");
            var startA = Time.realtimeSinceStartup;
            var time0A = psA.time;
            yield return WaitSeconds(0.8f);
            var elapsedA = Time.realtimeSinceStartup - startA;
            var deltaA = psA.time - time0A;
            var countA = psA.particleCount;
            var rateAtEndA = psA.main.simulationSpeed;
            Runner.Stop();
            Assert.That(rateAtEndA, Is.EqualTo(1.0f).Within(1e-4f));
            Assert.That(VfxInstances().Count, Is.Zero, "Stop 后实例清理。");
            Assert.That(deltaA, Is.GreaterThan(0.1f), "length=2s 的粒子系统在真实时间中确实推进（ParticleSystem.time 增量 > 0）。");
            yield return null;

            // ---- 会话 B：同一节点 length 改 4s → rate 0.5
            node.length = 4f;
            Assert.That(Runner.Play(Asset), Is.True, "session L=4 Play");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0f);
            var instanceB = SingleInstance();
            var psB = FindPs(instanceB);
            var rateB = FindRate(instanceB);
            Assert.That(rateB, Is.EqualTo(0.5f).Within(1e-4f), "length=4s、D=2s、speed=1 → simulationSpeed=0.5。");
            var startB = Time.realtimeSinceStartup;
            var time0B = psB.time;
            yield return WaitSeconds(0.8f);
            var elapsedB = Time.realtimeSinceStartup - startB;
            var deltaB = psB.time - time0B;
            var countB = psB.particleCount;
            var rateAtEndB = psB.main.simulationSpeed;
            Runner.Stop();
            Assert.That(rateAtEndB, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(VfxInstances().Count, Is.Zero, "Stop 后实例清理。");
            Assert.That(deltaB, Is.GreaterThan(0.05f), "length=4s 的粒子系统仍在真实时间中推进（只是更慢）。");

            var speedRatio = rateA / rateB;
            var timeRatio = deltaA / deltaB;
            Assert.That(speedRatio, Is.EqualTo(2.0f).Within(1e-4f), "length 2s vs 4s 的 simulationSpeed 严格 2:1。");
            Assert.That(timeRatio, Is.InRange(1.5f, 2.7f), "真实粒子时间推进量按约 2:1 变化（含帧时序容差）；实测 " + F(timeRatio));
            Assert.That(deltaA, Is.GreaterThan(deltaB), "length=2s 的粒子实际跑得比 length=4s 快。");
            Assert.That(countA, Is.GreaterThan(countB), "同一时刻 length=2s 的粒子系统已发射的存活粒子数更多（发射/寿命按 simulationSpeed 推进）。");

            evidence.AppendLine(F(2f) + "\t" + F(rateA, 4) + "\t" + F(speedRatio, 4) + "\t" + F(elapsedA, 3) + "\t" + F(deltaA, 4) + "\t" +
                                F(timeRatio, 4) + "\t" + countA + "\tnew session, before Stop");
            evidence.AppendLine(F(4f) + "\t" + F(rateB, 4) + "\t" + F(speedRatio, 4) + "\t" + F(elapsedB, 3) + "\t" + F(deltaB, 4) + "\t" +
                                F(timeRatio, 4) + "\t" + countB + "\tnew session, before Stop");
            evidence.AppendLine();
            evidence.AppendLine("结论：同一特效节点（同一 Prefab，D=2.0s）length 2s 时 simulationSpeed=1.0，length 4s 时 simulationSpeed=0.5（2:1）；");
            evidence.AppendLine("      真实等待约 0.8s 后，length=2s 的 ParticleSystem.time 增量约 " + F(deltaA, 3) + "s，length=4s 约 " + F(deltaB, 3) +
                                "s，比值 " + F(timeRatio, 3) + "（≈2:1）；同一时刻存活粒子数 length=2s 为 " + countA + " 个、length=4s 为 " + countB +
                                " 个，与实际粒子运行快慢一致。");

            // ---- 2) live length 改动（同一实例、不重建会话）：前后半段真实推进量 ≈2:1
            evidence.AppendLine();
            evidence.AppendLine("== 2) 同一会话同一实例内 live 改 length 2s → 4s（下一次求值即生效，不重建实例） ==");
            evidence.AppendLine("阶段\tlength(s)\tsimulationSpeed\t真实等待(s)\tParticleSystem.time 增量(s)\t比值(前/后)");
            node.length = 2f;
            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            var liveInstance = SingleInstance();
            var livePs = FindPs(liveInstance);
            Assert.That(FindRate(liveInstance), Is.EqualTo(1f).Within(1e-4f));
            var liveStart1 = Time.realtimeSinceStartup;
            var liveTime1 = livePs.time;
            yield return WaitSeconds(0.5f);
            var liveElapsed1 = Time.realtimeSinceStartup - liveStart1;
            var liveDelta1 = livePs.time - liveTime1;

            // 修改节点 length → 4s：下一次 Tick 重算并写回 simulationSpeed=0.5，实例仍是同一个。
            node.length = 4f;
            Runner.Tick(0.01f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1));
            Assert.That(VfxInstances()[0] == liveInstance, Is.True, "live 改 length 不重建实例。");
            Assert.That(FindRate(liveInstance), Is.EqualTo(0.5f).Within(1e-4f), "同一实例的 simulationSpeed 立即从 1.0 变为 0.5。");
            yield return null;
            var liveStart2 = Time.realtimeSinceStartup;
            var liveTime2 = livePs.time;
            yield return WaitSeconds(0.5f);
            var liveElapsed2 = Time.realtimeSinceStartup - liveStart2;
            var liveDelta2 = livePs.time - liveTime2;
            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(3), "三次会话（L=2、L=4、live）各 Release 一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(3));
            Assert.That(liveDelta1, Is.GreaterThan(0.05f));
            Assert.That(liveDelta2, Is.GreaterThan(0.02f));
            var liveRatio = liveDelta1 / liveDelta2;
            Assert.That(liveRatio, Is.InRange(1.4f, 3.0f), "live 改 length 后，前半段(2s)推进量约为后半段(4s)的 2 倍；实测 " + F(liveRatio));
            Assert.That(liveDelta1, Is.GreaterThan(liveDelta2));

            evidence.AppendLine("前段\t" + F(2f) + "\t" + F(1f, 4) + "\t" + F(liveElapsed1, 3) + "\t" + F(liveDelta1, 4) + "\t" + F(liveRatio, 4));
            evidence.AppendLine("后段\t" + F(4f) + "\t" + F(0.5f, 4) + "\t" + F(liveElapsed2, 3) + "\t" + F(liveDelta2, 4) + "\t" + F(liveRatio, 4));
            evidence.AppendLine("结论：同一实例内 live 把 length 2s 改为 4s 后，simulationSpeed 立即由 1.0 变为 0.5；后段真实粒子推进量约为前段一半（比值 " +
                                F(liveRatio, 3) + "），实例未被重建。");
            evidence.AppendLine();
            evidence.AppendLine("测试：PowerCellStudio.Tests.PlayMode.ActVfxStretchPlayModeTests.SameVfxNode_Length2sVs4s_SimulationSpeedIs2To1_AndActualParticleTimeProgresses2To1（通过）");

            WriteEvidence("08-stretch-playmode.txt", evidence.ToString());
        }

        private static IEnumerator WaitSeconds(float seconds)
        {
            var start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < seconds)
            {
                yield return null;
            }
        }
    }
#endif
}
