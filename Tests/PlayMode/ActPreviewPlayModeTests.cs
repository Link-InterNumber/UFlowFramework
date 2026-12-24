using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using UnityEditor;
#endif
using Object = UnityEngine.Object;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>PlayMode 预览测试用简单数值目标：公开可写 float 字段（数值属性节点）。</summary>
    public sealed class ActPreviewPlayModeTarget : MonoBehaviour
    {
        public float speed = 1f;
    }

    /// <summary>
    /// Ticket 10 PlayMode 测试：隔离 Play 模式预览宿主 <see cref="ActPreviewRuntimeHost"/>（运行时，不引用 UnityEditor）：
    /// 在临时运行时场景里克隆源、真实执行全部节点（含音效/粒子/3D/2D 受力）、不写入源对象/工作场景、
    /// 默认运行时加载器工厂入口、Dispose 清理克隆与临时场景、循环/速度参数、物理成对隔离。
    /// 资源节点测试经 <see cref="AssetUtils.SpawnLoader"/> 注入真实 UFlow 加载器（Editor PlayMode 下为同步的
    /// EditorFallbackLoader，按真实工程资产路径加载），不使用测试自建加载器替身。
    /// </summary>
    [TestFixture]
    public class ActPreviewPlayModeTests
    {
        private readonly List<GameObject> _owned = new List<GameObject>();
        private readonly List<ActAsset> _assets = new List<ActAsset>();
        private readonly List<ActPreviewRuntimeHost> _hosts = new List<ActPreviewRuntimeHost>();
        private IAssetLoader _loader;
        private int _baselineSceneCount;
#if UNITY_EDITOR
        /// <summary>工程内既有真实 AudioClip 资产（只读）；EditorFallbackLoader 经 AssetDatabase 同步加载。</summary>
        private const string RealAudioClipPath = "Assets/Res/Audio/Button.wav";
        private string _tempFolder;
#endif

#if UNITY_EDITOR
        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _tempFolder = "Assets/__ActPreviewPMTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
            {
                AssetDatabase.DeleteAsset(_tempFolder);
            }

            AssetDatabase.Refresh();
            _tempFolder = null;
        }
#endif

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Time.timeScale = 1f;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            ActAnimationNode.ResetDiagnostics();
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            _loader = AssetUtils.SpawnLoader("ActPreviewPlayModeTests");
            _baselineSceneCount = SceneManager.sceneCount;
            yield return null;
            _baselineSceneCount = SceneManager.sceneCount;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                for (var i = 0; i < _hosts.Count; i++)
                {
                    if (_hosts[i] != null)
                    {
                        try
                        {
                            _hosts[i].Dispose();
                        }
                        catch (Exception exception)
                        {
                            Debug.LogException(exception);
                        }
                    }
                }

                _hosts.Clear();
                yield return null;
                yield return null;

                // 清理可能残留的临时预览运行时场景（按宿主固定根/相机/克隆对象名识别，不碰测试框架场景）。
                for (var i = SceneManager.sceneCount - 1; i >= 0; i--)
                {
                    var scene = SceneManager.GetSceneAt(i);
                    if (!scene.IsValid() || !scene.isLoaded)
                    {
                        continue;
                    }

                    var roots = scene.GetRootGameObjects();
                    for (var r = 0; r < roots.Length; r++)
                    {
                        if (roots[r] != null && roots[r].name == ActPreviewRuntimeHost.RootName)
                        {
                            SceneManager.UnloadSceneAsync(scene);
                            break;
                        }
                    }
                }

                for (var i = 0; i < _owned.Count; i++)
                {
                    if (_owned[i] != null)
                    {
                        Object.Destroy(_owned[i]);
                    }
                }

                _owned.Clear();
                for (var i = 0; i < _assets.Count; i++)
                {
                    if (_assets[i] != null)
                    {
                        Object.Destroy(_assets[i]);
                    }
                }

                _assets.Clear();
                yield return null;
                yield return null;
                Time.timeScale = 1f;
                ActAudioNode.ResetDiagnostics();
                ActVfxPrefabNode.ResetDiagnostics();
                ActAnimationNode.ResetDiagnostics();
                ActRigidbodyForceNode.ResetDiagnostics();
                ActRigidbody2DForceNode.ResetDiagnostics();
            }
            finally
            {
                // 宿主都已 Dispose（Runner 只借用注入的加载器、不负责归还）之后，测试持有的加载器由这里归还池，
                // 保证即使中途断言失败也不会泄漏一次 Spawn。
                if (_loader != null)
                {
                    AssetUtils.DeSpawnLoader(_loader);
                    _loader = null;
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private GameObject NewGameObject(string name)
        {
            var go = new GameObject(name);
            _owned.Add(go);
            return go;
        }

        private ActAsset NewAsset(params ActNode[] nodes)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            for (var i = 0; i < nodes.Length; i++)
            {
                var track = ActTrack.CreateDefault(i + 1);
                nodes[i].EnsureId();
                track.nodes.Add(nodes[i]);
                asset.tracks.Add(track);
            }

            _assets.Add(asset);
            return asset;
        }

        private ActPreviewRuntimeHost StartHost(GameObject source, ActAsset asset, bool loop = false, float speed = 1f,
            IAssetLoader loader = null)
        {
            var host = ActPreviewRuntimeHost.Start(source, asset, null, loader ?? _loader, loop: loop, speed: speed);
            _hosts.Add(host);
            return host;
        }

        private static ActTransformNode MoveNode(string id, float start, float length, Vector3 from, Vector3 to,
            ActTransformEndBehavior end = ActTransformEndBehavior.Keep)
        {
            return new ActTransformNode
            {
                id = id,
                start = start,
                length = length,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = from,
                toValue = to,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = end
            };
        }

        private static ActNumericPropertyNode NumericNode(string id, float start, float length, string field, double from, double to,
            ActNumericEndBehavior end = ActNumericEndBehavior.Restore)
        {
            return new ActNumericPropertyNode
            {
                id = id,
                start = start,
                length = length,
                componentTypeName = typeof(ActPreviewPlayModeTarget).AssemblyQualifiedName,
                fieldName = field,
                fromValue = from,
                toValue = to,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                blendMode = ActNumericBlendMode.Override,
                endBehavior = end
            };
        }

        private static ActEventKeyNode EventNode(string id, float start, float length, string key)
        {
            return new ActEventKeyNode { id = id, start = start, length = length, key = key, trigger = ActEventTrigger.Both };
        }

        private static IEnumerator WaitUntil(Func<bool> condition, float timeoutSeconds, string description)
        {
            var deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    Assert.Fail("等待超时（" + timeoutSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s）：" + description);
                }

                yield return null;
            }
        }

        private static string DescribeState(ActPreviewRuntimeHost host)
        {
            if (host == null)
            {
                return "<host null>";
            }

            var problems = host.Runner != null ? host.Runner.Problems : null;
            var text = "state=" + host.RunnerState + " t=" + host.CurrentTime.ToString("0.###", CultureInfo.InvariantCulture) +
                       " clone=" + (host.Clone != null ? host.Clone.name : "<null>") + " problems=";
            if (problems != null)
            {
                for (var i = 0; i < problems.Count; i++)
                {
                    text += "[" + (problems[i].IsError ? "E" : "W") + "]" + problems[i].Message + " ";
                }
            }

            return text;
        }

