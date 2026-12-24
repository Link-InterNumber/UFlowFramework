using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PowerCellStudio.Act;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests.PlayMode
{
#if UNITY_EDITOR
    /// <summary>
    /// 08「特效 / 特效 Prefab」节点 PlayMode 实测（真实 Instantiate / ParticleSystem / Destroy）：
    ///  - 节点地址是真实临时 Prefab 资产路径（<see cref="PrefabUtility.SaveAsPrefabAsset"/> 生成），经
    ///    AssetUtils.SpawnLoader()（Editor PlayMode 下为 EditorFallbackLoader）从 AssetDatabase 同步加载；
    ///  - 进入区间：在目标处实例化（父级目标 Transform、世界位置/旋转 = 目标、可辨识名称），每个 ParticleSystem 的
    ///    simulationSpeed = speedMultiplier × D / length（D = max(duration + max(startDelay))，含未激活粒子系统）；
    ///  - 修改 length（live，下一次求值即生效）或 speedMultiplier 后 simulationSpeed 更新；新会话重新按 D 与 length 计算；
    ///  - 退出 / Stop / 自然播完 / 重播 / OnDestroy：销毁全部实例，不残留；实例只销毁自己创建的引用，不误删同名非己对象；
    ///    已接受地址在会话结束时经加载器 Release 一次（用 GetAllLoadedAssets() 与节点诊断计数观察）；
    ///  - 源 Prefab 资产不被实例改写；无粒子系统 Prefab 原样实例化并给 Warning；
    ///  - 首次 Tick 前 Stop、同址共享同步 loader、Attach 在测试目标上的 ActRunner 自动 Play 到结束状态正确。
    /// 「length 2s vs 4s 的 simulationSpeed 2:1 及实际粒子运行表现」见 ActVfxStretchPlayModeTests 与 08-stretch-playmode.txt。
    /// </summary>
    public class ActVfxPlayModeTests : PlayModeAudioVfxTestBase
    {
        [UnityTest]
        public IEnumerator Enter_InstantiatesUnderTarget_SetsSimulationSpeedOnEveryParticleSystem_ExitDestroysAll_AndSourceUntouched()
        {
            // D = max(2 + 0.5, 1 + 0) = 2.5；L=2, speed=1 → rate 1.25。
            var prefabPath = CreateVfxPrefabAsset("Act08PM_Vfx", new PlayModeParticleSpec(2f, 0.5f), new PlayModeParticleSpec(1f));
            var sourceSystems = LoadPrefabAsset(prefabPath).GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(sourceSystems.Length, Is.EqualTo(2));
            foreach (var ps in sourceSystems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1f), "源 Prefab 初始 simulationSpeed = 1。");
            }

            var targetPosition = Target.transform.position;
            var targetRotation = Target.transform.rotation;
            AddTrack(Vfx("vfx12345678", prefabPath, 0f, 2f, 1f));

            Assert.That(Runner.Play(Asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下立即 Playing。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "Prepare 按真实资产路径加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }), "加载完成后加载器登记该地址。");
            Assert.That(VfxInstances().Count, Is.Zero, "Prepare 完成不自动进入，首次 Tick 才进入区间。");

            Runner.Tick(0f); // 进入 [0,2)
            var instances = VfxInstances();
            Assert.That(instances.Count, Is.EqualTo(1), "进入区间时在目标处实例化一个特效 Prefab。");
            var instance = instances[0];
            Assert.That(instance.transform.parent, Is.EqualTo(Target.transform), "实例父级 = 目标 Transform。");
            Assert.That(instance.transform.position, Is.EqualTo(targetPosition), "实例世界位置 = 目标位置。");
            Assert.That(instance.transform.rotation, Is.EqualTo(targetRotation), "实例世界旋转 = 目标旋转。");
            Assert.That(instance.transform.localPosition, Is.EqualTo(Vector3.zero));
            Assert.That(instance.name, Does.StartWith("Act08PM_Vfx (ActVfx vfx12345)"), "实例名可辨识（Prefab 名 + ActVfx + 节点 id 短码）。");
            Assert.That(instance.name, Does.Contain("(ActVfx "));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.EqualTo(1));

            // 实例内全部粒子系统（含未激活子对象）都设置 simulationSpeed = 1 × 2.5 / 2 = 1.25。
            var instanceSystems = instance.GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(instanceSystems.Length, Is.EqualTo(2));
            foreach (var ps in instanceSystems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1.25f).Within(1e-4f), "每个 ParticleSystem 的 main.simulationSpeed 都写成 rate。");
                Assert.That(ps.gameObject.scene.IsValid(), Is.True);
            }

            // 源 Prefab 资产未被改写；目标本身未被改写/未被删除。
            foreach (var ps in sourceSystems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1f), "实例化/设置倍率绝不改写源 Prefab 的 simulationSpeed。");
            }

            Assert.That(Target.transform.position, Is.EqualTo(targetPosition));
            Assert.That(Target.transform.rotation, Is.EqualTo(targetRotation));
            Assert.That(Target.transform.childCount, Is.EqualTo(1));

            // 再 Tick：不多建实例、不重复创建；稳态不写到第二个实例。
            yield return null;
            Runner.Tick(0.5f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1), "区间内不重复实例化。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1));
            foreach (var ps in VfxInstances()[0].GetComponentsInChildren<ParticleSystem>(true))
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1.25f).Within(1e-4f));
            }

            // t=1.5 仍在区间 [0,2) 内：实例保留。
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(VfxInstances().Count, Is.EqualTo(1));

            // 离开区间（t=2.0 为结束边界）：全部实例销毁、自然结束、资源归还一次、无残留。
            Runner.Tick(0.5f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(VfxInstances().Count, Is.Zero, "退出区间后实例数归零。");
            Assert.That(instance == null, Is.True, "创建的实例对象已被销毁。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesDestroyed, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "退出区间归还已接受地址一次。");
            Assert.That(LoadedAddresses(), Is.Empty, "Release 后加载器不再登记该地址。");
            yield return null;
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, DescribeProblems(Runner.Problems));
        }

        [UnityTest]
        public IEnumerator LiveLengthAndSpeedMultiplierChanges_RecomputeAllParticleSystems_WithoutRebuildingSession()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08PM_LiveRate", new PlayModeParticleSpec(2f), new PlayModeParticleSpec(1.5f)); // D = 2
            var node = Vfx("vfx", prefabPath, 0f, 2f, 1f);
            AddTrack(node);

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Runner.Tick(0f);
            var instance = VfxInstances()[0];
            AssertRate(instance, 1f); // 1 × 2 / 2 = 1

            // live 修改节点 length 2 → 4（同一会话，不重建）：下一次 Tick 立即用新倍率 0.5。
            node.length = 4f;
            Runner.Tick(0.1f);
            AssertRate(instance, 0.5f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1), "live 改 length 不重建实例。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1));

            // live 修改 speedMultiplier 1 → 3：rate = 3 × 2 / 4 = 1.5。
            node.speedMultiplier = 3f;
            Runner.Tick(0.1f);
            AssertRate(instance, 1.5f);

            // 压短 length 到 0.5：rate = 3 × 2 / 0.5 = 12。
            node.length = 0.5f;
            Runner.Tick(0.1f);
            AssertRate(instance, 12f);

            // 不变时重复 Tick 仍保持正确值。
            Runner.Tick(0.05f);
            AssertRate(instance, 12f);

            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1), "整个过程中只有一次实例化。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);

            // 新会话：按相同节点（length=0.5, speed=3）重新加载、实例化并重新计算 → 12；原实例已销毁。
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2), "新会话重新加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Runner.Tick(0f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1));
            Assert.That(VfxInstances()[0] == instance, Is.False, "重播创建的是全新实例。");
            AssertRate(VfxInstances()[0], 12f);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(2));
            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2), "两次会话各 Release 一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Replay_Stop_NaturalEnd_EachCleanUpAllInstances_AndNeverTouchNonOwnedObjects()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08PM_Replay", new PlayModeParticleSpec(1f));
            AddTrack(Vfx("v", prefabPath, 0f, 1f));

            // 一个与本节点所创建实例“完全同名”的非己对象：清理绝不能误删它，也不得改写它的粒子系统。
            var bystander = new GameObject("Act08PM_Replay (ActVfx v)");
            bystander.transform.SetParent(Target.transform, false);
            var bystanderChild = new GameObject("BystanderParticle");
            bystanderChild.transform.SetParent(bystander.transform, false);
            var bystanderPs = bystanderChild.AddComponent<ParticleSystem>();
            var bmain = bystanderPs.main;
            bmain.playOnAwake = false;
            bystanderPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            bmain.duration = 1f;
            bmain.simulationSpeed = 0.77f;

            // 本节点创建的实例 = 目标下除 bystander 外的直接子对象（实现只持有并销毁自己创建的引用，不按名称删除）。
            List<GameObject> Owned()
            {
                var list = new List<GameObject>();
                for (var i = 0; i < Target.transform.childCount; i++)
                {
                    var child = Target.transform.GetChild(i);
                    if (child.gameObject != bystander)
                    {
                        list.Add(child.gameObject);
                    }
                }

                return list;
            }

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Runner.Tick(0f);
            Assert.That(Owned().Count, Is.EqualTo(1), "进入后只新增一个本节点创建的实例（与同名 bystander 并存，共 2 个直接子对象）。");
            Assert.That(Target.transform.childCount, Is.EqualTo(2), "同名非己对象 + 本节点实例共存。");
            Assert.That(Owned()[0].name, Is.EqualTo(bystander.name), "本节点实例与 bystander 完全同名（证明清理不能靠名称）。");
            Assert.That(bystander != null, Is.True);
            Assert.That(bystanderPs.main.simulationSpeed, Is.EqualTo(0.77f).Within(1e-4f), "不触碰非己创建的对象。");
            Runner.Tick(0.25f);
            Runner.Stop();
            Assert.That(bystander != null, Is.True, "Stop 不误删同名的非己对象。");
            Assert.That(Target.transform.childCount, Is.EqualTo(1), "仅销毁本节点创建的实例，bystander 保留。");
            Assert.That(bystanderPs.main.simulationSpeed, Is.EqualTo(0.77f).Within(1e-4f));
            Assert.That(Owned().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);

            // 重播 → 进入 → 区间结束前 Stop：实例清理、无残留。
            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            Assert.That(Owned().Count, Is.EqualTo(1));
            Runner.Tick(0.4f);
            Runner.Stop();
            Assert.That(Owned().Count, Is.Zero);
            Assert.That(Target.transform.childCount, Is.EqualTo(1), "bystander 仍在。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(2));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesDestroyed, Is.EqualTo(2));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(LoadedAddresses(), Is.Empty);

            // 第三次：自然播完 → 实例在区间退出的同一 Tick 被销毁。
            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            Assert.That(Owned().Count, Is.EqualTo(1));
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Owned().Count, Is.Zero);
            Assert.That(Target.transform.childCount, Is.EqualTo(1), "bystander 始终保留。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(3));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesDestroyed, Is.EqualTo(3));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(3), "三次会话各 Release 一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(3));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(bystander != null, Is.True, "整个过程中非己对象始终保留。");
            Assert.That(bystanderPs.main.simulationSpeed, Is.EqualTo(0.77f).Within(1e-4f));

            Object.Destroy(bystander);
            yield return null;
        }

        [UnityTest]
        public IEnumerator PrefabWithInactiveParticleSystem_AllSystemsGetRate_IncludingInactiveChildren()
        {
            var source = NewVfxPrefab("Act08PM_InactivePs", new PlayModeParticleSpec(1f, 0.25f));
            var inactiveChild = new GameObject("InactiveFx");
            inactiveChild.transform.SetParent(source.transform, false);
            var inactivePs = inactiveChild.AddComponent<ParticleSystem>();
            var imain = inactivePs.main;
            imain.playOnAwake = false;
            inactivePs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            imain.duration = 3f;
            imain.startDelay = 0.5f; // 自然时长 3.5 → D = 3.5
            imain.loop = false;
            imain.startLifetime = 0.2f;
            inactiveChild.SetActive(false);
            var prefabPath = SaveVfxPrefab(source, "Act08PM_InactivePs");

            AddTrack(Vfx("v", prefabPath, 0f, 2f, 1f)); // rate = 1 × 3.5 / 2 = 1.75
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Runner.Tick(0f);
            var instance = VfxInstances()[0];
            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(systems.Length, Is.EqualTo(2));
            foreach (var ps in systems)
            {
                Assert.That(ps.main.simulationSpeed, Is.EqualTo(1.75f).Within(1e-4f), "GetComponentsInChildren<ParticleSystem>(true) 含未激活子对象。");
            }

            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
        }

        [UnityTest]
        public IEnumerator PrefabWithoutParticleSystem_IsInstantiatedAsIs_WithWarning_AndDestroyedOnExit()
        {
            var plain = Track(new GameObject("Act08PM_NoParticles"));
            var child = new GameObject("PlainVisual");
            child.transform.SetParent(plain.transform, false);
            child.AddComponent<BoxCollider>(); // 非粒子内容：原样实例化
            var prefabPath = SaveVfxPrefab(plain, "Act08PM_NoParticles");
            var completed = 0;
            Runner.Completed += r => completed++;
            AddTrack(Vfx("plain", prefabPath, 0f, 1f));

            Assert.That(Runner.Play(Asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "无粒子系统只是 Warning，不阻塞。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty, DescribeProblems(Runner.Problems));
            var warnings = Runner.Problems.FindAll(p => !p.IsError);
            Assert.That(warnings.Count, Is.EqualTo(1), DescribeProblems(Runner.Problems));
            Assert.That(warnings[0].Message, Does.Contain("没有 ParticleSystem").And.Contain(prefabPath));

            Runner.Tick(0f);
            var instances = VfxInstances();
            Assert.That(instances.Count, Is.EqualTo(1), "无粒子系统 Prefab 原样实例化。");
            Assert.That(instances[0].GetComponentInChildren<ParticleSystem>(true), Is.Null);
            Assert.That(instances[0].GetComponentInChildren<BoxCollider>(true), Is.Not.Null, "原有非粒子内容保留。");
            Assert.That(instances[0].transform.parent, Is.EqualTo(Target.transform));

            yield return null;
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(VfxInstances().Count, Is.Zero, "退出同样销毁无粒子系统实例。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator SharedAddress_SyncLoader_TwoOverlappingNodes_PlayTogether_EachOwnsAndDestroysItsOwnInstance()
        {
            // 两个节点不同轨道同时 [0,1)，D=1：a length=1 → rate 1；b length=2 → rate 0.5。同址只加载一次。
            var prefabPath = CreateVfxPrefabAsset("Act08PM_Shared", new PlayModeParticleSpec(1f));
            var a = Vfx("a", prefabPath, 0f, 1f, 1f);
            var b = Vfx("b", prefabPath, 0f, 2f, 1f);
            AddTrack(a);
            AddTrack(b);

            Assert.That(Runner.Play(Asset), Is.True, DescribeProblems(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同址 + 同步 loader：所有 waiter 立即结算，不能停在 Preparing。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "同址共享只加载一次。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }), "同址在加载器只登记一个地址。");

            Runner.Tick(0f);
            var instances = VfxInstances();
            Assert.That(instances.Count, Is.EqualTo(2), "两个重叠的特效节点各自实例化一个。");
            var rates = new List<float>();
            for (var i = 0; i < instances.Count; i++)
            {
                var ps = instances[i].GetComponentsInChildren<ParticleSystem>(true)[0];
                rates.Add(ps.main.simulationSpeed);
                Assert.That(instances[i].name, Does.Contain("(ActVfx " + (i == 0 ? "a" : "b") + ")"));
            }

            rates.Sort();
            Assert.That(rates[0], Is.EqualTo(0.5f).Within(1e-4f), "b：1 × 1 / 2 = 0.5。");
            Assert.That(rates[1], Is.EqualTo(1f).Within(1e-4f), "a：1 × 1 / 1 = 1。");
            Assert.That(instances[0] == instances[1], Is.False, "两个节点各自持有独立实例。");

            // t=1.0：a 退出（[0,1) 结束），只销毁 a 的实例；b 仍活跃并保留自己的实例。
            Runner.Tick(1.0f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1), "a 退出只销毁自己的实例，b 的实例保留。");
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.EqualTo(1));
            var remaining = VfxInstances()[0];
            Assert.That(remaining.name, Does.Contain("(ActVfx b)"));
            Assert.That(remaining.GetComponentsInChildren<ParticleSystem>(true)[0].main.simulationSpeed, Is.EqualTo(0.5f).Within(1e-4f));

            // t=2.0：b 退出；自然结束后无残留，共享地址只 Release 一次。
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(2));
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesDestroyed, Is.EqualTo(2));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "共享地址只 Release 一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "两个节点共享同一次加载。");
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
        }

        [UnityTest]
        public IEnumerator StopBeforeFirstTick_CreatesNoInstance_ReplayWithNewPrefabCreatesFreshInstance()
        {
            var prefabPathA = CreateVfxPrefabAsset("Act08PM_LateA", new PlayModeParticleSpec(1f));
            var prefabPathB = CreateVfxPrefabAsset("Act08PM_LateB", new PlayModeParticleSpec(1f));
            var node = Vfx("v", prefabPathA, 0f, 1f);
            AddTrack(node);
            var completed = 0;
            Runner.Completed += r => completed++;

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "同步 loader 下 Play 返回即 Playing。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPathA }));

            // 首次 Tick 进入区间前 Stop：不得实例化；已接受地址仍要归还一次。
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);
            Assert.That(Runner.Problems.FindAll(p => p.IsError), Is.Empty);
            Assert.That(completed, Is.Zero);
            yield return null;
            Assert.That(VfxInstances().Count, Is.Zero);

            // 重播并指向新的 Prefab 资产：新会话重新加载，只实例化新会话的资产（旧会话结果不得残留或被复用）。
            node.prefab.assetPath = prefabPathB;
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2), "重播新会话重新加载自己的 prefab。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPathB }));
            Runner.Tick(0f);
            var instances = VfxInstances();
            Assert.That(instances.Count, Is.EqualTo(1));
            Assert.That(instances[0].name, Does.StartWith("Act08PM_LateB (ActVfx v)"));
            // 实例内容来自 prefabB（子对象名含 Act08PM_LateB），而非旧会话的 prefabA。
            var childNames = new List<string>();
            for (var i = 0; i < instances[0].transform.childCount; i++)
            {
                childNames.Add(instances[0].transform.GetChild(i).name);
            }

            Assert.That(childNames.Exists(n => n.Contains("Act08PM_LateB")), Is.True, "新会话使用自己的加载结果：" + string.Join(",", childNames));
            Assert.That(childNames.Exists(n => n.Contains("Act08PM_LateA")), Is.False, "不使用旧会话的加载结果。");

            Runner.Tick(1.0f);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2));
            Assert.That(LoadedAddresses(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator AutoUpdateRunner_PlaysToEnd_InstantiatesAndDestroys_CompletedOnce_StateIdle()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08PM_Auto", new PlayModeParticleSpec(1.5f));
            AddTrack(Vfx("v", prefabPath, 0f, 0.4f, 2f)); // rate = 2 × 1.5 / 0.4 = 7.5
            var completed = 0;
            var started = 0;
            Runner.Completed += r => completed++;
            Runner.Started += r => started++;
            Runner.AutoUpdate = true;

            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(started, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));

            var sawInstance = false;
            var sawRate = false;
            var entered = false;
            var timeout = Time.realtimeSinceStartup + 5f;
            while (Runner.State == ActRunnerState.Playing && Time.realtimeSinceStartup < timeout)
            {
                var instances = VfxInstances();
                if (instances.Count > 0)
                {
                    sawInstance = true;
                    entered = true;
                    var ps = instances[0].GetComponentsInChildren<ParticleSystem>(true)[0];
                    if (Mathf.Abs(ps.main.simulationSpeed - 7.5f) < 1e-3f)
                    {
                        sawRate = true;
                    }
                }

                yield return null;
            }

            Assert.That(entered, Is.True, "自动更新期间应观察到已实例化的特效。");
            Assert.That(sawInstance, Is.True);
            Assert.That(sawRate, Is.True, "自动更新进入区间时 simulationSpeed = 2 × 1.5 / 0.4 = 7.5。");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle), "自动播完回到 Idle。");
            Assert.That(completed, Is.EqualTo(1), "Completed 只触发一次。");
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.4f).Within(1e-3f));
            Assert.That(VfxInstances().Count, Is.Zero, "自然结束后无残留实例。");
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
            Assert.That(VfxInstances().Count, Is.Zero);
        }

        [UnityTest]
        public IEnumerator DestroyingRunner_OnDestroy_DestroysInstances_AndReleasesOnce()
        {
            var prefabPath = CreateVfxPrefabAsset("Act08PM_OnDestroy", new PlayModeParticleSpec(2f));
            AddTrack(Vfx("v", prefabPath, 0f, 2f));

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            Assert.That(VfxInstances().Count, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));

            Object.Destroy(Runner);
            yield return null;
            yield return null;

            Assert.That(Target != null, Is.True, "目标对象本身仍在，实例必须由 Runner 的 OnDestroy 清理。");
            Assert.That(VfxInstances().Count, Is.Zero, "OnDestroy 清理后无残留实例。");
            Assert.That(Target.transform.childCount, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesDestroyed, Is.EqualTo(1));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "OnDestroy 归还已接受地址一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
        }

        [UnityTest]
        public IEnumerator PrefabDurationDChanged_NewSessionRecomputesRate_DoesNotCacheOldDuration_AndSourceStaysUntouched()
        {
            // 会话 1：Prefab 自然时长 D=2，节点 length=2、speed=1 → rate = 1 × 2 / 2 = 1。
            var prefabPath = CreateVfxPrefabAsset("Act08PM_DChange", new PlayModeParticleSpec(2f));
            var node = Vfx("v", prefabPath, 0f, 2f, 1f);
            AddTrack(node);

            Assert.That(Runner.Play(Asset), Is.True);
            Runner.Tick(0f);
            AssertRate(VfxInstances()[0], 1f);
            var sourcePs = LoadPrefabAsset(prefabPath).GetComponentsInChildren<ParticleSystem>(true)[0];
            Assert.That(sourcePs.main.duration, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(sourcePs.main.simulationSpeed, Is.EqualTo(1f).Within(1e-4f), "源 Prefab 的 simulationSpeed 未被任何会话改写（仍为 1）。");
            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1));
            Assert.That(LoadedAddresses(), Is.Empty);

            // 同一地址的 Prefab 资产换成自然时长 D=4 的版本（删除旧临时资产后按同一路径保存新资产）：
            // 新会话必须重新读取当前资产并重算 D，不能沿用旧会话缓存的 D=2。
            Assert.That(AssetDatabase.DeleteAsset(prefabPath), Is.True, "应删除旧临时 Prefab 资产。");
            var replacedPath = CreateVfxPrefabAsset("Act08PM_DChange", new PlayModeParticleSpec(4f));
            Assert.That(replacedPath, Is.EqualTo(prefabPath), "同址换为 D=4 的 Prefab 资产。");
            var replacedSource = LoadPrefabAsset(replacedPath).GetComponentsInChildren<ParticleSystem>(true)[0];
            Assert.That(replacedSource.main.duration, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(replacedSource.main.simulationSpeed, Is.EqualTo(1f).Within(1e-4f), "源 Prefab 的 simulationSpeed 未被改写。");

            // 会话 2：按当前 Prefab 重新计算 D=4 → rate = 1 × 4 / 2 = 2；不使用旧会话缓存的 D=2。
            Assert.That(Runner.Play(Asset), Is.True);
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(2), "新会话重新加载同一地址。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { prefabPath }));
            Runner.Tick(0f);
            var instance = VfxInstances()[0];
            Assert.That(instance.GetComponentsInChildren<ParticleSystem>(true)[0].main.duration, Is.EqualTo(4f).Within(1e-4f));
            AssertRate(instance, 2f);
            Assert.That(replacedSource.main.simulationSpeed, Is.EqualTo(1f).Within(1e-4f), "给实例写 simulationSpeed 绝不改写源 Prefab。");

            // 再改 speedMultiplier=0.5（live）：rate = 0.5 × 4 / 2 = 1。
            node.speedMultiplier = 0.5f;
            Runner.Tick(0.1f);
            AssertRate(instance, 1f);

            Runner.Stop();
            Assert.That(VfxInstances().Count, Is.Zero);
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(2), "两次会话各 Release 一次。");
            Assert.That(LoadedAddresses(), Is.Empty);
            yield return null;
        }

        private static void AssertRate(GameObject instance, float expected)
        {
            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(systems.Length, Is.GreaterThan(0));
            for (var i = 0; i < systems.Length; i++)
            {
                Assert.That(systems[i].main.simulationSpeed, Is.EqualTo(expected).Within(1e-4f), "ParticleSystem[" + i + "].main.simulationSpeed");
            }
        }

        private static string DescribeProblems(IReadOnlyList<ActProblem> problems)
        {
            var parts = new List<string>();
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                parts.Add((problem.IsError ? "Error" : "Warning") + " T" + problem.TrackIndex + " N" + problem.NodeIndex +
                          " [" + problem.NodeId + "]: " + problem.Message);
            }

            return string.Join(" | ", parts);
        }
    }
#endif
}
