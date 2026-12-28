using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 07 真实窗口级回归：<see cref="ActEditorWindow"/> 在专用 ACT 场景未激活时禁用预览控件并给出进入引导；
    /// 真实点击「进入 ACT 预览场景」后控件可用；原生 ObjectField 接受活动专用场景对象、拒绝其他场景对象与
    /// Project Prefab 资产并回滚显示、不顶掉现有有效目标，也不随普通 Scene 选择自动换目标；
    /// 真实指针点击播放/暂停/停止与刻度尺拖动驱动的是专用场景里的真实目标（无克隆/无旧预览场景/无 RT）；
    /// 停止还原目标根、时间归 0、目标保留；Play 模式按钮是可用的真实 Play 入口（取消保存提示留在 EditMode）；ticket 10 覆盖。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowDirectPreviewTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private ActPreviewSceneScope _scope;
        private string _assetPath;
        private GameObject _target;
        private GameObject _otherTarget;
        private GameObject _prefabInstance;
        private GameObject _stageCameraObject;
        private Camera _stageCamera;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private int _baselinePreviewCount;
        private int _baselineRtCount;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            SessionState.EraseString(SidebarTabKey);
            SessionState.EraseString(AssetKey);
            SessionState.EraseString(SelectionKey);
            Selection.activeObject = null;
            CloseExistingWindows();

            _baselinePreviewCount = EditorSceneManager.previewSceneCount;
            _baselineRtCount = CountRenderTextures();

            _scope = ActPreviewSceneScope.Begin("__Act07WindowTests_");
            _scope.CreateWorkScene();
            var dedicated = _scope.CreateDedicatedScene();

            _stageCameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(_stageCameraObject, dedicated);
            _stageCameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            _stageCamera = _stageCameraObject.AddComponent<Camera>();

            _target = new GameObject("StageTarget");
            SceneManager.MoveGameObjectToScene(_target, dedicated);
            _target.transform.localPosition = new Vector3(1f, 2f, 3f);
            _target.AddComponent<ActPreviewTestTarget>();
            _target.AddComponent<ActPreviewSnapshotProbe>();

            _otherTarget = new GameObject("StageOtherTarget");
            SceneManager.MoveGameObjectToScene(_otherTarget, dedicated);
            _otherTarget.transform.localPosition = new Vector3(5f, 0f, 0f);

            // 场景里的 Prefab 实例（原生对象字段也应接受它作为目标）。
            var prefabSource = new GameObject("StagePrefabSource");
            SceneManager.MoveGameObjectToScene(prefabSource, dedicated);
            prefabSource.AddComponent<BoxCollider>();
            var stagePrefab = PrefabUtility.SaveAsPrefabAsset(prefabSource, _scope.TempFolder + "/StagePrefab.prefab");
            UnityEngine.Object.DestroyImmediate(prefabSource);
            Assert.That(stagePrefab, Is.Not.Null, "夹具：临时场景 Prefab 资产");
            _prefabInstance = (GameObject)PrefabUtility.InstantiatePrefab(stagePrefab, dedicated);
            _prefabInstance.transform.localPosition = new Vector3(7f, 0f, 0f);

            _scope.SaveDedicatedScene(dedicated);

            _assetPath = _scope.TempFolder + "/DirectPreview.asset";
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var moveTrack = new ActTrack { name = "Move" };
            moveTrack.nodes.Add(new ActTransformNode
            {
                id = "direct-move",
                start = 0f,
                length = 2f,
                channel = ActTransformChannel.EulerRotation,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(0f, 0f, 90f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            });
            asset.tracks.Add(moveTrack);
            var eventTrack = new ActTrack { name = "Events" };
            eventTrack.nodes.Add(new ActEventKeyNode
            {
                id = "direct-event",
                start = 0.5f,
                length = 0.25f,
                key = "hit",
                trigger = ActEventTrigger.Both
            });
            asset.tracks.Add(eventTrack);
            AssetDatabase.CreateAsset(asset, _assetPath);
            AssetDatabase.SaveAssets();

            // 初始：工作场景为活动场景（专用场景仍加载但非活动）→ 打开窗口时预览控件应禁用并显示进入引导。
            _scope.OpenWorkAdditive();
            EditorSceneManager.SetActiveScene(SceneManager.GetSceneByPath(_scope.WorkScenePath));
            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (_window != null)
                {
                    _window.Close();
                    _window = null;
                    _session = null;
                    _preview = null;
                }
            }
            catch (Exception)
            {
                // 关窗尽力而为。
            }

            try
            {
                Selection.activeObject = null;
                _scope?.End();
                _scope = null;
            }
            catch (Exception)
            {
                // 还原临时场景/设置。
            }

            SessionState.SetString(AssetKey, _savedAssetPath ?? string.Empty);
            SessionState.SetString(SelectionKey, _savedSelection ?? string.Empty);
            if (string.IsNullOrEmpty(_savedSidebarTab))
            {
                SessionState.EraseString(SidebarTabKey);
            }
            else
            {
                SessionState.SetString(SidebarTabKey, _savedSidebarTab);
            }
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator InactiveDedicatedScene_DisablesPreviewControlsWithGuidance_EnterButtonEnablesAndAllowsTargetSelection()
        {
            yield return OpenWindow();

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var clear = FindByName(root, "ActPreviewClearTargetButton");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var loop = FindByName(root, "ActPreviewLoopToggle");
            var speed = FindByName(root, "ActPreviewSpeedField");
            var status = (Label)FindByName(root, "ActPreviewStatusLabel");
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            Assert.That(field, Is.Not.Null, "原生 ObjectField ActPreviewTargetField 应存在");
            Assert.That(clear, Is.Not.Null);
            Assert.That(play, Is.Not.Null);
            Assert.That(pause, Is.Not.Null);
            Assert.That(stop, Is.Not.Null);
            Assert.That(enter, Is.Not.Null);

            // 原生对象字段：objectType 为 GameObject、允许场景对象（保留原生拖入/选择器）；不再有「刷新克隆」按钮。
            Assert.That(field.objectType, Is.EqualTo(typeof(GameObject)), "目标字段必须是原生 GameObject 对象字段");
            Assert.That(field.allowSceneObjects, Is.True, "允许从 Scene/Hierarchy 拖入场景对象");
            Assert.That(FindByName(root, "ActPreviewRefreshCloneButton"), Is.Null, "旧「刷新克隆」按钮应退出产品路径");
            Assert.That(FindByName(root, "ActPreviewView"), Is.Null, "不再有内嵌预览图");
            Assert.That(FindByName(root, "ActPreviewPanel"), Is.Null, "不再有右栏 ACT 预览面板");

            // 专用场景已加载但非活动：全部预览控件禁用，给出如何进入的引导。
            Assert.That(_preview.IsDedicatedSceneActive, Is.False, "前置：当前活动场景是工作场景");
            Assert.That(field.enabledSelf, Is.False, "非活动专用场景时目标字段禁用");
            Assert.That(clear.enabledSelf, Is.False, "非活动专用场景时清除目标禁用");
            Assert.That(play.enabledSelf, Is.False, "非活动专用场景时播放禁用");
            Assert.That(pause.enabledSelf, Is.False, "非活动专用场景时暂停禁用");
            Assert.That(stop.enabledSelf, Is.False, "非活动专用场景时停止禁用");
            Assert.That(loop.enabledSelf, Is.False, "非活动专用场景时循环开关禁用");
            Assert.That(speed.enabledSelf, Is.False, "非活动专用场景时速度输入禁用");
            Assert.That(status.text, Does.Contain("进入 ACT 预览场景"), "非活动状态应给出进入专用场景的可读原因：" + status.text);
            Assert.That(status.text, Does.Not.Contain("克隆"), "引导文案不再提克隆");
            Assert.That(_preview.Target, Is.Null);
            Assert.That(enter.enabledSelf, Is.True, "进入按钮始终可达");
            Assert.That(FindByName(root, "ActPreviewSceneSettingsButton").enabledSelf, Is.True, "路径设置入口始终可达");

            // 只打开窗口：不切换活动场景、不建旧预览场景/RT、不改工作场景。
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.WorkScenePath), "打开窗口不切场景");
            Assert.That(_scope.WorkScene.isDirty, Is.False, "打开窗口不弄脏工作场景");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "打开窗口不建立旧临时预览场景");
            Assert.That(CountRenderTextures(), Is.EqualTo(_baselineRtCount), "打开窗口不创建预览 RT");

            // 真实指针点击「进入 ACT 预览场景」：已加载专用场景 → 只激活，不重开。
            Click(enter);
            yield return WaitFrames(10);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.DedicatedScenePath), "进入后活动场景是专用 ACT 场景");
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);

            // 进入后控件可用；尚无目标/未打开 Act 时按门禁给出原因。
            Assert.That(field.enabledSelf, Is.True, "进入专用场景后目标字段可用");
            Assert.That(loop.enabledSelf, Is.True, "进入专用场景后循环开关可用");
            Assert.That(speed.enabledSelf, Is.True, "进入专用场景后速度输入可用");
            Assert.That(play.enabledSelf, Is.False, "未打开 Act/未选目标时播放仍禁用");
            Assert.That(status.text, Does.Contain("未打开 Act").Or.Contain("未选择预览目标"), "状态应说明下一步：" + status.text);

            // 打开 Act、用原生对象字段选入专用场景里的真实对象。
            Assert.That(_session.Open(_assetPath), Is.True, "session.Open 测试 Act 失败");
            yield return WaitFrames(4);
            Assert.That(_preview.Asset, Is.SameAs(_session.CurrentAsset));
            Assert.That(status.text, Does.Contain("未选择预览目标"), "打开 Act 后应提示选择目标：" + status.text);
            Assert.That(field.enabledSelf, Is.True);

            // 场景内 Prefab 实例也可经原生对象字段设为目标。
            field.value = _prefabInstance;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_prefabInstance), "原生对象字段接受活动专用场景里的 Prefab 实例");
            Assert.That(field.value, Is.SameAs(_prefabInstance));
            Assert.That(_preview.IsRoundOpen, Is.False, "仅选目标不开轮");
            Assert.That(_prefabInstance.GetComponent<ActRunner>() == null, Is.True, "仅选目标不挂临时 Runner、不写入");

            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), "原生对象字段赋值接受活动专用场景里的 GameObject");
            Assert.That(field.value, Is.SameAs(_target), "字段显示真实目标引用");
            Assert.That(_preview.IsRoundOpen, Is.False, "仅选目标不开轮、不取基线");
            Assert.That(_preview.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "仅选目标不挂临时 Runner");
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)), "仅选目标不写目标");
            Assert.That(play.enabledSelf, Is.True, "选定有效目标后播放可用");
            Assert.That(clear.enabledSelf, Is.True, "选定目标后清除目标可用");
            Assert.That(pause.enabledSelf, Is.False, "未播放时暂停禁用");
            Assert.That(stop.enabledSelf, Is.False, "未开始轮时停止禁用");
            Assert.That(status.text, Does.Contain("就绪"), "态文案应显示就绪：" + status.text);
            Assert.That(status.text, Does.Contain("StageTarget"), "状态应指向真实的场景目标对象：" + status.text);
            Assert.That(status.text, Does.Not.Contain("克隆"));
        }

        [UnityTest]
        public IEnumerator NotLoadedDedicatedScene_DisablesPreviewControlsWithEnterGuidance_WhileEnterAndSettingsStayReachable()
        {
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(_scope.TempFolder + "/MissingStage/Stage.unity", out var error),
                Is.True, error);
            yield return OpenWindow();

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var loop = FindByName(root, "ActPreviewLoopToggle");
            var speed = FindByName(root, "ActPreviewSpeedField");
            var status = (Label)FindByName(root, "ActPreviewStatusLabel");
            var enter = FindByName(root, "ActEnterPreviewSceneButton");
            var settings = FindByName(root, "ActPreviewSceneSettingsButton");

            Assert.That(_preview.IsDedicatedSceneActive, Is.False, "专用场景资产不存在/未加载时不可预览");
            Assert.That(field.enabledSelf, Is.False, "未加载专用场景时目标字段禁用");
            Assert.That(play.enabledSelf, Is.False);
            Assert.That(pause.enabledSelf, Is.False);
            Assert.That(stop.enabledSelf, Is.False);
            Assert.That(loop.enabledSelf, Is.False);
            Assert.That(speed.enabledSelf, Is.False);
            Assert.That(status.text, Does.Contain("进入 ACT 预览场景"), "应给出如何进入专用场景的可读引导：" + status.text);
            Assert.That(status.text, Does.Not.Contain("克隆"));
            Assert.That(enter.enabledSelf, Is.True, "进入按钮始终可达");
            Assert.That(settings.enabledSelf, Is.True, "路径设置入口始终可达");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Target, Is.Null);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.WorkScenePath), "只打开窗口不切场景");
        }

        [UnityTest]
        public IEnumerator ObjectField_RejectsOtherSceneAndPrefabAsset_KeepsValidTargetAndRound_AndSceneSelectionDoesNotChangeTarget()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(_session.Open(_assetPath), Is.True);
            yield return WaitFrames(4);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");

            // 通过原生对象字段选定合法目标并开始一轮（擦洗到 0.4s）。
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);
            Assert.That(_preview.ScrubTo(0.4f), Is.True, _preview.LastActionMessage);
            yield return WaitFrames(4);
            var timeBefore = _preview.Time;
            var serialBefore = _preview.RoundSerial;
            var rotationBefore = _target.transform.localEulerAngles;
            Assert.That(_preview.IsRoundOpen, Is.True, "前置：预览轮未结束");
            Assert.That(rotationBefore.z, Is.GreaterThan(10f), "前置：真实目标已被求值");

            // Project 中的 Prefab 资产 → 拒绝、原因可读、回滚字段显示、不顶掉有效目标/本轮。
            var prefabSource = new GameObject("PreviewPrefabAssetSource");
            SceneManager.MoveGameObjectToScene(prefabSource, SceneManager.GetActiveScene());
            prefabSource.AddComponent<BoxCollider>();
            var prefabPath = _scope.TempFolder + "/PreviewPrefabAsset.prefab";
            var prefabAsset = PrefabUtility.SaveAsPrefabAsset(prefabSource, prefabPath);
            UnityEngine.Object.DestroyImmediate(prefabSource);
            Assert.That(prefabAsset, Is.Not.Null, "夹具：临时 Prefab 资产");

            field.value = prefabAsset;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), "拒绝 Project Prefab 资产后保留原有效目标");
            Assert.That(field.value, Is.SameAs(_target), "拒绝后字段显示回滚到原有效目标");
            Assert.That(feedback.text, Does.Contain("Prefab").Or.Contain("资产"), "应显示可读拒绝原因：" + feedback.text);
            Assert.That(_preview.IsRoundOpen, Is.True, "无效赋值不结束当前轮");
            Assert.That(_preview.RoundSerial, Is.EqualTo(serialBefore), "无效赋值不换轮");
            Assert.That(_preview.Time, Is.EqualTo(timeBefore).Within(0.02f), "无效赋值不动时间");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(rotationBefore.z).Within(0.6f), "无效赋值不还原/不写目标");

            // 其他已加载场景（工作场景）的对象 → 拒绝、回滚、保留原有效目标。
            field.value = _scope.WorkTarget;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), "拒绝其他场景对象后保留原有效目标");
            Assert.That(field.value, Is.SameAs(_target), "拒绝后字段显示回滚");
            Assert.That(feedback.text, Does.Contain("专用 ACT 场景").Or.Contain("当前活动"), "应说明只能选择活动专用场景里的对象：" + feedback.text);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(serialBefore));
            Assert.That(_preview.Time, Is.EqualTo(timeBefore).Within(0.02f));
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(rotationBefore.z).Within(0.6f));

            // 非 GameObject（ObjectField objectType=GameObject 本应过滤；直接派发 ChangeEvent 仍应拒绝并回滚）。
            var transform = _target.GetComponent<Transform>();
            using (var evt = ChangeEvent<UnityEngine.Object>.GetPooled(_target, transform))
            {
                field.SendEvent(evt);
            }

            yield return WaitFrames(2);
            Assert.That(_preview.Target, Is.SameAs(_target), "非 GameObject 被拒绝，不清空目标");
            Assert.That(field.value, Is.SameAs(_target), "非 GameObject 被拒绝后回滚显示");
            Assert.That(feedback.text, Does.Contain("GameObject"), "非 GameObject 应给出可读原因：" + feedback.text);

            // 普通 Scene 选择变化不自动换目标（不订阅 selectionChanged）。
            Selection.activeGameObject = _otherTarget;
            yield return WaitFrames(6);
            Assert.That(_preview.Target, Is.SameAs(_target), "普通 Scene 选择变化不得自动换目标");
            Assert.That(field.value, Is.SameAs(_target));
            Assert.That(_preview.RoundSerial, Is.EqualTo(serialBefore), "选择变化不影响本轮");

            // 清空字段（null）按清目标处理：先停并还原旧目标、时间 0、目标清空、保留 Act。
            field.value = null;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.Null, "清空字段按清目标处理");
            Assert.That(field.value, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Asset, Is.SameAs(_session.CurrentAsset), "清目标保留当前 Act");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "清目标前先还原旧目标根到基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "清目标后移除临时 Runner");
        }

        [UnityTest]
        public IEnumerator RealPlayPauseStopButtons_AndRulerPointerDrag_DriveRealTarget_StopRestores_NoCloneSceneOrRenderTexture()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(_session.Open(_assetPath), Is.True);
            yield return WaitFrames(4);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            var rootsBefore = SceneManager.GetActiveScene().GetRootGameObjects().Select(r => r.GetInstanceID()).ToArray();
            var cameraTargetBefore = _stageCamera.targetTexture;
            var rtBefore = CountRenderTextures();

            // 真实指针点击播放：开始一轮（真实目标、临时 Runner），不进入 Play、不建克隆/旧预览场景。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Playing), "点击播放按钮应开始播放：" + _preview.LastActionMessage);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));
            Assert.That(_preview.Target, Is.SameAs(_target));
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "首次有效播放后真实目标上挂临时 ActRunner");
            Assert.That(_target.GetComponent<ActRunner>().AutoUpdate, Is.False);
            Assert.That(EditorApplication.isPlaying, Is.False, "EditMode 预览不进入 Unity Play");
            Assert.That(SceneManager.GetActiveScene().GetRootGameObjects().Select(r => r.GetInstanceID()).ToArray(),
                Is.EqualTo(rootsBefore), "真实目标预览不新增克隆/工具相机根对象");
            Assert.That(_target.name, Is.EqualTo("StageTarget"), "真实目标未被改名/克隆");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "不建立旧临时预览场景");
            Assert.That(CountRenderTextures(), Is.EqualTo(rtBefore), "不创建/占用预览 RenderTexture");
            Assert.That(_stageCamera.targetTexture, Is.EqualTo(cameraTargetBefore), "不接管 Scene 相机");

            _preview.Tick(0.4f);
            var timeAfterTick = _preview.Time;
            var rotationAfterTick = _target.transform.localEulerAngles.z;
            Assert.That(timeAfterTick, Is.GreaterThan(0.35f), "真实时钟/手动 Tick 推进时间");
            Assert.That(rotationAfterTick, Is.GreaterThan(10f), "真实目标的 Transform 被求值");

            // 真实指针点击暂停：时间停住、真实目标字段不再变化。
            Click(pause);
            yield return WaitFrames(2);
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused), "点击暂停后应为暂停态");
            var pausedTime = _preview.Time;
            var pausedRotation = _target.transform.localEulerAngles.z;
            yield return WaitFrames(3);
            Assert.That(_preview.Time, Is.EqualTo(pausedTime).Within(0.02f), "暂停后时间不再推进");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(pausedRotation).Within(0.6f), "暂停后目标不再被写");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));

            // 真实指针点击播放：继续同一轮（不取新基线、不归零）。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Playing), "暂停中点击播放应继续");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1), "继续不换轮");
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(pausedTime - 0.02f), "继续从当前时间续播，不归零");

            // 真实指针点击停止：结束本轮、目标根还原到轮初基线、时间 0、目标保留、临时 Runner 移除、日志清空。
            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle));
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "停止清空本轮事件日志");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1), "结束轮后序号保留");
            Assert.That(_preview.Target, Is.SameAs(_target), "停止保留目标选择");
            Assert.That(field.value, Is.SameAs(_target), "目标字段仍显示原目标");
            Assert.That(_preview.Runner, Is.Null);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "停止还原真实目标 Transform 到轮初基线");
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)));

            // 真实指针拖刻度尺：从 0 到 0.5 s 擦洗真实目标，开启新一轮。
            var ruler = (VisualElement)ReadField(_window, "_rulerCanvas");
            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            var rulerY = ruler.worldBound.y + ruler.worldBound.height * 0.5f;
            Assert.That(pps, Is.GreaterThan(0f));
            SendDown(ruler, RulerTimeX(ruler, pps, 0.5f), rulerY);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.True, "按下刻度尺应进入擦洗手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.True, "指针捕获在 rootVisualElement");
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused));
            Assert.That(_preview.Time, Is.EqualTo(0.5f).Within(0.02f), "按下 0.5s 刻度尺后时间应为 0.5s");
            Assert.That(_preview.IsRoundOpen, Is.True, "首次有效擦洗开启新一轮");
            Assert.That(_preview.RoundSerial, Is.EqualTo(2), "停止后再擦洗是新轮");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(22.5f).Within(1.5f), "0.5s 时 0→90° 线性旋转应为 22.5°");
            SendMove(root, RulerTimeX(ruler, pps, 1.0f), rulerY);
            Assert.That(_preview.Time, Is.EqualTo(1.0f).Within(0.02f), "拖动到 1.0s 时间应跟随");
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(45f).Within(2.5f), "1.0s 时旋转应为 45°");
            SendUp(root, RulerTimeX(ruler, pps, 1.0f), rulerY);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.False, "松开后擦洗手势复位");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "松开后指针捕获释放");
            Assert.That(_preview.RoundSerial, Is.EqualTo(2), "拖动全程保持同一轮");
            Assert.That(ReadFloat(_window, "_playheadTime"), Is.EqualTo(1.0f).Within(0.02f), "时间轴播放头与预览时间同步");

            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localEulerAngles.z, Is.EqualTo(0f).Within(0.6f), "停止还原擦洗造成的旋转");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);

            // 全程没有旧克隆/旧预览场景/RT/额外相机。
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount));
            Assert.That(CountRenderTextures(), Is.EqualTo(rtBefore));
            Assert.That(SceneManager.GetActiveScene().GetRootGameObjects().Select(r => r.GetInstanceID()).ToArray(),
                Is.EqualTo(rootsBefore), "整个窗口预览流程不新增/删除场景根对象");
            Assert.That(Camera.allCameras.Length, Is.EqualTo(1), "没有工具预览相机");
            Assert.That(_scope.WorkTarget.transform.localPosition, Is.EqualTo(Vector3.zero), "工作场景对象不被写");
        }

        private sealed class CancelPlayEntry : IActPlayEntry
        {
            public int ConfirmCount;
            public int EnterCount;
            public int ExitCount;

            public bool ConfirmSaveForPlay()
            {
                ConfirmCount++;
                return false;
            }

            public void EnterPlay()
            {
                EnterCount++;
            }

            public void ExitPlay()
            {
                ExitCount++;
            }
        }

        [UnityTest]
        public IEnumerator PlayModeEntry_IsEnabledDirectPlayButton_NoLegacyHost_AndCancelStaysInEditMode()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();

            var root = _window.rootVisualElement;
            var playModeButton = FindByName(root, "ActPreviewPlayModeButton") as Button;
            Assert.That(playModeButton, Is.Not.Null, "应有 Play 模式入口按钮（ticket 10 直接进入 Unity Play）");
            Assert.That(playModeButton.text, Is.EqualTo("Play 模式预览"), "EditMode 文案固定为「Play 模式预览」：" + playModeButton.text);
            Assert.That(playModeButton.tooltip ?? string.Empty, Does.Not.Contain("尚未接入").And.Not.Contain("待 ticket 10"));
            Assert.That(playModeButton.tooltip ?? string.Empty, Does.Contain("保存"));
            Assert.That(playModeButton.enabledSelf, Is.True, "Play 入口可用（不依赖 Act/目标/专用场景）");
            Assert.That(FindByName(root, "ActPreviewAutoExitToggle"), Is.Null, "旧 Play 自动退出开关应退出产品路径");

            // 注入 fake 入口模拟「用户在标准保存提示点取消」：不得进入 Play、不得回退旧克隆宿主；无 Act/目标也可请求。
            var fake = new CancelPlayEntry();
            ((ActEditorWindow)_window).PlayEntry = fake;
            var handler = _window.GetType().GetMethod("OnPreviewPlayModeClicked", Flags);
            Assert.That(handler, Is.Not.Null);
            handler.Invoke(_window, null);
            yield return WaitFrames(4);
            Assert.That(fake.ConfirmCount, Is.EqualTo(1), "取消路径先走 Unity 标准保存提示 seam");
            Assert.That(fake.EnterCount, Is.EqualTo(0), "取消不进 Play");
            Assert.That(fake.ExitCount, Is.EqualTo(0));
            Assert.That(EditorApplication.isPlaying, Is.False);
            Assert.That(EditorApplication.isPlayingOrWillChangePlaymode, Is.False);
            Assert.That(FindByName(root, "ActPreviewRefreshCloneButton"), Is.Null);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "不得建立旧临时预览场景");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("取消"), "应反馈已取消进入 Play：" + feedback.text);
            Assert.That(FindByName(root, "ActDedicatedSceneStateLabel"), Is.Not.Null);
            Assert.That(FindByName(root, "ActPreviewRefreshCloneButton"), Is.Null);
            Assert.That(_preview.Target, Is.Null, "进入专用场景但未选目标时应保持目标为空");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.IsPlayDomain, Is.False, "取消后回到 EditMode 域");
        }

        // ------------------------------------------------------------------ helpers

        private IEnumerator OpenWindow()
        {
            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();
            var pos = _window.position;
            _window.position = new Rect(pos.x, pos.y, 1283f, 800f);

            VisualElement root = null;
            VisualElement ruler = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                ruler = ReadField(_window, "_rulerCanvas") as VisualElement;
                if (root != null && root.panel != null && ruler != null && ruler.panel != null &&
                    ruler.worldBound.width > 100f && FindByName(root, "ActPreviewTargetField") != null &&
                    FindByName(root, "ActSidebarTabs") != null)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(root, Is.Not.Null, "窗口 rootVisualElement 为空");
            Assert.That(root.panel, Is.Not.Null, "窗口 UI 未挂到面板（ShowTab 失败？）");
            Assert.That(ruler, Is.Not.Null, "刻度尺画布未建立");
            Assert.That(ruler.worldBound.width, Is.GreaterThan(100f), "刻度尺宽度为 0（布局未完成）");
            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            Assert.That(_session, Is.Not.Null);
            Assert.That(_preview, Is.Not.Null);
            yield return WaitFrames(8);
        }

        private IEnumerator EnterDedicatedScene()
        {
            var enter = FindByName(_window.rootVisualElement, "ActEnterPreviewSceneButton");
            Assert.That(enter, Is.Not.Null);
            Click(enter);
            yield return WaitFrames(10);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.DedicatedScenePath),
                "点击进入后活动场景应为专用 ACT 场景：" + SceneManager.GetActiveScene().path);
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);
        }

        private static IEnumerator WaitFrames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        private static int CountRenderTextures()
        {
            var textures = Resources.FindObjectsOfTypeAll<RenderTexture>();
            var count = 0;
            for (var i = 0; i < textures.Length; i++)
            {
                if (textures[i] != null && textures[i].name != null &&
                    (textures[i].name.Contains("ActPreview") || textures[i].name.Contains("Act Preview")))
                {
                    count++;
                }
            }

            return count;
        }

        private static void CloseExistingWindows()
        {
            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            for (var i = 0; i < existing.Length; i++)
            {
                if (existing[i] != null)
                {
                    existing[i].Close();
                }
            }
        }

        private static void SendDown(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerDownEvent), 0, x, y));
        }

        private static void SendMove(VisualElement target, float x, float y)
        {
            target.SendEvent(NewPointerEvent(typeof(PointerMoveEvent), 0, x, y));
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

        private static void Click(VisualElement target)
        {
            Assert.That(target, Is.Not.Null, "Click: target is null");
            var center = target.worldBound.center;
            SendDown(target, center.x, center.y);
            SendUp(target, center.x, center.y);
        }

        private static float RulerTimeX(VisualElement ruler, float pixelsPerSecond, float time)
        {
            return ruler.worldBound.x + time * pixelsPerSecond;
        }

        private static object ReadField(object target, string name)
        {
            Assert.That(target, Is.Not.Null, "ReadField(" + name + "): target is null");
            var field = target.GetType().GetField(name, Flags);
            Assert.That(field, Is.Not.Null, "field " + name + " not found on " + target.GetType().Name);
            return field.GetValue(target);
        }

        private static bool ReadBool(object target, string name)
        {
            return (bool)ReadField(target, name);
        }

        private static float ReadFloat(object target, string name)
        {
            return (float)ReadField(target, name);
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
    }
}
