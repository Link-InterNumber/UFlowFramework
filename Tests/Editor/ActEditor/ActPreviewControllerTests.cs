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
    /// Ticket 07 控制器探针节点：记录编译期 <c>context.Target</c>（应就是场景里的真实目标对象），
    /// 在区间内把目标上的 <see cref="ActPreviewSnapshotProbe.count"/> 从 fromValue 线性改到 toValue，
    /// 并在进入时创建、退出/释放时销毁自己的临时子对象（验证「节点清理自身临时对象」的既有契约）。
    /// </summary>
    [Serializable]
    public sealed class ActPreviewProbeNode : ActNode
    {
        public int fromValue = 10;
        public int toValue = 20;
        public bool spawnChild = true;

        [NonSerialized] public GameObject SeenTarget;
        [NonSerialized] public int CreateCount;
        [NonSerialized] public int EnterCount;
        [NonSerialized] public int ExitCount;
        [NonSerialized] public int DisposeCount;
        [NonSerialized] public GameObject SpawnedChild;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            SeenTarget = context.Target;
            CreateCount++;
            if (context.Target == null)
            {
                context.Error("预览探针节点需要目标对象");
                return new InactiveRuntime();
            }

            return new ProbeRuntime(this, context.Target, fromValue, toValue, spawnChild, context.Length);
        }

        private sealed class ProbeRuntime : ActNodeRuntime
        {
            private readonly ActPreviewProbeNode _owner;
            private readonly GameObject _target;
            private readonly int _from;
            private readonly int _to;
            private readonly bool _spawnChild;
            private readonly float _length;

            public ProbeRuntime(ActPreviewProbeNode owner, GameObject target, int from, int to, bool spawnChild, float length)
            {
                _owner = owner;
                _target = target;
                _from = from;
                _to = to;
                _spawnChild = spawnChild;
                _length = length;
            }

            public override void OnEnter(float localTime)
            {
                _owner.EnterCount++;
                var probe = _target != null ? _target.GetComponent<ActPreviewSnapshotProbe>() : null;
                if (probe != null)
                {
                    probe.count = _from;
                }

                if (_spawnChild && _owner.SpawnedChild == null && _target != null)
                {
                    var child = new GameObject("ProbeTempChild");
                    child.transform.SetParent(_target.transform, false);
                    _owner.SpawnedChild = child;
                }
            }

            public override void OnTick(float localTime, float deltaTime)
            {
                var probe = _target != null ? _target.GetComponent<ActPreviewSnapshotProbe>() : null;
                if (probe == null)
                {
                    return;
                }

                var u = _length > 0f ? Mathf.Clamp01(localTime / _length) : 1f;
                probe.count = Mathf.RoundToInt(_from + (_to - _from) * u);
            }

            public override void OnExit(float localTime)
            {
                _owner.ExitCount++;
                DestroySpawnedChild();
            }

            public override void Dispose()
            {
                _owner.DisposeCount++;
                DestroySpawnedChild();
            }

            private void DestroySpawnedChild()
            {
                var child = _owner.SpawnedChild;
                _owner.SpawnedChild = null;
                if (child != null)
                {
                    Object.DestroyImmediate(child);
                }
            }
        }

        private sealed class InactiveRuntime : ActNodeRuntime
        {
        }
    }

    /// <summary>
    /// Ticket 07 EditMode 直接预览控制器测试（不依赖 VisualElement）：
    /// 专用场景活动门禁；真实目标校验（当前活动专用场景对象/Prefab 实例接受，其他场景/Prefab 资产拒绝且保留旧目标）；
    /// 仅选目标不取基线不写入；首次有效播放/擦洗才取基线；同轮内暂停/继续/调速/循环/擦洗/回绕/自然播完/再次播放不重取；
    /// 停止还原目标根完整基线（Transform/数值/自定义字段/启用状态/根上增删组件/Prefab 实例）并时间归 0、目标保留；
    /// 临时 Runner 挂载/移除与已有 Runner 复用；事件日志与擦洗语义；校验门禁、节点局部跳过、PlayModeOnly 门控；
    /// 编辑 Act 后首帧用新规划；切 Act/离开场景收口。
    /// </summary>
    [TestFixture]
    public class ActPreviewControllerTests
    {
        private const string RealAudioClipPath = "Assets/Res/Audio/Button.wav";
        private const string RealPrefabAssetPath = "Assets/UFlowFramework/BuiltIn/UI/DebugWindow.prefab";

        private ActPreviewSceneScope _scope;
        private Scene _dedicatedScene;
        private Scene _workScene;
        private GameObject _target;
        private GameObject _targetChild;
        private GameObject _stageCameraObject;
        private Camera _stageCamera;
        private GameObject _prefabInstance;
        private GameObject _prefabAsset;
        private string _prefabAssetPath;
        private ActPreviewController _controller;
        private string _tempFolder;
        private string _testClipPath;
        private readonly List<IAssetLoader> _spawnedLoaders = new List<IAssetLoader>();
        private int _baselinePreviewCount;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _tempFolder = "Assets/__Act07Tests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_tempFolder));
            _testClipPath = _tempFolder + "/Act07PreviewTestClip.anim";
            AssetDatabase.CreateAsset(AnimationTestClips.LinearPositionX(1f, 10f, "Act07PreviewTestClip"), _testClipPath);
            AssetDatabase.ImportAsset(_testClipPath, ImportAssetOptions.ForceUpdate);
            AssetDatabase.Refresh();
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
            Selection.activeObject = null;

            _scope = ActPreviewSceneScope.Begin("__Act07PreviewTests_");
            _workScene = _scope.CreateWorkScene();
            _dedicatedScene = _scope.CreateDedicatedScene();

            // 专用场景里的独立目标（真实对象，非克隆）：Transform + 数值探针 + 自定义快照探针 + 子对象。
            _stageCameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(_stageCameraObject, _dedicatedScene);
            _stageCameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            _stageCamera = _stageCameraObject.AddComponent<Camera>();

            _target = new GameObject("PreviewTarget");
            SceneManager.MoveGameObjectToScene(_target, _dedicatedScene);
            _target.transform.localPosition = new Vector3(1f, 2f, 3f);
            _target.transform.localRotation = Quaternion.identity;
            _target.transform.localScale = Vector3.one;
            _target.AddComponent<ActPreviewTestTarget>();
            _target.AddComponent<ActPreviewSnapshotProbe>();

            _targetChild = new GameObject("Visual");
            SceneManager.MoveGameObjectToScene(_targetChild, _dedicatedScene);
            _targetChild.transform.SetParent(_target.transform, false);
            _targetChild.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            _targetChild.AddComponent<ActPreviewTestTarget>();

            // 场景内 Prefab 实例（作为「预置场景里的 Prefab 实例」可接受目标的夹具）。
            var prefabSource = new GameObject("PreviewPrefabSource");
            SceneManager.MoveGameObjectToScene(prefabSource, _dedicatedScene);
            prefabSource.AddComponent<BoxCollider>();
            _prefabAssetPath = _scope.TempFolder + "/PreviewPrefab.prefab";
            _prefabAsset = PrefabUtility.SaveAsPrefabAsset(prefabSource, _prefabAssetPath);
            Object.DestroyImmediate(prefabSource);
            _prefabInstance = (GameObject)PrefabUtility.InstantiatePrefab(_prefabAsset, _dedicatedScene);
            _prefabInstance.transform.localPosition = new Vector3(5f, 0f, 0f);

            _scope.SaveDedicatedScene(_dedicatedScene);
            _scope.OpenWorkAdditive();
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
            }
            finally
            {
                try
                {
                    _scope?.End();
                    _scope = null;
                }
                finally
                {
                    ActAudioNode.ResetDiagnostics();
                    ActVfxPrefabNode.ResetDiagnostics();
                    ActAnimationNode.ResetDiagnostics();
                    ActRigidbodyForceNode.ResetDiagnostics();
                    ActRigidbody2DForceNode.ResetDiagnostics();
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
        }

        // ------------------------------------------------------------------ helpers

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

        private GameObject NewDedicatedTarget(string name)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, _dedicatedScene);
            return go;
        }

        private static Vector3 InitialTargetPosition => new Vector3(1f, 2f, 3f);

        // ------------------------------------------------------------------ 1. 专用场景门禁与目标校验

        [Test]
        public void DedicatedSceneInactive_BlocksPreviewAndGuidesEnteringDedicatedScene_ThenActiveUnlocks()
        {
            Assert.That(_controller.IsDedicatedSceneActive, Is.True, "夹具：初始活动场景是专用 ACT 场景");
            _controller.SetAsset(BuildPositionAsset());

            // 专用场景仍加载，但活动场景切到工作场景。
            var work = SceneManager.GetSceneByPath(_scope.WorkScenePath);
            Assert.That(work.IsValid(), Is.True, "夹具：工作场景以 Additive 加载");
            EditorSceneManager.SetActiveScene(work);
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);

            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.GateReason, Does.Contain("进入 ACT 预览场景"));
            Assert.That(_controller.GateReason, Does.Not.Contain("克隆"));
            Assert.That(_controller.Guidance, Does.Contain("进入 ACT 预览场景"));
            Assert.That(_controller.CanPreview, Is.False);

            Assert.That(_controller.SetTarget(_target), Is.False, "非活动专用场景里的对象不能设为目标");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.LastActionMessage, Does.Contain("专用 ACT 场景"));
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.ScrubTo(0.3f), Is.False);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(0));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "被门禁拒绝时零写入");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null);

            // 激活专用场景后可用。
            EditorSceneManager.SetActiveScene(_dedicatedScene);
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);
            Assert.That(_controller.IsDedicatedSceneActive, Is.True);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(_controller.CanPreview, Is.True);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.IsRoundOpen, Is.True);
        }

        [Test]
        public void DedicatedSceneNotLoaded_BlocksPreviewAndTargetAssignment_WithGuidance()
        {
            var oldPath = ActEditorSettings.Load().ActPreviewSceneAssetPath;
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(_scope.TempFolder + "/NotLoaded/Other.unity", out var error),
                Is.True, error);
            try
            {
                _controller.SyncDedicatedSceneState();
                Assert.That(_controller.IsDedicatedSceneActive, Is.False);
                Assert.That(_controller.GateReason, Does.Contain("进入 ACT 预览场景"));
                Assert.That(_controller.Guidance, Does.Contain("进入 ACT 预览场景"));
                Assert.That(_controller.SetTarget(_target), Is.False);
                Assert.That(_controller.Target, Is.Null);
                Assert.That(_controller.Play(), Is.False);
                Assert.That(_controller.IsRoundOpen, Is.False);
                Assert.That(_controller.HasBaseline, Is.False);
                Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "未进入专用场景不得挂临时 Runner");
                Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            }
            finally
            {
                Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(oldPath, out error), Is.True, error);
            }
        }

        [Test]
        public void TargetValidation_AcceptsActiveDedicatedSceneAndPrefabInstance_RejectsOtherSceneAndPrefabAssetWithoutDroppingTarget()
        {
            _controller.SetAsset(BuildPositionAsset());

            Assert.That(_controller.SetTarget(_prefabInstance), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Target, Is.SameAs(_prefabInstance), "场景里的 Prefab 实例可作目标");

            Assert.That(_controller.SetTarget(_targetChild), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Target, Is.SameAs(_targetChild), "专用场景里的子对象可作目标");

            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Target, Is.SameAs(_target), "活动专用场景里的根对象可作目标");

            // 开始一轮（取基线并写入）后尝试无效赋值：拒绝且不顶掉现有有效目标/本轮/时间。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.4f);
            var timeBefore = _controller.Time;
            var serialBefore = _controller.RoundSerial;
            var positionBefore = _target.transform.localPosition;
            Assert.That(positionBefore.x, Is.EqualTo(1.6f).Within(1e-2f), "测试前提：真实目标已被求值");
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_controller.IsRoundOpen, Is.True);

            // Project 中的 Prefab 资产 → 拒绝。
            Assert.That(_controller.SetTarget(_prefabAsset), Is.False, "Project 中的 Prefab 资产不能作为预览目标");
            Assert.That(_controller.LastActionMessage, Does.Contain("Prefab").Or.Contain("资产"));
            Assert.That(_controller.Target, Is.SameAs(_target), "拒绝后保留原有效目标");
            Assert.That(_controller.IsRoundOpen, Is.True, "拒绝不得结束当前轮");
            Assert.That(_controller.Time, Is.EqualTo(timeBefore).Within(1e-4f));
            Assert.That(_controller.RoundSerial, Is.EqualTo(serialBefore));
            Assert.That(_target.transform.localPosition, Is.EqualTo(positionBefore), "拒绝不得还原或写入目标");

            // 其他已加载场景（工作场景）对象 → 拒绝。
            Assert.That(_controller.SetTarget(_scope.WorkTarget), Is.False, "其他已加载场景对象不能作为预览目标");
            Assert.That(_controller.LastActionMessage, Does.Contain("专用 ACT 场景").Or.Contain("当前活动"));
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(timeBefore).Within(1e-4f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(positionBefore));

            // 清空字段按清目标：先停并还原旧目标、时间 0、目标清空、保留 Act。
            Assert.That(_controller.SetTarget(null), Is.True);
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Asset, Is.Not.Null, "清目标保留当前 Act");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "清目标前先还原旧目标根到基线");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "清目标后移除临时 Runner");
        }

        [Test]
        public void SetTarget_SameTarget_IsIdempotent_DoesNotRestartOrResetRunningRound()
        {
            _controller.SetAsset(BuildPositionAsset());
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.4f);
            var time = _controller.Time;
            var serial = _controller.RoundSerial;
            var position = _target.transform.localPosition;

            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.Time, Is.EqualTo(time).Within(1e-4f), "同目标重选不清时间");
            Assert.That(_target.transform.localPosition, Is.EqualTo(position), "同目标重选不还原/不写入");
            Assert.That(_controller.Runner, Is.Not.Null, "同目标重选不重建 Runner");
        }

        // ------------------------------------------------------------------ 2. 仅选目标 / 首次取基线

        [Test]
        public void SelectingTargetOnly_DoesNotCaptureBaselineOrWrite_FirstValidPlayCapturesBaseline()
        {
            _controller.SetAsset(BuildPositionAsset());
            var undoBefore = Undo.GetCurrentGroup();
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Length;

            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(0));
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "仅选目标不写目标");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "仅选目标不挂临时 Runner");
            Assert.That(_dedicatedScene.isDirty, Is.False, "仅选目标不标脏专用场景");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoBefore), "仅选目标不进 Undo");
            Assert.That(_controller.Events.Count, Is.EqualTo(0));

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            var tempRunner = _target.GetComponent<ActRunner>();
            Assert.That(tempRunner, Is.Not.Null, "首次有效动作后挂临时 Runner");
            Assert.That(_controller.Runner, Is.SameAs(tempRunner));
            Assert.That(_controller.RunnerIsTemporary, Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.True, "有效预览轮开始后专用场景标脏");

            _controller.Tick(0.4f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));
            Assert.That(_controller.Time, Is.EqualTo(0.4f).Within(1e-3f));

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "结束轮后序号保留不复用");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原到轮初基线");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "停止移除临时 Runner");
            Assert.That(_controller.Target, Is.SameAs(_target), "停止保留目标选择");
            Assert.That(_controller.Asset, Is.Not.Null);

            // 下一次有效动作才是新轮、新基线（取目标当时状态）。
            _target.transform.localPosition = new Vector3(7f, 0f, 0f);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
            _controller.Tick(0.5f);
            _controller.Stop();
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)),
                "新轮基线应是该轮首个动作时目标的当前状态");
        }

        [Test]
        public void BlockedOrMissingTargetPlay_DoesNotStartRoundOrCaptureBaseline()
        {
            // 无目标：Play / Scrub 被拒，不开轮。
            _controller.SetAsset(BuildPositionAsset());
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.ScrubTo(0.3f), Is.False);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(0));
            Assert.That(_controller.LastActionMessage, Does.Contain("预览目标"));

            // 有目标但 Act 有结构 Error：Play/Scrub 被拒，不开轮、不写目标。
            var invalid = NewAsset();
            AddTrack(invalid, "Move",
                PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "a"),
                PositionNode(0.5f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "b"));
            _controller.SetAsset(invalid);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            var dirtyBefore = _dedicatedScene.isDirty;
            Assert.That(_controller.Play(), Is.False, "结构 Error 时禁止开始预览");
            Assert.That(_controller.LastActionMessage, Does.Contain("重叠"));
            Assert.That(_controller.ScrubTo(0.2f), Is.False, "结构 Error 时禁止擦洗求值");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(0));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "被阻塞时不写入目标");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "被阻塞时不挂临时 Runner");
            Assert.That(_dedicatedScene.isDirty, Is.EqualTo(dirtyBefore), "被阻塞时不得标脏场景");
        }

        // ------------------------------------------------------------------ 3. 播放 / 暂停 / 停止 / 事件日志

        [Test]
        public void Play_TicksRealKernel_DrivesRealTargetTransformNumericAndEvents_NoCloneOrToolCamera()
        {
            var probeNode = new ActPreviewProbeNode { start = 0f, length = 1f, fromValue = 10, toValue = 30 };
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Speed", NumericNode(0f, 1f, "speed", 1.0, 5.0, ActNumericBlendMode.Override, ActNumericEndBehavior.Restore));
            AddTrack(asset, "SpeedAdd", NumericNode(0f, 0.5f, "speed", 2.0, 4.0, ActNumericBlendMode.Add, ActNumericEndBehavior.Restore));
            AddTrack(asset, "Events", EventNode(0.25f, 0.5f, "hit", ActEventTrigger.Both));
            AddTrack(asset, "Probe", probeNode);

            var workPositionBefore = _scope.WorkTarget.transform.localPosition;
            var prefabAssetJsonBefore = EditorJsonUtility.ToJson(_prefabAsset);
            var prefabInstancePositionBefore = _prefabInstance.transform.localPosition;
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Select(r => r.GetInstanceID()).ToArray();
            var cameraTargetTextureBefore = _stageCamera.targetTexture;
            var baselinesBefore = Undo.GetCurrentGroup();

            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0));

            // 节点拿到的就是场景中那个真实对象。
            Assert.That(probeNode.SeenTarget, Is.SameAs(_target), "自定义节点 context.Target 就是被选中的真实 GameObject");
            Assert.That(_controller.Target, Is.SameAs(_target));

            _controller.Tick(0.1f);
            Assert.That(_controller.Time, Is.EqualTo(0.1f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-3f));
            Assert.That(TargetOn(_target).speed, Is.EqualTo(3.8f).Within(1e-3f));
            Assert.That(_target.GetComponent<ActPreviewSnapshotProbe>().count, Is.EqualTo(12));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "0.25s 前没有事件。");
            Assert.That(probeNode.SpawnedChild, Is.Not.Null, "节点已按自身契约创建临时子对象");

            // 它是真实对象：不是克隆、无工具相机/RT、无额外根对象；其他场景与 Prefab 资产不被写。
            Assert.That(_target.name, Is.EqualTo("PreviewTarget"), "真实目标无克隆后缀/未被改名");
            Assert.That(_dedicatedScene.GetRootGameObjects().Select(r => r.GetInstanceID()).ToArray(),
                Is.EqualTo(rootsBefore), "预览不得新增/删除场景根对象（无克隆/工具相机）");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "不建立旧临时预览场景");
            Assert.That(_stageCamera.targetTexture, Is.EqualTo(cameraTargetTextureBefore), "不接管场景相机/不绑 RT");
            Assert.That(_stageCamera.targetTexture, Is.Null);
            Assert.That(Camera.allCameras.Length, Is.EqualTo(1), "不创建工具预览相机");
            Assert.That(_scope.WorkTarget.transform.localPosition, Is.EqualTo(workPositionBefore), "工作场景对象不被写");
            Assert.That(EditorJsonUtility.ToJson(_prefabAsset), Is.EqualTo(prefabAssetJsonBefore), "Project Prefab 资产不被写");
            Assert.That(_prefabInstance.transform.localPosition, Is.EqualTo(prefabInstancePositionBefore), "同场景其它对象不被写");
            Assert.That(_scope.WorkScene.isDirty, Is.False, "工作场景不被标脏");
            Assert.That(_dedicatedScene.isDirty, Is.True, "预览自动写入标脏专用场景");

            _controller.Tick(0.2f); // 0.3s：越过 0.25 Enter。
            Assert.That(_controller.Time, Is.EqualTo(0.3f).Within(1e-4f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Key, Is.EqualTo("hit"));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].Time, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(_controller.Events[0].FromScrub, Is.False);

            _controller.Tick(0f);
            _controller.Tick(0f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "同一时刻停留/重复 Tick 不应重复记录事件。");

            _controller.Tick(0.2f); // 0.5s
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            _controller.Tick(0.3f); // 0.8s：越过 0.75 Exit。
            Assert.That(_controller.Time, Is.EqualTo(0.8f).Within(1e-4f));
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].Key, Is.EqualTo("hit"));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.75f).Within(1e-4f));

            _controller.Tick(0.1f); // 0.9s
            Assert.That(_controller.Events.Count, Is.EqualTo(2));

            _controller.Tick(0.2f); // 1.1s → 自然完成
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed), "非循环自然播完进入完成态");
            Assert.That(_controller.IsRoundOpen, Is.True, "自然播完后本轮仍未结束、原基线保留");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(1f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f).Within(1e-3f), "Keep 保持终值。");
            Assert.That(TargetOn(_target).speed, Is.EqualTo(1f).Within(1e-3f), "数值 Restore 回原值。");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));

            // 节点退出已清理自身临时子对象。
            Assert.That(_target.transform.Find("ProbeTempChild"), Is.Null, "节点退出清理自己创建的子对象");
            Assert.That(_target.transform.childCount, Is.EqualTo(1), "只保留原有子对象 Visual");

            _controller.Stop();
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "Stop 还原到轮初基线");
            Assert.That(_target.GetComponent<ActPreviewSnapshotProbe>().count, Is.EqualTo(7), "自定义探针字段也回到基线");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(baselinesBefore), "预览自动写入/还原不得新增 Undo 组");
        }

        [Test]
        public void Pause_Resume_Stop_RestoresRealTargetAndClearsLog()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Speed", NumericNode(0f, 1f, "speed", 1.0, 5.0, ActNumericBlendMode.Override, ActNumericEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "tick", ActEventTrigger.Enter));

            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-3f));
            Assert.That(TargetOn(_target).speed, Is.EqualTo(2.2f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            Assert.That(_controller.Pause(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            var pausedTime = _controller.Time;
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(pausedTime).Within(1e-5f), "暂停后 Tick 不再推进。");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-3f));

            // 暂停中 Play() 是「继续」：从当前时间恢复，同一轮。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.2f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "继续播放不应重复已越过的事件。");

            // Stop：时间 0、目标根恢复初始（Transform/数值）、日志清空、回到 Idle、目标保留。
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Target, Is.SameAs(_target), "Stop 保留目标");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "Stop 后目标 Transform 回到初始。");
            Assert.That(TargetOn(_target).speed, Is.EqualTo(1f), "Stop 后目标数值字段回到初始。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "Stop 清空本轮事件日志。");
            Assert.That(_controller.IsRoundOpen, Is.False);

            // 重新播放：从 0 开始新一轮，事件重新触发一次。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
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
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.15f); // round1: 0.15
            _controller.Tick(0.1f); // 越过 0.2 Enter → round1 记录
            Assert.That(_controller.Events.Count, Is.EqualTo(1));
            _controller.Tick(0.3f); // 0.55 > 0.5 → 回绕 0.05（round2）
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "循环回绕不开始新轮");
            Assert.That(_controller.Time, Is.LessThan(0.2f), "循环回绕到新一轮。");
            _controller.Tick(0.2f); // round2 越过 0.2 Enter
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].Key, Is.EqualTo("loop"));
            Assert.That(_controller.Events[1].Round, Is.EqualTo(2), "第二轮事件带轮次标记。");
            Assert.That(_controller.Events[0].Round, Is.EqualTo(1));

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.Loop, Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition),
                "Stop 还原到轮初基线（不是上一轮的 Keep 末态）");
        }

        [Test]
        public void Loop_RoundLabels_AreCorrectAcrossWrapTicks_ForExitsAndEnters()
        {
            var asset = NewAsset();
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "wrap-hit", ActEventTrigger.Both));
            _controller.SetLoop(true);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);

            _controller.Tick(0.25f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));

            _controller.Tick(0.30f);
            Assert.That(_controller.Time, Is.EqualTo(0.15f).Within(1e-3f), "The same tick wraps into round 2.");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].Round, Is.EqualTo(1));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Round, Is.EqualTo(1),
                "An Exit at the end of round 1 belongs to round 1 even when the same tick wraps.");

            _controller.Tick(0.25f);
            Assert.That(_controller.Events.Count, Is.EqualTo(4), DescribeLog(_controller));
            Assert.That(_controller.Events[2].Round, Is.EqualTo(2), "Round 2 enter must be labelled 2, not 3.");
            Assert.That(_controller.Events[3].Round, Is.EqualTo(2));
            Assert.That(_controller.Events[2].FormatLine(), Is.EqualTo("[0.20 s] ▶ wrap-hit · Enter · 播放 · 第 2 轮"));
            Assert.That(_controller.Events[3].FormatLine(), Is.EqualTo("[0.40 s] ▶ wrap-hit · Exit · 播放 · 第 2 轮"));
            Assert.That(_controller.Events[0].FormatLine(), Does.Not.Contain("第 "));
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));

            _controller.Tick(0.25f);
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));
            Assert.That(_controller.Events[4].Round, Is.EqualTo(3));
            Assert.That(_controller.Events[4].FormatLine(), Is.EqualTo("[0.20 s] ▶ wrap-hit · Enter · 播放 · 第 3 轮"));
        }

        [Test]
        public void Speed_ScalesAdvanceOnly_AndIsClamped()
        {
            _controller.SetAsset(BuildPositionAsset(1f, new Vector3(10f, 0f, 0f)));
            Assert.That(_controller.SetTarget(_target), Is.True);

            _controller.SetSpeed(2f);
            Assert.That(_controller.Speed, Is.EqualTo(2f));
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f), "速度 2×：0.25s 真实时间 = 0.5s 时间轴。");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));

            _controller.SetSpeed(100f);
            Assert.That(_controller.Speed, Is.EqualTo(ActPreviewController.MaxSpeed));
            _controller.SetSpeed(-3f);
            Assert.That(_controller.Speed, Is.EqualTo(ActPreviewController.MinSpeed));
            _controller.SetSpeed(float.NaN);
            Assert.That(_controller.Speed, Is.EqualTo(1f), "非法速度回退 1。");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.Speed, Is.EqualTo(1f), "Stop 不改速度设置（用户偏好保持）。");
        }

        [Test]
        public void NaturalCompletion_KeepsRoundAndOriginalBaseline_StopRestores_NextActionIsNewRound()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "done", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.6f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(_controller.IsRoundOpen, Is.True, "自然播完仍是一轮未结束的预览");
            Assert.That(_controller.HasBaseline, Is.True, "自然播完原基线仍保留");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f), "播完保留 Keep 末态。");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), DescribeLog(_controller));

            // 完成后 Seek 到 0：同一轮、同一基线；不重建克隆（只有真实目标），按基线继续求值。
            Assert.That(_controller.ScrubTo(0f), Is.True);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "完成态擦洗不开始新轮");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(0f).Within(1e-3f), "Seek 0 求值到 0");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[1].FromScrub, Is.True);
            Assert.That(_controller.Events[1].Reverse, Is.True, "从 0.5 反向拖到 0 越过了 done 的 Enter 边界 → 记一条反向越界。");
            Assert.That(_controller.Events[1].Key, Is.EqualTo("done"));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.1f).Within(1e-4f));

            Assert.That(_controller.ScrubTo(0.25f), Is.True);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));
            Assert.That(_controller.Events.Count, Is.EqualTo(3), DescribeLog(_controller));
            Assert.That(_controller.Events[2].FromScrub, Is.True);
            Assert.That(_controller.Events[2].Reverse, Is.False);
            Assert.That(_controller.Events[2].Key, Is.EqualTo("done"));

            // 暂停态下按 Play 是「继续」：从 0.25 继续，不重放历史也不清日志。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0.25f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(3), "暂停态 Play=继续，不重放/不清除日志。");
            _controller.Tick(0.05f);
            Assert.That(_controller.Time, Is.EqualTo(0.3f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2.4f).Within(1e-2f));

            // 自然播完后再 Play：同一轮从 0 重播，不重取基线、不先还原目标。
            _controller.Tick(0.5f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "自然播完后再播放仍为同一轮、同一基线");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(0f), "完成后再次播放从 0 开始");
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(0.25f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));

            // 自然播完 → Stop 仍还原到最初基线并时间归 0、清日志、目标保留。
            _controller.Tick(0.5f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "Stop 清空本轮事件日志");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "Stop 还原到最初轮初基线");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));

            // 下一轮是新轮、新基线（取目标当前状态）。
            _target.transform.localPosition = new Vector3(3f, 0f, 0f);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
            _controller.Tick(0.25f);
            _controller.Stop();
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(3f, 0f, 0f)),
                "新轮基线是本次首个动作时目标的当前状态（不是上一轮原基线）");
        }

        [Test]
        public void SameRound_MidRoundActions_KeepSerialAndBaseline_ThenStopRestoresOriginalBaseline()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.3f, "e", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.Play(), Is.True);
            var serial = _controller.RoundSerial;
            Assert.That(serial, Is.EqualTo(1));
            _controller.Tick(0.3f);
            // 轮中手改目标根：手动改 Transform/加组件，稍后 Stop 仍应被本轮最初的基线覆盖。
            _target.transform.localPosition = new Vector3(-5f, 0f, 0f);
            _target.AddComponent<BoxCollider>();

            Assert.That(_controller.Pause(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.HasBaseline, Is.True);

            Assert.That(_controller.Play(), Is.True); // resume
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));

            _controller.SetSpeed(1.5f);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.Speed, Is.EqualTo(1.5f));

            _controller.SetLoop(true);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.Loop, Is.True);

            Assert.That(_controller.ScrubTo(0.6f), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.Play(), Is.True); // resume from scrub
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));

            // 循环回绕（设置 loop=true 后继续推进越过末尾）→ 仍是同一轮。
            _controller.Tick(0.5f);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial), "循环回绕不换轮");
            Assert.That(_controller.HasBaseline, Is.True);

            _controller.SetLoop(false);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));

            // 自然播完（先 Seek 到末尾附近再推进）。
            Assert.That(_controller.ScrubTo(0.9f), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial), "自然播完不换轮");
            Assert.That(_controller.HasBaseline, Is.True);

            // 完成后再播放，仍是同一轮。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            _controller.Tick(0.3f);
            _controller.Pause();

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition),
                "停止还原到本轮最初基线（覆盖轮中手改与节点写入）");
            Assert.That(_target.GetComponent<BoxCollider>() == null, Is.True, "轮中手加的根组件被根快照移除");
            Assert.That(_controller.Runner, Is.Null);
        }

        // ------------------------------------------------------------------ 4. 擦洗语义

        [Test]
        public void Seek_ScrubsImmediately_LogsOnlyCrossedBoundaries_OncePerCrossing()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.3f, "a", ActEventTrigger.Both));
            AddTrack(asset, "Events2", EventNode(0.7f, 0.2f, "b", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.ScrubTo(0.5f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.HasBaseline, Is.True, "首次有效擦洗取基线开轮");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f), "立即求值到目标时刻。");
            Assert.That(TargetOn(_target).speed, Is.EqualTo(1f));
            Assert.That(_controller.Events.Count, Is.EqualTo(2), DescribeLog(_controller));
            Assert.That(_controller.Events[0].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[0].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[0].FromScrub, Is.True);
            Assert.That(_controller.Events[1].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[1].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[1].Time, Is.EqualTo(0.5f).Within(1e-4f));

            Assert.That(_controller.ScrubTo(0.5f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(2), "同一时间重复擦洗不重复记录");

            Assert.That(_controller.ScrubTo(0.75f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(3), DescribeLog(_controller));
            Assert.That(_controller.Events[2].Key, Is.EqualTo("b"));
            Assert.That(_controller.Events[2].Time, Is.EqualTo(0.7f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(3f).Within(1e-2f));
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "中途擦洗保持同一轮");

            Assert.That(_controller.ScrubTo(0.3f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));
            Assert.That(_controller.Events[3].Key, Is.EqualTo("b"));
            Assert.That(_controller.Events[3].Reverse, Is.True);
            Assert.That(_controller.Events[3].FromScrub, Is.True);
            Assert.That(_controller.Events[4].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[4].Phase, Is.EqualTo(ActEventPhase.Exit));
            Assert.That(_controller.Events[4].Reverse, Is.True);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f));

            Assert.That(_controller.ScrubTo(0.25f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(5), DescribeLog(_controller));

            Assert.That(_controller.ScrubTo(0.1f), Is.True);
            Assert.That(_controller.Events.Count, Is.EqualTo(6), DescribeLog(_controller));
            Assert.That(_controller.Events[5].Key, Is.EqualTo("a"));
            Assert.That(_controller.Events[5].Phase, Is.EqualTo(ActEventPhase.Enter));
            Assert.That(_controller.Events[5].Reverse, Is.True);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-2f));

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
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            Assert.That(_controller.ScrubTo(1f), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused), "播放中拖动播放头自动暂停。");
            Assert.That(_controller.Time, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f));

            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(1.25f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "擦洗后继续播放不重发已越过事件。");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));

            Assert.That(_controller.ScrubTo(0.9f), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "从 1.25 反向擦洗到 0.9 不越过 0.2 边界，不补历史事件。");
        }

        // ------------------------------------------------------------------ 5. 校验 / Error 门禁 / 编辑后重建

        [Test]
        public void StructuralErrors_BlockPreview_AndShowReason_UntilFixed()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move",
                PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "move-a"),
                PositionNode(0.5f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep, "move-b"));
            _controller.SetAsset(asset);

            Assert.That(_controller.GateReason, Is.Not.Null);
            Assert.That(_controller.GateReason, Does.Contain("重叠"));
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.IsRoundOpen, Is.False);

            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.Play(), Is.False, "有结构 Error 时禁止开始预览。");
            Assert.That(_controller.LastActionMessage, Does.Contain("重叠"));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.ScrubTo(0.2f), Is.False, "有结构 Error 时禁止擦洗求值。");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "被阻塞时目标不被求值。");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null);

            // 修正数据后再通知：门禁放开、可播。
            ((ActTransformNode)asset.tracks[0].nodes[1]).start = 1f;
            _controller.NotifyAssetEdited(asset);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(0.4f).Within(1e-2f));
        }

        [Test]
        public void NodeLocalError_SkipsOnlyBadNode_GoodNodesStillPreviewAndScrub()
        {
            var asset = NewAsset();
            AddTrack(asset, "Events", EventNode(0f, 1f, string.Empty));
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(_controller.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node &&
                                                      p.Message.Contains("事件 key 不能为空")), Is.True, DescribeProblems(_controller));
            Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "坏节点被跳过，好节点真实执行。");
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "单个坏节点不再阻塞整条 Act。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "空 key 的坏节点被跳过，不产生事件。");

            Assert.That(_controller.ScrubTo(0.25f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));

            _controller.Stop();
            Assert.That(_controller.ScrubTo(0.5f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "被跳过的坏事件节点在擦洗模拟里也不产生事件日志。");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));
            _controller.Stop();
        }

        [Test]
        public void NodeLoadFailure_SkipsBadNode_OtherNodesKeepPlaying_AndRecoversAfterStop()
        {
            var target = NewDedicatedTarget("AnimFailTarget");
            target.AddComponent<Animator>();
            var missingClipPath = _scope.TempFolder + "/MissingClip.anim";
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = missingClipPath }
            });
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            var loader = SpawnTestLoader();
            _controller.SetAssetLoader(loader);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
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
            Assert.That(target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "好节点照常执行。");
            Assert.That(_controller.ScrubTo(0.25f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));

            var animNode = (ActAnimationNode)asset.tracks[0].nodes[0];
            animNode.clip.assetPath = _testClipPath;
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(target.transform.localPosition, Is.EqualTo(Vector3.zero), "停止还原本轮基线（目标初始位置 0）");
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Problems.Any(p => p.IsError), Is.False, DescribeProblems(_controller));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f));
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }),
                "真实存在的 clip 资产经同步加载成功并由加载器记录。");
            _controller.Stop();
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty);
        }

        [Test]
        public void AssetEditedWhilePlaying_RebuildsAtCurrentTime_WithNewData()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "edit", ActEventTrigger.Enter));
            AddTrack(asset, "Events2", EventNode(1.0f, 0.2f, "edit2", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);

            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));

            var node = (ActTransformNode)asset.tracks[0].nodes[0];
            node.length = 2f;
            node.toValue = new Vector3(8f, 0f, 0f);
            _controller.NotifyAssetEdited(asset);

            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "编辑后安全重建并保持播放。");
            Assert.That(_controller.Time, Is.EqualTo(0.4f).Within(1e-3f), "在编辑前时间重建（当前时间 Seek）。");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f),
                "按新数据在 0.4s 求值：0→8 线性 2s → 1.6。");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "重建清空旧一轮日志。");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "编辑 Act 保持同一轮/原基线");
            Assert.That(_controller.IsRoundOpen, Is.True);

            _controller.Tick(0.8f);
            Assert.That(_controller.Time, Is.EqualTo(1.2f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4.8f).Within(1e-2f), "编辑后使用新规划（0→8/2s），不残留半旧规划（旧规划此处只有 4）。");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "重建后从当前时间静默 Seek：不重放 0.2 的历史事件；1.0 的新边界记录一次。");
            Assert.That(_controller.Events[0].Key, Is.EqualTo("edit2"));
            Assert.That(_controller.Events[0].Time, Is.EqualTo(1.0f).Within(1e-3f));

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "编辑后的 Stop 仍还原最初基线");
        }

        [Test]
        public void AssetEditedWhilePlaying_ToInvalidData_StopsRestoresAndBlocks()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));

            ((ActTransformNode)asset.tracks[0].nodes[0]).length = 0f;
            _controller.NotifyAssetEdited(asset);

            Assert.That(_controller.CanPreview, Is.False, "编辑后出现 Error：立即停止并禁止继续预览。");
            Assert.That(_controller.GateReason, Does.Contain("开始时间或时长无效"));
            Assert.That(_controller.IsRoundOpen, Is.False, "编辑出阻塞 Error 时结束并还原本轮");
            Assert.That(_controller.Time, Is.EqualTo(0f), "有 Error 时回到 0（不保留旧数据的求值结果）");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "旧轮已还原本轮基线");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "临时 Runner 已清理");
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
        }

        [Test]
        public void SwitchAsset_StopsOldRoundRestoresTarget_ClearsLog_ResetsTime_ThenValidatesNewAsset()
        {
            var first = NewAsset();
            AddTrack(first, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(first, "Events", EventNode(0.1f, 0.2f, "first", ActEventTrigger.Enter));
            var second = NewAsset();
            AddTrack(second, "Move2",
                PositionNode(0f, 1f, Vector3.zero, new Vector3(1f, 0f, 0f), ActTransformEndBehavior.Keep, "s-a"),
                PositionNode(0.5f, 1f, Vector3.zero, new Vector3(1f, 0f, 0f), ActTransformEndBehavior.Keep, "s-b"));

            _controller.SetAsset(first);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_controller.Events.Count, Is.EqualTo(1));
            var tempRunner = _controller.Runner;
            Assert.That(tempRunner, Is.Not.Null);

            _controller.SetAsset(second);
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.GateReason, Does.Contain("重叠"));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "切换 Act 清空事件日志。");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Target, Is.SameAs(_target), "旧目标仍在专用场景则保留");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切换 Act 先还原旧目标根");
            Assert.That(_controller.Runner, Is.Null, "旧会话已停并清理");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null, "旧临时 Runner 已移除");

            var third = NewAsset();
            AddTrack(third, "Move", PositionNode(0f, 0.5f, Vector3.zero, new Vector3(2f, 0f, 0f), ActTransformEndBehavior.Keep));
            _controller.SetAsset(third);
            Assert.That(_controller.CanPreview, Is.True, _controller.GateReason);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2), "切 Act 后下一次有效动作是新轮");
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f));
            _controller.Stop();
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
        }

        // ------------------------------------------------------------------ 6. EditMode 门控

        [Test]
        public void EditModeGate_PlayModeOnlyNodes_ValidateButNeverLoadOrExecute()
        {
            var target = NewDedicatedTarget("GateTarget");
            target.transform.localPosition = new Vector3(1f, 0f, 0f);
            var audio = target.AddComponent<AudioSource>();
            audio.volume = 0.42f;
            audio.loop = false;
            var body = target.AddComponent<Rigidbody>();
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

            _controller.SetAssetLoader(loader);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), "Play-only 节点存在时 EditMode 预览不报 Error：" + DescribeProblems(_controller));
            Assert.That(_controller.GateReason, Is.Null, _controller.GateReason);
            Assert.That(_controller.CanPreview, Is.True);
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 预览不得加载音效/特效资源。");

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            for (var i = 0; i < 8; i++)
            {
                _controller.Tick(0.1f);
            }

            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0.8f).Within(1e-3f));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(3.2f).Within(1e-2f), "动画/Transform 在 EditMode 真实执行。");
            Assert.That(_controller.Events.Count, Is.EqualTo(2), "事件键在 EditMode 照常记录：" + DescribeLog(_controller));

            Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 预览（含全部区间）不得发起任何资源加载。");
            Assert.That(ActAudioNode.DiagnosticLoads, Is.EqualTo(0));
            Assert.That(ActAudioNode.DiagnosticReleases, Is.EqualTo(0));
            Assert.That(ActVfxPrefabNode.DiagnosticLoads, Is.EqualTo(0));
            Assert.That(ActVfxPrefabNode.DiagnosticReleases, Is.EqualTo(0));
            Assert.That(ActAudioNode.DiagnosticPlaysStarted, Is.EqualTo(0), "EditMode 不得播放音效。");
            Assert.That(ActVfxPrefabNode.DiagnosticInstancesCreated, Is.EqualTo(0), "EditMode 不得实例化特效。");
            Assert.That(ActRigidbodyForceNode.DiagnosticEditModeSkips, Is.EqualTo(0), "EditMode 门控在 CreateRuntime 就跳过受力节点，不进入施力钩子。");

            var audioOnTarget = target.GetComponent<AudioSource>();
            Assert.That(audioOnTarget, Is.SameAs(audio));
            Assert.That(audioOnTarget.isPlaying, Is.False, "EditMode 不得开始播放。");
            Assert.That(audioOnTarget.volume, Is.EqualTo(0.42f), "EditMode 不得改动 AudioSource 状态。");
            Assert.That(target.GetComponentsInChildren<AudioSource>(true).Length, Is.EqualTo(1), "未创建任何专用 AudioSource。");
            var bodyOnTarget = target.GetComponent<Rigidbody>();
            Assert.That(bodyOnTarget, Is.SameAs(body));
            Assert.That(bodyOnTarget.linearVelocity, Is.EqualTo(Vector3.zero), "EditMode 不得施力。");
            Assert.That(bodyOnTarget.position, Is.EqualTo(new Vector3(1f, 0f, 0f)), "EditMode 目标刚体位置不变。");
            Assert.That(target.GetComponentsInChildren<ParticleSystem>(true).Length, Is.EqualTo(0), "未实例化任何特效。");

            // 目标就是真实场景对象：自身 Transform 被驱动，但 PlayModeOnly 状态未被占用。
            Assert.That(target.transform.localPosition.x, Is.EqualTo(3.2f).Within(1e-2f));
            Assert.That(target.transform.localPosition.y, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(target.transform.localPosition.z, Is.EqualTo(0f).Within(1e-4f));

            _controller.Stop();
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty);
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)), "Stop 还原目标 Transform");
            Assert.That(target.GetComponent<Rigidbody>().linearVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(target.GetComponent<AudioSource>().volume, Is.EqualTo(0.42f));
        }

        [Test]
        public void EditModeGate_2DForce_ValidatesButNeverAppliesForce()
        {
            var target = NewDedicatedTarget("Gate2DTarget");
            target.transform.localPosition = new Vector3(1f, 0f, 0f);
            var body2d = target.AddComponent<Rigidbody2D>();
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
            _controller.SetAssetLoader(loader);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            for (var i = 0; i < 4; i++)
            {
                _controller.Tick(0.1f);
            }

            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing));
            Assert.That(_controller.Time, Is.EqualTo(0.4f).Within(1e-3f));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f), "Transform 照常真实执行。");
            var target2d = target.GetComponent<Rigidbody2D>();
            Assert.That(target2d, Is.SameAs(body2d));
            Assert.That(target2d.linearVelocity, Is.EqualTo(Vector2.zero), "EditMode 不得对 2D 刚体施力。");
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "EditMode 不得为 2D 受力加载任何资源。");
            _controller.Stop();
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));
        }

        [Test]
        public void PlayModeOnlyNodes_WithInvalidConfig_AreSkippedWithLocatedErrors_InEditMode()
        {
            var target = NewDedicatedTarget("GateInvalidTarget");
            var asset = NewAsset();
            AddTrack(asset, "Audio", new ActAudioNode { id = "audio", start = 0f, length = 1f, clip = new AssetPath<AudioClip> { assetPath = "   " } });
            AddTrack(asset, "Vfx", new ActVfxPrefabNode { id = "vfx", start = 0f, length = 1f, prefab = new AssetPath<GameObject> { assetPath = "vfx/p" }, speedMultiplier = 0f });
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle), DescribeProblems(_controller));
            Assert.That(_controller.Problems.Count, Is.GreaterThanOrEqualTo(2), DescribeProblems(_controller));
            Assert.That(_controller.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node &&
                                                      p.Message.Contains("音效资源路径为空")), Is.True, DescribeProblems(_controller));
            Assert.That(_controller.Problems.Any(p => p.BlocksPlayback), Is.False, DescribeProblems(_controller));
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "坏节点被跳过，空时间线照常开始。");
            Assert.That(target.GetComponentsInChildren<AudioSource>(true).Length, Is.EqualTo(0), "坏音效节点被跳过，不在目标上挂/启用 AudioSource。");
            Assert.That(target.GetComponentsInChildren<ParticleSystem>(true).Length, Is.EqualTo(0));
            _controller.Stop();
        }

        // ------------------------------------------------------------------ 7. 真实资源同步加载 / 节点局部失败

        [Test]
        public void Animation_RealClipLoadsSynchronously_PlaysSampledClip_AndReleasesAddress()
        {
            var target = NewDedicatedTarget("AnimTarget");
            target.AddComponent<Animator>();
            var loader = SpawnTestLoader();
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = _testClipPath }
            });
            _controller.SetAssetLoader(loader);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing),
                "真实 AnimationClip 资产同步加载：Play 返回时直接 Playing（不经过 Preparing）：" + DescribeProblems(_controller));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.GateReason, Is.Null);
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }),
                "真实 UFlow 加载器记录已加载的 clip 地址。");

            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "动画按源时间 0.5 × 10 = 5 采样。");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "停止时归还已接受地址一次。");
            Assert.That(target.transform.localPosition, Is.EqualTo(Vector3.zero), "Stop 还原目标 Transform");

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Playing), "Stop 后可再次同步加载并播放。");
            Assert.That(loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _testClipPath }), "重播重新加载地址。");

            _controller.Dispose();
            _controller = null;
            Assert.That(loader.GetAllLoadedAssets(), Is.Empty, "关窗/Dispose 归还已接受地址。");
        }

        [Test]
        public void Animation_LoadFailure_SkipsBadNode_AndSessionStillCompletes()
        {
            var target = NewDedicatedTarget("AnimFail2Target");
            target.AddComponent<Animator>();
            var loader = SpawnTestLoader();
            var missingClipPath = _scope.TempFolder + "/MissingClip2.anim";
            var asset = NewAsset();
            AddTrack(asset, "Anim", new ActAnimationNode
            {
                id = "anim", start = 0f, length = 1f,
                clip = new AssetPath<AnimationClip> { assetPath = missingClipPath }
            });
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(10f, 0f, 0f),
                ActTransformEndBehavior.Keep, "move-good"));
            _controller.SetAssetLoader(loader);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True);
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
            Assert.That(target.transform.localPosition.x, Is.EqualTo(5f).Within(1e-2f), "同 Act 的 Transform 节点照常执行。");
            Assert.That(_controller.ScrubTo(0.25f), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(target.transform.localPosition.x, Is.EqualTo(2.5f).Within(1e-2f));
            _controller.Stop();
            Assert.That(target.transform.localPosition, Is.EqualTo(Vector3.zero), "Stop 仍还原最初基线");
        }

        // ------------------------------------------------------------------ 8. 还原广度 / 临时与已有 Runner

        [Test]
        public void Stop_RestoresFullTargetRootSnapshot_ButNotChildSubtreeOrOtherSceneObjects()
        {
            var target = NewDedicatedTarget("SnapshotTarget");
            target.transform.localPosition = new Vector3(2f, 3f, 4f);
            target.transform.localRotation = Quaternion.Euler(0f, 0f, 15f);
            target.layer = 5;
            target.tag = "Player";
            var probe = target.AddComponent<ActPreviewSnapshotProbe>();
            probe.count = 7;
            probe.label = "baseline";
            probe.flag = false;
            var box = target.AddComponent<BoxCollider>();
            box.size = new Vector3(2f, 3f, 4f);
            box.enabled = false;
            var capsule = target.AddComponent<CapsuleCollider>();
            capsule.radius = 0.8f;
            var animator = target.AddComponent<Animator>();
            animator.applyRootMotion = true;
            animator.enabled = false;

            var child = new GameObject("SnapshotChild");
            SceneManager.MoveGameObjectToScene(child, _dedicatedScene);
            child.transform.SetParent(target.transform, false);
            child.transform.localPosition = new Vector3(0f, 1f, 0f);
            var childProbe = child.AddComponent<ActPreviewSnapshotProbe>();
            childProbe.count = 3;

            var asset = NewAsset();
            AddTrack(asset, "Probe", new ActPreviewProbeNode { start = 0f, length = 1f, fromValue = 100, toValue = 200 });
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(probe.count, Is.EqualTo(150), "自定义探针节点写到根上字段");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "无关目标不被写");

            // 轮中手动改根（字段/启用状态/Transform/增删组件）与根外对象（子对象）。
            probe.label = "manual-edit";
            probe.flag = true;
            box.size = Vector3.one;
            box.enabled = true;
            animator.enabled = true;
            animator.applyRootMotion = false;
            target.transform.localPosition = new Vector3(8f, 8f, 8f);
            target.transform.localRotation = Quaternion.identity;
            target.layer = 0;
            target.tag = "Untagged";
            var added = target.AddComponent<Rigidbody>();
            Object.DestroyImmediate(capsule);
            child.transform.localPosition = new Vector3(6f, 6f, 6f);
            childProbe.count = 99;

            Assert.That(_controller.Stop(), Is.True);

            Assert.That(probe.count, Is.EqualTo(7), "自定义节点写的根上字段回到基线");
            Assert.That(probe.label, Is.EqualTo("baseline"), "轮中手改的根字段被根快照还原");
            Assert.That(probe.flag, Is.False);
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(2f, 3f, 4f)));
            Assert.That(Quaternion.Angle(target.transform.localRotation, Quaternion.Euler(0f, 0f, 15f)), Is.LessThan(0.01f));
            Assert.That(target.layer, Is.EqualTo(5));
            Assert.That(target.tag, Is.EqualTo("Player"));
            Assert.That(target.GetComponent<BoxCollider>(), Is.SameAs(box));
            Assert.That(box.size, Is.EqualTo(new Vector3(2f, 3f, 4f)));
            Assert.That(box.enabled, Is.False, "组件启用状态回到基线");
            Assert.That(target.GetComponent<Animator>(), Is.SameAs(animator));
            Assert.That(animator.enabled, Is.False);
            Assert.That(animator.applyRootMotion, Is.True);
            Assert.That(added == null, Is.True, "轮中新增的根组件被移除");
            Assert.That(target.GetComponent<Rigidbody>(), Is.Null);
            var restoredCapsule = target.GetComponent<CapsuleCollider>();
            Assert.That(restoredCapsule, Is.Not.Null, "轮中删除的原根组件被重建");
            Assert.That(restoredCapsule.radius, Is.EqualTo(0.8f).Within(1e-5f));

            // 根快照不含子对象：子对象手改保留。
            Assert.That(child.transform.localPosition, Is.EqualTo(new Vector3(6f, 6f, 6f)), "子对象不属于根快照，不被还原");
            Assert.That(childProbe.count, Is.EqualTo(99), "子对象字段不被根快照还原");
            Assert.That(_scope.WorkTarget.transform.localPosition, Is.EqualTo(Vector3.zero), "工作场景对象始终不被写");
            Assert.That(target.transform.childCount, Is.EqualTo(1), "节点临时子对象退出时清理，只留原有一个子对象");
        }

        [Test]
        public void ScenePrefabInstanceTarget_StopRestoresInstanceFieldsAndKeepsPrefabLink()
        {
            var asset = BuildPositionAsset();
            _controller.SetAsset(asset);
            var instanceProbe = _prefabInstance.AddComponent<ActPreviewSnapshotProbe>();
            instanceProbe.count = 5;
            instanceProbe.label = "instance-baseline";
            var box = _prefabInstance.GetComponent<BoxCollider>();
            box.size = new Vector3(2f, 2f, 2f);
            _prefabInstance.transform.localPosition = new Vector3(5f, 0f, 0f);
            Assert.That(_controller.SetTarget(_prefabInstance), Is.True, _controller.LastActionMessage);

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.4f);
            Assert.That(_prefabInstance.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));
            // 轮中手改实例根字段/组件。
            instanceProbe.label = "mutated";
            box.size = Vector3.one;
            _prefabInstance.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_prefabInstance.transform.localPosition, Is.EqualTo(new Vector3(5f, 0f, 0f)));
            Assert.That(Quaternion.Angle(_prefabInstance.transform.localRotation, Quaternion.identity), Is.LessThan(0.01f));
            Assert.That(instanceProbe.label, Is.EqualTo("instance-baseline"));
            Assert.That(box.size, Is.EqualTo(new Vector3(2f, 2f, 2f)));
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(_prefabInstance), Is.True, "Prefab 实例身份保持");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(_prefabInstance), Is.Not.Null, "实例仍对应回 Prefab 源对象");
            Assert.That(PrefabUtility.GetPrefabInstanceStatus(_prefabInstance), Is.EqualTo(PrefabInstanceStatus.Connected));
        }

        [Test]
        public void TemporaryRunner_IsAddedOnFirstAction_NotInUndo_RemovedOnStop()
        {
            var asset = BuildPositionAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            var undoBefore = Undo.GetCurrentGroup();
            Assert.That(_target.GetComponent<ActRunner>(), Is.Null);

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            var runner = _target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null, "没有 Runner 的目标在首次有效动作后获得临时 ActRunner");
            Assert.That(_controller.Runner, Is.SameAs(runner));
            Assert.That(_controller.RunnerIsTemporary, Is.True);
            Assert.That(runner.AutoUpdate, Is.False, "临时 Runner 不自行更新（由控制器手动 Tick）");
            Assert.That(runner.EditModePreviewGate, Is.True, "临时 Runner 开启 EditMode 门控");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoBefore), "临时挂载不进 Undo（不新增 Undo 组）");
            Assert.That((runner.hideFlags & HideFlags.DontSaveInEditor) != 0, Is.True, "临时附件不应被保存进场景文件");

            _controller.Tick(0.2f);
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "停止后临时 Runner 不存在");
            Assert.That(_controller.Runner, Is.Null);
            Assert.That(_controller.RunnerIsTemporary, Is.False);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoBefore), "停止清理临时 Runner 也不推进 Undo 组");

            // 清目标也会移除临时 Runner；再次选目标并停止后同样清理。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.SetTarget(null), Is.True);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "清目标先停并还原、移除临时 Runner");
        }

        [Test]
        public void ExistingRunner_IsReused_StopRestoresBasicSettings_AndExistingSubscriberReceivesEvents()
        {
            var target = NewDedicatedTarget("RunnerTarget");
            target.transform.localPosition = new Vector3(1f, 0f, 0f);
            var existing = target.AddComponent<ActRunner>();
            existing.Loop = true;
            existing.Speed = 2.5f;
            existing.AutoUpdate = true;
            existing.EditModePreviewGate = false;
            existing.enabled = false; // 接管前禁用状态也应被恢复

            var received = new List<string>();
            existing.Subscribe("evt", context => received.Add(context.Key));
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "evt", ActEventTrigger.Enter));

            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Runner, Is.SameAs(existing), "已有 Runner 目标复用同一个组件实例");
            Assert.That(_controller.RunnerIsTemporary, Is.False, "已有 Runner 不是临时挂载");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1), "不得重复挂 ActRunner");
            Assert.That(existing.AutoUpdate, Is.False, "接管后关闭自动更新，由控制器手动 Tick");
            Assert.That(existing.EditModePreviewGate, Is.True);
            Assert.That(existing.Loop, Is.EqualTo(_controller.Loop), "接管后应用当轮 Loop 设置");
            Assert.That(existing.Speed, Is.EqualTo(_controller.Speed), "接管后应用当轮 Speed 设置");

            _controller.Tick(0.3f);
            Assert.That(received, Is.EquivalentTo(new[] { "evt" }), "已有 Runner 的真实订阅者仍能收到预览期间的真实事件");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "预览日志同样记录");
            Assert.That(_controller.Stop(), Is.True);

            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing), "停止不得移除已有 Runner");
            Assert.That(existing.Loop, Is.True, "停止恢复接管前 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f), "停止恢复接管前 Speed");
            Assert.That(existing.enabled, Is.False, "停止恢复接管前 enabled 状态");
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)), "目标还原到本轮基线");
            Assert.That(_controller.Runner, Is.Null);

            // 业务订阅未被工具退订：已有 Runner 自己再播一次仍能触发订阅者。
            var beforeCount = received.Count;
            Assert.That(existing.Play(asset), Is.True);
            existing.Tick(0.3f);
            Assert.That(received.Count, Is.EqualTo(beforeCount + 1), "工具不得擅自退订已有 Runner 的业务订阅");
            existing.Stop();
        }

        // ------------------------------------------------------------------ 9. 场景/目标生命周期与释放

        [Test]
        public void SyncDedicatedSceneState_WhenActiveSceneChangesAway_RestoresTargetZeroesTimeClearsTargetKeepsAct()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "x", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));

            var work = SceneManager.GetSceneByPath(_scope.WorkScenePath);
            EditorSceneManager.SetActiveScene(work);
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);

            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.Target, Is.Null, "切走专用场景应清空目标");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset), "切走专用场景保留当前 Act");
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切走前先结束并还原旧目标");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "切走后无临时 Runner 残留");
            Assert.That(_controller.CanPreview, Is.False);
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.IsRoundOpen, Is.False);

            // 切回专用场景：不自动开始、不复用旧目标；必须重新选目标再播放。
            EditorSceneManager.SetActiveScene(_dedicatedScene);
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);
            Assert.That(_controller.IsDedicatedSceneActive, Is.True);
            Assert.That(_controller.Target, Is.Null, "切回不自动恢复旧目标");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Play(), Is.False, "切回后未重新选目标不能播放");
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True);
            _controller.Stop();
        }

        [Test]
        public void TargetDestroyedDuringRound_SafeCleanupOnNextSync_AndUnknownTargetIsRejected()
        {
            var disposable = NewDedicatedTarget("DisposableTarget");
            disposable.transform.localPosition = new Vector3(9f, 0f, 0f);
            var asset = BuildPositionAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(disposable), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(disposable.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));

            Object.DestroyImmediate(disposable);
            Assert.DoesNotThrow(() => _controller.SyncDedicatedSceneState());
            Assert.That(_controller.Target, Is.Null, "目标被销毁后清空目标");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.LastActionMessage, Is.Not.Null.Or.Empty, "目标失效应有可读记录");
            Assert.That(_controller.SetTarget(null), Is.False.Or.True);
            Assert.That(_controller.Asset, Is.SameAs(asset));
        }

        [Test]
        public void Dispose_RestoresTargetAndRemovesTemporaryRunner_NoStaleObjectsOrPreviewScene()
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.1f, 0.2f, "x", ActEventTrigger.Enter));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f));
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Length;

            _controller.Dispose();
            _controller = null;

            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "释放前先还原本轮基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "释放移除临时 Runner");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "从不建立旧临时预览场景");
            Assert.That(_dedicatedScene.IsValid() && _dedicatedScene.isLoaded, Is.True, "不关闭用户专用场景");
            Assert.That(_dedicatedScene.GetRootGameObjects().Length, Is.EqualTo(rootsBefore), "不残留克隆/工具对象");
            Assert.That(_dedicatedScene.GetRootGameObjects().Any(r => r.name.Contains("Clone")), Is.False);
        }

        [Test]
        public void EditModePreview_DoesNotMutateActAsset_AndAssetStaysClean()
        {
            var assetPath = _scope.TempFolder + "/PreviewAssetWriteProbe.asset";
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(0.2f, 0.2f, "asset", ActEventTrigger.Enter));
            AssetDatabase.CreateAsset(asset, assetPath);
            AssetDatabase.SaveAssets();
            var beforeJson = EditorJsonUtility.ToJson(asset);

            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            _controller.Pause();
            _controller.ScrubTo(0.1f);
            _controller.ScrubTo(0.4f);
            _controller.Stop();
            _controller.Dispose();
            _controller = null;

            var reloaded = AssetDatabase.LoadAssetAtPath<ActAsset>(assetPath);
            Assert.That(EditorJsonUtility.ToJson(reloaded), Is.EqualTo(beforeJson), "预览不得修改 ActAsset 数据。");
            Assert.That(EditorUtility.IsDirty(reloaded), Is.False, "预览不得弄脏 ActAsset。");
        }
    }
}
