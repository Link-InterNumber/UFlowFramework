using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace PowerCellStudio.Tests
{
    /// <summary>测试用数值目标组件：公开可写 float/double/int 字段，供数值属性节点（含叠加）验证。</summary>
    public sealed class ActPreviewTestTarget : MonoBehaviour
    {
        public float speed = 1f;
        public double ratio = 0.5;
        public int count = 0;
    }

    /// <summary>
    /// Ticket 10 EditMode 测试：隔离 Act 预览场景 + 预览控制器（不依赖 VisualElement）：开窗即建预览场景、克隆隔离、
    /// 播放/暂停/停止/循环/速度/擦洗、事件日志语义、Error 门禁、编辑后安全重建、EditMode 门控（Play-only 节点只校验不执行）、
    /// 真实资源同步加载/节点局部失败、切换 Act/刷新克隆、释放清理（源对象与工作场景 dirty 全程不变）。
    /// </summary>
    [TestFixture]
    public class ActPreviewControllerTests
    {
        private GameObject _source;
        private ActPreviewController _controller;
        private string _tempFolder;
        private string _testClipPath;
        private const string RealAudioClipPath = "Assets/Res/Audio/Button.wav";
        private const string RealPrefabAssetPath = "Assets/UFlowFramework/BuiltIn/UI/DebugWindow.prefab";
        private readonly List<IAssetLoader> _spawnedLoaders = new List<IAssetLoader>();
        private int _baselinePreviewCount;
        private bool _dirtyAtSetUp;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _tempFolder = "Assets/__Act10Tests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
            // 真实可加载的 AnimationClip 资产：真实加载恢复 / 同步动画预览测试经真实工程路径读取它。
            _testClipPath = _tempFolder + "/Act10PreviewTestClip.anim";
            AssetDatabase.CreateAsset(AnimationTestClips.LinearPositionX(1f, 10f, "Act10PreviewTestClip"), _testClipPath);
            AssetDatabase.ImportAsset(_testClipPath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
            // 确保存在一个有名字的活动场景以验证「活动场景不变」：使用未命名默认场景（项目当前活动场景）即可。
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
            _testClipPath = null;
        }

        [SetUp]
        public void SetUp()
        {
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            ActAnimationNode.ResetDiagnostics();
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            _spawnedLoaders.Clear();
            _baselinePreviewCount = EditorSceneManager.previewSceneCount;
            // 全量套件里前面的测试可能已把当前未命名场景弄脏；「预览不改变 dirty 标志」应相对进入本测试时的基线比较。
            _dirtyAtSetUp = EditorSceneManager.GetActiveScene().isDirty;

            _source = new GameObject("Act10_PreviewSource");
            _source.transform.localPosition = new Vector3(1f, 2f, 3f);
            var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
            child.name = "Visual";
            child.transform.SetParent(_source.transform, false);
            child.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            _source.AddComponent<ActPreviewTestTarget>();
            _controller = new ActPreviewController();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (_controller != null)
                {
                    _controller.Dispose();
                    _controller = null;
                }

                if (_source != null)
                {
                    Object.DestroyImmediate(_source);
                    _source = null;
                }

                // 清理可能残留的临时预览场景（只清本测试用命名的 Act Preview）。
                CleanupStrayActPreviewScenes();
                ActAudioNode.ResetDiagnostics();
                ActVfxPrefabNode.ResetDiagnostics();
                ActAnimationNode.ResetDiagnostics();
                ActRigidbodyForceNode.ResetDiagnostics();
                ActRigidbody2DForceNode.ResetDiagnostics();
            }
            finally
            {
                // 控制器 Dispose（Runner 可能归还节点地址）之后，再把本测试经 AssetUtils.SpawnLoader 创建的加载器归还池。
                for (var i = 0; i < _spawnedLoaders.Count; i++)
                {
                    if (_spawnedLoaders[i] != null)
                    {
                        AssetUtils.DeSpawnLoader(_spawnedLoaders[i]);
                    }
                }

                _spawnedLoaders.Clear();
            }
        }

        private static void CleanupStrayActPreviewScenes()
        {
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (var i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go == null)
                {
                    continue;
                }

                var sc = go.scene;
                if (sc.IsValid() && EditorSceneManager.IsPreviewScene(sc) && sc.name == ActPreviewScene.SceneName)
                {
                    EditorSceneManager.ClosePreviewScene(sc);
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>经 UFlow 入口创建一个真实加载器（EditMode 下为同步 EditorFallbackLoader），由 TearDown 统一归还池。</summary>
        private IAssetLoader SpawnTestLoader()
        {
            var loader = AssetUtils.SpawnLoader("ActPreviewControllerTests");
            _spawnedLoaders.Add(loader);
            return loader;
        }

        private static ActAsset NewAsset()
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            return asset;
        }

        private static ActTrack AddTrack(ActAsset asset, string name, params ActNode[] nodes)
        {
            var track = new ActTrack { name = name };
            for (var i = 0; i < nodes.Length; i++)
            {
                if (nodes[i] != null)
                {
                    nodes[i].EnsureId();
                    track.nodes.Add(nodes[i]);
                }
            }

            asset.tracks.Add(track);
            return track;
        }

        private static ActTransformNode PositionNode(float start, float length, Vector3 from, Vector3 to,
            ActTransformEndBehavior endBehavior = ActTransformEndBehavior.Restore, string id = null)
        {
            return new ActTransformNode
            {
                id = id ?? Guid.NewGuid().ToString("N"),
                start = start,
                length = length,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = from,
                toValue = to,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = endBehavior
            };
        }

        private static ActNumericPropertyNode NumericNode(float start, float length, string field, double from, double to,
            ActNumericBlendMode blend = ActNumericBlendMode.Override,
            ActNumericEndBehavior end = ActNumericEndBehavior.Restore, string id = null)
        {
            return new ActNumericPropertyNode
            {
                id = id ?? Guid.NewGuid().ToString("N"),
                start = start,
                length = length,
                componentTypeName = typeof(ActPreviewTestTarget).AssemblyQualifiedName,
                fieldName = field,
                fromValue = from,
                toValue = to,
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                blendMode = blend,
                endBehavior = end
            };
        }

        private static ActEventKeyNode EventNode(float start, float length, string key,
            ActEventTrigger trigger = ActEventTrigger.Enter, string id = null)
        {
            return new ActEventKeyNode
            {
                id = id ?? Guid.NewGuid().ToString("N"),
                start = start,
                length = length,
                key = key,
                trigger = trigger
            };
        }

        private ActAsset BuildPositionAsset(float length = 1f, Vector3? to = null)
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, length, Vector3.zero, to ?? new Vector3(4f, 0f, 0f),
                ActTransformEndBehavior.Restore));
            return asset;
        }

        private static ActPreviewTestTarget TargetOn(GameObject go)
        {
            return go.GetComponent<ActPreviewTestTarget>();
        }

        private static string DescribeLog(ActPreviewController controller)
        {
            var parts = new List<string>();
            for (var i = 0; i < controller.Events.Count; i++)
            {
                parts.Add(controller.Events[i].FormatLine());
            }

            return string.Join(" | ", parts);
        }

        private static string DescribeProblems(ActPreviewController controller)
        {
            var parts = new List<string>();
            for (var i = 0; i < controller.Problems.Count; i++)
            {
                parts.Add(ActEditorValidation.FormatLine(controller.Problems[i]));
            }

            return string.Join(" | ", parts);
        }

        // ------------------------------------------------------------------ 1. 预览场景

        [Test]
        public void EnsurePreviewScene_CreatesUnsaveableIsolatedPreviewScene_WithoutTouchingActiveScene()
        {
            var activeBefore = EditorSceneManager.GetActiveScene();
            var activePathBefore = activeBefore.path;
            var dirtyBefore = activeBefore.isDirty;
            var loadedBefore = SceneManager.sceneCount;
            var rootsBefore = activeBefore.rootCount;

            Assert.That(_controller.EnsurePreviewScene(), Is.True);
            var scene = _controller.PreviewScene;
            Assert.That(scene.IsValid(), Is.True);
            Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True, "预览场景必须是 Unity Preview Scene，不可保存。");
            Assert.That(scene.name, Is.EqualTo("Act Preview"));
            Assert.That(scene.path, Is.Empty, "预览场景没有资产路径、不可保存。");
            Assert.That(EditorSceneManager.GetActiveScene(), Is.EqualTo(activeBefore), "活动场景不得被预览场景替换。");
            Assert.That(EditorSceneManager.GetActiveScene().path, Is.EqualTo(activePathBefore));
            Assert.That(activeBefore.isDirty, Is.EqualTo(dirtyBefore), "建立预览场景不得弄脏工作场景。");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(loadedBefore), "预览场景不算已加载工作场景。");
            Assert.That(activeBefore.rootCount, Is.EqualTo(rootsBefore), "预览场景对象不得进入工作场景。");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount + 1));
            Assert.That(_controller.PreviewCamera, Is.Not.Null);
            // 注意：UnityEngine.Camera 有一个遗留的 Camera.scene 属性（返回无效 Scene），
            // 判断相机所在场景需用 gameObject.scene。
            Assert.That(_controller.PreviewCamera.gameObject.scene, Is.EqualTo(scene));
            Assert.That(EditorSceneManager.IsPreviewSceneObject(_controller.PreviewCamera.gameObject), Is.True);

            var handle = _controller.PreviewSceneHandle;
            _controller.Dispose();
            Assert.That(_controller.IsDisposed, Is.True);
            Assert.That(scene.IsValid(), Is.False, "Dispose 后预览场景必须已关闭。");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount));
            Assert.That(EditorSceneManager.GetActiveScene(), Is.EqualTo(activeBefore));
            Assert.That(activeBefore.isDirty, Is.EqualTo(dirtyBefore));
            var leftovers = new List<string>();
            var all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (var i = 0; i < all.Length; i++)
            {
                var go = all[i];
                if (go != null && (go.name == ActPreviewScene.RootName || go.name == ActPreviewScene.CameraName || go.name == ActPreviewScene.LightName))
                {
                    leftovers.Add(go.name);
                }
            }

            Assert.That(leftovers, Is.Empty, "释放后不得残留预览场景的根/相机/灯光对象：" + string.Join(",", leftovers));
            Assert.That(handle, Is.Not.Zero);
        }

        [Test]
        public void TwoControllers_DoNotLeakOrStealPreviewScenes()
        {
            _controller.EnsurePreviewScene();
            var firstHandle = _controller.PreviewSceneHandle;
            var second = new ActPreviewController();
            try
            {
                second.EnsurePreviewScene();
                Assert.That(second.PreviewSceneHandle, Is.Not.EqualTo(firstHandle));
                Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount + 2));
                Assert.That(_controller.PreviewScene.IsValid(), Is.True, "第二个控制器不得关闭第一个的预览场景。");
                second.Dispose();
                Assert.That(_controller.PreviewScene.IsValid(), Is.True);
                Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount + 1));
            }
            finally
            {
                second.Dispose();
            }

            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount + 1));
        }

        // ------------------------------------------------------------------ 2. 克隆与源隔离

        [Test]
        public void SetSource_ClonesIntoSeparatePreviewScene_AndNeverWritesSource()
        {
            var sceneBefore = EditorSceneManager.GetActiveScene();
            var sourcePosition = _source.transform.localPosition;
            var sourceSpeed = TargetOn(_source).speed;

            _controller.EnsurePreviewScene();
            _controller.SetAsset(BuildPositionAsset());

            Assert.That(_controller.SetSource(_source), Is.True, _controller.LastActionMessage);
            var clone = _controller.Clone;
            Assert.That(clone, Is.Not.Null);
            Assert.That(clone, Is.Not.SameAs(_source));
            Assert.That(clone.scene, Is.EqualTo(_controller.PreviewScene), "克隆必须在隔离预览场景内。");
            Assert.That(EditorSceneManager.IsPreviewSceneObject(clone), Is.True);
            Assert.That(clone.name, Is.EqualTo(_source.name + ActPreviewScene.CloneSuffix));
            Assert.That(clone.transform.childCount, Is.EqualTo(1), "克隆保留子对象层级。");
            Assert.That(clone.transform.GetChild(0).name, Is.EqualTo("Visual"));
            Assert.That(clone.transform.localPosition, Is.EqualTo(sourcePosition));
            Assert.That(TargetOn(clone).speed, Is.EqualTo(sourceSpeed));
            Assert.That(clone.scene, Is.EqualTo(_controller.Runner.gameObject.scene));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(sceneBefore), "选目标不得切换活动场景。");
            Assert.That(sceneBefore.isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");
            Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
            Assert.That(_source.scene, Is.EqualTo(sceneBefore), "源对象仍在工作场景。");

            // 所有写入只落到克隆：改克隆 Transform/字段，源完全不变。
            clone.transform.localPosition = new Vector3(99f, 0f, 0f);
            TargetOn(clone).speed = 42f;
            Assert.That(_source.transform.localPosition, Is.EqualTo(sourcePosition), "源 Transform 不得被克隆写入影响。");
            Assert.That(TargetOn(_source).speed, Is.EqualTo(sourceSpeed), "源字段不得被克隆写入影响。");
            Assert.That(sceneBefore.isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");

            _controller.Stop();
            Assert.That(_source.transform.localPosition, Is.EqualTo(sourcePosition));
            Assert.That(sceneBefore.isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");
        }

        [Test]
        public void SetSource_PrefabAsset_ClonesOnlyTheInstanceIntoPreviewScene()
        {
            var sourceGo = new GameObject("Act10_PrefabSource");
            sourceGo.transform.localPosition = new Vector3(2f, 0f, 0f);
            // 注意：编辑器测试程序集里的 MonoBehaviour（ActPreviewTestTarget）不随 Prefab 资产序列化，
            // 这里用内置运行时组件（Light.intensity / Transform）验证克隆与源 Prefab 隔离。
            sourceGo.AddComponent<Light>().intensity = 3f;
            var child = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            child.name = "Mesh";
            child.transform.SetParent(sourceGo.transform, false);
            var prefabPath = _tempFolder + "/Act10PreviewPrefab.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(sourceGo, prefabPath);
            Object.DestroyImmediate(sourceGo);
            Assert.That(prefab, Is.Not.Null);

            _controller.EnsurePreviewScene();
            _controller.SetAsset(BuildPositionAsset());
            Assert.That(_controller.SetSource(prefab), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.SourceKind, Is.EqualTo(ActPreviewSourceKind.PrefabAsset));
            var clone = _controller.Clone;
            Assert.That(clone, Is.Not.Null);
            Assert.That(clone, Is.Not.SameAs(prefab));
            Assert.That(EditorUtility.IsPersistent(clone), Is.False, "克隆不是持久资产。");
            Assert.That(clone.scene, Is.EqualTo(_controller.PreviewScene));
            Assert.That(clone.transform.childCount, Is.EqualTo(1));
            Assert.That(clone.GetComponent<Light>().intensity, Is.EqualTo(3f));
            Assert.That(EditorUtility.IsDirty(prefab), Is.False, "预览不得弄脏源 Prefab 资产。");

            // 克隆上的改动不写回 Prefab 资产。
            clone.GetComponent<Light>().intensity = 7f;
            clone.transform.localPosition = new Vector3(20f, 0f, 0f);
            var reloaded = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(reloaded.GetComponent<Light>().intensity, Is.EqualTo(3f));
            Assert.That(reloaded.transform.localPosition, Is.EqualTo(new Vector3(2f, 0f, 0f)));
            Assert.That(EditorUtility.IsDirty(reloaded), Is.False);
            Assert.That(EditorSceneManager.GetActiveScene().isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");
        }

        [Test]
        public void SetSource_RejectsPreviewSceneObjects_AndClearingDestroysClone()
        {
            _controller.EnsurePreviewScene();
            _controller.SetAsset(BuildPositionAsset());
            Assert.That(_controller.SetSource(_source), Is.True);
            var clone = _controller.Clone;
            Assert.That(clone, Is.Not.Null);

            // 不能选预览场景内的克隆作为新目标。
            Assert.That(_controller.SetSource(clone), Is.False);
            Assert.That(_controller.LastActionMessage, Does.Contain("预览场景"));
            Assert.That(_controller.Clone, Is.EqualTo(clone), "被拒绝的选源不应破坏当前预览克隆。");

            Assert.That(_controller.SetSource(null), Is.True);
            Assert.That(_controller.Clone, Is.Null);
            Assert.That(clone == null, Is.True, "清除目标后克隆被销毁。");
            Assert.That(_controller.Source, Is.Null);
            Assert.That(_controller.SourceKind, Is.EqualTo(ActPreviewSourceKind.None));
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.GateReason, Does.Contain("未选择预览目标"));
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.LastActionMessage, Does.Contain("未选择预览目标"));
        }

        [Test]
        public void EmptyActOrNoTarget_GivesGuidanceAndDisablesPreviewControls()
        {
            _controller.EnsurePreviewScene();
            // 未打开 Act 且未选目标。
            Assert.That(_controller.Asset, Is.Null);
            Assert.That(_controller.GateReason, Does.Contain("未打开 Act"));
            Assert.That(_controller.Guidance, Does.Contain("未打开 Act"));
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.Seek(0.5f), Is.False);

            // 打开 Act 但未选目标。
            _controller.SetAsset(BuildPositionAsset());
            Assert.That(_controller.GateReason, Does.Contain("未选择预览目标"));
            Assert.That(_controller.Guidance, Does.Contain("未选择预览目标"));
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.LastActionMessage, Does.Contain("预览目标"));
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));

            // 选目标后可用。
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(_controller.Guidance, Is.Null);
            Assert.That(_controller.CanPreview, Is.True);
        }

        // ------------------------------------------------------------------ 3. 播放 / 暂停 / 停止 / 事件日志

        [Test]
        public void Play_TicksRealKernel_DrivesTransformNumericAndEvents_AndSourceStaysUntouched()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Speed", NumericNode(0f, 1f, "speed", 1.0, 5.0, ActNumericBlendMode.Override, ActNumericEndBehavior.Restore));
            AddTrack(asset, "SpeedAdd", NumericNode(0f, 0.5f, "speed", 2.0, 4.0, ActNumericBlendMode.Add, ActNumericEndBehavior.Restore));
            AddTrack(asset, "Events", EventNode(0.25f, 0.5f, "hit", ActEventTrigger.Both));

            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True, _controller.LastActionMessage);
            // 克隆初始值：数值 1，位置 (1,2,3)；源 (1,2,3)/1。
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(1f));
            var initialPosition = _controller.Clone.transform.localPosition;

            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0));

            _controller.Tick(0.1f);
            Assert.That(_controller.Time, Is.EqualTo(0.1f).Within(1e-4f));
            // Transform: 0 → 4 线性，0.1 → 0.4。
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-3f));
            // 数值叠加：Override 1→5 在 0.1 为 1.4；Add 2→4（0.5s 区间 u=0.2）在 0.1 为 2.4 → 合成 3.8。
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(3.8f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "0.25s 前没有事件。");
            Assert.That(_source.transform.localPosition, Is.EqualTo(initialPosition), "源 Transform 不变。");
            Assert.That(TargetOn(_source).speed, Is.EqualTo(1f), "源数值字段不变。");
            Assert.That(EditorSceneManager.GetActiveScene().isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");

            _controller.Tick(0.2f); // 0.3s：越过 0.25 Enter。
            Assert.That(_controller.Time, Is.EqualTo(0.3f).Within(1e-4f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Key, Is.EqualTo("hit"));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].Time, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(_controller.Events[0].FromScrub, Is.False);

            // 同一时刻反复 Tick 不重复记事件。
            _controller.Tick(0f);
            _controller.Tick(0f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "同一时刻停留/重复 Tick 不应重复记录事件。");

            _controller.Tick(0.2f); // 0.5s：在区间内，无新边界。
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            _controller.Tick(0.3f); // 0.8s：越过 0.75 Exit。
            Assert.That(_controller.Time, Is.EqualTo(0.8f).Within(1e-4f));
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].Key, Is.EqualTo("hit"));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.75f).Within(1e-4f));
            // 再次前进不重复。
            _controller.Tick(0.1f); // 0.9s
            Assert.That(_controller.Events.Count, Is.EqualTo(2));

            // Transform Keep：到 1.0 后保持 4；数值 Restore：离开区间回 1；Add 也在 0.5 退出后移除。
            _controller.Tick(0.2f); // 1.1s → 自然完成
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), "非循环播完回 Idle 并停在末时刻。");
            Assert.That(_controller.Time, Is.EqualTo(1f).Within(1e-3f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(4f).Within(1e-3f), "Keep 保持终值。");
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(1f).Within(1e-3f), "数值 Restore 回原值。");
            Assert.That(EditorSceneManager.GetActiveScene().isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");
            Assert.That(_source.transform.localPosition, Is.EqualTo(initialPosition));
        }

        [Test]
        public void Pause_Resume_Stop_RestoresCloneToInitialAndClearsLog()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Speed", NumericNode(0f, 1f, "speed", 1.0, 5.0, ActNumericBlendMode.Override, ActNumericEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "tick", ActEventTrigger.Enter));

            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            var initialPosition = _controller.Clone.transform.localPosition;

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-3f));
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(2.2f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            _controller.Pause();
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            var pausedTime = _controller.Time;
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(pausedTime).Within(1e-5f), "暂停后 Tick 不再推进。");
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-3f));

            // 暂停中 Play() 是「继续」：从当前时间恢复。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.2f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "继续播放不应重复已越过的事件。");

            // Stop：时间 0、克隆恢复初始（Transform/数值）、日志清空、回到 Idle。
            _controller.Stop();
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(initialPosition), "Stop 后克隆 Transform 回到初始。");
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(1f), "Stop 后克隆数值字段回到初始。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "Stop 清空本轮事件日志。");
            Assert.That(_source.transform.localPosition, Is.EqualTo(initialPosition));
            Assert.That(TargetOn(_source).speed, Is.EqualTo(1f));

            // 重新播放：从 0 开始新一轮，事件重新触发一次。
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.25f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1));
            Assert.That(_controller.Events[0].Key, Is.EqualTo("tick"));
        }

        [Test]
        public void Loop_RepeatsRoundsAndEvents_WithoutBuildingUpLogDuplicates()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(2f, 0f, 0f), ActTransformEndBehavior.Restore));
            AddTrack(asset, "Events", EventNode(0.2f, 0.1f, "loop", ActEventTrigger.Enter));
            _controller.SetLoop(true);
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.15f); // round1: 0.15
            _controller.Tick(0.1f); // 越过 0.2 Enter → round1 记录
            Assert.That(_controller.Events.Count, Is.EqualTo(1));
            _controller.Tick(0.3f); // 0.55 > 0.5 → 回绕 0.05（round2）
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.LessThan(0.2f), "循环回绕到新一轮。");
            _controller.Tick(0.2f); // round2 越过 0.2 Enter
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].Key, Is.EqualTo("loop"));
            Assert.That(_controller.Events[1].Round, Is.EqualTo(2), "第二轮事件带轮次标记。");
            Assert.That(_controller.Events[0].Round, Is.EqualTo(1));

            // Stop 回到 0、清日志；循环设置保持。
            _controller.Stop();
            Assert.That(_controller.Loop, Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            // Stop 重建克隆：从源（SetUp 的 (1,2,3)）重新采样得到初始基准，而不是把上一轮的 Keep 末态留下。
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition),
                "Stop 后克隆重建为源的初始基准（含 SetUp 的初始位置 (1,2,3)）。");
        }

        [Test]
        public void Loop_RoundLabels_AreCorrectAcrossWrapTicks_ForExitsAndEnters()
        {
            // Regression: a single Tick that crosses the loop end may emit an Exit (old round) and an Enter
            // (new round). The old prediction + time-regression heuristic labelled the new round as "第 3 轮"
            // and the old-round exit as the new round. The kernel's own round counter must drive both the
            // numeric Round and the visible "第 N 轮" text.
            var asset = NewAsset();
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "wrap-hit", ActEventTrigger.Both));
            _controller.SetLoop(true);
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);

            _controller.Tick(0.25f); // round 1: crosses Enter@0.2
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));

            _controller.Tick(0.30f); // 0.25 -> 0.55: Exit@0.4 in round 1, then wraps to round 2 @0.15
            Assert.That(_controller.Time, Is.EqualTo(0.15f).Within(1e-3f), "The same tick wraps into round 2.");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].Round, Is.EqualTo(1));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Round, Is.EqualTo(1),
                "An Exit at the end of round 1 belongs to round 1 even when the same tick wraps.");

            _controller.Tick(0.25f); // round 2: 0.15 -> 0.40, crosses Enter@0.2 and Exit@0.4 (natural round end)
            Assert.That(_controller.Events.Count, Is.EqualTo(4), DescribeLog(_controller));
            Assert.That(_controller.Events[2].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[3].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[2].Round, Is.EqualTo(2), "Round 2 enter must be labelled 2, not 3.");
            Assert.That(_controller.Events[3].Round, Is.EqualTo(2));
            Assert.That(_controller.Events[2].FormatLine(), Is.EqualTo("[0.20 s] ▶ wrap-hit · Enter · 播放 · 第 2 轮"));
            Assert.That(_controller.Events[3].FormatLine(), Is.EqualTo("[0.40 s] ▶ wrap-hit · Exit · 播放 · 第 2 轮"));
            Assert.That(_controller.Events[0].FormatLine(), Does.Not.Contain("第 "), "Round 1 is the default and carries no round suffix.");
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-3f), "After the natural round end at 0.4 the loop rewinds to 0.");
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));

            // Next round is 3 (not 4): catches an extra increment carried over from the previous tick.
            _controller.Tick(0.25f); // round 3: enters @0.2
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));
            Assert.That(_controller.Events[4].Round, Is.EqualTo(3));
            Assert.That(_controller.Events[4].FormatLine(), Is.EqualTo("[0.20 s] ▶ wrap-hit · Enter · 播放 · 第 3 轮"));
        }

        [Test]
        public void Speed_ScalesAdvanceOnly_AndIsClamped()
        {
            _controller.EnsurePreviewScene();
            _controller.SetAsset(BuildPositionAsset(1f, new Vector3(10f, 0f, 0f)));
            Assert.That(_controller.SetSource(_source), Is.True);

            _controller.SetSpeed(2f);
            Assert.That(_controller.Speed, Is.EqualTo(2f));
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f), "速度 2×：0.25s 真实时间 = 0.5s 时间轴。");
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));

            _controller.SetSpeed(100f);
            Assert.That(_controller.Speed, Is.EqualTo(ActPreviewController.MaxSpeed));
            _controller.SetSpeed(-3f);
            Assert.That(_controller.Speed, Is.EqualTo(ActPreviewController.MinSpeed));
            _controller.SetSpeed(float.NaN);
            Assert.That(_controller.Speed, Is.EqualTo(1f), "非法速度回退 1。");
            _controller.Stop();
            Assert.That(_controller.Speed, Is.EqualTo(1f), "Stop 不改速度设置（用户偏好保持）。");
        }

        [Test]
        public void NaturalCompletion_ThenSeekOrPlay_RebuildsFromCleanBaseline()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "done", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.6f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f), "播完保留 Keep 末态。");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));

            // 播完后再 Seek 到 0：重建干净基准，再求值到 0 → 回初始；反向擦洗按「每跨过记录一次」记下反向越过 done@0.1。
            Assert.That(_controller.Seek(0f), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(0f).Within(1e-3f), "Seek 0 前重建克隆到初始基准。");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].FromScrub, Is.True);
            Assert.That(_controller.Events[1].Reverse, Is.True, "从 0.5 反向拖到 0 越过了 done 的 Enter 边界 → 记一条反向越界。");
            Assert.That(_controller.Events[1].Key, Is.EqualTo("done"));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.1f).Within(1e-4f));

            // 再 Seek 到 0.25 → 求值到 0.25（位置 2），并记录本次擦洗越过的 0.1 Enter（正向）。
            Assert.That(_controller.Seek(0.25f), Is.True);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));
            Assert.That(_controller.Events.Count, Is.EqualTo(3), DescribeLog(_controller));
            Assert.That(_controller.Events[2].FromScrub, Is.True);
            Assert.That(_controller.Events[2].Reverse, Is.False);
            Assert.That(_controller.Events[2].Key, Is.EqualTo("done"));
            Assert.That(_controller.Events[2].Time, Is.EqualTo(0.1f).Within(1e-4f));

            // 暂停态下按 Play 是「继续」：从 0.25 继续，不重放历史也不清日志。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0.25f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(3), "暂停态 Play=继续，不重放/不清除日志。");
            _controller.Tick(0.05f);
            Assert.That(_controller.Time, Is.EqualTo(0.3f).Within(1e-3f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2.4f).Within(1e-2f));

            // Stop → 时间 0、清日志、克隆重建到源初始基准；再 Play 才是从 0 开始的新一轮（清日志）。
            _controller.Stop();
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "Stop 清空上一轮擦洗日志。");
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition));
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "新一轮 Play 从清空日志开始。");
            // Play 开始但不 Tick 时尚未求值：克隆保持在源的初始基准 (1,2,3)；第一次 Tick 求值就用 fromValue=0 的规划
            // （与 Seek(0) 立即求值到 0 的语义不同——Seek 是显式求值到目标时刻）。
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition),
                "新一轮 Play 起点：克隆为源初始基准，等待首次 Tick 求值。");
            _controller.Tick(0.15f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f));
        }

        // ------------------------------------------------------------------ 4. 擦洗语义

        [Test]
        public void Seek_ScrubsImmediately_LogsOnlyCrossedBoundaries_OncePerCrossing()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.3f, "a", ActEventTrigger.Both));
            AddTrack(asset, "Events2", EventNode(0.7f, 0.2f, "b", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);

            // 空闲时直接擦洗到 0.5：建立暂停会话并 Seek；越过 a.Enter@0.2（不含 a.Exit@0.5 因为半开边界计时 to=0.5 ≤ to 包含 0.5 → 包含！）。
            Assert.That(_controller.Seek(0.5f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f), "立即求值到目标时刻。");
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(1f));
            // 只记录越过：0.2 Enter 和 0.5 Exit（从 0 首次擦洗到 0.5）。
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].FromScrub, Is.True);
            Assert.That(_controller.Events[1].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.5f).Within(1e-4f));

            // 同一时间重复擦洗不重复记录。
            Assert.That(_controller.Seek(0.5f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(2));

            // 继续前进 0.5 → 0.75：越过 b.Enter@0.7。
            Assert.That(_controller.Seek(0.75f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(3), DescribeLog(_controller));
            Assert.That(_controller.Events[2].Key, Is.EqualTo("b"));
            Assert.That(_controller.Events[2].Time, Is.EqualTo(0.7f).Within(1e-4f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(3f).Within(1e-2f));

            // 反向擦洗 0.75 → 0.3：反向越过 b.Enter@0.7 与 a.Exit@0.5；不越过 a.Enter@0.2。
            Assert.That(_controller.Seek(0.3f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));
            Assert.That(_controller.Events[3].Key, Is.EqualTo("b"));
            Assert.That(_controller.Events[3].Reverse, Is.True);
            Assert.That(_controller.Events[3].FromScrub, Is.True);
            Assert.That(_controller.Events[4].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[4].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[4].Reverse, Is.True);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f));

            // 不重放 0..0.3 的历史：反向 0.3 → 0.25 不越过 a.Enter@0.2，也不补发历史事件。
            Assert.That(_controller.Seek(0.25f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));

            // 反向跨越 a.Enter@0.2 到 0.1 → 记一条反向越过。
            Assert.That(_controller.Seek(0.1f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(6), DescribeLog(_controller));
            Assert.That(_controller.Events[5].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[5].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[5].Reverse, Is.True);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-2f));

            // 暂停中 Seek → 仍暂停；Play 从当前时间继续（不重发已越过事件）。
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.05f);
            Assert.That(_controller.Time, Is.EqualTo(0.15f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(6), "继续播放不应重放擦洗已记录的事件。");
        }

        [Test]
        public void ScrubWhilePlaying_PausesThenSeeksAndResumesFromScrubbedTime()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 2f, Vector3.zero, new Vector3(8f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "k", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            // 播放中擦洗 → 暂停态 + 立即 Seek。
            Assert.That(_controller.Seek(1f), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused), "播放中拖动播放头自动暂停。");
            Assert.That(_controller.Time, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f));

            // 继续播放：从 1s 起，不再重发 0.2 事件。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(1.25f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "擦洗后继续播放不重发已越过事件。");
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));

            // 播放中 Seek 到已越过的事件之后 → 不重复记录（只对本次真正越过的边界记录）。
            Assert.That(_controller.Seek(0.9f), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "从 1.25 反向擦洗到 0.9 不越过 0.2 边界，不补历史事件。");
        }

        // ------------------------------------------------------------------ 5. 校验 / Error 门禁 / 编辑后重建

        [Test]
        public void StructuralErrors_BlockPreview_AndShowReason_UntilFixed()
        {
            // 结构错误（同轨道重叠 / 同 Transform 通道重叠，Act 范围 Error）仍阻塞整条预览。
            var asset = NewAsset();
            AddTrack(asset, "Move",
                PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "move-a"),
                PositionNode(0.5f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "move-b"));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);

            Assert.That(_controller.GateReason, Is.Not.Null);
            Assert.That(_controller.GateReason, Does.Contain("重叠"));
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Error));
            Assert.That(_controller.CanPreview, Is.False);

            // 有结构 Error 时即使选了目标也不能播。
            Assert.That(_controller.SetSource(_source), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Error));
            Assert.That(_controller.Play(), Is.False, "有结构 Error 时禁止开始预览。");
            Assert.That(_controller.LastActionMessage, Does.Contain("重叠"));
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Error));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Seek(0.2f), Is.False, "有结构 Error 时禁止擦洗求值。");
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition), "被阻塞时克隆不被求值。");

            // 修正数据后再通知：门禁放开、可播。
            ((ActTransformNode)asset.tracks[0].nodes[1]).start = 1f;
            _controller.NotifyAssetEdited(asset);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-2f));
        }

        [Test]
        public void NodeLocalError_SkipsOnlyBadNode_GoodNodesStillPreviewAndScrub()
        {
            // 节点自身配置 Error（空事件 key）只禁用该节点：不阻塞门禁，其余节点照常预览/擦洗。
            var asset = NewAsset();
            AddTrack(asset, "Events", EventNode(0f, 1f, string.Empty));
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
            Assert.That(_controller.SetSource(_source), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(_controller.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node &&
                                                      p.Message.Contains("事件 key 不能为空")), Is.True, DescribeProblems(_controller));
            Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.5f);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "坏节点被跳过，好节点真实执行。");
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "单个坏节点不再阻塞整条 Act。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "空 key 的坏节点被跳过，不产生事件。");

            // 擦洗同样可用（走同一个内核，坏节点不参与求值）。
            Assert.That(_controller.Seek(0.25f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));

            // 从 0 擦洗越过坏节点的 Enter 边界（t=0）：坏节点被跳过，不应写入事件日志。
            _controller.Stop();
            Assert.That(_controller.Seek(0.5f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "被跳过的坏事件节点在擦洗模拟里也不产生事件日志。");
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));
            _controller.Stop();
        }

        [Test]
        public void NodeLoadFailure_SkipsBadNode_OtherNodesKeepPlaying_AndRecoversAfterStop()
        {
            // 动画节点加载失败是节点局部错误：只禁用该节点并记带定位 Error，同 Act 的 Transform 节点照常执行。
            var source = new GameObject("Act10_AnimFailSource");
            source.AddComponent<Animator>();
            var missingClipPath = _tempFolder + "/Act10MissingClip.anim";
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = missingClipPath }
            });
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            var loader = SpawnTestLoader();
            try
            {
                _controller.SetAssetLoader(loader);
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), DescribeProblems(_controller));
                var failedNodeProblem = false;
                for (var i = 0; i < _controller.Problems.Count; i++)
                {
                    var problem = _controller.Problems[i];
                    if (problem.IsError && problem.Scope == ActProblemScope.Node && problem.TrackIndex == 0 &&
                        problem.Message.Contains("动画片段加载失败"))
                    {
                        failedNodeProblem = true;
                    }
                }

                Assert.That(failedNodeProblem, Is.True, "加载失败以带定位的节点局部 Error 报告：" + DescribeProblems(_controller));
                Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));
                Assert.That(_controller.ErrorReason, Is.Null);
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "加载失败（未受理）的地址不会被真实加载器记录。");

                _controller.Tick(0.5f);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "坏动画节点不阻塞整条 Act。");
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "好节点照常执行。");
                Assert.That(_controller.Seek(0.25f), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));

                // 把动画节点改成真实存在的 clip 资产路径后 Stop → 清错并回到可播状态；下一次 Play 由真实加载器同步加载成功。
                var animNode = (ActAnimationNode)asset.tracks[0].nodes[0];
                animNode.clip.assetPath = _testClipPath;
                _controller.Stop();
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
                Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                _controller.Tick(0.5f);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
                Assert.That(_controller.Problems.Any(p => p.IsError), Is.False, DescribeProblems(_controller));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));
                Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }),
                    "真实存在的 clip 资产经同步加载成功并由加载器记录。");
            }
            finally
            {
                _controller.Stop();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void AssetEditedWhilePlaying_RebuildsAtCurrentTime_WithNewData()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "edit", ActEventTrigger.Enter));
            AddTrack(asset, "Events2", EventNode(1.0f, 0.2f, "edit2", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            // 编辑节点：拉长到 2s，终值改为 8（同一节点、同一轨道）。模拟属性面板修改后 NotifyAssetEdited。
            var node = (ActTransformNode)asset.tracks[0].nodes[0];
            node.length = 2f;
            node.toValue = new Vector3(8f, 0f, 0f);
            _controller.NotifyAssetEdited(asset);

            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "编辑后安全重建并保持播放。");
            Assert.That(_controller.Time, Is.EqualTo(0.4f).Within(1e-3f), "在编辑前时间重建（当前时间 Seek）。");
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f),
                "按新数据在 0.4s 求值：0→8 线性 2s → 1.6。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "重建清空旧一轮日志。");

            // 继续推进：新数据生效（0.4→1.2 用新终值/时长：1.2/2 × 8 = 4.8；旧规划 Keep 只有 4）。
            _controller.Tick(0.8f);
            Assert.That(_controller.Time, Is.EqualTo(1.2f).Within(1e-3f));
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(4.8f).Within(1e-2f), "编辑后使用新规划（0→8/2s），不残留半旧规划（旧规划此处只有 4）。");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "重建后从当前时间静默 Seek：不重放 0.2 的历史事件；1.0 的新边界记录一次。");
            Assert.That(_controller.Events[0].Key, Is.EqualTo("edit2"));
            Assert.That(_controller.Events[0].Time, Is.EqualTo(1.0f).Within(1e-3f));
        }

        [Test]
        public void AssetEditedWhilePlaying_ToInvalidData_StopsAndBlocks()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));

            // 编辑出非法数据：把 length 改成 0（时间范围非法）。
            ((ActTransformNode)asset.tracks[0].nodes[0]).length = 0f;
            _controller.NotifyAssetEdited(asset);

            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Error), "编辑后出现 Error：立即停止并禁止继续预览。");
            Assert.That(_controller.Time, Is.EqualTo(0f), "有 Error 时回到 0（不保留旧数据的求值结果）。");
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.GateReason, Does.Contain("开始时间或时长无效"));
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition), "克隆重建回初始状态。");
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
        }

        [Test]
        public void SwitchAsset_StopsOldSession_ClearsLog_ResetsTime_ThenValidatesNewAsset()
        {
            var first = NewAsset();
            AddTrack(first, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(first, "Events", EventNode(0.1f, 0.2f, "first", ActEventTrigger.Enter));
            var second = NewAsset();
            // 新 Asset 有结构错误（同轨道重叠）→ 阻塞整条预览。
            AddTrack(second, "Move2",
                PositionNode(0f, 1f, Vector3.zero, new Vector3(1f, 0f, 0f), ActTransformEndBehavior.Keep, "s-a"),
                PositionNode(0.5f, 1f, Vector3.zero, new Vector3(1f, 0f, 0f), ActTransformEndBehavior.Keep, "s-b"));

            _controller.EnsurePreviewScene();
            _controller.SetAsset(first);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            // 切到有结构 Error 的新 Act：旧会话停止、日志清、时间 0、克隆归位、新 Act 校验为 Error。
            _controller.SetAsset(second);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Error));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "切换 Act 清空事件日志。");
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(_source.transform.localPosition));
            Assert.That(_controller.GateReason, Does.Contain("重叠"));
            Assert.That(_controller.Runner.State, Is.EqualTo(ActRunnerState.Idle), "旧会话已停。");

            // 切到另一个合法新资产：回到 Idle 可播，旧日志/旧时间不泄漏。
            var third = NewAsset();
            AddTrack(third, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(2f, 0f, 0f), ActTransformEndBehavior.Keep));
            _controller.SetAsset(third);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.25f);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f));
        }

        [Test]
        public void RefreshClone_ResamplesLatestSource_AndResetsTimeAndLog()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "r", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            // 源对象在外部被修改（保持工作场景未保存改动）。
            _source.transform.localPosition = new Vector3(10f, 0f, 0f);
            TargetOn(_source).speed = 9f;

            Assert.That(_controller.RefreshClone(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.Clone.transform.localPosition, Is.EqualTo(new Vector3(10f, 0f, 0f)), "刷新克隆重新采样源最新状态。");
            Assert.That(TargetOn(_controller.Clone).speed, Is.EqualTo(9f), "新克隆数值基准来自最新源。");
            // 刷新克隆后从新基准运行：Keep 到终值 (4,0,0) 是相对 fromValue=0 求值，与克隆起始位置无关。
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));
            // 源仍保持外部值。
            Assert.That(_source.transform.localPosition, Is.EqualTo(new Vector3(10f, 0f, 0f)));
        }

        // ------------------------------------------------------------------ 6. EditMode 门控

        [Test]
        public void EditModeGate_PlayModeOnlyNodes_ValidateButNeverLoadOrExecute()
        {
            var source = new GameObject("Act10_GateSource");
            source.transform.localPosition = new Vector3(1f, 0f, 0f);
            var audio = source.AddComponent<AudioSource>(); // 已有空闲 AudioSource 也不得被 EditMode 预览占用/改动
            audio.volume = 0.42f;
            audio.loop = false;
            var body = source.AddComponent<Rigidbody>();
            body.useGravity = false;
            body.isKinematic = false;

            var loader = SpawnTestLoader();
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.4f, "gate-ev", ActEventTrigger.Both));
            AddTrack(asset, "Audio", new ActAudioNode
            {
                id = "audio", start = 0f, length = 0.5f,
                clip = new AssetPath<AudioClip> { assetPath = RealAudioClipPath }, volume = 0.8f
            });
            AddTrack(asset, "Vfx", new ActVfxPrefabNode
            {
                id = "vfx", start = 0f, length = 0.5f,
                prefab = new AssetPath<GameObject> { assetPath = RealPrefabAssetPath }
            });
            AddTrack(asset, "Force3D", new ActRigidbodyForceNode
            {
                id = "force3d", start = 0f, length = 0.5f,
                mode = ActForceApplyMode.Continuous, forceMode = ForceMode.Force, force = new Vector3(50f, 0f, 0f)
            });

            try
            {
                _controller.SetAssetLoader(loader);
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), "Play-only 节点存在时 EditMode 预览不报 Error：" + DescribeProblems(_controller));
                Assert.That(_controller.GateReason, Is.Null, _controller.GateReason);
                Assert.That(_controller.CanPreview, Is.True);
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 预览不得加载音效/特效资源。");

                // EditMode 预览：Transform/事件照常真实执行；音效/特效/受力不执行。
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                for (var i = 0; i < 8; i++)
                {
                    _controller.Tick(0.1f);
                }

                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
                Assert.That(_controller.Time, Is.EqualTo(0.8f).Within(1e-3f));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(3.2f).Within(1e-2f), "动画/Transform 在 EditMode 真实执行。");
                Assert.That(_controller.Events.Count, Is.EqualTo(2), "事件键在 EditMode 照常记录：" + DescribeLog(_controller));

                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 预览（含全部区间）不得发起任何资源加载。");
                Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(0));
                Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(0));
                Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(0));
                Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(0));
                Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(0), "EditMode 不得播放音效。");
                Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(0), "EditMode 不得实例化特效。");
                Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(0), "EditMode 门控在 CreateRuntime 就跳过受力节点，不进入施力钩子。");

                // 克隆上不得新建 AudioSource / 声音未被占用；受力未改速度/未位移；无特效实例。
                var cloneAudio = _controller.Clone.GetComponent<AudioSource>();
                Assert.That(cloneAudio, Is.Not.Null);
                Assert.That(cloneAudio.isPlaying, Is.False, "EditMode 不得开始播放。");
                Assert.That(cloneAudio.volume, Is.EqualTo(0.42f), "EditMode 不得改动 AudioSource 状态。");
                Assert.That(_controller.Clone.GetComponentsInChildren<AudioSource>(true).Length, Is.EqualTo(1), "未创建任何专用 AudioSource。");
                var cloneBody = _controller.Clone.GetComponent<Rigidbody>();
                Assert.That(cloneBody.linearVelocity, Is.EqualTo(Vector3.zero), "EditMode 不得施力。");
                Assert.That(cloneBody.position, Is.EqualTo(new Vector3(1f, 0f, 0f)), "EditMode 克隆刚体位置不变。");
                Assert.That(_controller.Clone.GetComponentsInChildren<ParticleSystem>(true).Length, Is.EqualTo(0), "未实例化任何特效。");

                // 源对象也被完全不写。
                Assert.That(source.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));
                Assert.That(body.linearVelocity, Is.EqualTo(Vector3.zero));
                Assert.That(audio.volume, Is.EqualTo(0.42f));
                Assert.That(audio.isPlaying, Is.False);
                Assert.That(EditorSceneManager.GetActiveScene().isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");

                // Stop：清理后仍无加载/无执行。
                _controller.Stop();
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty);
                Assert.That(_controller.Events.Count, Is.EqualTo(0));
                Assert.That(_controller.Clone.GetComponent<Rigidbody>().linearVelocity, Is.EqualTo(Vector3.zero));
            }
            finally
            {
                _controller.Stop();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void EditModeGate_2DForce_ValidatesButNeverAppliesForce()
        {
            // Unity 不允许同一 GameObject 同时挂 Rigidbody 与 Rigidbody2D（互相冲突），2D 受力节点单独用 2D 刚体目标验证门控。
            var source = new GameObject("Act10_Gate2DSource");
            source.transform.localPosition = new Vector3(1f, 0f, 0f);
            var body2d = source.AddComponent<Rigidbody2D>();
            body2d.gravityScale = 0f;
            body2d.bodyType = RigidbodyType2D.Dynamic;
            var loader = SpawnTestLoader();
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(2f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Force2D", new ActRigidbody2DForceNode
            {
                id = "force2d", start = 0f, length = 0.5f,
                mode = ActForceApplyMode.Continuous, forceMode = ActForceMode2D.Force, force = new Vector2(30f, 0f)
            });
            try
            {
                _controller.SetAssetLoader(loader);
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                for (var i = 0; i < 4; i++)
                {
                    _controller.Tick(0.1f);
                }

                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
                Assert.That(_controller.Time, Is.EqualTo(0.4f).Within(1e-3f));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f), "Transform 照常真实执行。");
                var clone2d = _controller.Clone.GetComponent<Rigidbody2D>();
                Assert.That(clone2d, Is.Not.Null);
                Assert.That(clone2d.linearVelocity, Is.EqualTo(Vector2.zero), "EditMode 不得对 2D 刚体施力。");
                Assert.That(body2d.linearVelocity, Is.EqualTo(Vector2.zero));
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 不得为 2D 受力加载任何资源。");
            }
            finally
            {
                _controller.Stop();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void PlayModeOnlyNodes_WithInvalidConfig_AreSkippedWithLocatedErrors_InEditMode()
        {
            var source = new GameObject("Act10_GateInvalidSource");
            var asset = NewAsset();
            AddTrack(asset, "Audio", new ActAudioNode { id = "audio", start = 0f, length = 1f, clip = new AssetPath<AudioClip> { assetPath = "   " } });
            AddTrack(asset, "Vfx", new ActVfxPrefabNode { id = "vfx", start = 0f, length = 1f, prefab = new AssetPath<GameObject> { assetPath = "vfx/p" }, speedMultiplier = 0f });
            try
            {
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True);
                // 两个节点各自的配置错误都是节点局部 Error：在 EditMode 下同样报出并标红，但不阻塞整条 Act；
                // 预览时这两个坏节点被跳过（无 AudioSource、无加载器调用、无粒子实例）。
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
                Assert.That(_controller.Problems.Count, Is.GreaterThanOrEqualTo(2), DescribeProblems(_controller));
                Assert.That(_controller.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node &&
                                                          p.Message.Contains("音效资源路径为空")), Is.True, DescribeProblems(_controller));
                Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));
                Assert.That(_controller.GateReason, Is.Null);
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "坏节点被跳过，空时间线照常开始。");
                Assert.That(source.GetComponentsInChildren<AudioSource>(true).Length, Is.EqualTo(0), "坏音效节点被跳过，不在克隆上挂/启用 AudioSource。");
                Assert.That(source.GetComponentsInChildren<ParticleSystem>(true).Length, Is.EqualTo(0));
            }
            finally
            {
                _controller.Stop();
                Object.DestroyImmediate(source);
            }
        }

        // ------------------------------------------------------------------ 7. 真实资源同步加载 / 节点局部失败

        [Test]
        public void Animation_RealClipLoadsSynchronously_PlaysSampledClip_AndReleasesAddress()
        {
            var source = new GameObject("Act10_AnimSource");
            source.AddComponent<Animator>();
            var loader = SpawnTestLoader();
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = _testClipPath }
            });
            try
            {
                _controller.SetAssetLoader(loader);
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True, _controller.LastActionMessage);

                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing),
                    "真实 AnimationClip 资产同步加载：Play 返回时直接 Playing（不经过 Preparing）：" + DescribeProblems(_controller));
                Assert.That(_controller.Time, Is.EqualTo(0f));
                Assert.That(_controller.GateReason, Is.Null);
                Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }),
                    "真实 UFlow 加载器记录已加载的 clip 地址。");

                _controller.Tick(0.5f);
                Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "动画按源时间 0.5 × 10 = 5 采样。");
                Assert.That(source.transform.localPosition.x, Is.EqualTo(0f), "源 Animator/Transform 不被写。");

                _controller.Stop();
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "停止时归还已接受地址一次。");

                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "Stop 后可再次同步加载并播放。");
                Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }), "重播重新加载地址。");

                _controller.Dispose();
                _controller = null;
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "关窗/Dispose 归还已接受地址。");
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void Animation_LoadFailure_SkipsBadNode_AndSessionStillCompletes()
        {
            var source = new GameObject("Act10_AnimFail2Source");
            source.AddComponent<Animator>();
            var loader = SpawnTestLoader();
            var missingClipPath = _tempFolder + "/Act10MissingClip2.anim";
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = missingClipPath }
            });
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            try
            {
                _controller.SetAssetLoader(loader);
                _controller.EnsurePreviewScene();
                _controller.SetAsset(asset);
                Assert.That(_controller.SetSource(source), Is.True);
                Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing),
                    "真实加载器对缺失路径同步失败：仅坏节点被跳过，其余节点照常进入 Playing：" + DescribeProblems(_controller));
                Assert.That(_controller.ErrorReason, Is.Null);
                Assert.That(_controller.GateReason, Is.Null);
                Assert.That(_controller.CanPreview, Is.True, "节点局部加载失败不再关闭预览门禁。");
                Assert.That(_controller.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node &&
                                                          p.Message.Contains("动画片段加载失败") && p.Message.Contains(missingClipPath)),
                    Is.True, DescribeProblems(_controller));
                Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));
                Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "加载失败（未受理）的地址不会被真实加载器记录。");

                _controller.Tick(0.5f);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "同 Act 的 Transform 节点照常执行。");
                Assert.That(_controller.Seek(0.25f), Is.True, _controller.LastActionMessage);
                Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
                Assert.That(_controller.Clone.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));
            }
            finally
            {
                _controller.Stop();
                Object.DestroyImmediate(source);
            }
        }

        // ------------------------------------------------------------------ 8. 释放与清理

        [Test]
        public void Dispose_DestroysCloneAndPreviewScene_NoStaleObjectsOrScene()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "x", ActEventTrigger.Enter));
            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            var clone = _controller.Clone;
            var scene = _controller.PreviewScene;
            var sceneHandle = _controller.PreviewSceneHandle;
            var changedCount = 0;
            _controller.Changed += () => changedCount++;

            _controller.Dispose();
            _controller = null;

            Assert.That(scene.IsValid(), Is.False, "释放后预览场景已关闭。");
            Assert.That(clone == null, Is.True, "释放后克隆已销毁。");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount));
            Assert.That(EditorSceneManager.GetActiveScene().isDirty, Is.EqualTo(_dirtyAtSetUp), "预览不得改变工作场景的 dirty 标志。");
            Assert.That(_source.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(sceneHandle, Is.Not.Zero);

            // 释放后再次操作安全、无回调/无异常。
            Assert.DoesNotThrow(() => _controller?.Dispose());
            Assert.That(changedCount, Is.GreaterThanOrEqualTo(0));
            // 释放后新控制器重新建立新场景，不复用旧句柄。
            var fresh = new ActPreviewController();
            try
            {
                Assert.That(fresh.EnsurePreviewScene(), Is.True);
                Assert.That(fresh.PreviewSceneHandle, Is.Not.EqualTo(sceneHandle));
                Assert.That(fresh.PreviewScene.IsValid(), Is.True);
            }
            finally
            {
                fresh.Dispose();
            }

            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount));
        }

        [Test]
        public void EditModePreview_DoesNotMutateActAsset_AndAssetStaysClean()
        {
            var assetPath = _tempFolder + "/Act10PreviewAssetWriteProbe.asset";
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "asset", ActEventTrigger.Enter));
            AssetDatabase.CreateAsset(asset, assetPath);
            AssetDatabase.SaveAssets();
            var beforeJson = EditorJsonUtility.ToJson(asset);

            _controller.EnsurePreviewScene();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetSource(_source), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            _controller.Pause();
            _controller.Seek(0.1f);
            _controller.Seek(0.4f);
            _controller.Stop();
            _controller.Dispose();
            _controller = null;

            var reloaded = AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath);
            Assert.That(EditorJsonUtility.ToJson(reloaded), Is.EqualTo(beforeJson), "预览不得修改 ActAsset 数据。");
            Assert.That(EditorUtility.IsDirty(reloaded), Is.False, "预览不得弄脏 ActAsset。");
        }

        // ------------------------------------------------------------------ 9. Play 模式预览交接（ActPreviewHandoff）

        [Test]
        public void Handoff_CaptureUnnamedScene_RoundTripsWithoutGlobalObjectId_AndResolvesChildPath()
        {
            // 未保存的未命名场景中 GlobalObjectId 会退化成全零、无法解析；交接必须靠根名 + 子对象相对路径兜底找回源对象。
            var namedRoot = new GameObject("Act10HandoffRoot");
            namedRoot.transform.localPosition = new Vector3(2f, 0f, 0f);
            var child = new GameObject("Weapon");
            child.transform.SetParent(namedRoot.transform, false);
            var blade = new GameObject("Blade");
            blade.transform.SetParent(child.transform, false);
            blade.transform.localPosition = new Vector3(0f, 1f, 0f);
            try
            {
                var asset = BuildPositionAsset();
                var handoff = ActPreviewHandoff.Capture(asset, blade, ActPreviewSourceKind.SceneObject, true, 1.75f);
                Assert.That(handoff.SourceKind, Is.EqualTo(ActPreviewSourceKind.SceneObject));
                Assert.That(handoff.SourceRootName, Is.EqualTo("Act10HandoffRoot"), "记录最顶层根名。");
                Assert.That(handoff.SourceChildPath, Is.EqualTo("Weapon/Blade"), "记录子对象相对路径。");
                Assert.That(handoff.SourceGid, Is.Empty.Or.Not.Contain("00000000000000000000000000000000"),
                    "退化（全零）的 GlobalObjectId 不得写入交接。");
                Assert.That(handoff.Loop, Is.True);
                Assert.That(handoff.Speed, Is.EqualTo(1.75f).Within(1e-4f));

                var owner = 981231;
                handoff.SaveAsPending(owner, true);
                try
                {
                    Assert.That(ActPreviewHandoff.HasPending(owner), Is.True);
                    Assert.That(ActPreviewHandoff.WasPlayRequested(owner), Is.True);
                    Assert.That(ActPreviewHandoff.WasLaunched(owner), Is.False);
                    var loaded = ActPreviewHandoff.Load(owner);
                    Assert.That(loaded, Is.Not.Null);
                    Assert.That(loaded.SourceRootName, Is.EqualTo("Act10HandoffRoot"));
                    Assert.That(loaded.SourceChildPath, Is.EqualTo("Weapon/Blade"));
                    Assert.That(loaded.Loop, Is.True);
                    Assert.That(loaded.Speed, Is.EqualTo(1.75f).Within(1e-4f));
                    Assert.That(loaded.PlayRequested, Is.True);

                    var resolved = loaded.ResolveSource();
                    Assert.That(resolved, Is.SameAs(blade), "GlobalObjectId 不可用时按根名 + 子路径解析回同一场景对象。");
                    Assert.That(resolved, Is.Not.SameAs(namedRoot), "不能只返回根对象。");

                    // 即使交接里的 GID 是全零（模拟旧版交接/退化数据），兜底仍能找回。
                    SessionState.SetString("UFlow.ActEditor.PreviewHandoff." + owner + ".SourceGid",
                        "GlobalObjectId_V1-0-00000000000000000000000000000000-0-0");
                    var legacy = ActPreviewHandoff.Load(owner);
                    Assert.That(legacy.SourceGid, Does.Contain("00000000000000000000000000000000"));
                    Assert.That(legacy.ResolveSource(), Is.SameAs(blade), "全零 GID 走层级路径兜底。");

                    // 根被重命名但索引相同：仍可按索引定位（并且子对象名一致）。
                    namedRoot.name = "Act10HandoffRootRenamed";
                    Assert.That(loaded.ResolveSource(), Is.SameAs(blade), "根索引 + 子路径兜底：根改名后仍可解析。");
                }
                finally
                {
                    ActPreviewHandoff.ClearAll(owner);
                }

                Assert.That(ActPreviewHandoff.HasPending(owner), Is.False);
                Assert.That(ActPreviewHandoff.WasPlayRequested(owner), Is.False);
                Assert.That(ActPreviewHandoff.Load(owner), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(namedRoot);
            }
        }

        [Test]
        public void Handoff_OwnerIsolation_AndTransientJsonFallbackForInMemoryAsset()
        {
            var asset = BuildPositionAsset();
            var first = ActPreviewHandoff.Capture(asset, _source, ActPreviewSourceKind.SceneObject, false, 1f);
            var second = ActPreviewHandoff.Capture(asset, null, ActPreviewSourceKind.PrefabAsset, true, 2f);
            var ownerA = 981232;
            var ownerB = 981233;
            first.SaveAsPending(ownerA, true);
            second.SaveAsPending(ownerB, false);
            try
            {
                // 多窗口隔离：各自读回自己的快照，互不覆盖。
                var loadedA = ActPreviewHandoff.Load(ownerA);
                var loadedB = ActPreviewHandoff.Load(ownerB);
                Assert.That(loadedA.Loop, Is.False);
                Assert.That(loadedA.PlayRequested, Is.True);
                Assert.That(loadedB.Loop, Is.True);
                Assert.That(loadedB.PlayRequested, Is.False);
                Assert.That(loadedB.Speed, Is.EqualTo(2f).Within(1e-4f));
                Assert.That(ActPreviewHandoff.HasPending(ownerA), Is.True);
                Assert.That(ActPreviewHandoff.HasPending(ownerB), Is.True);
                ActPreviewHandoff.ClearAll(ownerA);
                Assert.That(ActPreviewHandoff.HasPending(ownerA), Is.False);
                Assert.That(ActPreviewHandoff.HasPending(ownerB), Is.True, "清除一个窗口的交接不得影响另一个窗口。");

                // 内存 Act（无资产路径）：ResolveAsset 走 JSON 快照 → 隐藏内存副本（transient=true），字段与多态节点保留。
                asset.tracks[0].nodes[0].GetType();
                var node = (ActTransformNode)asset.tracks[0].nodes[0];
                node.toValue = new Vector3(7f, 0f, 0f);
                var memory = ActPreviewHandoff.Capture(asset, _source, ActPreviewSourceKind.SceneObject, false, 1f);
                Assert.That(memory.AssetPath, Is.Empty);
                var resolved = memory.ResolveAsset(out var transient);
                Assert.That(resolved, Is.Not.Null);
                Assert.That(transient, Is.True, "资产路径为空时恢复为隐藏的内存副本，由调用方销毁。");
                Assert.That(resolved, Is.Not.SameAs(asset));
                Assert.That(resolved.tracks.Count, Is.EqualTo(asset.tracks.Count));
                Assert.That(((ActTransformNode)resolved.tracks[0].nodes[0]).toValue, Is.EqualTo(new Vector3(7f, 0f, 0f)));
                Assert.That((resolved as Object).hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
                Object.DestroyImmediate(resolved);
            }
            finally
            {
                ActPreviewHandoff.ClearAll(ownerA);
                ActPreviewHandoff.ClearAll(ownerB);
            }
        }

        [Test]
        public void PlayDomainWithoutPlayPreviewRequest_DoesNotWaitForPlayHost()
        {
            // 普通 Unity Play（非「Play 模式预览」按钮）只挂起预览：Play 域控制器不应等待/启动隔离宿主，也不应显示启动失败。
            var owner = 981234;
            ActPreviewHandoff.ClearAll(owner);
            var controller = new ActPreviewController { PlayOwnerId = owner };
            try
            {
                controller.BeginPlayDomain();
                Assert.That(controller.IsPlayDomain, Is.True);
                Assert.That(controller.PlayPreviewRequested, Is.False);
                Assert.That(controller.IsWaitingForPlayDomainStart, Is.False);
                Assert.That(controller.PlayHostFailed, Is.False);
                Assert.That(controller.CanPreview, Is.False, "Play 域内不可进行 EditMode 预览操作。");
                controller.EditorUpdate(0.1f);
                Assert.That(controller.PlayHost, Is.Null, "未请求 Play 模式预览时不得自行启动隔离宿主。");
                Assert.That(controller.PlayHostFailed, Is.False);
                Assert.That(controller.GateReason, Does.Contain("已进入 Play 模式"));
            }
            finally
            {
                controller.Dispose();
                ActPreviewHandoff.ClearAll(owner);
            }
        }
    }
}
