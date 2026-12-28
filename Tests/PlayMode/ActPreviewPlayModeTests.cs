#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace PowerCellStudio.Tests.PlayMode
{
    /// <summary>PlayMode 预览测试用简单数值目标：公开可写 float 字段（数值属性节点）。</summary>
    public sealed class ActPreviewPlayModeTarget : MonoBehaviour
    {
        public float speed = 1f;
    }

    /// <summary>
    /// Ticket 10 真实 Play 域直接预览回归（替换旧克隆宿主 PlayMode 测试）：
    /// UTF PlayMode 在 <c>InitTestScene&lt;guid&gt;.unity</c> 的运行时副本里启动，测试内不会也不能再次调用 EnterPlaymode/ExitPlaymode。
    /// <see cref="IPrebuildSetup.Setup"/> 在进入 Play 前（EditMode）向 InitTestScene 写入带唯一 marker 的已保存对象并把
    /// GlobalObjectId 与场景路径记录到 SessionState（域重载后仍在）；Play 域经反射触达 <c>UFlow.Editor</c> 的
    /// <c>ActPreviewController</c>/<c>ActPreviewSceneService</c> 路径注入 seam 与测试资源，验证：
    /// 活动专用场景真实对象自身上的真实 ActRunner PlayerLoop 求值（不克隆/不建临时场景/相机）、无 Runner 临时挂载与移除、
    /// 已有 Runner 同实例接管与设置/订阅保留、PlayModeOnly 音频/粒子/3D 受力真实执行、暂停/继续/停止/循环/速度/擦洗/日志、
    /// 停止还原本轮基线并归 0、退出收口不套快照且不自动重播、活动场景门禁与目标校验、跨域 GID 身份解析、窗口 Play 中文案与
    /// 真实控件驱动。真实窗口按钮进 Play/保存提示/域重载/退出按钮由 ticket 10 的 MCP execute_code 走查覆盖（见证据）。
    /// </summary>
    [TestFixture]
    public class ActPreviewPlayModeTests : IPrebuildSetup, IPostBuildCleanup
    {
        private const string RealAudioClipPath = "Assets/Res/Audio/Button.wav";
        private const string ExistingPrefabAssetPath = "Assets/Res/MaskWindow.prefab";
        private const string SessionFolderKey = "Act10PM.Folder";
        private const string SessionAssetPathKey = "Act10PM.AssetPath";
        private const string SessionVfxPrefabPathKey = "Act10PM.VfxPrefabPath";
        private const string SessionIdentityGidKey = "Act10PM.IdentityGid";
        private const string SessionIdentityScenePathKey = "Act10PM.IdentityScenePath";
        private const string SessionIdentityName = "Act10PM_SavedIdentityTarget";
        private const string SessionIdentityOtherName = "Act10PM_SavedIdentityOther";
        private const string SavedGidKey = "UFlow.ActEditor.PlayPreview.TargetGid";
        private const string SavedScenePathKey = "UFlow.ActEditor.PlayPreview.TargetScenePath";
        private const string ReturnGidKey = "UFlow.ActEditor.PlayPreview.ReturnTargetGid";
        private const string ReturnScenePathKey = "UFlow.ActEditor.PlayPreview.ReturnTargetScenePath";
        private const string WindowAssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string WindowSelectionKey = "UFlow.ActEditor.Selection";
        private const string WindowSidebarKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const string WindowLoopKey = "UFlow.ActEditor.Preview.Loop";
        private const string WindowSpeedKey = "UFlow.ActEditor.Preview.Speed";
        private const int PointerId = 0;

        private readonly List<GameObject> _owned = new List<GameObject>();
        private readonly List<Scene> _createdScenes = new List<Scene>();
        private IAssetLoader _loader;
        private ActAsset _savedAsset;
        private string _savedAssetPath;
        private GameObject _savedIdentityTarget;
        private GameObject _savedIdentityOther;
        private object _controller;
        private EditorWindow _window;
        private bool _disposedController;
        private Scene _originalActiveScene;
        private int _baselineSceneCount;
        private int _baselinePreviewCount;
        private string _origAssetPathKey;
        private string _origSelectionKey;
        private string _origSidebarKey;
        private bool _origLoopKey;
        private float _origSpeedKey;
        private string _origSavedGid;
        private string _origSavedScenePath;
        private string _origReturnGid;
        private string _origReturnScenePath;
        private string _identityGid;
        private string _identityScenePath;
        private GameObject _identityTarget;

        // ------------------------------------------------------------------ IPrebuildSetup / IPostBuildCleanup（域重载前/后）

        /// <summary>
        /// 进入 Play 前（EditMode，InitTestScene 已创建保存后）：向 InitTestScene 保存两个带唯一名字的已存对象并记录其
        /// GlobalObjectId + 场景路径；创建临时 Act 资产与临时 VFX Prefab（测试结束由 <see cref="Cleanup"/> 删除）。
        /// </summary>
        public void Setup()
        {
            var folder = "Assets/__Act10PMTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));

            var scene = SceneManager.GetActiveScene();
            var savedTarget = new GameObject(SessionIdentityName);
            savedTarget.transform.localPosition = new Vector3(3f, 0f, 0f);
            var other = new GameObject(SessionIdentityOtherName);
            other.transform.localPosition = new Vector3(-2f, 0f, 0f);
            EditorSceneManager.MarkSceneDirty(scene);
            var saved = string.IsNullOrEmpty(scene.path) ? false : EditorSceneManager.SaveScene(scene, scene.path);
            Debug.Log("[Act10PM] prebuild setup scene='" + scene.path + "' saved=" + saved + " rootCount=" + scene.GetRootGameObjects().Length);
            var gid = GlobalObjectId.GetGlobalObjectIdSlow(savedTarget);
            SessionState.SetString(SessionIdentityGidKey, gid.ToString());
            SessionState.SetString(SessionIdentityScenePathKey, scene.path);

            // 跨 Play 域使用的真实 Act 资产（窗口测试经 SessionState 打开它；读盘资产在 Play 域仍可用）。
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var moveTrack = new ActTrack { name = "Move" };
            moveTrack.nodes.Add(new ActTransformNode
            {
                id = "pm-saved-move",
                start = 0f,
                length = 0.5f,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(4f, 0f, 0f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            });
            asset.tracks.Add(moveTrack);
            var eventTrack = new ActTrack { name = "Events" };
            eventTrack.nodes.Add(new ActEventKeyNode
            {
                id = "pm-saved-event",
                start = 0.1f,
                length = 0.1f,
                key = "pm-saved-hit",
                trigger = ActEventTrigger.Both
            });
            asset.tracks.Add(eventTrack);
            var assetPath = folder + "/ActPreviewPlayMode.asset";
            AssetDatabase.CreateAsset(asset, assetPath);

            // 临时真实 VFX Prefab（含一个真实 ParticleSystem；PlayModeOnly 粒子节点按路径经真实加载器加载）。
            var prefabRoot = new GameObject("Act10PM_VfxPrefab");
            var prefabChild = new GameObject("Fx0");
            prefabChild.transform.SetParent(prefabRoot.transform, false);
            var ps = prefabChild.AddComponent<ParticleSystem>();
            var main = ps.main;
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
            main.playOnAwake = true;
            var vfxPrefabPath = folder + "/Act10PM_VfxPrefab.prefab";
            var vfxPrefab = PrefabUtility.SaveAsPrefabAsset(prefabRoot, vfxPrefabPath);
            Object.DestroyImmediate(prefabRoot);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            SessionState.SetString(SessionFolderKey, folder);
            SessionState.SetString(SessionAssetPathKey, assetPath);
            SessionState.SetString(SessionVfxPrefabPathKey, vfxPrefab != null ? vfxPrefabPath : string.Empty);
            Debug.Log("[Act10PM] prebuild setup asset='" + assetPath + "' vfxPrefab='" + vfxPrefabPath + "' gid=" + gid);
        }

        /// <summary>退出 Play 后（EditMode）删除本 fixture 的临时资产/文件夹并清掉全部 SessionState 测试键。</summary>
        public void Cleanup()
        {
            try
            {
                var folder = SessionState.GetString(SessionFolderKey, string.Empty);
                if (!string.IsNullOrEmpty(folder) && AssetDatabase.IsValidFolder(folder))
                {
                    AssetDatabase.DeleteAsset(folder);
                }

                AssetDatabase.Refresh();
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Act10PM] postbuild cleanup failed: " + exception.Message);
            }

            SessionState.EraseString(SessionFolderKey);
            SessionState.EraseString(SessionAssetPathKey);
            SessionState.EraseString(SessionVfxPrefabPathKey);
            SessionState.EraseString(SessionIdentityGidKey);
            SessionState.EraseString(SessionIdentityScenePathKey);
            SessionState.EraseString(SavedGidKey);
            SessionState.EraseString(SavedScenePathKey);
            SessionState.EraseString(ReturnGidKey);
            SessionState.EraseString(ReturnScenePathKey);
            SessionState.EraseString(WindowAssetKey);
            SessionState.EraseString(WindowSelectionKey);
            SessionState.EraseString(WindowSidebarKey);
            SessionState.EraseBool(WindowLoopKey);
            SessionState.EraseFloat(WindowSpeedKey);
            SessionState.EraseString("Act10PM.SavedWindowAssetPathBefore");
        }

        // ------------------------------------------------------------------ UnitySetUp / UnityTearDown

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Time.timeScale = 1f;
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            ActAnimationNode.ResetDiagnostics();
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();

            _controller = null;
            _window = null;
            _disposedController = false;
            _owned.Clear();
            _createdScenes.Clear();

            _origAssetPathKey = SessionState.GetString(WindowAssetKey, string.Empty);
            _origSelectionKey = SessionState.GetString(WindowSelectionKey, string.Empty);
            _origSidebarKey = SessionState.GetString(WindowSidebarKey, string.Empty);
            _origLoopKey = SessionState.GetBool(WindowLoopKey, false);
            _origSpeedKey = SessionState.GetFloat(WindowSpeedKey, 1f);
            _origSavedGid = SessionState.GetString(SavedGidKey, string.Empty);
            _origSavedScenePath = SessionState.GetString(SavedScenePathKey, string.Empty);
            _origReturnGid = SessionState.GetString(ReturnGidKey, string.Empty);
            _origReturnScenePath = SessionState.GetString(ReturnScenePathKey, string.Empty);
            SessionState.EraseString(WindowSelectionKey);
            SessionState.EraseString(WindowSidebarKey);
            SessionState.EraseBool(WindowLoopKey);
            SessionState.EraseFloat(WindowSpeedKey);
            SessionState.EraseString(SavedGidKey);
            SessionState.EraseString(SavedScenePathKey);
            SessionState.EraseString(ReturnGidKey);
            SessionState.EraseString(ReturnScenePathKey);
            CloseExistingWindows();

            _originalActiveScene = SceneManager.GetActiveScene();
            _baselineSceneCount = SceneManager.sceneCount;
            _baselinePreviewCount = EditorSceneManager.previewSceneCount;

            _identityGid = SessionState.GetString(SessionIdentityGidKey, string.Empty);
            _identityScenePath = SessionState.GetString(SessionIdentityScenePathKey, string.Empty);
            Assert.That(EditorApplication.isPlaying, Is.True, "UTF PlayMode 测试应在真实 Play 中运行");
            Assert.That(_originalActiveScene.path, Is.Not.Null.And.Not.Empty, "UTF InitTestScene 应有资产路径");
            Assert.That(_identityScenePath, Is.EqualTo(_originalActiveScene.path),
                "IPrebuildSetup 保存对象所在场景应为当前 Play 活动场景（InitTestScene）：expected='" + _identityScenePath + "' actual='" + _originalActiveScene.path + "'");
            Assert.That(_identityGid, Does.StartWith("GlobalObjectId_V1-2-"), "IPrebuildSetup 记录的应为有效已保存场景对象 GID：" + _identityGid);

            _identityTarget = FindRoot(_originalActiveScene, SessionIdentityName);
            _savedIdentityTarget = _identityTarget;
            _savedIdentityOther = FindRoot(_originalActiveScene, SessionIdentityOtherName);
            Assert.That(_identityTarget, Is.Not.Null, "IPrebuildSetup 应已在 InitTestScene 保存身份目标");
            Assert.That(_savedIdentityOther, Is.Not.Null);

            // Play 域专用场景路径注入：把 UTF 的 InitTestScene 运行时副本当作「当前专用场景」（不改设置资产、不建场景）。
            EdAct.SetOverride(_originalActiveScene.path);

            _savedAssetPath = SessionState.GetString(SessionAssetPathKey, string.Empty);
            _savedAsset = string.IsNullOrEmpty(_savedAssetPath) ? null : AssetDatabase.LoadAssetAtPath<ActAsset>(_savedAssetPath);
            Assert.That(_savedAsset, Is.Not.Null, "IPrebuildSetup 应创建可在 Play 域按路径加载的临时 Act 资产：" + _savedAssetPath);

            _loader = AssetUtils.SpawnLoader("ActPreviewPlayModeTests");
            yield return null;
            _baselineSceneCount = SceneManager.sceneCount;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                try
                {
                    if (_window != null)
                    {
                        _window.Close();
                        _window = null;
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[Act10PM] close window in teardown: " + exception.Message);
                }

                yield return null;

                try
                {
                    if (_controller != null && !_disposedController)
                    {
                        EdAct.CallNoThrow(_controller, "Dispose");
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[Act10PM] dispose controller in teardown: " + exception.Message);
                }

                _controller = null;
                _disposedController = false;

                for (var i = 0; i < _owned.Count; i++)
                {
                    if (_owned[i] != null)
                    {
                        Object.Destroy(_owned[i]);
                    }
                }

                _owned.Clear();

                for (var i = 0; i < _createdScenes.Count; i++)
                {
                    var created = _createdScenes[i];
                    if (created.IsValid() && created.isLoaded)
                    {
                        SceneManager.UnloadSceneAsync(created);
                    }
                }

                _createdScenes.Clear();
                yield return null;
                yield return null;

                if (_originalActiveScene.IsValid() && _originalActiveScene.isLoaded)
                {
                    SceneManager.SetActiveScene(_originalActiveScene);
                }

                EdAct.ClearOverride();
                SessionState.SetString(WindowAssetKey, _origAssetPathKey ?? string.Empty);
                SessionState.SetString(WindowSelectionKey, _origSelectionKey ?? string.Empty);
                SessionState.SetString(WindowSidebarKey, _origSidebarKey ?? string.Empty);
                SessionState.SetBool(WindowLoopKey, _origLoopKey);
                SessionState.SetFloat(WindowSpeedKey, _origSpeedKey);
                RestoreOrErase(SavedGidKey, _origSavedGid);
                RestoreOrErase(SavedScenePathKey, _origSavedScenePath);
                RestoreOrErase(ReturnGidKey, _origReturnGid);
                RestoreOrErase(ReturnScenePathKey, _origReturnScenePath);
                yield return null;
                yield return null;
            }
            finally
            {
                Time.timeScale = 1f;
                ActAudioNode.ResetDiagnostics();
                ActVfxPrefabNode.ResetDiagnostics();
                ActAnimationNode.ResetDiagnostics();
                ActRigidbodyForceNode.ResetDiagnostics();
                ActRigidbody2DForceNode.ResetDiagnostics();
                if (_loader != null)
                {
                    AssetUtils.DeSpawnLoader(_loader);
                    _loader = null;
                }

                EdAct.ClearOverride();
            }
        }

        private static void RestoreOrErase(string key, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                SessionState.EraseString(key);
            }
            else
            {
                SessionState.SetString(key, value);
            }
        }

        // ------------------------------------------------------------------ fixtures / helpers

        private GameObject NewTarget(string name, Vector3 localPosition)
        {
            var go = new GameObject(name);
            go.transform.localPosition = localPosition;
            _owned.Add(go);
            return go;
        }

        private static GameObject FindRoot(Scene scene, string name)
        {
            var roots = scene.GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                if (roots[i] != null && roots[i].name == name)
                {
                    return roots[i];
                }
            }

            return null;
        }

        private object NewControllerInPlay()
        {
            var controller = EdAct.NewController();
            _controller = controller;
            _disposedController = false;
            EdAct.Call(controller, "SetAssetLoader", _loader);
            Assert.That((bool)EdAct.Call(controller, "EnterPlay"), Is.True, "进入 Play 域应被接受（当前活动场景为注入的专用场景）");
            Assert.That(EdAct.GetBool(controller, "IsPlayDomain"), Is.True);
            return controller;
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

        private static ActEventKeyNode EventNode(string id, float start, float length, string key,
            ActEventTrigger trigger = ActEventTrigger.Both)
        {
            return new ActEventKeyNode { id = id, start = start, length = length, key = key, trigger = trigger };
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

            return asset;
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

        private static IEnumerator WaitFrames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                yield return null;
            }
        }

        private static string Describe(object controller, ActRunner runner = null, GameObject target = null)
        {
            if (controller == null)
            {
                return "<controller null>";
            }

            var text = "phase=" + EdAct.GetString(controller, "PlaybackPhase") + " state=" + EdAct.GetString(controller, "State") +
                       " roundOpen=" + EdAct.GetBool(controller, "IsRoundOpen") + " time=" +
                       EdAct.GetFloat(controller, "Time").ToString("0.###", CultureInfo.InvariantCulture) +
                       " target=" + ((EdAct.GetObject(controller, "Target") as GameObject) != null ? ((GameObject)EdAct.GetObject(controller, "Target")).name : "<null>") +
                       " gate='" + EdAct.GetString(controller, "GateReason") + "' last='" + EdAct.GetString(controller, "LastActionMessage") + "'";
            if (runner != null)
            {
                text += " runnerState=" + runner.State + " runnerTime=" + runner.CurrentTime.ToString("0.###", CultureInfo.InvariantCulture) +
                        " autoUpdate=" + runner.AutoUpdate + " gateEdit=" + runner.EditModePreviewGate;
            }

            if (target != null)
            {
                text += " pos=" + target.transform.localPosition;
            }

            return text;
        }

        private static string[] AllActiveSceneRootNames()
        {
            return SceneManager.GetActiveScene().GetRootGameObjects().Select(r => r.name).ToArray();
        }

        private static void AssertNoCloneOrTempPreviewObjects(int sceneCountBefore, int rootsBefore, int previewSceneCountBefore,
            string[] rootNamesBefore)
        {
            Assert.That(SceneManager.sceneCount, Is.EqualTo(sceneCountBefore), "Play 域预览不新建/不卸载任何场景（不建临时克隆场景）");
            var roots = SceneManager.GetActiveScene().GetRootGameObjects();
            Assert.That(roots.Length, Is.EqualTo(rootsBefore), "Play 域预览不克隆目标、不新建临时相机/根对象");
            Assert.That(roots.Select(r => r.name).ToArray(), Is.EquivalentTo(rootNamesBefore), "活动场景根对象集合不变");
            for (var i = 0; i < roots.Length; i++)
            {
                var n = roots[i].name;
                Assert.That(n, Does.Not.Contain("Act Preview Clone"));
                Assert.That(n, Does.Not.Contain("ActPreviewPlayRoot"));
                Assert.That(n, Does.Not.Contain("ActPreviewPlayCamera"));
                Assert.That(n, Does.Not.Contain("ActPreviewPlayLight"));
            }

            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previewSceneCountBefore), "不建立旧渲染预览场景");
        }

        // ------------------------------------------------------------------ 1. 真实对象 + 真实 PlayerLoop（无 Runner → 临时挂载）

        [UnityTest]
        public IEnumerator RealPlay_NoRunner_TempRunnerOnTargetItself_RealPlayerLoop_StopRestoresBaselineAndRemovesTempRunner()
        {
            var initial = new Vector3(1f, 2f, 3f);
            var target = NewTarget("PM_RealTarget", initial);
            target.AddComponent<ActPreviewPlayModeTarget>().speed = 2f;
            var asset = NewAsset(
                MoveNode("move", 0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep),
                NumericNode("speed", 0f, 0.5f, "speed", 1.0, 5.0, ActNumericEndBehavior.Restore),
                EventNode("evt", 0.1f, 0.1f, "pm-hit"));

            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True,
                "Play 域应接受活动专用场景真实对象作为目标：" + EdAct.GetString(controller, "LastActionMessage"));
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True, "仅选目标不挂载 Runner、不写目标");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);
            Assert.That(target.transform.localPosition, Is.EqualTo(initial));

            var sceneCountBefore = SceneManager.sceneCount;
            var rootsBefore = SceneManager.GetActiveScene().GetRootGameObjects().Length;
            var rootNamesBefore = AllActiveSceneRootNames();
            var previewCountBefore = EditorSceneManager.previewSceneCount;

            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True,
                "Play 域真实点击播放应开始本轮：" + EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null, "无 ActRunner 的目标在首次有效播放时由工具临时挂载 Runner");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1), "目标对象本身上只有一个 ActRunner");
            Assert.That(EdAct.GetObject(controller, "Runner"), Is.SameAs(runner), "控制器驱动的就是目标自身上的真实 Runner");
            Assert.That(EdAct.GetBool(controller, "RunnerIsTemporary"), Is.True);
            Assert.That(runner.AutoUpdate, Is.True, "Play 域由真实 PlayerLoop（ActRunner.Update/FixedUpdate）驱动");
            Assert.That(runner.EditModePreviewGate, Is.False, "Play 域关闭 EditMode 门控：PlayModeOnly 节点真实执行");
            Assert.That(runner.IgnoreTimeScale, Is.False, "Play 域遵循真实 timeScale/time.deltaTime");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True);
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.True);

            // 防止双驱动：Play 域窗口时钟/外部 Tick 不得手动推进真实 Runner（只读同步时间）。
            var beforeManual = runner.CurrentTime;
            EdAct.Call(controller, "Tick", 0.5f);
            EdAct.Call(controller, "EditorUpdate", 0.5f);
            Assert.That(runner.CurrentTime, Is.EqualTo(beforeManual).Within(1e-4f),
                "Play 域 Tick/EditorUpdate 不得手动推进 Runner（否则与 PlayerLoop 双驱动）：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(runner.CurrentTime).Within(1e-3f),
                "Play 域 EditorUpdate 只读同步真实 Runner 的当前时间");

            yield return WaitUntil(() => runner.CurrentTime > 0.2f, 6f, "真实 PlayerLoop 应推进 Play 域预览：" + Describe(controller, runner, target));
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), Describe(controller, runner, target));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(4f * (runner.CurrentTime / 0.5f)).Within(0.25f),
                "Transform 节点写入的是目标自身（不是克隆）");
            Assert.That(target.GetComponent<ActPreviewPlayModeTarget>().speed, Is.GreaterThan(2.4f),
                "数值属性节点写入真实目标上原有组件字段（1→5 随真实时间）");
            var keys = EdAct.EventKeys(controller);
            Assert.That(keys, Does.Contain("pm-hit"), "真实 Runner 的事件到达预览日志（Play 域 EventRaised 采集）：" + string.Join(",", keys));
            Assert.That(EdAct.EventCount(controller), Is.GreaterThanOrEqualTo(1));

            AssertNoCloneOrTempPreviewObjects(sceneCountBefore, rootsBefore, previewCountBefore, rootNamesBefore);
            Assert.That(runner.gameObject, Is.SameAs(target), "Runner 就在选中的目标本身，不是克隆");

            EdAct.Call(controller, "EditorUpdate", 0f);
            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True, "Play 域停止应结束本轮");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "停止结束本轮");
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.False);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f), "停止后时间归 0");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(target), "停止保留目标选择");
            Assert.That(EdAct.GetObject(controller, "Asset"), Is.SameAs(asset));
            Assert.That(EdAct.EventCount(controller), Is.EqualTo(0), "停止清空 Play 域事件日志");
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "停止把目标根还原到 Play 域本轮基线（不是叠加 EditMode 快照/克隆恢复）");
            Assert.That(target.GetComponent<ActPreviewPlayModeTarget>().speed, Is.EqualTo(2f).Within(1e-4f), "停止还原数值字段到轮初基线");

            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True, "停止后工具临时挂载的 ActRunner 已从目标移除");
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "停止后不再有后台写入（无残留回调）");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "停止后不自动重播");
            AssertNoCloneOrTempPreviewObjects(sceneCountBefore, rootsBefore, previewCountBefore, rootNamesBefore);

            // 第二轮：停止后再点播放开启新轮，基线取当时目标状态（不是旧基线）。
            target.transform.localPosition = new Vector3(0.5f, 0f, 0f);
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(2), "停止后的下一次播放是新轮");
            var runner2 = target.GetComponent<ActRunner>();
            Assert.That(runner2, Is.Not.Null);
            yield return WaitUntil(() => runner2.CurrentTime > 0.05f, 5f, "第二轮真实 PlayerLoop 推进");
            EdAct.Call(controller, "Stop");
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(0.5f, 0f, 0f)), "新轮停止回到它自己的轮初基线");
            yield return WaitFrames(2);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 2. AutoUpdate 真实 PlayerLoop 自然完成（仍开轮）

        [UnityTest]
        public IEnumerator RealPlay_NaturalCompletion_AutoUpdate_KeepsRoundAndBaseline_ThenStopRestoresInitial()
        {
            var initial = new Vector3(1f, 0f, 0f);
            var target = NewTarget("PM_CompletionTarget", initial);
            var asset = NewAsset(MoveNode("move", 0f, 0.3f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            var completedCount = 0;
            runner.Completed += _ => completedCount++;
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1));

            yield return WaitUntil(() => EdAct.GetString(controller, "PlaybackPhase") == "Completed" && runner.State == ActRunnerState.Idle,
                8f, "真实 PlayerLoop（AutoUpdate=true）应把本轮推进到自然完成：" + Describe(controller, runner, target));
            EdAct.Call(controller, "EditorUpdate", 0f);
            Assert.That(completedCount, Is.EqualTo(1), "Completed 恰好触发一次");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True, "自然播完仍是未结束的一轮（原基线保留）");
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.True);
            Assert.That(EdAct.GetString(controller, "State"), Is.EqualTo("Idle"), "自然播完后 State 派生为 Idle，但仍开轮");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0.3f).Within(1e-2f), "自然完成停在 Duration");
            Assert.That(runner.CurrentTime, Is.EqualTo(0.3f).Within(1e-2f));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(4f).Within(0.08f), "Keep 末态留在目标上");
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1));

            // 完成态再等几帧：不自动还原、不自动重播。
            yield return WaitFrames(4);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True);
            Assert.That(target.transform.localPosition.x, Is.EqualTo(4f).Within(0.08f), "自然播完后保持末帧，不自动重置");
            Assert.That(completedCount, Is.EqualTo(1));

            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "自然播完后的 Stop 仍还原到本轮最初基线（不是 Keep 末帧）");
            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "自然完成 → Stop 后无后台写入");
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 3. 循环 / 速度（同轮同基线）+ 暂停/继续/擦洗/日志

        [UnityTest]
        public IEnumerator RealPlay_LoopSpeedPauseResumeScrub_KeepSameRoundAndBaseline_StopRestoresInitial()
        {
            var initial = new Vector3(0f, 0f, 0f);
            var target = NewTarget("PM_LoopScrubTarget", initial);
            var asset = NewAsset(
                MoveNode("move", 0f, 0.4f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep),
                EventNode("evt", 0.1f, 0.1f, "loop-hit"));
            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            Assert.That(runner.Loop, Is.False);
            Assert.That(runner.Speed, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1));

            yield return WaitUntil(() => runner.CurrentTime > 0.03f, 5f, "开始推进：" + Describe(controller, runner, target));
            EdAct.Call(controller, "SetLoop", true);
            EdAct.Call(controller, "SetSpeed", 2f);
            Assert.That(runner.Loop, Is.True, "轮中切循环立即下发到真实 Runner");
            Assert.That(runner.Speed, Is.EqualTo(2f).Within(1e-4f), "轮中调速立即下发到真实 Runner");
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1), "循环/速度不换轮");

            // 2× 速度 + loop：每 0.2s 回绕一次，事件键「loop-hit」重复触发；只认真实 PlayerLoop 驱动。
            yield return WaitUntil(() => EdAct.EventCount(controller) >= 3, 8f,
                "循环回绕应重复进入事件区间并经真实 PlayerLoop 推进：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True);
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.True);
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1), "循环回绕保持同一轮同一基线");
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), "循环模式不回 Idle");
            EdAct.Call(controller, "EditorUpdate", 0f);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.LessThanOrEqualTo(0.45f), "循环回绕后的预览时间仍在 [0,Duration]");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.GreaterThanOrEqualTo(0f));

            // 暂停：时间/目标停止推进（真实 PlayerLoop 不再 Tick）。
            Assert.That((bool)EdAct.Call(controller, "Pause"), Is.True, "Play 域应可暂停：" + Describe(controller, runner, target));
            yield return null;
            Assert.That(EdAct.GetString(controller, "PlaybackPhase"), Is.EqualTo("Paused"));
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            var pausedAt = runner.CurrentTime;
            var pausedPos = target.transform.localPosition;
            yield return WaitFrames(4);
            Assert.That(runner.CurrentTime, Is.EqualTo(pausedAt).Within(1e-4f), "暂停期间真实 PlayerLoop 不推进 Runner");
            Assert.That(target.transform.localPosition, Is.EqualTo(pausedPos), "暂停期间目标不再被写");

            // 暂停中擦洗：Seek 到目标时间，同一轮同一基线、不重取；事件日志记录本次擦洗越过的边界。
            var logBeforeScrub = EdAct.EventCount(controller);
            Assert.That((bool)EdAct.Call(controller, "ScrubTo", 0.25f), Is.True,
                "Play 域暂停中擦洗应成功：" + Describe(controller, runner, target));
            EdAct.Call(controller, "EditorUpdate", 0f);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0.25f).Within(1e-2f), "擦洗到 0.25s");
            Assert.That(target.transform.localPosition.x, Is.EqualTo(2.5f).Within(0.08f), "擦洗即时按节点求值到 0.25s（位置 2.5）");
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1), "擦洗不换轮");
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.True, "擦洗不重取/不丢基线");
            Assert.That(EdAct.GetString(controller, "PlaybackPhase"), Is.EqualTo("Paused"), "暂停中擦洗保持暂停");
            Assert.That(EdAct.EventCount(controller), Is.GreaterThanOrEqualTo(logBeforeScrub), "擦洗保持/追加事件日志");

            // 继续：从当前时间继续推进（不归零）。
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, "暂停中再次播放=继续：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetString(controller, "PlaybackPhase"), Is.EqualTo("Playing"));
            yield return WaitUntil(() => runner.CurrentTime > 0.3f, 5f, "继续后真实 PlayerLoop 从当前时间推进：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(1));

            // 播放中擦洗：先暂停再 Seek（同一轮，原基线）。
            Assert.That((bool)EdAct.Call(controller, "ScrubTo", 0.05f), Is.True, "播放中擦洗应先暂停并 Seek：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetString(controller, "PlaybackPhase"), Is.EqualTo("Paused"));
            Assert.That(runner.State, Is.EqualTo(ActRunnerState.Paused));
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0.05f).Within(1e-2f));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(0.5f).Within(0.08f));
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.True);
            yield return WaitFrames(3);
            Assert.That(runner.CurrentTime, Is.EqualTo(0.05f).Within(1e-2f), "擦洗后的暂停态不被 PlayerLoop 推进");

            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "循环/速度/暂停/继续/擦洗后 Stop 仍回到本轮最初基线");
            Assert.That(EdAct.EventCount(controller), Is.EqualTo(0), "停止清空 Play 域事件日志");
            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 4. PlayModeOnly：真实音频 + 真实粒子（在真实目标上，非克隆）

        [UnityTest]
        public IEnumerator RealPlay_PlayModeOnly_AudioAndVfx_RunOnRealTargetWithRealAssets_AndCleanUp()
        {
            var vfxPrefabPath = SessionState.GetString(SessionVfxPrefabPathKey, string.Empty);
            Assert.That(vfxPrefabPath, Is.Not.Null.And.Not.Empty, "IPrebuildSetup 应创建临时 VFX Prefab");
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(vfxPrefabPath), Is.Not.Null, "临时 VFX Prefab 必须可按路径被真实加载器加载：" + vfxPrefabPath);
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(RealAudioClipPath);
            Assert.That(clip, Is.Not.Null, "真实 AudioClip 资产必须存在：" + RealAudioClipPath);

            var initial = new Vector3(10f, 0f, 0f);
            var target = NewTarget("PM_AvSource", initial);
            // InitTestScene 为空场景：给真实目标加一个 AudioListener，避免 AudioSource 播放时刷 "no audio listeners" 日志。
            target.AddComponent<AudioListener>();
            var targetAudio = target.AddComponent<AudioSource>();
            targetAudio.playOnAwake = false;
            targetAudio.volume = 0.25f;
            targetAudio.loop = false;
            targetAudio.Stop();
            var sourceChild = new GameObject("SourceOnlyChild");
            _owned.Add(sourceChild);
            sourceChild.transform.SetParent(target.transform, false);

            var asset = NewAsset(
                new ActAudioNode
                {
                    id = "audio", start = 0f, length = 0.35f, volume = 0.6f, loop = true,
                    clip = new AssetPath<AudioClip> { assetPath = RealAudioClipPath }
                },
                new ActVfxPrefabNode
                {
                    id = "vfx", start = 0f, length = 0.35f, speedMultiplier = 1f,
                    prefab = new AssetPath<GameObject> { assetPath = vfxPrefabPath }
                });

            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True,
                "PlayModeOnly 音效/特效节点在 Play 域应可成功启动：" + Describe(controller, null, target) + " last=" + EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            Assert.That(runner.AutoUpdate, Is.True);
            Assert.That(runner.EditModePreviewGate, Is.False, "Play 域关闭 EditMode 门控");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "音效节点向真实加载器请求一次");
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(1), "特效节点向真实加载器请求一次");
            var loaded = new List<string>(_loader.GetAllLoadedAssets());
            Assert.That(loaded, Is.EquivalentTo(new[] { RealAudioClipPath, vfxPrefabPath }),
                "真实加载器记录的正是两个节点请求的工程资产地址");

            yield return WaitUntil(() => ActAudioNode.DiagnosticPlaysStarted >= 1 && targetAudio.isPlaying, 6f,
                "音效节点在 Play 域真实开始播放（真实 PlayerLoop）：" + Describe(controller, runner, target));
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(1), "真实 Play 中音效节点确实加载了资源（不是 EditMode 门控跳过）");
            Assert.That(targetAudio.clip, Is.EqualTo(clip), "节点播放的是真实 AudioClip 资产");
            Assert.That(targetAudio.volume, Is.EqualTo(0.6f).Within(1e-3f));
            Assert.That(targetAudio.loop, Is.True);
            Assert.That(target.GetComponents<AudioSource>().Length, Is.EqualTo(1), "借用目标上已有的 AudioSource（不是克隆）");

            var vfxInstances = new List<GameObject>();
            var scanDeadline = Time.realtimeSinceStartup + 5f;
            while (vfxInstances.Count == 0 && Time.realtimeSinceStartup < scanDeadline)
            {
                vfxInstances.Clear();
                for (var i = 0; i < target.transform.childCount; i++)
                {
                    var child = target.transform.GetChild(i);
                    if (child != null && child.name.Contains("(ActVfx "))
                    {
                        vfxInstances.Add(child.gameObject);
                    }
                }

                if (vfxInstances.Count == 0)
                {
                    yield return null;
                }
            }

            Assert.That(vfxInstances.Count, Is.EqualTo(1), "VFX 节点在真实目标上真实实例化粒子 Prefab（非克隆）");
            Assert.That(vfxInstances[0].scene, Is.EqualTo(target.scene), "特效实例位于目标所在的活动专用场景");
            var vfxPs = vfxInstances[0].GetComponentsInChildren<ParticleSystem>(true);
            Assert.That(vfxPs.Length, Is.EqualTo(1));
            Assert.That(vfxPs[0].isPlaying, Is.True, "粒子系统真实播放");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(1));
            Assert.That(target.transform.childCount, Is.EqualTo(2), "目标原有子对象仍在 + 一个真实特效实例");

            yield return WaitUntil(() => EdAct.GetString(controller, "PlaybackPhase") == "Completed", 8f,
                "音效/特效节点经真实 PlayerLoop 自然完成：" + Describe(controller, runner, target));
            yield return WaitFrames(2);
            Assert.That(targetAudio.isPlaying, Is.False, "区间结束/自然完成后无声音残留");
            Assert.That(ActAudioNode.DiagnosticActivePlaybacks, Is.EqualTo(0));
            Assert.That(ActVfxPrefabNode.DiagnosticActiveInstances, Is.EqualTo(0), "区间结束后特效实例已清理");
            Assert.That(target.transform.childCount, Is.EqualTo(1), "特效实例已从真实目标移除，仅保留原有子对象");
            Assert.That(target.GetComponents<AudioSource>().Length, Is.EqualTo(1), "清理后只保留目标原有 AudioSource");
            Assert.That(targetAudio.volume, Is.EqualTo(0.25f).Within(1e-4f), "借用 AudioSource 的原配置恢复");
            var loadedAfter = new List<string>(_loader.GetAllLoadedAssets());
            Assert.That(loadedAfter, Is.Empty, "完成/清理时真实加载器归还两个已接受地址");
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(1), "音效地址恰好归还一次");
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(1), "特效地址恰好归还一次");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True, "自然播完仍为未结束轮");

            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "停止还原目标根（位置回到初始）");
            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(target.transform.childCount, Is.EqualTo(1));
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 5. PlayModeOnly：3D 受力真实 FixedUpdate（在真实目标上）

        [UnityTest]
        public IEnumerator RealPlay_PlayModeOnly_Rigidbody3DForce_RealFixedUpdate_OnRealTarget_StopRestoresRoot()
        {
            var initial = new Vector3(600f, 600f, 600f);
            var target = NewTarget("PM_Force3DTarget", initial);
            var body = target.AddComponent<Rigidbody>();
            body.useGravity = false;
            body.mass = 1f;
            body.linearDamping = 0f;
            body.angularDamping = 0f;
            body.sleepThreshold = 0f;
            body.interpolation = RigidbodyInterpolation.None;
            var collider = target.AddComponent<SphereCollider>();
            collider.radius = 0.5f;

            var asset = NewAsset(new ActRigidbodyForceNode
            {
                id = "force3d", start = 0f, length = 0.4f, mode = ActForceApplyMode.Instant,
                forceMode = ForceMode.VelocityChange, force = new Vector3(3f, 0f, 0f)
            });
            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, Describe(controller, null, target));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            Assert.That(runner.AutoUpdate, Is.True, "物理预览由真实 FixedUpdate 驱动");

            yield return WaitUntil(() => body.linearVelocity.x > 0.5f && target.transform.position.x > initial.x + 0.05f, 6f,
                "3D 受力节点在真实 FixedUpdate 中给真实目标刚体加速并位移：" + Describe(controller, runner, target) + " v=" + body.linearVelocity);
            Assert.That(ActRigidbodyForceNode.DiagnosticInstantApplications, Is.GreaterThan(0), "真实施力钩子被调用");
            Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(0), "EditMode 门控跳过次数为 0（Play 模式真实执行）");
            Assert.That(body.linearVelocity.x, Is.GreaterThan(0.5f), "真实刚体获得速度（Instant + VelocityChange，Δv=3）");
            Assert.That(target.transform.position.x, Is.GreaterThan(initial.x + 0.05f), "真实刚体在物理步中真实位移");

            yield return WaitUntil(() => EdAct.GetString(controller, "PlaybackPhase") == "Completed", 8f,
                "3D 受力节点经真实 PlayerLoop 自然播完：" + Describe(controller, runner, target));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True);

            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True);
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(target.transform.position, Is.EqualTo(initial), "停止还原目标根位置到轮初基线（同一真实对象）");
            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 6. 已有 ActRunner：同实例接管、真实事件、设置还原、订阅保留

        [UnityTest]
        public IEnumerator RealPlay_ExistingRunner_SameInstanceTakeover_RealEventsReachSubscriber_SettingsRestored_NotDisposed()
        {
            var initial = new Vector3(1f, 0f, 0f);
            var target = NewTarget("PM_ExistingRunnerTarget", initial);
            var existing = target.AddComponent<ActRunner>();
            existing.Loop = false;
            existing.Speed = 2.5f;
            existing.AutoUpdate = true;
            existing.IgnoreTimeScale = false;
            existing.EditModePreviewGate = false;
            existing.enabled = false;
            var hitByKey = 0;
            var hitByEvent = 0;
            existing.Subscribe("takeover-hit", _ => hitByKey++);
            existing.EventRaised += _ => hitByEvent++;
            var existingId = existing.GetInstanceID();

            var asset = NewAsset(
                MoveNode("move", 0f, 0.4f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep),
                EventNode("evt", 0.05f, 0.45f, "takeover-hit"));

            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            EdAct.Call(controller, "SetLoop", true);
            EdAct.Call(controller, "SetSpeed", 2f);
            Assert.That(existing.Loop, Is.False, "仅选目标/未开始预览时不得提前篡改已有 Runner 的 Inspector 原值");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-4f));
            Assert.That(existing.enabled, Is.False, "仅选目标时已有 Runner 的 enabled 原值不变");

            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing), "已有 Runner 复用同一个实例（不 AddComponent 第二份）");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1));
            Assert.That(EdAct.GetObject(controller, "Runner"), Is.SameAs(existing));
            Assert.That(EdAct.GetBool(controller, "RunnerIsTemporary"), Is.False, "已有 Runner 是临时接管，不是临时挂载");
            Assert.That(existing.AutoUpdate, Is.True, "Play 域保持真实 PlayerLoop 驱动");
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.enabled, Is.True, "原 enabled=false 的已有 Runner 在接管期间临时启用以便真实 PlayerLoop 运行");
            Assert.That(existing.Loop, Is.True, "接管应用当轮循环设置");
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-4f), "接管应用当轮速度设置");

            yield return WaitUntil(() => hitByKey >= 1 && hitByEvent >= 1 && EdAct.EventCount(controller) >= 1, 8f,
                "已有 Runner 的真实事件应到达原业务订阅者并被预览日志记录：" + Describe(controller, existing, target) +
                " hitByKey=" + hitByKey + " hitByEvent=" + hitByEvent + " log=" + EdAct.EventCount(controller));
            Assert.That(EdAct.EventKeys(controller), Does.Contain("takeover-hit"), "预览日志仍从同一 Runner 的 EventRaised 采集");
            Assert.That(target.transform.localPosition.x, Is.Not.EqualTo(initial.x), "真实目标被同一 Runner 驱动");
            Assert.That(existingId, Is.EqualTo(existing.GetInstanceID()));

            Assert.That((bool)EdAct.Call(controller, "Stop"), Is.True);
            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing), "停止后已有 Runner 仍保持同一实例（未移除）");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1));
            Assert.That(existing.Loop, Is.False, "停止恢复接管前 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-4f), "停止恢复接管前 Speed（不是预览设置 2）");
            Assert.That(existing.enabled, Is.False, "停止恢复接管前 enabled=false");
            Assert.That(existing.AutoUpdate, Is.True, "停止恢复接管前 AutoUpdate");
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "停止还原目标根基线");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);

            // 未 Dispose：原业务订阅仍在，直接驱动同一 Runner 仍能收到事件（预览控制器已退订自己的回调）。
            var beforeDirect = hitByKey;
            existing.enabled = true;
            Assert.That(existing.Play(asset), Is.True, "停止后同一已有 Runner 仍可被业务直接 Play（未被 Dispose/清订阅）");
            yield return WaitUntil(() => hitByKey > beforeDirect, 6f, "业务订阅在预览结束后仍有效（未 Dispose 清空订阅）");
            existing.Stop();
            existing.enabled = false;
            existing.Loop = false;
            existing.Speed = 2.5f;
            existing.AutoUpdate = true;
            existing.IgnoreTimeScale = false;
            existing.EditModePreviewGate = false;
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 7. 活动场景门禁 + Play 中目标校验（其他场景 / Project Prefab 拒绝）

        [UnityTest]
        public IEnumerator RealPlay_ActiveSceneGate_NonDedicatedActiveScene_BlocksPreview_AndTargetValidationRejectsOthers()
        {
            var initial = new Vector3(2f, 0f, 0f);
            var target = NewTarget("PM_GateTarget", initial);
            var controller = NewControllerInPlay();
            var asset = NewAsset(MoveNode("move", 0f, 0.4f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));

            // 另一个运行期生成的工作场景（作为活动场景时窗口不得驱动任何对象）。
            var workScene = SceneManager.CreateScene("Act10PM_RuntimeWorkScene");
            _createdScenes.Add(workScene);
            var workTarget = new GameObject("PM_OtherSceneTarget");
            SceneManager.MoveGameObjectToScene(workTarget, workScene);
            workTarget.transform.localPosition = new Vector3(9f, 0f, 0f);
            _owned.Add(workTarget);

            SceneManager.SetActiveScene(workScene);
            yield return null;
            EdAct.Call(controller, "SyncDedicatedSceneState");
            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.False, "活动场景不是专用场景 → 门禁不可用");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.Null, "切离专用场景清空目标，不留悬空引用");
            var gate = EdAct.GetString(controller, "GateReason");
            Assert.That(gate, Does.Contain("Play"), "Play 中非专用活动场景应给出可读原因：" + gate);
            Assert.That(gate, Does.Contain("不是专用 ACT 场景"), gate);
            Assert.That(EdAct.GetBool(controller, "IsPlayDomain"), Is.True, "仍在 Play 域");
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.False, "非专用活动场景时 Play 被门禁拒绝");
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.False, "非专用活动场景时不能选目标（即使对象在专用场景里）");
            Assert.That((bool)EdAct.Call(controller, "SetTarget", workTarget), Is.False, "其他场景对象不能作为目标");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "门禁拒绝不开始轮");
            Assert.That(target.transform.localPosition, Is.EqualTo(initial), "不驱动/不写任何场景对象");
            Assert.That(workTarget.transform.localPosition, Is.EqualTo(new Vector3(9f, 0f, 0f)));

            // 切回专用场景（InitTestScene 运行时副本）：门禁回到「未选目标」，可继续。
            SceneManager.SetActiveScene(_originalActiveScene);
            yield return null;
            EdAct.Call(controller, "SyncDedicatedSceneState");
            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.True);
            Assert.That(EdAct.GetString(controller, "GateReason"), Does.Contain("未选择预览目标"));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);

            // Play 中再次做目标校验：其他场景对象 / Project Prefab 资产仍被拒绝，且不顶掉当前有效目标。
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "SetTarget", workTarget), Is.False, "其他场景对象（非活动专用场景）被拒绝");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(target), "无效赋值不顶掉当前有效目标");
            var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ExistingPrefabAssetPath);
            Assert.That(prefabAsset, Is.Not.Null, "夹具：工程内已有 Prefab 资产 " + ExistingPrefabAssetPath);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", prefabAsset), Is.False, "Project 里的 Prefab 资产仍被拒绝");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(target), "Project Prefab 被拒不顶掉当前有效目标");
            Assert.That((string)EdAct.GetString(controller, "LastActionMessage"), Does.Contain("Prefab").Or.Contain("资产"));

            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            yield return WaitUntil(() => runner.CurrentTime > 0.05f, 5f, "切回后可在真实目标上播放");
            EdAct.Call(controller, "Stop");
            Assert.That(target.transform.localPosition, Is.EqualTo(initial));
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 8. 退出 Play 收口（不真退 Play；调用控制器退出入口）

        [UnityTest]
        public IEnumerator RealPlay_ExitPlay_CleansRoundWithoutSnapshotRestore_RemovesTempRunner_ZeroesTime_NoAutoRestart()
        {
            var initial = new Vector3(1f, 2f, 3f);
            var target = NewTarget("PM_ExitTarget", initial);
            var asset = NewAsset(MoveNode("move", 0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            var controller = NewControllerInPlay();
            EdAct.Call(controller, "SetAsset", asset);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            var serial = EdAct.GetInt(controller, "RoundSerial");
            yield return WaitUntil(() => runner.CurrentTime > 0.15f, 5f, "前置：Play 域本轮已推进");
            EdAct.Call(controller, "EditorUpdate", 0f);
            var evaluated = target.transform.localPosition;
            Assert.That(evaluated.x, Is.GreaterThan(initial.x), "前置：本轮已真实写入目标");

            // 事务型窗口/退出入口最终调用 ExitPlay：不发 RestoreBaseline（Unity 自己回滚运行前场景）。
            Assert.That((bool)EdAct.Call(controller, "ExitPlay", false), Is.True, "退出 Play 收口应被接受");
            Assert.That(EdAct.GetBool(controller, "IsPlayDomain"), Is.False, "退出回到 EditMode 域");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "退出结束 Play 域本轮");
            Assert.That(EdAct.GetBool(controller, "HasBaseline"), Is.False, "退出丢弃 Play 域基线");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f), "退出时间归 0");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.Null, "targetStillValid=false → 清空目标");
            Assert.That(EdAct.GetObject(controller, "Runner"), Is.Null);
            Assert.That(EdAct.EventCount(controller), Is.EqualTo(0), "退出清空 Play 域事件日志");
            Assert.That(target.transform.localPosition, Is.EqualTo(evaluated), "退出不套旧快照还原/不重写目标（由 Unity 回滚）");
            Assert.That((bool)EdAct.Call(controller, "ExitPlay", true), Is.False, "重复/迟到退出幂等空操作");

            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True, "退出后工具临时 ActRunner 已移除");
            Assert.That(target.transform.localPosition, Is.EqualTo(evaluated), "退出后不再有后台 Runner/回调写目标");
            yield return WaitFrames(4);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "退出后不自动重新播放");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(EdAct.GetInt(controller, "RoundSerial"), Is.EqualTo(serial), "退出不开始新轮");

            // targetStillValid=true：同一对象仍存在时保留目标（仍先清理、归零、不套快照）。
            Assert.That((bool)EdAct.Call(controller, "EnterPlay"), Is.True);
            Assert.That((bool)EdAct.Call(controller, "SetTarget", target), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            Assert.That((bool)EdAct.Call(controller, "Play"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            var runner2 = target.GetComponent<ActRunner>();
            Assert.That(runner2, Is.Not.Null);
            yield return WaitUntil(() => runner2.CurrentTime > 0.1f, 5f, "第二轮 Play 域本轮推进");
            var evaluated2 = target.transform.localPosition;
            Assert.That((bool)EdAct.Call(controller, "ExitPlay", true), Is.True);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(target), "退出时目标仍是同一对象 → 保留目标引用");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);
            Assert.That(target.transform.localPosition, Is.EqualTo(evaluated2), "退出不套快照还原（目标停留在退出前画面，由 Unity 回滚）");
            yield return WaitFrames(3);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(target.transform.localPosition, Is.EqualTo(evaluated2), "退出后无后台写入");
            _disposedController = true;
        }

        // ------------------------------------------------------------------ 9. 跨域目标身份（EditMode IPrebuildSetup 保存 GID → Play 域解析）

        [UnityTest]
        public IEnumerator CrossDomainIdentity_PrePlaySavedGid_ResolvesToSameRuntimeObject_AndRejectsSameNameImpostorOrMissing()
        {
            Assert.That(EdAct.TryResolve(_identityGid, _identityScenePath, out var resolved, out var reason), Is.True,
                "进入 Play（真实域重载）后，进入前保存的 GID 应解析到同一对象：" + reason);
            Assert.That(resolved, Is.Not.Null);
            Assert.That(resolved.name, Is.EqualTo(SessionIdentityName));
            Assert.That(resolved.scene.IsValid() && resolved.scene.isLoaded, Is.True);
            Assert.That(resolved.scene.path, Is.EqualTo(_identityScenePath), "解析到的对象属于原专用场景");
            Assert.That(resolved, Is.SameAs(_identityTarget), "解析到的就是 InitTestScene 运行时副本里的同一个对象");
            Assert.That(EditorUtility.IsPersistent(resolved), Is.False);
            Assert.That(EdAct.TryCapture(resolved, out var reCaptured), Is.True);
            Assert.That(reCaptured, Is.EqualTo(_identityGid), "Play 域运行时副本 GID round-trip 与进入前一致（不是裸实例 ID/名字）");

            // 同名同位置的新实例（不同 GID）：旧 GID 仍解析到原对象，不冒充。
            var impostor = NewTarget(SessionIdentityName, resolved.transform.localPosition);
            Assert.That(EdAct.TryCapture(impostor, out var impostorGid), Is.True, "Play 域新建对象也可捕获 GID");
            Assert.That(impostorGid, Is.Not.EqualTo(_identityGid), "同名新实例有不同 GID");
            Assert.That(EdAct.TryResolve(_identityGid, _identityScenePath, out var resolvedAgain, out _), Is.True);
            Assert.That(resolvedAgain, Is.SameAs(resolved), "旧 GID 仍解析到原对象，不被同名新实例冒充");
            Assert.That(resolvedAgain, Is.Not.SameAs(impostor));

            // 运行期新建并于 Play 中删除的对象：其旧 GID 不再解析（清空，不留悬空）。
            var transient = NewTarget("PM_TransientIdentity", new Vector3(-5f, 0f, 0f));
            Assert.That(EdAct.TryCapture(transient, out var transientGid), Is.True);
            Object.Destroy(transient);
            yield return null;
            yield return null;
            Assert.That(EdAct.TryResolve(transientGid, _identityScenePath, out var gone, out var goneReason), Is.False,
                "对象已销毁后旧 GID 不得再解析：" + goneReason);
            Assert.That(gone, Is.Null);

            // 坏串 / 全零 GID / 错误场景路径一律拒绝。
            Assert.That(EdAct.TryResolve("not-a-global-object-id", _identityScenePath, out var bad1, out _), Is.False);
            Assert.That(bad1, Is.Null);
            Assert.That(EdAct.TryResolve(new GlobalObjectId().ToString(), _identityScenePath, out var bad2, out _), Is.False, "全零 GID 拒绝");
            Assert.That(bad2, Is.Null);
            Assert.That(EdAct.TryResolve(string.Empty, _identityScenePath, out var bad3, out _), Is.False);
            Assert.That(bad3, Is.Null);
            Assert.That(EdAct.TryResolve(_identityGid, "Assets/SomeOtherScene.unity", out var bad4, out var wrongPathReason), Is.False,
                "GID 所属场景路径与专用场景路径不符时拒绝");
            Assert.That(bad4, Is.Null);
            Assert.That(wrongPathReason, Is.Not.Null.And.Not.Empty);
        }

        // ------------------------------------------------------------------ 10. Play 域真实窗口 UI：目标字段/控件/播放/停止（不点退出按钮）

        [UnityTest]
        public IEnumerator RealPlay_Window_ShowsExitButton_ControlsUsable_SelectAndPlayThroughRealControls_StopRestores()
        {
            var target = NewTarget("PM_WindowTarget", new Vector3(1f, 0f, 0f));
            // 窗口 Session 按 SessionState 路径打开 IPrebuildSetup 预建的盘上 Act 资产（0..0.5 0→4 + 事件 pm-saved-hit）。

            yield return OpenWindowInPlay(openAssetFromSession: true);
            var controller = EdAct.Field<object>(_window, "_preview");
            Assert.That(controller, Is.Not.Null);
            Assert.That(EdAct.GetBool(controller, "IsPlayDomain"), Is.True, "Play 中打开窗口应由 OnEnable 接管进入 Play 域");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "进入 Play 域/打开窗口不自动播放");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(EdAct.GetObject(controller, "Runner"), Is.Null, "进入 Play 域不预挂 Runner");
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var playButton = (Button)FindByName(root, "ActPreviewPlayButton");
            var pauseButton = (Button)FindByName(root, "ActPreviewPauseButton");
            var stopButton = (Button)FindByName(root, "ActPreviewStopButton");
            var playModeButton = (Button)FindByName(root, "ActPreviewPlayModeButton");
            Assert.That(playModeButton, Is.Not.Null);
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"), "Play 中窗口按钮变为退出入口");
            Assert.That(playModeButton.enabledSelf, Is.True, "Play 中退出按钮可用");
            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.True, "活动场景是注入的专用场景");
            Assert.That(field.enabledSelf, Is.True, "Play 且活动专用场景时目标字段可用");
            Assert.That(field.value, Is.Null, "进 Play 不自动选目标（无 handoff）");
            Assert.That(playButton.enabledSelf, Is.False, "未选目标时播放禁用");
            Assert.That(pauseButton.enabledSelf, Is.False);
            Assert.That(stopButton.enabledSelf, Is.False);

            // 真实原生 ObjectField 赋值 → 目标进入控制器（在 Play 域再次校验）。
            field.value = target;
            yield return WaitFrames(3);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(target), "Play 域窗口目标字段可选中真实对象：" + EdAct.GetString(controller, "LastActionMessage"));
            Assert.That(playButton.enabledSelf, Is.True, "选中目标后窗口播放可用");

            // 真实指针点击窗口播放：真实 Runner 在目标自身运行（不克隆）。
            Click(playButton);
            yield return WaitFrames(2);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True, "真实点击窗口播放开始 Play 域本轮：" + EdAct.GetString(controller, "LastActionMessage"));
            var runner = target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null, "点击窗口播放后在选中的真实目标本身上挂载 Runner");
            Assert.That(runner.AutoUpdate, Is.True);
            Assert.That(runner.EditModePreviewGate, Is.False);

            yield return WaitUntil(() => runner.CurrentTime > 0.12f, 6f, "窗口打开的 Play 域应有真实 PlayerLoop 推进：" + Describe(controller, runner, target));
            // 窗口 EditorApplication.update 时钟只同步读数（同一域同一控制器，无双驱动：runner 时间跟真实经过时间一致）。
            var syncedTime = runner.CurrentTime;
            EdAct.CallNoThrow(_window, "OnEditorUpdate");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(syncedTime).Within(1e-2f), "窗口时钟只读同步真实 Runner 时间");
            Assert.That(runner.CurrentTime, Is.LessThan(syncedTime + 0.2f), "窗口时钟不手动 Tick 造成双驱动（时间不跳变）");
            Assert.That(target.transform.localPosition.x, Is.Not.EqualTo(1f), "真实目标被驱动，不是克隆");

            Click(stopButton);
            yield return WaitFrames(3);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "真实点击停止结束本轮");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)), "窗口停止还原目标根基线");
            yield return WaitFrames(2);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"), "停止不等于退出 Play，按钮仍是退出入口");

            // 不点击退出按钮（会中止 UTF PlayMode 运行）；用控制器域收口接缝退出后关窗口。
            Assert.That((bool)EdAct.Call(controller, "ExitPlay", false), Is.True);
            _disposedController = true;
            yield return WaitFrames(2);
        }

        [UnityTest]
        public IEnumerator RealPlay_Window_NonDedicatedActiveScene_DisablesControlsWithReason_AndTargetRejectionRollsBack()
        {
            yield return OpenWindowInPlay(openAssetFromSession: true);
            var controller = EdAct.Field<object>(_window, "_preview");
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var playButton = (Button)FindByName(root, "ActPreviewPlayButton");
            var stopButton = (Button)FindByName(root, "ActPreviewStopButton");
            var loopToggle = (Toggle)FindByName(root, "ActPreviewLoopToggle");
            var speedField = (FloatField)FindByName(root, "ActPreviewSpeedField");
            var status = (Label)FindByName(root, "ActPreviewStatusLabel");
            var playModeButton = (Button)FindByName(root, "ActPreviewPlayModeButton");
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"));
            Assert.That(playModeButton.enabledSelf, Is.True);
            Assert.That(field.enabledSelf, Is.True, "活动专用场景（无目标）时目标字段可用");

            // 切到运行期工作场景：窗口不驱动任何对象，控件不可用 + 可读原因。
            var workScene = SceneManager.CreateScene("Act10PM_WindowWorkScene");
            _createdScenes.Add(workScene);
            var workTarget = new GameObject("PM_WindowOtherTarget");
            SceneManager.MoveGameObjectToScene(workTarget, workScene);
            workTarget.transform.localPosition = new Vector3(7f, 0f, 0f);
            _owned.Add(workTarget);
            SceneManager.SetActiveScene(workScene);
            yield return null;
            EdAct.CallNoThrow(_window, "SyncPreviewDedicatedSceneState");
            EdAct.CallNoThrow(_window, "RefreshPreviewControls");
            yield return null;

            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.False);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.Null, "切离专用场景清空目标");
            Assert.That(field.enabledSelf, Is.False, "非活动专用场景时目标字段禁用");
            Assert.That(playButton.enabledSelf, Is.False, "非活动专用场景时播放禁用");
            Assert.That(stopButton.enabledSelf, Is.False);
            Assert.That(loopToggle.enabledSelf, Is.False);
            Assert.That(speedField.enabledSelf, Is.False);
            Assert.That(status.text, Does.Contain("不是专用 ACT 场景"), "活动场景非专用时给出可读原因：" + status.text);
            Assert.That(playModeButton.enabledSelf, Is.True, "Play 中退出按钮仍始终可达");
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False);
            Assert.That(workTarget.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)));

            // 切回专用场景：控件重新可用；未选目标不能播放；状态说明未选目标。
            SceneManager.SetActiveScene(_originalActiveScene);
            yield return null;
            EdAct.CallNoThrow(_window, "SyncPreviewDedicatedSceneState");
            EdAct.CallNoThrow(_window, "RefreshPreviewControls");
            yield return null;
            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.True);
            Assert.That(field.enabledSelf, Is.True);
            Assert.That(playButton.enabledSelf, Is.False, "未选目标不能播放");
            Assert.That(status.text, Does.Contain("未选择预览目标"), "切回后给出未选目标提示：" + status.text);

            // Play 域中把其他场景对象拖入目标字段：拒绝、回滚显示、保留原有有效目标，不开始轮/不写对象。
            var validTarget = NewTarget("PM_WindowValidTarget", new Vector3(1f, 0f, 0f));
            field.value = validTarget;
            yield return WaitFrames(3);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(validTarget), EdAct.GetString(controller, "LastActionMessage"));
            field.value = workTarget;
            yield return WaitFrames(3);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(validTarget), "Play 域无效目标赋值不得顶掉当前有效目标");
            Assert.That(field.value, Is.SameAs(validTarget), "目标字段显示回滚到原有有效目标");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("无法选择预览目标"), "应给出拒绝原因：" + feedback.text);
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "无效赋值不开始轮");
            Assert.That(validTarget.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));
            Assert.That(workTarget.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)));

            Assert.That((bool)EdAct.Call(controller, "ExitPlay", false), Is.True);
            _disposedController = true;
            yield return WaitFrames(2);
        }

        [UnityTest]
        public IEnumerator RealPlay_Window_EntryHandoffGid_RestoresSameTargetOnPlayOpen_AndRejectsImpostorGid()
        {
            // 模拟「窗口按钮进入 Play 前捕获 GID 写 SessionState」：进入 Play 后新窗口 OnEnable 应按 GID 解析同一对象并保留，
            // 不自动播放。先做命中（保存的 InitTestScene 对象 GID → 运行时副本同一对象）。
            SessionState.SetString(WindowAssetKey, _savedAssetPath);
            SessionState.SetString(SavedGidKey, _identityGid);
            SessionState.SetString(SavedScenePathKey, _identityScenePath);
            yield return OpenWindowInPlay(openAssetFromSession: false);
            var controller = EdAct.Field<object>(_window, "_preview");
            yield return WaitFrames(3);

            Assert.That(EdAct.GetBool(controller, "IsPlayDomain"), Is.True);
            Assert.That(EdAct.GetObject(controller, "Asset"), Is.SameAs(_savedAsset), "窗口应从 SessionState 恢复当前 Act 并同步给 Play 域控制器");
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(_identityTarget),
                "进入 Play 后按 GID 解析到重载后的同一对象 → 保留选择：" + EdAct.GetString(controller, "LastActionMessage"));
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.False, "保留目标不等于自动播放");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            Assert.That(_identityTarget.GetComponent<ActRunner>() == null, Is.True, "进入 Play 后未点播放不挂 Runner");
            Assert.That(EdAct.GetBool(controller, "IsDedicatedSceneActive"), Is.True);
            Assert.That(SessionState.GetString(SavedGidKey, string.Empty), Is.Empty, "entry handoff 消费后清空");
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            Assert.That(field.value, Is.SameAs(_identityTarget), "目标字段显示被保留的同一对象");
            Assert.That(field.enabledSelf, Is.True);
            var playButton = (Button)FindByName(root, "ActPreviewPlayButton");
            Assert.That(playButton.enabledSelf, Is.True, "保留目标且有 Act 后窗口播放可用");
            var playModeButton = (Button)FindByName(root, "ActPreviewPlayModeButton");
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"));

            // 真实点窗口播放 → 在保留的真实对象上运行（进入 Play 不等于已播放，点播放才开始）。
            var startPos = _identityTarget.transform.localPosition;
            Click(playButton);
            yield return WaitFrames(2);
            var runner = _identityTarget.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null, "点窗口播放后临时 Runner 挂在保留的真实目标上");
            Assert.That(EdAct.GetBool(controller, "IsRoundOpen"), Is.True, EdAct.GetString(controller, "LastActionMessage"));
            yield return WaitUntil(() => runner.CurrentTime > 0.12f, 6f, "保留目标上真实 PlayerLoop 推进：" + Describe(controller, runner, _identityTarget));
            Assert.That(_identityTarget.transform.localPosition, Is.Not.EqualTo(startPos), "保留的真实目标被真实 Runner 驱动");
            var stopButton = (Button)FindByName(root, "ActPreviewStopButton");
            Click(stopButton);
            yield return WaitFrames(3);
            Assert.That(_identityTarget.transform.localPosition, Is.EqualTo(startPos), "窗口停止还原保留目标的轮初基线");
            Assert.That(EdAct.GetFloat(controller, "Time"), Is.EqualTo(0f));
            yield return WaitFrames(2);
            Assert.That(_identityTarget.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(EdAct.GetObject(controller, "Target"), Is.SameAs(_identityTarget), "停止保留目标");

            Assert.That((bool)EdAct.Call(controller, "ExitPlay", false), Is.True);
            _disposedController = true;
            yield return WaitFrames(2);

            // 不匹配：handoff GID 指向已不存在的对象（同名新实例不得冒充）→ 进入 Play 后目标为空，不绑定错对象。
            var missingGid = "GlobalObjectId_V1-2-" + new string('0', 32) + "-123456-0";
            SessionState.SetString(SavedGidKey, missingGid);
            SessionState.SetString(SavedScenePathKey, _identityScenePath);
            // 同名同位置的新实例在 Play 中存在（旧 GID 已失效）。
            var impostor = NewTarget(SessionIdentityName, new Vector3(3f, 0f, 0f));
            yield return OpenWindowInPlay(openAssetFromSession: false);
            var controller2 = EdAct.Field<object>(_window, "_preview");
            yield return WaitFrames(3);
            Assert.That(EdAct.GetBool(controller2, "IsPlayDomain"), Is.True);
            Assert.That(EdAct.GetObject(controller2, "Target"), Is.Null, "不存在的 GID 不得绑定到同名同位置新实例，进入 Play 后目标为空");
            Assert.That(EdAct.GetBool(controller2, "IsRoundOpen"), Is.False);
            Assert.That(impostor.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(SessionState.GetString(SavedGidKey, string.Empty), Is.Empty);
            Assert.That((bool)EdAct.Call(controller2, "ExitPlay", false), Is.True);
            _disposedController = true;
            yield return WaitFrames(2);
        }

        // ------------------------------------------------------------------ 11. 临时 Runner 默认加载器入口（迁出自旧宿主）

        [UnityTest]
        public IEnumerator DefaultLoaderEntry_SpawnAndRelease_IsBalancedAndDoesNotThrow()
        {
            IAssetLoader loader = null;
            Assert.DoesNotThrow(() => loader = EdAct.SpawnDefaultLoader());
            Assert.That(loader, Is.Not.Null, "默认入口必须返回可用加载器（池未初始化时创建 AssetUtils 的 Editor fallback 池）");
            Assert.That(loader.spawned, Is.True, "返回的加载器应已初始化（spawned=true）");
            Assert.DoesNotThrow(() => EdAct.ReleaseDefaultLoader(loader));
            Assert.That(loader.spawned, Is.False, "归还后加载器已回到池中（spawned=false）");
            Assert.DoesNotThrow(() => EdAct.ReleaseDefaultLoader(null), "释放 null 安全");
            yield return null;
        }

        // ------------------------------------------------------------------ window helpers

        private static void CloseExistingWindows()
        {
            var existing = Resources.FindObjectsOfTypeAll(EdAct.WindowType);
            for (var i = 0; i < existing.Length; i++)
            {
                var win = existing[i] as EditorWindow;
                if (win != null)
                {
                    try
                    {
                        win.Close();
                    }
                    catch (Exception)
                    {
                        // 尽力关闭旧窗口。
                    }
                }
            }
        }

        private IEnumerator OpenWindowInPlay(bool openAssetFromSession)
        {
            CloseExistingWindows();
            if (openAssetFromSession)
            {
                SessionState.SetString(WindowAssetKey, _savedAssetPath);
            }

            _window = EditorWindow.GetWindow(EdAct.WindowType);
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();
            var pos = _window.position;
            _window.position = new Rect(pos.x, pos.y, 1283f, 800f);

            VisualElement root = null;
            for (var i = 0; i < 400; i++)
            {
                root = _window.rootVisualElement;
                if (root != null && root.panel != null &&
                    FindByName(root, "ActPreviewTargetField") != null &&
                    FindByName(root, "ActPreviewPlayButton") != null &&
                    FindByName(root, "ActPreviewPlayModeButton") != null)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(root, Is.Not.Null, "Play 域窗口 rootVisualElement 为空");
            Assert.That(root.panel, Is.Not.Null, "Play 域窗口 UI 未挂到面板（ShowTab 失败？）");
            yield return WaitFrames(8);
        }

        private static void SendDown(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerDownEvent), 0, x, y));
        }

        private static void SendUp(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerUpEvent), 0, x, y));
        }

        private static EventBase NewPointerEvent(Type eventType, int button, float x, float y)
        {
            var evt = (EventBase)Activator.CreateInstance(eventType);
            var pbase = eventType;
            while (pbase != null && !(pbase.IsGenericType && pbase.GetGenericTypeDefinition().Name == "PointerEventBase`1"))
            {
                pbase = pbase.BaseType;
            }

            Assert.That(pbase, Is.Not.Null, "no PointerEventBase ancestor for " + eventType.Name);
            pbase.GetProperty("pointerId").SetValue(evt, PointerId, null);
            pbase.GetProperty("button").SetValue(evt, button, null);
            pbase.GetProperty("position").SetValue(evt, new Vector3(x, y, 0f), null);
            return evt;
        }

        /// <summary>真实 UI Toolkit 指针 down → up（worldBound 中心），走控件真实 Clickable/处理器路径。</summary>
        private static void Click(VisualElement target)
        {
            Assert.That(target, Is.Not.Null, "Click: target is null");
            Assert.That(target.panel, Is.Not.Null, "Click: target not in a panel");
            var center = target.worldBound.center;
            SendDown(target, center.x, center.y);
            SendUp(target, center.x, center.y);
        }

        private static VisualElement FindByName(VisualElement root, string name)
        {
            if (root == null)
            {
                return null;
            }

            if (root.name == name)
            {
                return root;
            }

            var children = root.Children();
            for (var i = 0; i < children.Count(); i++)
            {
                var nested = FindByName(children.ElementAt(i), name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        // ------------------------------------------------------------------ reflection bridge to UFlow.Editor

        /// <summary>
        /// PlayMode 测试 asmdef 不能引用 Editor-only 的 <c>UFlow.Editor</c>（Unity 禁止全平台 asmdef 引用 Editor 程序集，且 Editor-only
        /// 会被 UTF 归为 EditMode）——按接口约定集中在这里用反射触达编辑器侧公开入口（控制器/身份 helper/路径注入/窗口私有字段），
        /// 不为了测试给产品加后门；仅测试辅助。
        /// </summary>
        private static class EdAct
        {
            private static readonly Assembly Asm = Assembly.Load("UFlow.Editor");
            private static readonly Type ControllerType = Asm.GetType("PowerCellStudio.Editor.Act.ActPreviewController", true);
            private static readonly Type SceneServiceType = Asm.GetType("PowerCellStudio.Editor.Act.ActPreviewSceneService", true);
            private static readonly Type IdentityType = Asm.GetType("PowerCellStudio.Editor.Act.ActPreviewPlayIdentity", true);
            private static readonly Type LoaderType = Asm.GetType("PowerCellStudio.Editor.Act.ActPreviewDefaultLoader", true);
            public static readonly Type WindowType = Asm.GetType("PowerCellStudio.Editor.Act.ActEditorWindow", true);

            private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            public static object NewController()
            {
                return Activator.CreateInstance(ControllerType);
            }

            public static object Call(object instance, string name, params object[] args)
            {
                Assert.That(instance, Is.Not.Null, "Call(" + name + "): instance is null");
                var method = FindMethod(instance.GetType(), name, args.Length);
                Assert.That(method, Is.Not.Null, "method not found: " + instance.GetType().Name + "." + name);
                try
                {
                    return method.Invoke(instance, args);
                }
                catch (TargetInvocationException exception)
                {
                    throw new AssertionException("调用 " + name + " 抛出异常：" + exception.InnerException);
                }
            }

            public static object CallNoThrow(object instance, string name, params object[] args)
            {
                if (instance == null)
                {
                    return null;
                }

                var method = FindMethod(instance.GetType(), name, args.Length);
                if (method == null)
                {
                    return null;
                }

                return method.Invoke(instance, args);
            }

            private static MethodInfo FindMethod(Type type, string name, int argCount)
            {
                var methods = type.GetMethods(InstanceFlags | StaticFlags);
                for (var i = 0; i < methods.Length; i++)
                {
                    var m = methods[i];
                    if (m.Name != name)
                    {
                        continue;
                    }

                    if (m.GetParameters().Length == argCount)
                    {
                        return m;
                    }
                }

                return null;
            }

            public static T Field<T>(object instance, string name)
            {
                var field = instance.GetType().GetField(name, InstanceFlags);
                Assert.That(field, Is.Not.Null, "field not found: " + name + " on " + instance.GetType().Name);
                return (T)field.GetValue(instance);
            }

            public static T Get<T>(object instance, string property)
            {
                var prop = instance.GetType().GetProperty(property, InstanceFlags);
                Assert.That(prop, Is.Not.Null, "property not found: " + property + " on " + instance.GetType().Name);
                return (T)prop.GetValue(instance, null);
            }

            public static bool GetBool(object instance, string property) => Get<bool>(instance, property);
            public static int GetInt(object instance, string property) => Get<int>(instance, property);
            public static float GetFloat(object instance, string property) => Get<float>(instance, property);
            public static string GetString(object instance, string property) => Get<object>(instance, property) == null ? null : Get<object>(instance, property).ToString();
            public static object GetObject(object instance, string property) => Get<object>(instance, property);

            public static int EventCount(object controller)
            {
                var events = GetObject(controller, "Events");
                var countProp = events.GetType().GetProperty("Count", InstanceFlags);
                Assert.That(countProp, Is.Not.Null, "Events.Count not found");
                return Convert.ToInt32(countProp.GetValue(events, null));
            }

            public static List<string> EventKeys(object controller)
            {
                var keys = new List<string>();
                var events = GetObject(controller, "Events") as System.Collections.IEnumerable;
                if (events == null)
                {
                    return keys;
                }

                foreach (var entry in events)
                {
                    if (entry == null)
                    {
                        continue;
                    }

                    var keyProp = entry.GetType().GetProperty("Key", InstanceFlags);
                    if (keyProp != null)
                    {
                        keys.Add(keyProp.GetValue(entry, null) as string);
                    }
                }

                return keys;
            }

            public static void SetOverride(string scenePath)
            {
                var method = SceneServiceType.GetMethod("SetDedicatedScenePathOverrideForTests", StaticFlags);
                Assert.That(method, Is.Not.Null, "ActPreviewSceneService.SetDedicatedScenePathOverrideForTests not found");
                method.Invoke(null, new object[] { scenePath });
            }

            public static void ClearOverride()
            {
                var method = SceneServiceType.GetMethod("ClearDedicatedScenePathOverrideForTests", StaticFlags);
                if (method != null)
                {
                    method.Invoke(null, null);
                }
            }

            public static bool TryResolve(string gid, string scenePath, out GameObject target, out string reason)
            {
                var method = IdentityType.GetMethod("TryResolve", StaticFlags);
                Assert.That(method, Is.Not.Null, "ActPreviewPlayIdentity.TryResolve not found");
                var args = new object[] { gid, scenePath, null, null };
                var ok = (bool)method.Invoke(null, args);
                target = args[2] as GameObject;
                reason = args[3] as string;
                return ok;
            }

            public static bool TryCapture(GameObject target, out string gid)
            {
                var method = IdentityType.GetMethod("TryCapture", StaticFlags);
                Assert.That(method, Is.Not.Null, "ActPreviewPlayIdentity.TryCapture not found");
                var args = new object[] { target, null };
                var ok = (bool)method.Invoke(null, args);
                gid = args[1] as string;
                return ok;
            }

            public static IAssetLoader SpawnDefaultLoader()
            {
                var method = LoaderType.GetMethod("Spawn", StaticFlags);
                Assert.That(method, Is.Not.Null, "ActPreviewDefaultLoader.Spawn not found");
                return method.Invoke(null, null) as IAssetLoader;
            }

            public static void ReleaseDefaultLoader(IAssetLoader loader)
            {
                var method = LoaderType.GetMethod("Release", StaticFlags);
                Assert.That(method, Is.Not.Null, "ActPreviewDefaultLoader.Release not found");
                method.Invoke(null, new object[] { loader });
            }
        }
    }
}
#endif