#if UNITY_EDITOR
        /// <summary>当前测试持有的真实加载器（EditorFallbackLoader）已加载的地址快照。</summary>
        private List<string> LoadedAddresses()
        {
            return _loader == null ? new List<string>() : new List<string>(_loader.GetAllLoadedAssets());
        }
#endif

        // ------------------------------------------------------------------ 1. 克隆/临时场景隔离 + 真实内核

        [UnityTest]
        public IEnumerator Host_Start_ClonesIntoTransientRuntimeScene_RunsRealKernel_AndNeverWritesSource()
        {
            var activeBefore = SceneManager.GetActiveScene();
            var rootsBefore = activeBefore.GetRootGameObjects().Length;
            var source = NewGameObject("Act10PM_Source");
            source.transform.localPosition = new Vector3(3f, 4f, 5f);
            var sourceTarget = source.AddComponent<ActPreviewPlayModeTarget>();
            sourceTarget.speed = 2f;
            var visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _owned.Add(visual);
            visual.name = "Visual";
            visual.transform.SetParent(source.transform, false);
            visual.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            var rootsWithSource = activeBefore.GetRootGameObjects().Length;

            var asset = NewAsset(
                MoveNode("move", 0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f)),
                NumericNode("speed", 0f, 0.5f, "speed", 1.0, 5.0, ActNumericEndBehavior.Restore),
                EventNode("evt", 0.1f, 0.1f, "pm-hit"));

            var host = StartHost(source, asset);
            Assert.That(host.Succeeded, Is.True, "宿主应已成功请求播放：" + DescribeState(host));
            Assert.That(host.Runner, Is.Not.Null);
            Assert.That(host.Runner.State, Is.EqualTo(ActRunnerState.Playing), DescribeState(host));
            Assert.That(host.Scene.IsValid(), Is.True);
            Assert.That(host.Scene.isLoaded, Is.True);
            Assert.That(host.Scene, Is.Not.EqualTo(activeBefore), "预览必须运行在独立的临时运行时场景，而不是工作场景。");
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(activeBefore), "起预览不得切换活动场景。");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount + 1));
            Assert.That(host.Scene.name, Is.EqualTo(host.SceneName));

            var clone = host.Clone;
            Assert.That(clone, Is.Not.Null);
            Assert.That(clone, Is.Not.SameAs(source));
            Assert.That(clone.scene, Is.EqualTo(host.Scene), "克隆必须位于临时运行时场景。");
            Assert.That(clone.name, Is.EqualTo(source.name + ActPreviewRuntimeHost.CloneSuffix));
            Assert.That(clone.transform.parent, Is.Not.Null);
            Assert.That(clone.transform.parent.name, Is.EqualTo(ActPreviewRuntimeHost.RootName), "克隆挂在临时场景根下。");
            Assert.That(clone.transform.childCount, Is.EqualTo(1), "克隆保留子对象层级。");
            Assert.That(clone.transform.GetChild(0).name, Is.EqualTo("Visual"));
            Assert.That(host.Runner, Is.SameAs(clone.GetComponent<ActRunner>()), "Runner 挂在克隆上，不在源对象上。");
            Assert.That(source.GetComponent<ActRunner>(), Is.Null, "源对象不得被挂上 ActRunner。");
            Assert.That(host.RenderCamera, Is.Not.Null);
            Assert.That(host.RenderCamera.gameObject.scene, Is.EqualTo(host.Scene));
            Assert.That(host.RenderCamera.enabled, Is.False, "预览相机默认禁用，不接管 Game 视图。");
            Assert.That(host.RenderLight, Is.Not.Null);
            Assert.That(host.RenderLight.gameObject.scene, Is.EqualTo(host.Scene));

            // 改为手动 Tick 做确定性断言（宿主默认 AutoUpdate=true 的真实时钟路径另有测试）。
            host.Runner.AutoUpdate = false;
            var events = new List<ActEventContext>();
            host.Runner.EventRaised += context => events.Add(context);

            host.Runner.Tick(0f); // 进入 [0, ...) 的 Transform/数值节点
            Assert.That(clone.transform.localPosition, Is.EqualTo(Vector3.zero), "t=0 求值：Transform fromValue=(0,0,0)。");
            Assert.That(clone.GetComponent<ActPreviewPlayModeTarget>().speed, Is.EqualTo(1f).Within(1e-4f), "t=0 求值：数值 fromValue=1。");
            Assert.That(source.transform.localPosition, Is.EqualTo(new Vector3(3f, 4f, 5f)), "源 Transform 不被写入。");
            Assert.That(sourceTarget.speed, Is.EqualTo(2f), "源字段不被写入。");
            Assert.That(clone.transform.localPosition, Is.Not.EqualTo(source.transform.localPosition), "克隆状态与源状态彼此独立。");

            host.Runner.Tick(0.15f); // t=0.15
            Assert.That(host.CurrentTime, Is.EqualTo(0.15f).Within(1e-3f), DescribeState(host));
            Assert.That(clone.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f), "Transform：0→4 / 0.5s，0.15s → 1.2。");
            Assert.That(clone.GetComponent<ActPreviewPlayModeTarget>().speed, Is.EqualTo(2.2f).Within(1e-2f), "数值：1→5，0.15s → 2.2。");
            Assert.That(events.Count, Is.EqualTo(1), "越过事件键 Enter@0.1 → 1 条事件。");
            Assert.That(events[0].Key, Is.EqualTo("pm-hit"));
            Assert.That(events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(events[0].Runner, Is.SameAs(host.Runner));
            Assert.That(events[0].Time, Is.EqualTo(0.1f).Within(1e-3f));

            host.Runner.Tick(0.2f); // t=0.35
            Assert.That(host.CurrentTime, Is.EqualTo(0.35f).Within(1e-3f));
            Assert.That(clone.transform.localPosition.x, Is.EqualTo(2.8f).Within(1e-2f));
            Assert.That(clone.GetComponent<ActPreviewPlayModeTarget>().speed, Is.EqualTo(3.8f).Within(1e-2f));
            Assert.That(events.Count, Is.EqualTo(2), "越过事件键 Exit@0.2 → 再 1 条事件（不重复）。");
            Assert.That(events[1].Key, Is.EqualTo("pm-hit"));
            Assert.That(events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(events[1].Time, Is.EqualTo(0.2f).Within(1e-3f));

            host.Runner.Tick(0.2f); // t=0.55 → 自然完成
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Idle), DescribeState(host));
            Assert.That(host.CurrentTime, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(clone.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f), "Keep 终值 4。");
            Assert.That(clone.GetComponent<ActPreviewPlayModeTarget>().speed, Is.EqualTo(2f).Within(1e-2f),
                "Restore 恢复进入区间前克隆上的原值（来自源 speed=2）。");
            Assert.That(source.transform.localPosition, Is.EqualTo(new Vector3(3f, 4f, 5f)));
            Assert.That(sourceTarget.speed, Is.EqualTo(2f));
            Assert.That(visual.transform.localPosition, Is.EqualTo(new Vector3(0f, 0.5f, 0f)));
            Assert.That(source.transform.childCount, Is.EqualTo(1), "源对象子对象未被写入。");
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(activeBefore));
            Assert.That(activeBefore.GetRootGameObjects().Length, Is.EqualTo(rootsWithSource),
                "工作场景根对象不变（无预览对象泄漏进工作场景；仅测试自己创建的源对象）。");

            var scene = host.Scene;
            object cloneRunner = host.Runner;
            host.Dispose();
            Assert.That(host.IsDisposed, Is.True);
            Assert.That(host.IsAlive, Is.False);
            Assert.That(host.Clone, Is.Null);
            Assert.That(host.Runner, Is.Null);
            Assert.That(host.CurrentTime, Is.EqualTo(0f));
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Idle));
            yield return null;
            yield return null;
            Assert.That(clone == null, Is.True, "Dispose 后克隆已销毁。");
            Assert.That((Object)cloneRunner == null, Is.True);
            Assert.That(scene.IsValid() == false || !scene.isLoaded, Is.True, "临时运行时场景已被卸载。");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount));
            Assert.That(host.Scene.IsValid(), Is.False);
            Assert.That(host.SceneName, Is.Not.Null);
            Assert.DoesNotThrow(() => host.Dispose(), "Dispose 幂等。");
        }

        // ------------------------------------------------------------------ 2. 真实时钟 AutoUpdate + 循环/速度

        [UnityTest]
        public IEnumerator Host_AutoUpdate_DrivesRealEditorClockToNaturalCompletion()
        {
            var source = NewGameObject("Act10PM_RealtimeSource");
            source.transform.localPosition = new Vector3(1f, 0f, 0f);
            var asset = NewAsset(MoveNode("move", 0f, 0.35f, Vector3.zero, new Vector3(2f, 0f, 0f), ActTransformEndBehavior.Keep));
            var host = StartHost(source, asset);

            Assert.That(host.Runner.AutoUpdate, Is.True, "宿主默认由真实 Unity Update 驱动。");
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing), DescribeState(host));
            var started = 0;
            var completed = 0;
            host.Runner.Started += _ => started++;
            host.Runner.Completed += _ => completed++;
            var observedTime = 0f;
            yield return WaitUntil(() =>
            {
                if (host.Runner != null && host.CurrentTime > observedTime)
                {
                    observedTime = host.CurrentTime;
                }

                return host.RunnerState == ActRunnerState.Idle && host.CurrentTime >= 0.35f - 1e-3f;
            }, 5f, "真实编辑器时钟推进预览到自然完成：" + DescribeState(host));

            Assert.That(host.CurrentTime, Is.EqualTo(0.35f).Within(1e-2f));
            Assert.That(host.Clone.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f), "AutoUpdate 真实推进后的 Keep 末态。");
            Assert.That(observedTime, Is.GreaterThan(0f), "AutoUpdate 期间 CurrentTime 曾 > 0。");
            Assert.That(started, Is.EqualTo(0), "Started 在 Start 内已触发（订阅前）；AutoUpdate 推进不重复 Started。");
            Assert.That(completed, Is.EqualTo(1), "自然完成触发 Completed 一次。");
            Assert.That(source.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)), "源对象不被写入。");
            host.Dispose();
            yield return null;
            yield return null;
        }

        [UnityTest]
        public IEnumerator Host_LoopAndSpeed_ForwardedToRunner_AndObservedInPreview()
        {
            var source = NewGameObject("Act10PM_LoopSource");
            source.transform.localPosition = new Vector3(1f, 0f, 0f);
            var asset = NewAsset(MoveNode("move", 0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Restore));
            var host = StartHost(source, asset, loop: true, speed: 2f);
            Assert.That(host.Runner.Loop, Is.True, "loop=true 透传到 Runner。");
            Assert.That(host.Runner.Speed, Is.EqualTo(2f).Within(1e-4f), "speed=2 透传到 Runner。");
            host.Runner.AutoUpdate = false;
            var events = new List<ActEventContext>();
            host.Runner.EventRaised += context => events.Add(context);

            host.Runner.Tick(0.15f); // 0.3 时间轴
            Assert.That(host.CurrentTime, Is.EqualTo(0.3f).Within(1e-3f));
            Assert.That(host.Clone.transform.localPosition.x, Is.EqualTo(2.4f).Within(1e-2f), "2× 速度 + 位置 4·(0.3/0.5)=2.4。");
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing));

            host.Runner.Tick(0.15f); // 0.3 → 0.6 回绕到 0.1
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing), "循环模式不回 Idle：" + DescribeState(host));
            Assert.That(host.CurrentTime, Is.EqualTo(0.1f).Within(1e-2f), "到时长后回绕到新一轮。");
            Assert.That(host.Clone.transform.localPosition.x, Is.EqualTo(0.8f).Within(3e-2f), "新一轮从轮初基准 Restore 后求值。");

            host.Runner.Tick(0.1f); // → 0.3
            host.Runner.Tick(0.1f); // → 0.5 又一轮结束
            host.Runner.Tick(0.05f); // → 回绕 0.1
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing), "持续循环保持 Playing。");
            Assert.That(host.CurrentTime, Is.LessThan(0.5f));

            host.Dispose();
            yield return null;
            yield return null;
        }

        // ------------------------------------------------------------------ 3. Play-only 节点：音效 / 粒子真实执行

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator Host_PlayOnlyNodes_RealAudioAndVfx_ExecuteOnlyOnClone_AndCleanUp()
        {
            // 源对象：带一个空闲 AudioSource（volume=0.25），节点进入区间后应借用/播放它；源自身状态必须保持原样。
            var source = NewGameObject("Act10PM_AvSource");
            source.transform.localPosition = new Vector3(10f, 0f, 0f);
            var sourceAudio = source.AddComponent<AudioSource>();
            sourceAudio.playOnAwake = false;
            sourceAudio.volume = 0.25f;
            sourceAudio.loop = false;
            sourceAudio.Stop();
            var sourceChild = new GameObject("SourceOnlyChild");
            _owned.Add(sourceChild);
            sourceChild.transform.SetParent(source.transform, false);

            // 真实资产：工程内既有 AudioClip + 临时工程 Prefab（含一个真实 ParticleSystem）。Editor PlayMode 下的
            // EditorFallbackLoader 按实际 Assets 路径用 AssetDatabase.LoadAssetAtPath 同步加载。
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(RealAudioClipPath);
            Assert.That(clip, Is.Not.Null, "真实 AudioClip 资产必须存在：" + RealAudioClipPath);
            var prefabPath = _tempFolder + "/Act10PM_VfxPrefab.prefab";
            var prefabRoot = new GameObject("Act10PM_VfxPrefab");
            _owned.Add(prefabRoot);
            var prefabChild = new GameObject("Fx0");
            prefabChild.transform.SetParent(prefabRoot.transform, false);
            var ps = prefabChild.AddComponent<ParticleSystem>();
            var main = ps.main;
            // PlayMode 里 ParticleSystem 默认 playOnAwake 会立刻开始播放；Unity 禁止对正在播放的系统设置 duration。
            // 先关掉 playOnAwake 并完全停止，再配置 duration/startLifetime 等，最后按 08 语义把 playOnAwake 打开并保存为 Prefab。
            main.playOnAwake = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            main.duration = 0.3f;
            main.loop = false;
            main.startLifetime = 0.25f;
            main.startSpeed = 0.1f;
            main.maxParticles = 32;
            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = 8f;
            // 08 语义：VFX Prefab 进入区间时被实例化并真实播放（模板自身 playOnAwake 随资产保存，克隆实例激活时自行播放）。
            main.playOnAwake = true;
            var prefab = PrefabUtility.SaveAsPrefabAsset(prefabRoot, prefabPath);
            Assert.That(prefab, Is.Not.Null, "临时 VFX Prefab 资产应保存成功：" + prefabPath);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath), Is.Not.Null,
                "临时 VFX Prefab 必须能按路径被真实加载器加载：" + prefabPath);

            var asset = NewAsset(
                new ActAudioNode
                {
                    id = "audio", start = 0f, length = 0.5f, volume = 0.6f, loop = true,
                    clip = new AssetPath<AudioClip> { assetPath = RealAudioClipPath }
                },
                new ActVfxPrefabNode
                {
                    id = "vfx", start = 0f, length = 0.5f, speedMultiplier = 1f,
                    prefab = new AssetPath<GameObject> { assetPath = prefabPath }
                });
            var host = StartHost(source, asset);
            Assert.That(host.Succeeded, Is.True, "音效/特效节点在 Play 模式可成功启动：" + DescribeState(host));
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing),
                "真实资产同步加载完成后直接进入 Playing：" + DescribeState(host));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { RealAudioClipPath, prefabPath }),
                "真实加载器记录的正是两个节点请求的工程资产地址。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "音效节点向真实加载器请求一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "特效节点向真实加载器请求一次。");
            host.Runner.AutoUpdate = false;

            host.Runner.Tick(0f);
            var clone = host.Clone;
            var cloneSources = clone.GetComponentsInChildren<AudioSource>(true);
            Assert.That(cloneSources.Length, Is.EqualTo(1), "Play 模式预览中 AudioSource 被真实使用（克隆上沿用源的 AudioSource）。");
            var cloneAudio = cloneSources[0];
            Assert.That(cloneAudio, Is.Not.SameAs(sourceAudio));
            Assert.That(cloneAudio.isPlaying, Is.True, "音效节点在 Play 预览中真实开始播放。");
            Assert.That(cloneAudio.clip, Is.EqualTo(clip), "节点播放的是真实 AudioClip 资产。");
            Assert.That(cloneAudio.volume, Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(cloneAudio.loop, Is.True);
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(1));
            Assert.That(sourceAudio.isPlaying, Is.False, "源对象的 AudioSource 不被播放（只读克隆）。");
            Assert.That(sourceAudio.volume, Is.EqualTo(0.25f));
            Assert.That(sourceAudio.clip, Is.Null);

            var vfxInstances = new List<GameObject>();
            for (var i = 0; i < clone.transform.childCount; i++)
            {
                var child = clone.transform.GetChild(i);
                if (child != null && child.name.Contains("(ActVfx "))
                {
                    vfxInstances.Add(child.gameObject);
                }
            }

            Assert.That(vfxInstances.Count, Is.EqualTo(1), "VFX 节点在 Play 预览中真实实例化了粒子 Prefab（克隆下）。");
            Assert.That(vfxInstances[0].scene, Is.EqualTo(host.Scene), "特效实例位于临时运行时场景。");
            var vfxPs = vfxInstances[0].GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(vfxPs.Length, Is.EqualTo(1));
            Assert.That(vfxPs[0].isPlaying, Is.True, "粒子系统真实播放。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1));
            Assert.That(source.transform.childCount, Is.EqualTo(1), "源对象下不得出现特效实例。");
            Assert.That(source.transform.GetChild(0).name, Is.EqualTo("SourceOnlyChild"));

            host.Runner.Tick(0.6f); // 越过 [0,0.5) 末尾 → 自然完成并清理
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Idle), DescribeState(host));
            Assert.That(clone.GetComponentsInChildren<AudioSource>(true).Length, Is.EqualTo(1), "清理后只保留源克隆自带的 AudioSource。");
            var remainingAudio = clone.GetComponent<AudioSource>();
            Assert.That(remainingAudio.isPlaying, Is.False, "区间结束/Audio 清理后无声音残留。");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(0));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.EqualTo(0), "区间结束后特效实例已清理。");
            var afterInstances = 0;
            for (var i = 0; i < clone.transform.childCount; i++)
            {
                if (clone.transform.GetChild(i).name.Contains("(ActVfx "))
                {
                    afterInstances++;
                }
            }

            Assert.That(afterInstances, Is.EqualTo(0));
            Assert.That(LoadedAddresses(), Is.Empty,
                "完成/清理时真实加载器归还两个已接受地址（EditorFallbackLoader 移除已加载键）。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "完成/清理时音效地址恰好归还一次。");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "完成/清理时特效地址恰好归还一次。");
            Assert.That(sourceAudio.isPlaying, Is.False);
            Assert.That(sourceAudio.volume, Is.EqualTo(0.25f));
            Assert.That(source.transform.childCount, Is.EqualTo(1));

            host.Dispose();
            yield return null;
            yield return null;
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount));
        }
