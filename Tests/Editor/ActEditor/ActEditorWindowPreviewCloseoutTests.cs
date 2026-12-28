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
    /// Ticket 09 真实窗口级生命周期回归：用真实 <see cref="ActEditorWindow"/> 控件（ObjectField/按钮/文件行指针事件）
    /// 与真实 Unity 场景事件（EditorSceneManager.sceneClosing/sceneClosed/activeSceneChangedInEditMode）驱动预览结束入口：
    /// 关闭专用场景前（场景仍 loaded 可写）先还原目标根、时间 0、清目标、保留 Act；切走再切回不自动选回/自动播；
    /// 真实点击文件行切 Act 先还原旧轮保留目标，新 Act 新轮取自己的基线；真实播放/循环/速度/停止按钮接管已有 ActRunner
    /// 并以同实例还原接管前设置与订阅；真实关窗收口；折叠日志计数与记录在结束轮后一致。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowPreviewCloseoutTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const string PreviewLoopKey = "UFlow.ActEditor.Preview.Loop";
        private const string PreviewSpeedKey = "UFlow.ActEditor.Preview.Speed";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private bool _savedLoop;
        private float _savedSpeed;
        private ActPreviewSceneScope _scope;
        private Scene _dedicatedScene;
        private Scene _workScene;
        private GameObject _target;
        private GameObject _otherTarget;
        private string _assetPathA;
        private string _assetPathB;
        private ActAsset _assetA;
        private ActAsset _assetB;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private int _baselinePreviewCount;

        private static Vector3 InitialTargetPosition => new Vector3(1f, 2f, 3f);

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            _savedLoop = SessionState.GetBool(PreviewLoopKey, false);
            _savedSpeed = SessionState.GetFloat(PreviewSpeedKey, 1f);
            SessionState.EraseString(AssetKey);
            SessionState.EraseString(SelectionKey);
            SessionState.EraseString(SidebarTabKey);
            SessionState.EraseBool(PreviewLoopKey);
            SessionState.EraseFloat(PreviewSpeedKey);
            Selection.activeObject = null;
            CloseExistingWindows();

            _baselinePreviewCount = EditorSceneManager.previewSceneCount;

            _scope = ActPreviewSceneScope.Begin("__Act09WindowTests_");
            _workScene = _scope.CreateWorkScene();
            _dedicatedScene = _scope.CreateDedicatedScene();

            var cameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, _dedicatedScene);
            cameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            cameraObject.AddComponent<Camera>();

            // 磁盘场景只放内置组件（Transform/Camera 等）；测试程序集组件/已有 Runner 都在首次动作或内存中临时加，
            // 不在关场景重开时依赖测试脚本反序列化。
            _target = new GameObject("StageTarget");
            SceneManager.MoveGameObjectToScene(_target, _dedicatedScene);
            _target.transform.localPosition = InitialTargetPosition;
            _target.transform.localRotation = Quaternion.identity;
            _target.transform.localScale = Vector3.one;

            _otherTarget = new GameObject("StageOtherTarget");
            SceneManager.MoveGameObjectToScene(_otherTarget, _dedicatedScene);
            _otherTarget.transform.localPosition = new Vector3(5f, 0f, 0f);

            _scope.SaveDedicatedScene(_dedicatedScene);
            _scope.OpenWorkAdditive();
            _workScene = _scope.WorkScene; // OpenWorkAdditive 重新加载后的新 Scene 句柄（CreateDedicatedScene Single 时旧句柄已卸载）

            _assetPathA = _scope.TempFolder + "/CloseoutA.asset";
            _assetPathB = _scope.TempFolder + "/CloseoutB.asset";
            _assetA = CreateAsset(_assetPathA, 4f, "hit");
            _assetB = CreateAsset(_assetPathB, 8f, "hit");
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

            SessionState.SetBool(PreviewLoopKey, _savedLoop);
            SessionState.SetFloat(PreviewSpeedKey, _savedSpeed);
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator RealCloseScene_RestoresBeforeUnload_ClearsTargetKeepsAct_ReopenDoesNotAutoSelectOrPlay()
        {
            // 先让工作场景活动，再真实点击「进入 ACT 预览场景」激活已加载的专用场景。
            EditorSceneManager.SetActiveScene(_workScene);
            yield return OpenWindow();
            yield return EnterDedicatedScene();

            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "窗口应把当前 Act 同步给预览控制器");

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, "真实播放按钮开始一轮");
            _preview.Tick(0.4f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThan(0.35f), "前置：本轮已推进");
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(1.4f), "前置：真实目标已被求值");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "前置：临时 Runner 在目标上");
            Assert.That(_preview.Events.Count, Is.EqualTo(1), "前置：本轮事件日志有 1 条");
            Assert.That(logCount.text, Is.EqualTo("1 条"), "前置：日志计数与记录一致");

            // 在窗口已订阅之后订阅 sceneClosing：验证「场景仍 loaded 可写」时窗口已先结束并还原。
            var closingObserved = false;
            var closingTime = -1f;
            var closingRoundOpen = true;
            var closingTargetWasNull = true;
            var closingRunnerWasNull = false;
            var closingPosition = Vector3.zero;
            var closingHadEntered = false;
            EditorSceneManager.SceneClosingCallback closingHandler = (scene, removing) =>
            {
                if (scene.handle != _dedicatedScene.handle)
                {
                    return;
                }

                closingObserved = true;
                closingHadEntered = true;
                closingTime = _preview.Time;
                closingRoundOpen = _preview.IsRoundOpen;
                closingTargetWasNull = _preview.Target == null;
                closingRunnerWasNull = _preview.Runner == null;
                closingPosition = _target != null ? _target.transform.localPosition : new Vector3(-999f, -999f, -999f);
            };
            EditorSceneManager.sceneClosing += closingHandler;
            try
            {
                Assert.That(EditorSceneManager.CloseScene(_dedicatedScene, true), Is.True, "关闭专用场景应成功");
            }
            finally
            {
                EditorSceneManager.sceneClosing -= closingHandler;
            }

            yield return WaitFrames(4);
            Assert.That(closingObserved, Is.True, "sceneClosing 应已触发");
            Assert.That(closingHadEntered, Is.True);
            Assert.That(closingPosition, Is.EqualTo(InitialTargetPosition), "sceneClosing 时（卸载前）目标根应已还原到轮初基线");
            Assert.That(closingTime, Is.EqualTo(0f), "sceneClosing 时时间已归 0");
            Assert.That(closingRoundOpen, Is.False, "sceneClosing 时本轮已结束");
            Assert.That(closingTargetWasNull, Is.True, "sceneClosing 时旧目标已清空");
            Assert.That(closingRunnerWasNull, Is.True, "sceneClosing 时临时 Runner 已移除");

            // 关闭后窗口读数：专用场景非活动、目标空、时间 0、空闲、Act 保留、日志清空。
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.WorkScenePath), "关闭专用场景后活动场景回到工作场景");
            Assert.That(_preview.IsDedicatedSceneActive, Is.False);
            Assert.That(_preview.Target, Is.Null, "关闭专用场景后目标清空");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "关闭专用场景保留当前 Act");
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "结束轮清空事件日志");
            Assert.That(logCount.text, Is.EqualTo("0 条"), "窗口日志计数随清空归 0");
            Assert.That(field.value, Is.Null, "目标字段显示为空");
            Assert.That(field.enabledSelf, Is.False, "专用场景未加载时目标字段禁用");
            Assert.That(play.enabledSelf, Is.False, "专用场景未加载时播放禁用");
            Assert.That(stop.enabledSelf, Is.False);
            var status = (Label)FindByName(root, "ActPreviewStatusLabel");
            Assert.That(status.text, Does.Contain("进入 ACT 预览场景"), "状态行给出进入引导：" + status.text);

            // 旧轮不会在后台继续写（旧对象已随场景关闭，控制器时间保持 0、无 Runner）。
            _preview.Tick(0.5f);
            _preview.EditorUpdate(0.5f);
            Assert.That(_preview.Time, Is.EqualTo(0f), "结束后的 Tick/EditorUpdate 不再推进旧轮");
            Assert.That(_preview.IsRoundOpen, Is.False);

            // 真实点击进入按钮重新打开专用场景：不自动选回旧目标、不自动播。
            yield return EnterDedicatedScene();
            yield return WaitFrames(6);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);
            Assert.That(_preview.Target, Is.Null, "回来不自动选回旧目标");
            Assert.That(field.value, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False, "回来不自动开始/求值");
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Stopped));
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.RoundSerial, Is.EqualTo(1), "回来不自动开新轮");
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "回来仍保留当前 Act");
            Assert.That(play.enabledSelf, Is.False, "未重新选目标前播放仍禁用");

            var reopenedRoots = SceneManager.GetActiveScene().GetRootGameObjects();
            var reopenedTarget = reopenedRoots.FirstOrDefault(r => r.name == "StageTarget");
            Assert.That(reopenedTarget, Is.Not.Null, "重新打开的专用场景应保留原布置对象");
            Assert.That(reopenedTarget.GetComponent<ActRunner>() == null, Is.True, "旧轮临时 Runner 没有被写进场景文件或带回来");
            Assert.That(reopenedTarget.transform.localPosition, Is.EqualTo(InitialTargetPosition), "磁盘里的场景仍是未预览前的布置");

            // 即使点了禁用的播放按钮也不会开始；必须重新选目标再播放，新轮新序号。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.False, "未重新选目标不能开始预览");
            field.value = reopenedTarget;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(reopenedTarget), _preview.LastActionMessage);
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, "重新选目标后真实点击播放开启新轮");
            Assert.That(_preview.RoundSerial, Is.EqualTo(2), "回来后的第一轮是新的轮次序号");
            _preview.Tick(0.25f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(0.25f));
            Assert.That(reopenedTarget.transform.localPosition.x, Is.EqualTo(4f * _preview.Time).Within(0.08f),
                "新轮从自己的基线求值（位置 = 4 × 当前时间：" + reopenedTarget.transform.localPosition.x + " / " + _preview.Time + "）");
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(reopenedTarget.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原新轮基线");
            Assert.That(_preview.Time, Is.EqualTo(0f));
        }

        [UnityTest]
        public IEnumerator RealActiveSceneSwitchAway_RestoresAndClears_ThenSwitchBackDoesNotAutoSelectOrPlay()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");

            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);
            field.value = _target;
            yield return WaitFrames(4);
            Click(play);
            yield return WaitFrames(2);
            _preview.Tick(0.4f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.Events.Count, Is.EqualTo(1));
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(1.4f), "前置：真实目标已被求值");
            Assert.That(logCount.text, Is.EqualTo("1 条"));

            // 真实活动场景切换：另一已加载场景成为活动场景（activeSceneChangedInEditMode，专用场景仍 loaded）。
            EditorSceneManager.SetActiveScene(_workScene);
            yield return WaitFrames(3);

            Assert.That(_preview.IsDedicatedSceneActive, Is.False);
            Assert.That(_preview.Target, Is.Null, "切走专用场景清空目标");
            Assert.That(_preview.IsRoundOpen, Is.False, "切走结束本轮");
            Assert.That(_preview.Time, Is.EqualTo(0f), "切走时间归 0");
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "切走保留当前 Act");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切走前先还原旧目标根");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "切走移除临时 Runner");
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(logCount.text, Is.EqualTo("0 条"));
            Assert.That(field.value, Is.Null);
            Assert.That(play.enabledSelf, Is.False, "切走后控件禁用");

            // 切走后旧轮不再写入。
            _preview.Tick(0.6f);
            _preview.EditorUpdate(0.6f);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切走后旧轮不再写目标");

            // 切回专用场景：不自动选回/自动求值；必须重新选目标再播放。
            EditorSceneManager.SetActiveScene(_dedicatedScene);
            yield return WaitFrames(4);
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);
            Assert.That(_preview.Target, Is.Null, "切回不自动选回旧目标");
            Assert.That(_preview.IsRoundOpen, Is.False, "切回不自动开始/求值");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.RoundSerial, Is.EqualTo(1), "切回不自动开新轮");
            Assert.That(field.value, Is.Null);
            Assert.That(play.enabledSelf, Is.False, "切回后未选目标不能播放");
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.False);

            // 重新选目标并真实点击播放 → 新轮新序号，停止正常还原。
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);
            Assert.That(play.enabledSelf, Is.True);
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(2));
            _preview.Tick(0.25f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(0.25f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f * _preview.Time).Within(0.08f),
                "新轮从自己的基线求值（位置 = 4 × 当前时间：" + _target.transform.localPosition.x + " / " + _preview.Time + "）");
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Target, Is.SameAs(_target));
        }

        [UnityTest]
        public IEnumerator RealFileRowClick_SwitchesAct_RestoresOldTargetZeroesTimeKeepsTarget_ThenNewRoundUsesNewBaseline()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");

            // 把会话扫描根目录指向临时 Act 目录，让真实文件行出现并可点击。
            Assert.That(_session.TrySetRootDirectory(_scope.TempFolder, out var rootError), Is.True, rootError);
            for (var i = 0; i < 120; i++)
            {
                if (FindByName(root, "ActFileRow_CloseoutA") != null && FindByName(root, "ActFileRow_CloseoutB") != null)
                {
                    break;
                }

                yield return WaitFrames(1);
            }

            yield return WaitFrames(8);
            var rowA = FindByName(root, "ActFileRow_CloseoutA");
            var rowB = FindByName(root, "ActFileRow_CloseoutB");
            Assert.That(rowA, Is.Not.Null, "应显示测试 Act A 的真实文件行");
            Assert.That(rowB, Is.Not.Null, "应显示测试 Act B 的真实文件行");
            Assert.That(rowA.worldBound.width, Is.GreaterThan(10f), "文件行应已完成布局可点击：" + rowA.worldBound);
            Assert.That(rowA.worldBound.height, Is.GreaterThan(5f), "文件行应已完成布局可点击：" + rowA.worldBound);

            Click(rowA);
            yield return WaitFrames(6);
            Assert.That(_session.CurrentAsset, Is.SameAs(_assetA), "真实点击文件行打开 Act A");
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "窗口应把当前 Act 同步给预览控制器");

            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True);
            _preview.Tick(0.4f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(0.4f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f * _preview.Time).Within(0.1f),
                "Act A：0→4 线性，位置应等于 4 × 当前时间（时间=" + _preview.Time + "）");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));
            Assert.That(logCount.text, Is.EqualTo("1 条"), "前置：Act A 的本轮日志有 1 条");

            // 真实点击另一个 Act 文件行：先结束并还原旧轮、时间 0、旧目标保留、清旧日志；新 Act 挂上但还不开轮。
            // 点击行 A 后列表已重建，需重新取得当前树里的行 B（旧引用已脱离层级）。
            yield return WaitFrames(4);
            rowB = FindByName(root, "ActFileRow_CloseoutB");
            Assert.That(rowB, Is.Not.Null, "列表重建后应仍有 Act B 的文件行");
            Assert.That(rowB.worldBound.width, Is.GreaterThan(10f), "Act B 文件行应已完成布局可点击：" + rowB.worldBound);
            Click(rowB);
            yield return WaitFrames(4);
            Assert.That(_session.CurrentAsset, Is.SameAs(_assetB), "真实点击文件行打开 Act B");
            Assert.That(_preview.Asset, Is.SameAs(_assetB), "预览控制器切到 Act B");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切 Act 先还原旧轮目标根");
            Assert.That(_preview.Target, Is.SameAs(_target), "目标仍在当前专用场景 → 保留目标");
            Assert.That(field.value, Is.SameAs(_target), "目标字段仍显示原目标");
            Assert.That(_preview.IsRoundOpen, Is.False, "切 Act 结束旧轮");
            Assert.That(_preview.Time, Is.EqualTo(0f), "切 Act 时间归 0");
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "切 Act 清理临时 Runner");
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "切 Act 清空旧日志");
            Assert.That(logCount.text, Is.EqualTo("0 条"), "日志计数与记录一致");
            Assert.That(play.enabledSelf, Is.True, "新 Act + 有效目标可播放");

            _preview.Tick(0.4f);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切 Act 后旧轮不再写");

            // 新 Act 首个有效动作才开新轮，按它自己的求值推进；停止还原到它自己的基线。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(2), "切 Act 后第一轮是新轮新序号");
            _preview.Tick(0.5f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(0.5f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(8f * _preview.Time).Within(0.15f),
                "Act B：0→8 线性，位置应等于 8 × 当前时间（时间=" + _preview.Time + "）");
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原 Act B 的轮初基线");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Target, Is.SameAs(_target), "停止保留目标");
            Assert.That(_preview.Asset, Is.SameAs(_assetB), "停止保留当前 Act");
        }

        [UnityTest]
        public IEnumerator RealPlayLoopSpeedStopClicks_ExistingRunnerTakeover_KeepsInstanceRestoresInspectorAndSubscriber_ThenRealCloseWindow()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var loopToggle = (Toggle)FindByName(root, "ActPreviewLoopToggle");
            var speedField = (FloatField)FindByName(root, "ActPreviewSpeedField");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");

            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);

            // 目标原本已有 ActRunner（在内存中预置，不写进磁盘场景）。
            var existing = _target.AddComponent<ActRunner>();
            existing.Loop = false;
            existing.Speed = 2.5f;
            existing.AutoUpdate = true;
            existing.IgnoreTimeScale = false;
            existing.EditModePreviewGate = false;
            existing.enabled = false;
            var received = new List<string>();
            var raised = new List<string>();
            existing.Subscribe("hit", context => received.Add(context.Key));
            Action<ActEventContext> onRaised = context => raised.Add(context.Key);
            existing.EventRaised += onRaised;

            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            // 尚未开始的预览设置（真实循环开关点击 + 速度输入）不得篡改已有 Runner 的 Inspector 原值。
            Click(loopToggle);
            yield return WaitFrames(2);
            speedField.value = 2f;
            yield return WaitFrames(2);
            Assert.That(_preview.Loop, Is.True, "真实循环开关应写入控制器设置");
            Assert.That(_preview.Speed, Is.EqualTo(2f).Within(1e-4f), "真实速度输入应写入控制器设置");
            Assert.That(existing.Loop, Is.False, "尚未开始预览时不得改已有 Runner 的 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f), "尚未开始预览时不得改已有 Runner 的 Speed");
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);

            // 真实点击播放：接管同一实例、停原播放、应用当轮设置（不新增第二个 Runner，不进 Undo 组）。
            var undoGroupBefore = Undo.GetCurrentGroup();
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, "真实点击播放开始一轮：" + _preview.LastActionMessage);
            Assert.That(_preview.Runner, Is.SameAs(existing), "复用同一个 ActRunner 实例");
            Assert.That(_target.GetComponents<ActRunner>().Length, Is.EqualTo(1), "同对象只有一个 ActRunner（DisallowMultipleComponent）");
            Assert.That(existing.AutoUpdate, Is.False, "接管后关闭自动更新，由预览时钟手动 Tick");
            Assert.That(existing.EditModePreviewGate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.True);
            Assert.That(existing.Loop, Is.True, "接管后应用当轮 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-4f), "接管后应用当轮 Speed");
            Assert.That(existing.enabled, Is.False, "接管不改原 enabled");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "接管不产生 Undo 条目");

            _preview.Tick(0.3f);
            yield return WaitFrames(2);
            Assert.That(received, Is.EquivalentTo(new[] { "hit" }), "原 key 订阅者收到预览期间的真实事件");
            Assert.That(raised, Is.EquivalentTo(new[] { "hit" }), "原 EventRaised 订阅者同样收到真实事件");
            Assert.That(_preview.Events.Count, Is.EqualTo(1), "预览事件日志仍正确记录");
            Assert.That(logCount.text, Is.EqualTo("1 条"), "窗口日志计数与记录一致");

            // 真实点击停止：同实例、Inspector 设置与启用状态还原到接管前（不是预览最后设置），订阅保留。
            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_target.GetComponent<ActRunner>(), Is.SameAs(existing), "停止不移除已有 Runner，实例保持");
            Assert.That(_target.GetComponents<ActRunner>().Length, Is.EqualTo(1));
            Assert.That(existing.Loop, Is.False, "恢复接管前 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f), "恢复接管前 Speed，不是预览设置 2");
            Assert.That(existing.AutoUpdate, Is.True, "恢复接管前 AutoUpdate");
            Assert.That(existing.IgnoreTimeScale, Is.False, "恢复接管前 IgnoreTimeScale");
            Assert.That(existing.EditModePreviewGate, Is.False, "恢复接管前 EditModePreviewGate");
            Assert.That(existing.enabled, Is.False, "恢复接管前 enabled 状态");
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(existing.CurrentTime, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原目标根");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Target, Is.SameAs(_target), "停止保留目标");
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(logCount.text, Is.EqualTo("0 条"));
            Assert.That(field.value, Is.SameAs(_target));

            // 重复点击停止不二次还原、不覆盖停止后的手改。
            _target.transform.localPosition = new Vector3(7f, 0f, 0f);
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)), "重复停止不二次还原，保留用户手改");

            // 业务订阅仍在：原 Runner 自播一次仍触发订阅者；预览日志不再记录（预览 handler 已退订）。
            var receivedBefore = received.Count;
            Assert.That(existing.Play(_assetA), Is.True);
            existing.Tick(0.3f);
            Assert.That(received.Count, Is.EqualTo(receivedBefore + 1), "停止后原订阅者仍在，可直接驱动原 Runner");
            Assert.That(raised[raised.Count - 1], Is.EqualTo("hit"));
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "预览不再记录已结束会话之外的事件");
            existing.Stop();

            // 真实关窗：已接管 Runner 也必须还原并保留同实例，目标根还原、时间 0、目标清空、不能 Dispose 原 Runner。
            _target.transform.localPosition = new Vector3(7f, 0f, 0f);
            Assert.That(_preview.Play(), Is.True, _preview.LastActionMessage);
            yield return WaitFrames(2);
            _preview.Tick(0.3f);
            Assert.That(existing.AutoUpdate, Is.False, "关窗前处于接管中");
            var receivedAtClose = received.Count;
            var previewRef = _preview;
            _window.Close();
            _window = null;
            yield return WaitFrames(4);
            Assert.That(previewRef.IsDisposed, Is.True, "关窗释放预览控制器");
            Assert.That(_target.GetComponent<ActRunner>(), Is.SameAs(existing), "关窗撤销接管但保留同实例");
            Assert.That(existing.Loop, Is.False);
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(existing.CurrentTime, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)), "关窗先还原到本轮基线（(7,0,0)）");
            Assert.That(previewRef.Target, Is.Null);
            Assert.That(previewRef.Time, Is.EqualTo(0f));
            existing.EventRaised -= onRaised;

            // 业务订阅在关窗后仍保留（Dispose 原 Runner 会清订阅，这里必须没有）。
            Assert.That(existing.Play(_assetA), Is.True);
            existing.Tick(0.3f);
            Assert.That(received.Count, Is.EqualTo(receivedAtClose + 1), "关窗后原订阅者仍能收到事件（原 Runner 未被 Dispose）");
            existing.Stop();
        }

        [UnityTest]
        public IEnumerator NaturalCompletion_KeepsRoundAndLog_ThenRealStopRestoresOriginalBaseline_ClearsLog_NextRoundNewBaseline()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");

            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);
            field.value = _target;
            yield return WaitFrames(4);
            Click(play);
            yield return WaitFrames(2);
            _preview.Tick(1.2f);
            yield return WaitFrames(2);
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed), "自然播完进入完成态");
            Assert.That(_preview.IsRoundOpen, Is.True, "自然播完仍是同一未结束轮");
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.Target, Is.SameAs(_target));
            Assert.That(_preview.Events.Count, Is.EqualTo(1), "自然播完不清日志");
            Assert.That(logCount.text, Is.EqualTo("1 条"));
            Assert.That(stop.enabledSelf, Is.True, "播完后仍可点停止");

            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "播完再停止仍还原最初基线（Keep 末帧不是基线）");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Events.Count, Is.EqualTo(0), "停止清空日志");
            Assert.That(logCount.text, Is.EqualTo("0 条"));
            Assert.That(_preview.Target, Is.SameAs(_target));

            // 再点一次停止（已无轮）幂等；手改不被还原。
            _target.transform.localPosition = new Vector3(8f, 0f, 0f);
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(8f, 0f, 0f)), "重复停止不二次还原");

            // 下一轮以当前状态为基线；播放事件日志从 0 开始。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.RoundSerial, Is.EqualTo(2), "停止后再播是新轮");
            _preview.Tick(0.3f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(0.3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f * _preview.Time).Within(0.1f), "新轮从自己的基线求值");
            Assert.That(logCount.text, Is.EqualTo("1 条"), "新轮日志从 0 开始记录");
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(8f, 0f, 0f)), "第二轮还原到它自己的轮初状态");
            Assert.That(logCount.text, Is.EqualTo("0 条"));
        }

        [UnityTest]
        public IEnumerator HandleScriptsWillReload_MidRound_RestoresTakeoverRemovesTempRunner_ClearsTargetKeepsAct_IsIdempotent_AndWindowRemainsUsable()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(ReadBool(_window, "_dedicatedSceneEventsHooked"), Is.True,
                "窗口应已订阅专用场景事件（含 AssemblyReloadEvents.beforeAssemblyReload / EditorApplication.quitting 的同一收口入口）");
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var logCount = (Label)FindByName(root, "ActPreviewLogCountLabel");

            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);

            // 已有 Runner 目标：接管中触发「脚本将重载」收口。
            var existing = _target.AddComponent<ActRunner>();
            existing.Loop = true;
            existing.Speed = 2.5f;
            existing.AutoUpdate = true;
            existing.IgnoreTimeScale = false;
            existing.EditModePreviewGate = false;
            existing.enabled = false;
            field.value = _target;
            yield return WaitFrames(4);
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(0.3f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(existing.AutoUpdate, Is.False, "前置：已有 Runner 处于接管中");
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(1.1f), "前置：真实目标已被求值");
            Assert.That(_preview.Events.Count, Is.EqualTo(1));
            Assert.That(logCount.text, Is.EqualTo("1 条"));

            // 与 beforeAssemblyReload / quitting 相同的内部收口接缝：同步结束并还原、清理、时间 0、清目标、保留 Act。
            ((ActEditorWindow)_window).HandleScriptsWillReload();
            yield return WaitFrames(2);
            Assert.That(_target.GetComponent<ActRunner>(), Is.SameAs(existing), "重载收口撤销接管但保留原 Runner 实例（不 Dispose）");
            Assert.That(existing.Loop, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(existing.CurrentTime, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "重载收口先还原目标根");
            Assert.That(_preview.Target, Is.Null, "重载收口清空目标");
            Assert.That(field.value, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(logCount.text, Is.EqualTo("0 条"));
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "重载收口保留当前 Act");
            Assert.That(_preview.IsDisposed, Is.False, "重载收口不清毁窗口控制器（由宿主/重载后新实例负责）");
            Assert.That(_window != null && _window.rootVisualElement.panel != null, Is.True, "窗口保持可用");
            Assert.That(ReadBool(_window, "_dedicatedSceneEventsHooked"), Is.True, "重载收口后事件订阅仍在（幂等，不重复订阅）");

            // 重复/迟到（例如 quitting 紧接 beforeAssemblyReload）幂等：不二次还原、不抛异常。
            _target.transform.localPosition = new Vector3(6f, 0f, 0f);
            Assert.DoesNotThrow(() => ((ActEditorWindow)_window).HandleScriptsWillReload());
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(6f, 0f, 0f)), "重复重载通知不二次还原，保留用户手改");
            Assert.That(_preview.Target, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False);

            // 无 Runner 临时目标：同样在重载收口时移除临时 Runner、还原、清目标。
            _target.transform.localPosition = InitialTargetPosition;
            field.value = _otherTarget;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_otherTarget), _preview.LastActionMessage);
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(0.3f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_otherTarget.GetComponent<ActRunner>(), Is.Not.Null, "前置：临时 Runner 在目标上");
            ((ActEditorWindow)_window).HandleScriptsWillReload();
            yield return WaitFrames(2);
            Assert.That(_otherTarget.GetComponent<ActRunner>() == null, Is.True, "重载收口移除临时 Runner");
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(5f, 0f, 0f)), "临时目标还原到轮初状态");
            Assert.That(_preview.Target, Is.Null);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Asset, Is.SameAs(_assetA), "重载收口后 Act 仍保留");

            // 收口后窗口仍可重新选目标并播新轮（新序号、新基线），证明没有残留旧会话。
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);
            Assert.That(play.enabledSelf, Is.True, "重新选有效目标后可播放");
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            Assert.That(_preview.RoundSerial, Is.EqualTo(3), "重载收口后的第一轮是新轮（前两轮：已有 Runner 目标、临时 Runner 目标各 1 轮）");
            _preview.Tick(0.25f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f * _preview.Time).Within(0.08f), "新轮按新基线求值");
            Click(stop);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "新轮停止还原到其基线（重载收口时恢复的轮初状态）");
            Assert.That(_preview.Time, Is.EqualTo(0f));

            // 关窗后事件订阅解除。
            _window.Close();
            _window = null;
            yield return WaitFrames(4);
        }

        [UnityTest]
        public IEnumerator CloseWindow_AfterRun_UnsubscribesSceneAndReloadEvents_AndLeavesNoResidue()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");

            // 加载专用场景并通过真实点击开启一轮（临时 Runner）。
            Assert.That(_session.Open(_assetPathA), Is.True);
            yield return WaitFrames(4);
            field.value = _target;
            yield return WaitFrames(4);
            Click(play);
            yield return WaitFrames(2);
            _preview.Tick(0.4f);
            _preview.Pause();
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);

            var previewRef = _preview;
            _window.Close();
            _window = null;
            yield return WaitFrames(4);

            Assert.That(previewRef.IsDisposed, Is.True, "关窗释放预览控制器");
            Assert.That(previewRef.Target, Is.Null);
            Assert.That(previewRef.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "关窗先还原目标");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "关窗移除临时 Runner");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "不建立/不残留旧临时预览场景");

            // 关窗时事件已退订：之后真实切换/关闭场景不会因旧窗口订阅而异常或重新写对象。
            Assert.DoesNotThrow(() => EditorSceneManager.SetActiveScene(_workScene));
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "关窗后切换场景不再由旧窗口写目标");
            Assert.DoesNotThrow(() => EditorSceneManager.SetActiveScene(_dedicatedScene));
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
        }

        // ------------------------------------------------------------------ helpers

        private static ActAsset CreateAsset(string path, float toX, string eventKey)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var moveTrack = new ActTrack { name = "Move" };
            moveTrack.nodes.Add(new ActTransformNode
            {
                id = "move-" + System.IO.Path.GetFileNameWithoutExtension(path),
                start = 0f,
                length = 1f,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(toX, 0f, 0f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            });
            asset.tracks.Add(moveTrack);
            var eventTrack = new ActTrack { name = "Events" };
            eventTrack.nodes.Add(new ActEventKeyNode
            {
                id = "evt-" + System.IO.Path.GetFileNameWithoutExtension(path),
                start = 0.2f,
                length = 0.2f,
                key = eventKey,
                trigger = ActEventTrigger.Enter
            });
            asset.tracks.Add(eventTrack);
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            return asset;
        }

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
