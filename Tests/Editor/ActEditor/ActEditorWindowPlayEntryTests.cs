using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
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
    /// Ticket 10 窗口 Play 入口/退出收口 EditMode 回归（不触发真实 Play、真实保存模态或真实 PlayMode 转换）：
    /// 通过注入 fake <see cref="IActPlayEntry"/> 与反射派发 <see cref="PlayModeStateChange"/> 验证窗口/控制器的 Play 域状态机：
    /// 窗口 Play 按钮先结束并还原 EditMode 轮（含自然播完未停止）→ 标准保存提示（取消不进 Play、不自动保存、保留脏与目标）
    /// → 保存决定后写 GlobalObjectId handoff → 只请求进入 Play（不调用控制器播放）；Unity 自带入口（ExitingEditMode）同样结束并
    /// 还原并写 handoff；进入 Play 域接管/活动场景门禁/退出收口/按 GID 保留或清空目标（同名新实例不冒充）；按钮文案与控件可用性。
    /// 真实 Play/域重载/原生保存模态由 ticket 10 的 MCP 走查与 PlayMode 测试覆盖。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowPlayEntryTests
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
        private string _savedEntryGid;
        private string _savedEntryScene;
        private string _savedReturnGid;
        private string _savedReturnScene;
        private ActPreviewSceneScope _scope;
        private Scene _dedicatedScene;
        private Scene _workScene;
        private GameObject _target;
        private string _assetPath;
        private ActAsset _asset;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private int _baselinePreviewCount;

        private static Vector3 InitialPosition => new Vector3(1f, 2f, 3f);

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            _savedLoop = SessionState.GetBool(PreviewLoopKey, false);
            _savedSpeed = SessionState.GetFloat(PreviewSpeedKey, 1f);
            _savedEntryGid = SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty);
            _savedEntryScene = SessionState.GetString(ActPreviewPlayIdentity.EntryScenePathKey, string.Empty);
            _savedReturnGid = SessionState.GetString(ActPreviewPlayIdentity.ReturnTargetGidKey, string.Empty);
            _savedReturnScene = SessionState.GetString(ActPreviewPlayIdentity.ReturnScenePathKey, string.Empty);
            SessionState.EraseString(AssetKey);
            SessionState.EraseString(SelectionKey);
            SessionState.EraseString(SidebarTabKey);
            SessionState.EraseBool(PreviewLoopKey);
            SessionState.EraseFloat(PreviewSpeedKey);
            ActPreviewPlayIdentity.ClearHandoff();
            Selection.activeObject = null;
            CloseExistingWindows();

            _baselinePreviewCount = EditorSceneManager.previewSceneCount;

            _scope = ActPreviewSceneScope.Begin("__Act10WindowPlayTests_");
            _workScene = _scope.CreateWorkScene();
            _dedicatedScene = _scope.CreateDedicatedScene();

            var cameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, _dedicatedScene);
            cameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            cameraObject.AddComponent<Camera>();

            _target = new GameObject("PlayEntryTarget");
            SceneManager.MoveGameObjectToScene(_target, _dedicatedScene);
            _target.transform.localPosition = InitialPosition;
            _target.transform.localRotation = Quaternion.identity;
            _target.transform.localScale = Vector3.one;

            _scope.SaveDedicatedScene(_dedicatedScene);
            _scope.OpenWorkAdditive();
            _workScene = _scope.WorkScene;

            _assetPath = _scope.TempFolder + "/PlayEntry.asset";
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            var moveTrack = new ActTrack { name = "Move" };
            moveTrack.nodes.Add(new ActTransformNode
            {
                id = "entry-move",
                start = 0f,
                length = 2f,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(8f, 0f, 0f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            });
            _asset.tracks.Add(moveTrack);
            var eventTrack = new ActTrack { name = "Events" };
            eventTrack.nodes.Add(new ActEventKeyNode
            {
                id = "entry-event",
                start = 0.5f,
                length = 0.5f,
                key = "hit",
                trigger = ActEventTrigger.Both
            });
            _asset.tracks.Add(eventTrack);
            AssetDatabase.CreateAsset(_asset, _assetPath);
            AssetDatabase.SaveAssets();
            _asset = AssetDatabase.LoadAssetAtPath<ActAsset>(_assetPath);
            Assert.That(_asset, Is.Not.Null, "夹具：临时 Act 资产");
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
                var dedicated = SceneManager.GetSceneByPath(_scope != null ? _scope.DedicatedScenePath : string.Empty);
                if (dedicated.IsValid() && dedicated.isLoaded)
                {
                    EditorSceneManager.SetActiveScene(dedicated);
                }

                _scope?.End();
                _scope = null;
            }
            catch (Exception)
            {
                // 还原临时场景/设置。
            }

            ActPreviewPlayIdentity.ClearHandoff();
            SessionState.SetString(AssetKey, _savedAssetPath ?? string.Empty);
            SessionState.SetString(SelectionKey, _savedSelection ?? string.Empty);
            RestoreOrErase(SidebarTabKey, _savedSidebarTab);
            SessionState.SetBool(PreviewLoopKey, _savedLoop);
            SessionState.SetFloat(PreviewSpeedKey, _savedSpeed);
            RestoreOrErase(ActPreviewPlayIdentity.EntryTargetGidKey, _savedEntryGid);
            RestoreOrErase(ActPreviewPlayIdentity.EntryScenePathKey, _savedEntryScene);
            RestoreOrErase(ActPreviewPlayIdentity.ReturnTargetGidKey, _savedReturnGid);
            RestoreOrErase(ActPreviewPlayIdentity.ReturnScenePathKey, _savedReturnScene);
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

        // ------------------------------------------------------------------ fakes / helpers

        private sealed class FakePlayEntry : IActPlayEntry
        {
            public readonly List<string> Calls = new List<string>();
            public bool ConfirmResult = true;
            public int ConfirmCount;
            public int EnterCount;
            public int ExitCount;
            public Action OnConfirm;
            public Action OnEnter;

            public bool ConfirmSaveForPlay()
            {
                ConfirmCount++;
                Calls.Add("confirm");
                OnConfirm?.Invoke();
                return ConfirmResult;
            }

            public void EnterPlay()
            {
                EnterCount++;
                Calls.Add("enter");
                OnEnter?.Invoke();
            }

            public void ExitPlay()
            {
                ExitCount++;
                Calls.Add("exit");
            }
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
            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            Assert.That(_session, Is.Not.Null);
            Assert.That(_preview, Is.Not.Null);
            yield return WaitFrames(8);
        }

        private IEnumerator OpenAssetAndSelectTarget()
        {
            Assert.That(_session.Open(_assetPath), Is.True, "打开临时 Act");
            yield return WaitFrames(4);
            Assert.That(_preview.Asset, Is.SameAs(_asset), "窗口应把当前 Act 同步给预览控制器");
            var field = (ObjectField)FindByName(_window.rootVisualElement, "ActPreviewTargetField");
            Assert.That(field, Is.Not.Null);
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), "真实目标字段应选中专用场景里的真实对象：" + _preview.LastActionMessage);
        }

        private void InstallFake(FakePlayEntry fake)
        {
            ((ActEditorWindow)_window).PlayEntry = fake;
        }

        private void InvokePlayMode(PlayModeStateChange change)
        {
            var method = typeof(ActEditorWindow).GetMethod("OnPlayModeStateChanged", Flags);
            Assert.That(method, Is.Not.Null, "OnPlayModeStateChanged not found");
            method.Invoke(_window, new object[] { change });
        }

        private Button PlayModeButton()
        {
            var button = FindByName(_window.rootVisualElement, "ActPreviewPlayModeButton") as Button;
            Assert.That(button, Is.Not.Null);
            return button;
        }

        private void ClickPlayModeButton()
        {
            Click(PlayModeButton());
        }

        private void AssertNoClonesOrTempScene(int sceneCountBefore, string[] scenePathsBefore, int rootsBefore)
        {
            Assert.That(SceneManager.sceneCount, Is.EqualTo(sceneCountBefore), "不新增/不卸载任何场景");
            var paths = new List<string>();
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                paths.Add(SceneManager.GetSceneAt(i).path);
            }

            Assert.That(paths, Is.EquivalentTo(scenePathsBefore), "已加载场景布局（含工作场景）不应被移动/另建/关闭");
            Assert.That(_dedicatedScene.GetRootGameObjects().Length, Is.EqualTo(rootsBefore), "不克隆目标、不新建临时相机/场景根对象");
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(_baselinePreviewCount), "不建立旧预览场景");
            var roots = _dedicatedScene.GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                Assert.That(roots[i].name, Does.Not.Contain("Act Preview Clone"));
                Assert.That(roots[i].name, Does.Not.Contain("ActPreviewPlayRoot"));
                Assert.That(roots[i].name, Does.Not.Contain("ActPreviewPlayCamera"));
            }
        }

        private static string[] LoadedScenePaths()
        {
            var paths = new string[SceneManager.sceneCount];
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                paths[i] = SceneManager.GetSceneAt(i).path;
            }

            return paths;
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator WindowPlayButton_ConfirmSave_RestoresRoundBeforePrompt_CapturesGidAfter_RequestsPlayOnce_NoAutoPlay()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            var root = _window.rootVisualElement;
            var playButton = FindByName(root, "ActPreviewPlayButton");
            var playModeButton = PlayModeButton();
            Assert.That(playModeButton.enabledSelf, Is.True, "Play 入口按钮应可用（不依赖 Act/目标/专用场景）");
            Assert.That(playModeButton.text, Is.EqualTo("Play 模式预览"));
            Assert.That(playModeButton.text, Does.Not.Contain("ticket 10").And.Not.Contain("待"));

            // 真实点击播放开一轮并推进（不暂停：进入 Play 前必须结束并还原仍在进行的轮）。
            Click(playButton);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(0.5f);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(InitialPosition.x + 0.5f), "前置：预览已真实写入目标");
            Assert.That(_dedicatedScene.isDirty, Is.True, "前置：有效轮后专用场景已脏");
            var roundSerialBefore = _preview.RoundSerial;

            var sceneCountBefore = SceneManager.sceneCount;
            var pathsBefore = LoadedScenePaths();
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Length;

            var fake = new FakePlayEntry();
            var confirmSnapshot = new Dictionary<string, object>();
            var enterSnapshot = new Dictionary<string, object>();
            fake.OnConfirm = () =>
            {
                confirmSnapshot["isPlaying"] = Application.isPlaying;
                confirmSnapshot["editorPlaying"] = EditorApplication.isPlaying;
                confirmSnapshot["roundOpen"] = _preview.IsRoundOpen;
                confirmSnapshot["time"] = _preview.Time;
                confirmSnapshot["target"] = _preview.Target;
                confirmSnapshot["pos"] = _target.transform.localPosition;
                confirmSnapshot["runner"] = _preview.Runner;
                confirmSnapshot["targetRunner"] = _target.GetComponent<ActRunner>();
                confirmSnapshot["events"] = _preview.Events.Count;
                confirmSnapshot["dirty"] = _dedicatedScene.isDirty;
                confirmSnapshot["playDomain"] = _preview.IsPlayDomain;
                confirmSnapshot["sceneCount"] = SceneManager.sceneCount;
                confirmSnapshot["roots"] = _dedicatedScene.GetRootGameObjects().Length;
                confirmSnapshot["previewCount"] = EditorSceneManager.previewSceneCount;
                confirmSnapshot["enterCount"] = fake.EnterCount;
                confirmSnapshot["handoffBefore"] = ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _);
            };
            fake.OnEnter = () =>
            {
                enterSnapshot["roundOpen"] = _preview.IsRoundOpen;
                enterSnapshot["time"] = _preview.Time;
                enterSnapshot["phase"] = _preview.PlaybackPhase;
                enterSnapshot["runner"] = _preview.Runner;
                enterSnapshot["hasBaseline"] = _preview.HasBaseline;
                enterSnapshot["confirmCount"] = fake.ConfirmCount;
                enterSnapshot["pos"] = _target.transform.localPosition;
                enterSnapshot["hasHandoff"] = ActPreviewPlayIdentity.TryReadEntryHandoff(out var gid, out var path);
                enterSnapshot["gid"] = SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty);
                enterSnapshot["handoffPath"] = SessionState.GetString(ActPreviewPlayIdentity.EntryScenePathKey, string.Empty);
                enterSnapshot["resolves"] = ActPreviewPlayIdentity.TryResolve(SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty),
                    SessionState.GetString(ActPreviewPlayIdentity.EntryScenePathKey, string.Empty), out var resolved, out _) && ReferenceEquals(resolved, _target);
                enterSnapshot["isPlaying"] = Application.isPlaying;
            };
            InstallFake(fake);

            ClickPlayModeButton();
            yield return WaitFrames(3);

            Assert.That(fake.Calls, Is.EqualTo(new[] { "confirm", "enter" }), "顺序必须是：先结束还原 EditMode 轮 → 保存提示 → 捕获身份 → 请求进入 Play");
            Assert.That(fake.ConfirmCount, Is.EqualTo(1));
            Assert.That(fake.EnterCount, Is.EqualTo(1), "EnterPlay 恰好请求 1 次");
            Assert.That(fake.ExitCount, Is.EqualTo(0));

            Assert.That(confirmSnapshot["roundOpen"], Is.EqualTo(false), "保存提示前已结束并还原本轮");
            Assert.That((float)confirmSnapshot["time"], Is.EqualTo(0f), "保存提示前时间已归 0");
            Assert.That(confirmSnapshot["target"], Is.SameAs(_target), "保存提示前目标保留");
            Assert.That((Vector3)confirmSnapshot["pos"], Is.EqualTo(InitialPosition), "保存提示前目标根已还原到轮初基线");
            Assert.That(confirmSnapshot["runner"], Is.Null);
            Assert.That(confirmSnapshot["targetRunner"], Is.Null, "临时 ActRunner 已在保存提示前移除");
            Assert.That(confirmSnapshot["events"], Is.EqualTo(0), "结束轮清空事件日志");
            Assert.That(confirmSnapshot["dirty"], Is.EqualTo(true), "还原后专用场景仍脏（走 Unity 标准保存提示）");
            Assert.That(confirmSnapshot["playDomain"], Is.EqualTo(true), "进入边界切到 Play 域（等待真实 Play）");
            Assert.That(confirmSnapshot["isPlaying"], Is.EqualTo(false), "fake 不真的进入 Play");
            Assert.That(confirmSnapshot["sceneCount"], Is.EqualTo(sceneCountBefore));
            Assert.That(confirmSnapshot["roots"], Is.EqualTo(rootsBefore));
            Assert.That(confirmSnapshot["previewCount"], Is.EqualTo(_baselinePreviewCount));
            Assert.That(confirmSnapshot["enterCount"], Is.EqualTo(0), "保存提示时尚未请求进入 Play");

            Assert.That(enterSnapshot["roundOpen"], Is.EqualTo(false), "进入 Play 不等于已开始播放");
            Assert.That((float)enterSnapshot["time"], Is.EqualTo(0f));
            Assert.That(enterSnapshot["hasBaseline"], Is.EqualTo(false), "进入 Play 不取 Play 基线");
            Assert.That(enterSnapshot["runner"], Is.Null);
            Assert.That(enterSnapshot["phase"], Is.Not.EqualTo(ActPreviewPlaybackPhase.Playing));
            Assert.That(enterSnapshot["confirmCount"], Is.EqualTo(1), "捕获身份必须发生在保存决定（保存提示）之后");
            Assert.That(enterSnapshot["hasHandoff"], Is.EqualTo(true), "保存决定后写入 GID handoff");
            Assert.That(enterSnapshot["handoffPath"], Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(enterSnapshot["resolves"], Is.EqualTo(true), "handoff 的 GID 解析回同一个真实目标");
            Assert.That((string)enterSnapshot["gid"], Does.StartWith("GlobalObjectId_V1-2-"));
            Assert.That((Vector3)enterSnapshot["pos"], Is.EqualTo(InitialPosition));
            Assert.That(enterSnapshot["isPlaying"], Is.EqualTo(false), "只请求进入 Play，不自行调用 Play/节点");

            Assert.That(_preview.RoundSerial, Is.EqualTo(roundSerialBefore), "确认路径不开始新一轮");
            AssertNoClonesOrTempScene(sceneCountBefore, pathsBefore, rootsBefore);
            Assert.That(_scope.WorkTarget.transform.position, Is.EqualTo(Vector3.zero), "工作场景对象不被写");
            Assert.That(playModeButton.text, Is.EqualTo("退出 Play 模式预览"), "Play 域中按钮应变为退出入口");

            // 真实 Unity 接下来会发 EnteredPlayMode（域重载后的新窗口 OnEnable 走同一接管入口）；在同域内模拟验证幂等接管。
            InvokePlayMode(PlayModeStateChange.EnteredPlayMode);
            yield return WaitFrames(3);
            Assert.That(_preview.IsPlayDomain, Is.True);
            Assert.That(_preview.IsRoundOpen, Is.False, "进入 Play 域不自动播放");
            Assert.That(_preview.Target, Is.SameAs(_target), "GID 解析到同一对象 → 保留选择");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialPosition), "进入 Play 域后目标仍未被写");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "进入 Play 域不预挂 Runner");
            Assert.That(PlayModeButton().enabledSelf, Is.True, "Play 中退出按钮可用");
            Assert.That(PlayModeButton().text, Is.EqualTo("退出 Play 模式预览"));
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False, "接管后消费 entry handoff");
        }

        [UnityTest]
        public IEnumerator WindowPlayButton_ConfirmCancel_DoesNotEnterPlayOrSave_KeepsDirtyAndTarget_EndsAndRestoresRound()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            var root = _window.rootVisualElement;
            Click(FindByName(root, "ActPreviewPlayButton"));
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(0.5f);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(InitialPosition.x + 0.5f), "前置：预览已真实写入目标");
            Assert.That(_dedicatedScene.isDirty, Is.True);

            var scenePath = Path.Combine(Directory.GetCurrentDirectory(), _scope.DedicatedScenePath);
            var bytesBefore = File.ReadAllBytes(scenePath);
            var mtimeBefore = File.GetLastWriteTimeUtc(scenePath);
            var roundSerialBefore = _preview.RoundSerial;
            var sceneCountBefore = SceneManager.sceneCount;
            var pathsBefore = LoadedScenePaths();
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Length;

            var fake = new FakePlayEntry { ConfirmResult = false };
            InstallFake(fake);
            ClickPlayModeButton();
            yield return WaitFrames(4);

            Assert.That(fake.ConfirmCount, Is.EqualTo(1));
            Assert.That(fake.EnterCount, Is.EqualTo(0), "取消不得请求进入 Play");
            Assert.That(fake.ExitCount, Is.EqualTo(0));
            Assert.That(EditorApplication.isPlaying, Is.False);
            Assert.That(_preview.IsPlayDomain, Is.False, "取消后控制域回到 EditMode");
            Assert.That(_preview.IsRoundOpen, Is.False, "进入边界已结束当前 EditMode 轮");
            Assert.That(_preview.HasBaseline, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Target, Is.SameAs(_target), "取消仍保留目标选择");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialPosition), "取消前已还原本轮基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "临时 Runner 已移除");
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(_dedicatedScene.isDirty, Is.True, "取消后专用场景仍脏（未自动保存、未清脏）");
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out _, out _), Is.False, "取消不写 GID handoff");
            Assert.That(SessionState.GetString(ActPreviewPlayIdentity.EntryTargetGidKey, string.Empty), Is.Empty);
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(bytesBefore), "取消不得私自保存专用场景文件");
            Assert.That(File.GetLastWriteTimeUtc(scenePath), Is.EqualTo(mtimeBefore));
            Assert.That(PlayModeButton().text, Is.EqualTo("Play 模式预览"), "取消后按钮仍是 EditMode 文案");
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("取消"), "应给出取消的可读反馈：" + feedback.text);
            AssertNoClonesOrTempScene(sceneCountBefore, pathsBefore, rootsBefore);

            // 不自动重新播放：等待若干帧后轮仍关闭、时间 0、目标未被再次写入。
            yield return WaitFrames(6);
            Assert.That(_preview.IsRoundOpen, Is.False, "取消后不得自动重新播放");
            Assert.That(_preview.RoundSerial, Is.EqualTo(roundSerialBefore), "取消不开始新一轮");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialPosition));
        }

        [UnityTest]
        public IEnumerator WindowPlayButton_AfterNaturalCompletion_StillEndsAndRestoresOpenRoundBeforePrompt()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            var root = _window.rootVisualElement;
            Click(FindByName(root, "ActPreviewPlayButton"));
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(3f);
            yield return WaitFrames(3);
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed), "前置：本轮自然播完");
            Assert.That(_preview.IsRoundOpen, Is.True, "前置：自然播完未停止，轮仍开放");
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(2f - 1e-2f), "前置：停在末帧时间");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(8f).Within(0.05f), "前置：Keep 末态");

            var fake = new FakePlayEntry();
            var confirmRoundOpen = true;
            var confirmPos = Vector3.zero;
            fake.OnConfirm = () =>
            {
                confirmRoundOpen = _preview.IsRoundOpen;
                confirmPos = _target.transform.localPosition;
            };
            InstallFake(fake);
            ClickPlayModeButton();
            yield return WaitFrames(3);

            Assert.That(fake.ConfirmCount, Is.EqualTo(1));
            Assert.That(fake.EnterCount, Is.EqualTo(1));
            Assert.That(confirmRoundOpen, Is.False, "自然播完未停止的开放轮也要在进入 Play 前结束");
            Assert.That(confirmPos, Is.EqualTo(InitialPosition), "自然播完后停止仍还原最初基线（不是 Keep 末帧）");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out var gid, out var path), Is.True);
            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, path, out var resolved, out _) && ReferenceEquals(resolved, _target), Is.True);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
        }

        [UnityTest]
        public IEnumerator UnityNativePlayEntry_EndsAndRestoresRound_CapturesGid_DoesNotUseSaveEntryOrAutoPlay()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            var root = _window.rootVisualElement;
            Click(FindByName(root, "ActPreviewPlayButton"));
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            _preview.Tick(0.5f);
            yield return WaitFrames(2);
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(InitialPosition.x + 0.5f));

            var fake = new FakePlayEntry();
            InstallFake(fake);
            var sceneCountBefore = SceneManager.sceneCount;
            var pathsBefore = LoadedScenePaths();
            var rootsBefore = _dedicatedScene.GetRootGameObjects().Length;

            // Unity 自带 Play 入口：ExitingEditMode 边界（不经过窗口按钮、不弹工具自己的保存框）。
            InvokePlayMode(PlayModeStateChange.ExitingEditMode);
            yield return WaitFrames(2);

            Assert.That(fake.ConfirmCount, Is.EqualTo(0), "Unity 自带入口不由工具额外弹保存提示");
            Assert.That(fake.EnterCount, Is.EqualTo(0), "Unity 自带入口由 Unity 自己进入 Play，窗口不调用 EnterPlaymode");
            Assert.That(fake.ExitCount, Is.EqualTo(0));
            Assert.That(_preview.IsPlayDomain, Is.True, "进入边界切到 Play 域");
            Assert.That(_preview.IsRoundOpen, Is.False, "进入边界先结束并还原 EditMode 轮");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.HasBaseline, Is.False);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialPosition), "进入边界还原目标根到轮初基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "临时 Runner 已移除");
            Assert.That(ActPreviewPlayIdentity.TryReadEntryHandoff(out var gid, out var path), Is.True, "自带入口也捕获 GID handoff");
            Assert.That(path, Is.EqualTo(_scope.DedicatedScenePath));
            Assert.That(ActPreviewPlayIdentity.TryResolve(gid, path, out var resolved, out _) && ReferenceEquals(resolved, _target), Is.True);
            AssertNoClonesOrTempScene(sceneCountBefore, pathsBefore, rootsBefore);

            // EnteredPlayMode：用 GID 保留仍存在的同一目标；不自动播放。
            InvokePlayMode(PlayModeStateChange.EnteredPlayMode);
            yield return WaitFrames(3);
            Assert.That(_preview.IsPlayDomain, Is.True);
            Assert.That(_preview.Target, Is.SameAs(_target), "GID 解析到同一对象 → 进入 Play 后保留目标");
            Assert.That(_preview.IsRoundOpen, Is.False, "进入 Play 后不自动播放");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(PlayModeButton().text, Is.EqualTo("退出 Play 模式预览"));
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).enabledSelf, Is.True, "Play 域中活动专用场景时目标字段可用");
            Assert.That(((Button)FindByName(root, "ActPreviewPlayButton")).enabledSelf, Is.True, "Play 域中可选目标后点播放");
            Assert.That(((Button)FindByName(root, "ActPreviewPauseButton")).enabledSelf, Is.False);
            Assert.That(((Button)FindByName(root, "ActPreviewStopButton")).enabledSelf, Is.False);

            // 退出收口（ExitingPlayMode）：写 return GID、清 Play 域目标/时间、不套快照还原；EnteredEditMode 按 GID 恢复同一目标。
            var positionAtExit = _target.transform.localPosition;
            InvokePlayMode(PlayModeStateChange.ExitingPlayMode);
            yield return WaitFrames(2);
            Assert.That(_preview.IsPlayDomain, Is.False, "退出 Play 回到 EditMode 域");
            Assert.That(_preview.Target, Is.Null, "退出 Play 先清运行时目标引用（防悬空）");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(_target.transform.localPosition, Is.EqualTo(positionAtExit), "退出 Play 不再套一层快照还原/重写目标");
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out var returnGid, out var returnPath), Is.True);
            Assert.That(returnPath, Is.EqualTo(_scope.DedicatedScenePath));

            InvokePlayMode(PlayModeStateChange.EnteredEditMode);
            yield return WaitFrames(3);
            Assert.That(_preview.IsPlayDomain, Is.False);
            Assert.That(_preview.Target, Is.SameAs(_target), "退出后仍存在的同一对象保留目标");
            Assert.That(_preview.IsRoundOpen, Is.False, "退出后不自动播放");
            Assert.That(_preview.HasBaseline, Is.False, "退出后无残留基线");
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_preview.Events.Count, Is.EqualTo(0));
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "退出后无临时 Runner");
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.False, "消费并清空 return handoff");
            Assert.That(PlayModeButton().text, Is.EqualTo("Play 模式预览"));
            var feedback = (Label)FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.text, Does.Contain("已退出 Play 模式预览"));
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).value, Is.SameAs(_target));
            yield return WaitFrames(6);
            Assert.That(_preview.IsRoundOpen, Is.False, "回到 EditMode 后等待若干帧仍不自动播放");
            Assert.That(_target.transform.localPosition, Is.EqualTo(positionAtExit), "不把 Play 结果/旧基线重放回 EditMode");
        }

        [UnityTest]
        public IEnumerator ExitingPlayAndBack_DeletedOrReplacedTarget_IsCleared_NotBoundToSameNameInstance()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            InvokePlayMode(PlayModeStateChange.ExitingEditMode);
            InvokePlayMode(PlayModeStateChange.EnteredPlayMode);
            yield return WaitFrames(3);
            Assert.That(_preview.Target, Is.SameAs(_target));

            // 退出时先抓 return GID（当前目标是原对象）；然后模拟「退出后原对象已不在、场景里出现同名同位置的新实例」。
            InvokePlayMode(PlayModeStateChange.ExitingPlayMode);
            yield return WaitFrames(1);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.True);

            // 同名同位置的新实例（不同 GID，例如原对象仍存在时新建），随后删除原对象：旧 GID 不得解析到新实例。
            var replacement = new GameObject("PlayEntryTarget");
            SceneManager.MoveGameObjectToScene(replacement, _dedicatedScene);
            replacement.transform.localPosition = InitialPosition;
            UnityEngine.Object.DestroyImmediate(_target);
            _target = null;
            EditorSceneManager.SaveScene(_dedicatedScene);

            InvokePlayMode(PlayModeStateChange.EnteredEditMode);
            yield return WaitFrames(3);
            Assert.That(_preview.IsPlayDomain, Is.False);
            Assert.That(_preview.Target, Is.Null, "旧 GID 解析不到原对象时清空目标，不得绑定同名同位置新实例");
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(((ObjectField)FindByName(_window.rootVisualElement, "ActPreviewTargetField")).value, Is.Null);
            Assert.That(ActPreviewPlayIdentity.TryReadReturnHandoff(out _, out _), Is.False);
            Assert.That(replacement.GetComponent<ActRunner>() == null, Is.True);
        }

        [UnityTest]
        public IEnumerator PlayDomain_NonDedicatedActiveScene_DisablesControlsWithReason_NoWrites_ThenReturns()
        {
            yield return OpenWindow();
            yield return OpenAssetAndSelectTarget();
            var fake = new FakePlayEntry();
            InstallFake(fake);
            ClickPlayModeButton();
            yield return WaitFrames(1);
            InvokePlayMode(PlayModeStateChange.EnteredPlayMode);
            yield return WaitFrames(3);
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);
            Assert.That(_preview.Target, Is.SameAs(_target));

            // 活动场景变成工作场景（专用场景仍加载但非活动）：Play 域窗口不得驱动任何对象，控件不可用 + 可读原因。
            EditorSceneManager.SetActiveScene(_workScene);
            yield return WaitFrames(4);
            _preview.EditorUpdate(0f);
            yield return WaitFrames(2);
            Assert.That(_preview.IsDedicatedSceneActive, Is.False);
            Assert.That(_preview.Target, Is.Null, "切离专用场景后清空目标，不留悬空引用");
            Assert.That(_preview.IsPlayDomain, Is.True, "仍在 Play 域");
            Assert.That(_preview.GateReason, Does.Contain("活动场景不是专用 ACT 场景"));
            Assert.That(_preview.GateReason, Does.Contain("Play"));
            var root = _window.rootVisualElement;
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).enabledSelf, Is.False, "非活动专用场景时目标字段禁用");
            Assert.That(((Button)FindByName(root, "ActPreviewPlayButton")).enabledSelf, Is.False, "非活动专用场景时播放禁用");
            Assert.That(((Button)FindByName(root, "ActPreviewPauseButton")).enabledSelf, Is.False);
            Assert.That(((Button)FindByName(root, "ActPreviewStopButton")).enabledSelf, Is.False);
            Assert.That(((Toggle)FindByName(root, "ActPreviewLoopToggle")).enabledSelf, Is.False);
            Assert.That(((FloatField)FindByName(root, "ActPreviewSpeedField")).enabledSelf, Is.False);
            var status = (Label)FindByName(root, "ActPreviewStatusLabel");
            Assert.That(status.text, Does.Contain("不是专用 ACT 场景"));
            Assert.That(PlayModeButton().enabledSelf, Is.True, "Play 中退出按钮仍始终可达");
            Assert.That(PlayModeButton().text, Is.EqualTo("退出 Play 模式预览"));

            // 其他场景对象与 Project Prefab 资产不能作为目标（Play 域再次校验），且不写目标/不开始轮。
            var otherField = (ObjectField)FindByName(root, "ActPreviewTargetField");
            otherField.SetValueWithoutNotify(_scope.WorkTarget);
            // 直接调用控制器校验：非活动专用场景时任何对象都被拒绝。
            Assert.That(_preview.SetTarget(_scope.WorkTarget), Is.False);
            Assert.That(_preview.Target, Is.Null);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_scope.WorkTarget.transform.position, Is.EqualTo(Vector3.zero));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialPosition), "Play 中非专用活动场景时不写原目标");

            // 切回专用场景：门禁回到「未选目标」，控件重新可用；仍不自动播放/不自动选目标。
            EditorSceneManager.SetActiveScene(_dedicatedScene);
            yield return WaitFrames(4);
            _preview.EditorUpdate(0f);
            yield return WaitFrames(2);
            Assert.That(_preview.IsDedicatedSceneActive, Is.True);
            Assert.That(_preview.GateReason, Does.Contain("未选择预览目标"));
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(((ObjectField)FindByName(root, "ActPreviewTargetField")).enabledSelf, Is.True);
            Assert.That(((Button)FindByName(root, "ActPreviewPlayButton")).enabledSelf, Is.False, "未选目标时不能播放");

            // 清理：以窗口退出按钮路径请求退出（fake ExitPlay 只记录），再走 ExitingPlayMode/EnteredEditMode 收口。
            ClickPlayModeButton();
            yield return WaitFrames(1);
            Assert.That(fake.ExitCount, Is.EqualTo(1), "Play 中点击按钮只请求退出 Unity Play");
            InvokePlayMode(PlayModeStateChange.ExitingPlayMode);
            yield return WaitFrames(1);
            InvokePlayMode(PlayModeStateChange.EnteredEditMode);
            yield return WaitFrames(2);
            Assert.That(_preview.IsPlayDomain, Is.False);
            Assert.That(_preview.Target, Is.Null, "切走时目标已清空，退出后不会自动恢复");
            Assert.That(PlayModeButton().text, Is.EqualTo("Play 模式预览"));
        }

        [UnityTest]
        public IEnumerator IdleWithNoActOrTarget_PlayButtonStillRequestsPlay_AndSecondClickCallsExit()
        {
            yield return OpenWindow();
            var root = _window.rootVisualElement;
            var playModeButton = PlayModeButton();
            Assert.That(playModeButton.enabledSelf, Is.True, "空闲/无 Act/无目标/未进专用场景时 Play 入口仍可请求进入 Unity Play");
            Assert.That(playModeButton.text, Is.EqualTo("Play 模式预览"));

            var fake = new FakePlayEntry();
            InstallFake(fake);
            var sceneCountBefore = SceneManager.sceneCount;
            var pathsBefore = LoadedScenePaths();
            var activeBefore = SceneManager.GetActiveScene().path;

            // 未进入专用场景、无 Act、无目标：按钮只请求进入 Unity Play，不依赖 Act/目标/门禁。
            ClickPlayModeButton();
            yield return WaitFrames(2);
            Assert.That(fake.ConfirmCount, Is.EqualTo(1), "空闲也走标准保存提示");
            Assert.That(fake.EnterCount, Is.EqualTo(1), "空闲也请求进入 Play，不依赖 Act/目标/校验");
            Assert.That(_preview.IsPlayDomain, Is.True);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Target, Is.Null);
            Assert.That(_preview.Runner, Is.Null);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(sceneCountBefore));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(activeBefore), "打开窗口/点 Play 入口不切活动场景/场景布局");
            Assert.That(LoadedScenePaths(), Is.EquivalentTo(pathsBefore), "打开窗口/点 Play 入口不移动/另建/关闭已加载场景");
            Assert.That(PlayModeButton().text, Is.EqualTo("退出 Play 模式预览"));

            // Play 中按钮第二次点击：只请求退出 Unity Play（不走 EnterPlaymode）。
            InstallFake(fake);
            ClickPlayModeButton();
            yield return WaitFrames(1);
            Assert.That(fake.ExitCount, Is.EqualTo(1), "Play 中点击按钮请求退出 Unity Play");
            Assert.That(fake.EnterCount, Is.EqualTo(1), "不再重复请求进入 Play");
            Assert.That(fake.ConfirmCount, Is.EqualTo(1), "退出不弹保存提示");
            Assert.That(_preview.IsPlayDomain, Is.True, "退出由 Unity 的 ExitingPlayMode 收口");

            InvokePlayMode(PlayModeStateChange.ExitingPlayMode);
            InvokePlayMode(PlayModeStateChange.EnteredEditMode);
            yield return WaitFrames(2);
            Assert.That(_preview.IsPlayDomain, Is.False);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(PlayModeButton().text, Is.EqualTo("Play 模式预览"));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(sceneCountBefore));
            Assert.That(LoadedScenePaths(), Is.EquivalentTo(pathsBefore));
        }

        // ------------------------------------------------------------------ helpers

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