#endif

        // ------------------------------------------------------------------ 4. 3D / 2D 受力真实执行 + 物理隔离

        [UnityTest]
        public IEnumerator Host_Rigidbody3DForce_AppliesToCloneOnly_AndIsolatesFromWorkingSceneColliders()
        {
            var source = NewGameObject("Act10PM_Force3DSource");
            source.transform.position = new Vector3(600f, 600f, 600f);
            var body = source.AddComponent<Rigidbody>();
            body.useGravity = false;
            body.mass = 1f;
            body.linearDamping = 0f;
            body.angularDamping = 0f;
            body.sleepThreshold = 0f;
            body.interpolation = RigidbodyInterpolation.None;
            var collider = source.AddComponent<SphereCollider>();
            collider.radius = 0.5f;

            // 工作场景里的另一个碰撞体（不隶属于源）：若未做忽略，可能会被克隆刚体撞到。
            var other = NewGameObject("Act10PM_WorkingSceneCollider");
            other.transform.position = new Vector3(601.2f, 600f, 600f);
            var otherCollider = other.AddComponent<BoxCollider>();

            var asset = NewAsset(new ActRigidbodyForceNode
            {
                id = "force3d", start = 0f, length = 0.5f, mode = ActForceApplyMode.Instant,
                forceMode = ForceMode.VelocityChange, force = new Vector3(3f, 0f, 0f)
            });
            var host = StartHost(source, asset);
            Assert.That(host.Succeeded, Is.True, DescribeState(host));
            Assert.That(host.Runner.AutoUpdate, Is.True, "物理预览由真实 FixedUpdate 驱动。");
            var cloneBody = host.Clone.GetComponent<Rigidbody>();
            Assert.That(cloneBody, Is.Not.Null);
            Assert.That(cloneBody, Is.Not.SameAs(body));
            Assert.That(cloneBody.useGravity, Is.False, "克隆继承源刚体设置（useGravity=false）。");

            // 工作场景静态 BoxCollider 在 601.2（克隆 600 出发的球体半径 0.5）；若不与工作场景碰撞体成对 IgnoreCollision，
            // 克隆球（右缘 600.5 起）会在 x≈600.2 处被挡住，无法穿过 Box（左缘 600.7）。
            yield return WaitUntil(() => host.Clone != null && host.Clone.transform.position.x > 600.8f, 3f,
                "3D 受力节点在真实 FixedUpdate 中给克隆刚体加速并穿过工作场景碰撞体：" + DescribeState(host));
            Assert.That(cloneBody.linearVelocity.x, Is.GreaterThan(1f), "克隆刚体获得真实速度（Instant + VelocityChange，Δv=3）。");
            Assert.That(host.Clone.transform.position.x, Is.GreaterThan(600.8f), "克隆穿过了工作场景静态碰撞体（成对碰撞忽略生效）。");
            Assert.That(Physics.GetIgnoreCollision(cloneBody.GetComponent<SphereCollider>(), otherCollider), Is.True,
                "克隆碰撞体与工作场景碰撞体成对 IgnoreCollision。");
            Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero), "源刚体不被打扰（只读）。");
            Assert.That(body.position, Is.EqualTo(new Vector3(600f, 600f, 600f)));
            Assert.That(other.transform.position, Is.EqualTo(new Vector3(601.2f, 600f, 600f)), "工作场景里的静态碰撞体不被克隆撞动。");
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.GreaterThan(0), "真实施力钩子被调用。");
            Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(0), "EditMode 门控跳过次数为 0（Play 模式真实执行）。");

            yield return WaitUntil(() => host.RunnerState == ActRunnerState.Idle, 3f, "3D 受力预览自然播完：" + DescribeState(host));
            var vEnd = cloneBody.linearVelocity.x;
            Assert.That(vEnd, Is.GreaterThan(0.05f), "播完后速度保持（离开区间不再施力）。");
            Assert.That(cloneBody.position.x, Is.GreaterThan(600.8f), "克隆刚体在物理步中真实位移。");
            var dead = (Object)host.Clone;
            host.Dispose();
            yield return null;
            yield return null;
            Assert.That(dead == null, Is.True, "Dispose 后克隆被销毁。");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount));
        }

        [UnityTest]
        public IEnumerator Host_Rigidbody2DForce_AppliesToCloneOnly_AndNeverWritesSource()
        {
            var source = NewGameObject("Act10PM_Force2DSource");
            source.transform.position = new Vector3(1200f, 1200f, 0f);
            var body2d = source.AddComponent<Rigidbody2D>();
            body2d.bodyType = RigidbodyType2D.Dynamic;
            body2d.gravityScale = 0f;
            body2d.mass = 1f;
            body2d.linearDamping = 0f;
            body2d.angularDamping = 0f;
            body2d.sleepMode = RigidbodySleepMode2D.NeverSleep;
            var collider2d = source.AddComponent<CircleCollider2D>();
            collider2d.radius = 0.5f;

            var asset = NewAsset(new ActRigidbody2DForceNode
            {
                id = "force2d", start = 0f, length = 0.3f, mode = ActForceApplyMode.Continuous,
                forceMode = ActForceMode2D.Force, force = new Vector2(60f, 0f)
            });
            var host = StartHost(source, asset);
            Assert.That(host.Succeeded, Is.True, DescribeState(host));
            var cloneBody2d = host.Clone.GetComponent<Rigidbody2D>();
            Assert.That(cloneBody2d, Is.Not.Null);
            Assert.That(cloneBody2d, Is.Not.SameAs(body2d));

            yield return WaitUntil(() => host.Clone != null && cloneBody2d.linearVelocity.x > 0.05f, 3f,
                "2D 受力节点在真实 FixedUpdate 中给克隆刚体加速：" + DescribeState(host));
            Assert.That(cloneBody2d.linearVelocity.x, Is.GreaterThan(0.05f));
            Assert.That(body2d.linearVelocity, Is.EqualTo(Vector2.zero), "源 2D 刚体不被写入/加速。");
            Assert.That(body2d.position, Is.EqualTo(new Vector2(1200f, 1200f)));
            Assert.That(ActRigidbody2DForceNode.DiagnosticContinuousApplications, Is.GreaterThan(0));

            yield return WaitUntil(() => host.RunnerState == ActRunnerState.Idle, 3f, "2D 受力预览自然播完：" + DescribeState(host));
            Assert.That(cloneBody2d.position.x, Is.GreaterThan(1200f + 1e-3f), "克隆 2D 刚体真实位移。");
            Assert.That(source.transform.position.x, Is.EqualTo(1200f), "源保持原位。");
            host.Dispose();
            yield return null;
            yield return null;
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount));
        }

        // ------------------------------------------------------------------ 5. 默认加载器工厂入口

        [UnityTest]
        public IEnumerator DefaultLoaderFactory_SpawnAndRelease_IsBalancedAndDoesNotThrow()
        {
            IAssetLoader loader = null;
            Assert.DoesNotThrow(() => loader = ActPreviewRuntimeHost.SpawnDefaultLoader());
            Assert.That(loader, Is.Not.Null, "默认入口必须返回可用加载器（池未初始化时创建 AssetUtils 的 Editor fallback 池）。");
            Assert.That(loader.spawned, Is.True, "返回的加载器应已初始化（spawned=true）。");
            Assert.DoesNotThrow(() => ActPreviewRuntimeHost.ReleaseDefaultLoader(loader));
            Assert.That(loader.spawned, Is.False, "归还后加载器已回到池中（spawned=false）。");
            Assert.DoesNotThrow(() => ActPreviewRuntimeHost.ReleaseDefaultLoader(null), "释放 null 安全。");
            yield return null;
        }

        // ------------------------------------------------------------------ 6. 真实资源同步加载（重播 / Stop / Dispose 归还地址）

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator Host_Audio_RealAssetLoadsSynchronously_ReplaysAndReleasesAddressOnStopAndDispose()
        {
            var source = NewGameObject("Act10PM_SyncAudioSource");
            var sourceAudio = source.AddComponent<AudioSource>();
            sourceAudio.playOnAwake = false;
            sourceAudio.Stop(); // 新建的 AudioSource 默认 playOnAwake=true；显式停下来，源才是真正空闲的。
            Assert.That(sourceAudio.isPlaying, Is.False, "源对象的 AudioSource 在预览启动前是空闲的。");
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(RealAudioClipPath);
            Assert.That(clip, Is.Not.Null, "真实 AudioClip 资产必须存在：" + RealAudioClipPath);
            var asset = NewAsset(new ActAudioNode
            {
                id = "audio", start = 0f, length = 0.4f, volume = 0.5f,
                clip = new AssetPath<AudioClip> { assetPath = RealAudioClipPath }
            });

            var host = StartHost(source, asset);
            Assert.That(host.Succeeded, Is.True, "真实资产同步加载请求应成功：" + DescribeState(host));
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing),
                "Editor Fallback 加载器同步完成：Start 返回时已在 Playing，不会停在 Preparing：" + DescribeState(host));
            Assert.That(host.CurrentTime, Is.EqualTo(0f));
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { RealAudioClipPath }), "真实加载器记录节点请求的地址。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(0), "首次 Tick 前尚未进入区间。");
            host.Runner.AutoUpdate = false;

            host.Runner.Tick(0f);
            var cloneAudio = host.Clone.GetComponent<AudioSource>();
            Assert.That(cloneAudio, Is.Not.Null);
            Assert.That(cloneAudio.clip, Is.EqualTo(clip), "音效节点播放真实 AudioClip 资产。");
            Assert.That(cloneAudio.isPlaying, Is.True, "克隆上的 AudioSource 真实开始播放。");
            Assert.That(cloneAudio.volume, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(sourceAudio.isPlaying, Is.False, "源对象的 AudioSource 不被播放。");

            host.Runner.Tick(0.5f); // 越过 0.4 末尾 → 自然完成
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Idle), DescribeState(host));
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(0), "自然完成后无声音残留。");
            Assert.That(LoadedAddresses(), Is.Empty, "自然完成时归还已接受地址。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1));

            // 重播：同一注入加载器再次同步加载地址；Stop 时归还一次。
            Assert.That(host.Runner.Play(asset), Is.True, "重播应成功：" + DescribeState(host));
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Playing), "重播同样同步完成。");
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { RealAudioClipPath }), "重播重新加载地址。");
            host.Runner.Tick(0f);
            Assert.That(host.Clone.GetComponent<AudioSource>().isPlaying, Is.True);
            host.Runner.Stop();
            Assert.That(host.RunnerState, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(LoadedAddresses(), Is.Empty, "Stop 归还已接受地址。");

            // 再起一轮并在活动期间 Dispose：同步加载场景下没有待处理回调，释放安全且归还地址。
            Assert.That(host.Runner.Play(asset), Is.True);
            host.Runner.Tick(0f);
            Assert.That(LoadedAddresses(), Is.EquivalentTo(new[] { RealAudioClipPath }));
            Assert.DoesNotThrow(() => host.Dispose(), "持有真实加载器时 Dispose 安全。");
            Assert.That(host.IsDisposed, Is.True);
            Assert.That(host.Clone, Is.Null);
            Assert.That(LoadedAddresses(), Is.Empty, "Dispose 归还已接受地址。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(3), "三次会话各加载一次地址。");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(3), "自然完成 / Stop / Dispose 各归还一次。");
            yield return null;
            yield return null;
            Assert.That(SceneManager.sceneCount, Is.EqualTo(_baselineSceneCount));
        }
#endif
    }
}
