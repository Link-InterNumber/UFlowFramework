using System;
using System.Collections;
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
    /// Ticket 08 真实窗口级写入边界测试：通过 <see cref="ActEditorWindow"/> 的真实 UI Toolkit 控件与键盘事件入口
    /// （<c>KeyDownEvent</c> 发到窗口 root，走窗口挂在 panel visualTree 涓滴阶段的真实快捷键 handler）验证：
    /// 预览进行中 Ctrl+Z 不被拦截、撤掉此前手动编辑、轮仍开放，继续求值后预览重新写回该字段，Stop 仍还原轮初基线；
    /// Ctrl+S 与「保存」按钮（真实指针点击）只保存当前 Act 资产，不改写场景文件、不清场景脏标记、不移动本轮基线或时间；
    /// Unity 菜单「File/Save」作为真实标准保存入口可把当前预览画面写盘而不移动本轮基线，停止后内存还原、场景脏、磁盘保持保存画面。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowWriteBoundaryTests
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
        private Scene _dedicatedScene;
        private GameObject _target;
        private GameObject _otherTarget;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private readonly System.Collections.Generic.List<string> _undoNames = new System.Collections.Generic.List<string>();
        private readonly System.Collections.Generic.List<bool> _undoRedos = new System.Collections.Generic.List<bool>();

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
            _undoNames.Clear();
            _undoRedos.Clear();
            Undo.undoRedoEvent += OnUndoRedoEvent;

            _scope = ActPreviewSceneScope.Begin("__Act08WindowTests_");
            _scope.CreateWorkScene();
            var dedicated = _scope.CreateDedicatedScene();
            _dedicatedScene = dedicated;

            var stageCameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(stageCameraObject, dedicated);
            stageCameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            stageCameraObject.AddComponent<Camera>();

            _target = new GameObject("StageTarget");
            SceneManager.MoveGameObjectToScene(_target, dedicated);
            _target.transform.localPosition = new Vector3(1f, 2f, 3f);
            _target.AddComponent<BoxCollider>().size = new Vector3(2f, 3f, 4f);

            _otherTarget = new GameObject("StageOtherTarget");
            SceneManager.MoveGameObjectToScene(_otherTarget, dedicated);
            _otherTarget.transform.localPosition = new Vector3(5f, 0f, 0f);

            _scope.SaveDedicatedScene(dedicated);

            _assetPath = _scope.TempFolder + "/WriteBoundary.asset";
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var moveTrack = new ActTrack { name = "Move" };
            moveTrack.nodes.Add(new ActTransformNode
            {
                id = "write-boundary-move",
                start = 0f,
                length = 2f,
                channel = ActTransformChannel.Position,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(8f, 0f, 0f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Restore
            });
            asset.tracks.Add(moveTrack);
            AssetDatabase.CreateAsset(asset, _assetPath);
            AssetDatabase.SaveAssets();

            // 初始：工作场景为活动场景（专用场景仍加载但非活动）；由测试真实点击「进入」。
            _scope.OpenWorkAdditive();
            EditorSceneManager.SetActiveScene(SceneManager.GetSceneByPath(_scope.WorkScenePath));
            ActPreviewSceneService.SaveModifiedScenesConfirmation = null;
        }

        [TearDown]
        public void TearDown()
        {
            Undo.undoRedoEvent -= OnUndoRedoEvent;
            _undoNames.Clear();
            _undoRedos.Clear();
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

        private void OnUndoRedoEvent(in UndoRedoInfo info)
        {
            _undoNames.Add(info.undoName ?? string.Empty);
            _undoRedos.Add(info.isRedo);
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator CtrlZ_DuringPreview_UndoesPriorManualEdit_KeepsRoundOpen_ThenPreviewRewritesField_StopRestoresBaseline()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(_session.Open(_assetPath), Is.True);
            yield return WaitFrames(4);
            Assert.That(_preview.Asset, Is.SameAs(_session.CurrentAsset), "窗口应把当前 Act 同步给预览控制器");
            _preview.SetSpeed(1f);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            Assert.That(field, Is.Not.Null);
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            // 无预览时的手动 Scene 编辑（正常 Unity Undo 路径：Undo.RecordObject + 改 Transform + flush）。
            // 初始 (1,2,3) → (3,2,3)：只改 x，便于区分「手动值 3」与「编辑前值 1」。
            var baselineAfterManualEdit = new Vector3(3f, 2f, 3f);
            Assert.That(Undo.GetCurrentGroupName(), Is.Not.EqualTo("08 手动移动"));
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 手动移动");
            Undo.RecordObject(_target.transform, "08 手动移动");
            _target.transform.localPosition = baselineAfterManualEdit;
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("08 手动移动"));
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(baselineAfterManualEdit));

            // 真实点击播放：本轮基线 = 手动编辑后的 (3,2,3)。
            Click(play);
            yield return WaitFrames(2);
            Assert.That(_preview.IsRoundOpen, Is.True, "点击播放应开始本轮：" + _preview.LastActionMessage);
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(1));
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing), "预览应在播放中（真实窗口时钟推进）");
            var roundBeforeUndo = _preview.RoundSerial;
            var timeBeforeUndo = _preview.Time;
            Assert.That(_target.transform.localPosition.x, Is.Not.EqualTo(baselineAfterManualEdit.x), "播放后预览自动写入已覆盖手动 Transform");

            // 真实快捷键路径：把 Ctrl+Z KeyDownEvent 发到窗口 root（窗口 handler 挂在 panel visualTree 涓滴阶段）。
            SendKeyDown(root, KeyCode.Z, EventModifiers.Control);

            Assert.That(_undoNames.Count, Is.EqualTo(1), "Ctrl+Z 应经窗口 handler 转到 Unity 原生 Undo（一次撤销）");
            Assert.That(_undoNames[0], Is.EqualTo("08 手动移动"), "撤销的是此前的手动编辑组，不是预览自动条目");
            Assert.That(_undoRedos[0], Is.False);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-3f),
                "手动编辑的 Transform x 被真实撤销回编辑前值 1（预览自动写入未占用 Undo 栈）");
            Assert.That(_preview.IsRoundOpen, Is.True, "Ctrl+Z 不得结束预览轮");
            Assert.That(_preview.HasBaseline, Is.True, "Ctrl+Z 不得丢弃本轮基线");
            Assert.That(_preview.RoundSerial, Is.EqualTo(roundBeforeUndo), "Ctrl+Z 不得换轮");
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing), "Ctrl+Z 不得暂停/停止预览");
            Assert.That(_preview.Time, Is.GreaterThanOrEqualTo(timeBeforeUndo - 1e-3f), "Ctrl+Z 不得把预览时间归零");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "Ctrl+Z 后临时 Runner 仍在");

            // 继续自动求值：下一帧/后续 Tick 由预览重写被撤销的字段（不冻结预览、不保护撤销结果）。
            yield return WaitFrames(4);
            var rewrittenTime = _preview.Time;
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(rewrittenTime, Is.GreaterThan(timeBeforeUndo), "撤销后预览继续推进");
            Assert.That(_target.transform.localPosition.x, Is.GreaterThan(0.001f), "撤销后预览重新写入被撤销的字段（不再等于撤销后的 1）");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f * rewrittenTime).Within(0.16f),
                "自动写入值应与当前预览时间一致（2s 从 0 到 8 的线性插值 = 8 * (t/2) = 4t）");

            // 停止仍还原到本轮最初基线（手动编辑后的 (3,2,3)），不受 Ctrl+Z 影响。
            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(baselineAfterManualEdit), "停止还原到轮初基线（手动编辑后的状态）");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.True, "停止后场景仍脏");
        }

        [UnityTest]
        public IEnumerator CtrlS_AndSaveButton_OnlySaveAct_NeverRewriteSceneOrMoveBaseline_AndRoundStaysOpen()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(_session.Open(_assetPath), Is.True);
            yield return WaitFrames(4);
            _preview.SetSpeed(1f);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            var saveButton = FindByName(root, "ActSaveButton") as Button;
            var feedback = FindByName(root, "ActFeedbackLabel") as Label;
            Assert.That(saveButton, Is.Not.Null, "应有 ActSaveButton");
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            // 开始预览并暂停在固定时刻 0.5s：真实目标 x=2、时间 0.5；场景为脏。
            Click(play);
            yield return WaitFrames(2);
            Click(pause);
            yield return WaitFrames(1);
            Assert.That(_preview.IsRoundOpen, Is.True, _preview.LastActionMessage);
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused), "点击暂停按钮后应进入暂停态");
            Assert.That(_preview.ScrubTo(0.5f), Is.True, _preview.LastActionMessage);
            Assert.That(_preview.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "测试前提：0.5s 时目标根 x=2");
            Assert.That(_dedicatedScene.isDirty, Is.True, "测试前提：预览/手动使专用场景变脏");
            var roundSerial = _preview.RoundSerial;
            var baselineTime = _preview.Time;
            var scenePath = _scope.DedicatedScenePath;
            var sceneBytesBefore = File.ReadAllBytes(scenePath);
            var sceneWriteTimeBefore = File.GetLastWriteTimeUtc(scenePath);

            // 弄脏当前 Act 资产（真实时间轴编辑入口：新增轨道，写盘后 Act 文件应更新）。
            var asset = _session.CurrentAsset;
            var assetTextBefore = File.ReadAllText(_assetPath);
            var trackCountBefore = asset.tracks.Count;
            ActTimelineEdits.AddTrack(asset);
            Assert.That(asset.tracks.Count, Is.EqualTo(trackCountBefore + 1));
            Assert.That(EditorUtility.IsDirty(asset), Is.True, "测试前提：Act 资产已脏");
            var newTrackName = asset.tracks[asset.tracks.Count - 1].name;

            // 真实快捷键路径：Ctrl+S 发到窗口 root。
            SendKeyDown(root, KeyCode.S, EventModifiers.Control);

            var assetTextAfterCtrlS = File.ReadAllText(_assetPath);
            Assert.That(assetTextAfterCtrlS, Is.Not.EqualTo(assetTextBefore), "Ctrl+S 应把当前 Act 资产写盘");
            Assert.That(assetTextAfterCtrlS, Does.Contain(newTrackName), "Act 文件应含刚新增的轨道");
            Assert.That(EditorUtility.IsDirty(asset), Is.False, "Ctrl+S 保存后 Act 资产不再脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(sceneBytesBefore), "Ctrl+S 不得改写专用场景文件");
            Assert.That(File.GetLastWriteTimeUtc(scenePath), Is.EqualTo(sceneWriteTimeBefore).Within(TimeSpan.FromMilliseconds(2)), "Ctrl+S 不得写场景文件");
            Assert.That(_dedicatedScene.isDirty, Is.True, "Ctrl+S 不得清专用场景脏标记");
            Assert.That(_preview.IsRoundOpen, Is.True, "Ctrl+S 不得结束本轮");
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(roundSerial), "Ctrl+S 不得换轮");
            Assert.That(_preview.Time, Is.EqualTo(baselineTime).Within(1e-3f), "Ctrl+S 不得重置/推进预览时间");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "Ctrl+S 不得还原/改写当前画面");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "Ctrl+S 不得清理临时 Runner");
            Assert.That(feedback.text, Does.Contain("Act"), "保存反馈应明确是 Act 资产：" + feedback.text);
            Assert.That(feedback.text, Does.Not.Contain("场景").Or.Contain("不保存"), "保存反馈不得声称保存了场景：" + feedback.text);

            // 再弄脏 Act，真实指针点击「保存」按钮：同样只保存 Act。
            ActTimelineEdits.AddTrack(asset);
            Assert.That(EditorUtility.IsDirty(asset), Is.True);
            var secondTrackName = asset.tracks[asset.tracks.Count - 1].name;
            var assetTextBeforeButton = File.ReadAllText(_assetPath);
            Click(saveButton);
            yield return WaitFrames(1);

            var assetTextAfterButton = File.ReadAllText(_assetPath);
            Assert.That(assetTextAfterButton, Is.Not.EqualTo(assetTextBeforeButton), "保存按钮应把当前 Act 资产写盘");
            Assert.That(assetTextAfterButton, Does.Contain(secondTrackName));
            Assert.That(EditorUtility.IsDirty(asset), Is.False, "保存按钮后 Act 资产不再脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(sceneBytesBefore), "保存按钮不得改写专用场景文件");
            Assert.That(_dedicatedScene.isDirty, Is.True, "保存按钮不得清专用场景脏标记");
            Assert.That(_preview.IsRoundOpen, Is.True, "保存按钮不得结束本轮");
            Assert.That(_preview.RoundSerial, Is.EqualTo(roundSerial));
            Assert.That(_preview.Time, Is.EqualTo(baselineTime).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);

            // 保存不移动基线：停止仍回到轮初基线 (1,2,3)，场景仍脏，磁盘保持未保存场景的原始字节。
            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)), "停止还原轮初基线（保存 Act 未移动本轮基线）");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(sceneBytesBefore), "整个 Ctrl+S/保存按钮流程都不改写场景文件");
        }

        [UnityTest]
        public IEnumerator UnityFileSaveMenu_DuringPreview_WritesCurrentPicture_WithoutMovingBaseline_StopRestoresInitialAndKeepsDirty()
        {
            yield return OpenWindow();
            yield return EnterDedicatedScene();
            Assert.That(_session.Open(_assetPath), Is.True);
            yield return WaitFrames(4);
            _preview.SetSpeed(1f);

            var root = _window.rootVisualElement;
            var field = (ObjectField)FindByName(root, "ActPreviewTargetField");
            var play = FindByName(root, "ActPreviewPlayButton");
            var pause = FindByName(root, "ActPreviewPauseButton");
            var stop = FindByName(root, "ActPreviewStopButton");
            field.value = _target;
            yield return WaitFrames(4);
            Assert.That(_preview.Target, Is.SameAs(_target), _preview.LastActionMessage);

            Click(play);
            yield return WaitFrames(2);
            Click(pause);
            yield return WaitFrames(1);
            Assert.That(_preview.ScrubTo(0.5f), Is.True, _preview.LastActionMessage);
            Assert.That(_preview.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_preview.IsRoundOpen, Is.True);
            Assert.That(_preview.HasBaseline, Is.True);
            var roundSerial = _preview.RoundSerial;
            var scenePath = _scope.DedicatedScenePath;
            // File/Save 保存所有已修改场景：先确认除专用场景外其它已加载场景都干净（不碰用户其它场景）。
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var loaded = SceneManager.GetSceneAt(i);
                if (loaded.handle != _dedicatedScene.handle)
                {
                    Assert.That(loaded.isDirty, Is.False, "File/Save 前其它已加载场景应干净：" + loaded.path);
                }
            }

            Assert.That(_dedicatedScene.isDirty, Is.True, "测试前提：专用场景脏");
            var diskBefore = File.ReadAllBytes(scenePath);
            var menuOk = EditorApplication.ExecuteMenuItem("File/Save");
            Assert.That(menuOk, Is.True, "Unity 菜单 File/Save 应可执行");
            Assert.That(_dedicatedScene.isDirty, Is.False, "真实 File/Save 保存后场景变干净（Unity 正常语义）");
            var diskAfter = File.ReadAllBytes(scenePath);
            Assert.That(diskAfter, Is.Not.EqualTo(diskBefore), "File/Save 应写盘");
            var savedText = System.Text.Encoding.UTF8.GetString(diskAfter);
            Assert.That(savedText, Does.Contain("m_LocalPosition: {x: 2, y: 0, z: 0}"), "磁盘记录的是当时预览画面（x=2）");
            Assert.That(savedText.IndexOf("ActRunner", StringComparison.Ordinal), Is.EqualTo(-1), "File/Save 保存文件不得含临时 ActRunner");
            Assert.That(savedText.IndexOf("5d27b2108fe8429b861789405e6d79e1", StringComparison.Ordinal), Is.EqualTo(-1));

            // 保存不移动本轮基线/时间/轮次。
            Assert.That(_preview.IsRoundOpen, Is.True, "保存不结束本轮");
            Assert.That(_preview.HasBaseline, Is.True);
            Assert.That(_preview.RoundSerial, Is.EqualTo(roundSerial));
            Assert.That(_preview.Time, Is.EqualTo(0.5f).Within(1e-3f), "保存不移动预览时间");
            Assert.That(_preview.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Paused));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);

            Click(stop);
            yield return WaitFrames(3);
            Assert.That(_preview.IsRoundOpen, Is.False);
            Assert.That(_preview.Time, Is.EqualTo(0f));
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)), "停止仍还原到本轮最初基线 (1,2,3)，不是已保存的 x=2");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(_dedicatedScene.isDirty, Is.True, "停止后场景相对刚保存的画面有变化并保持脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(diskAfter), "停止不改写磁盘，磁盘仍是保存的预览画面");
            Assert.That(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(scenePath)),
                Does.Contain("m_LocalPosition: {x: 2, y: 0, z: 0}"));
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

        /// <summary>把真实 KeyDownEvent 发到窗口 root（走 UI Toolkit 派发 → panel visualTree 涓滴上的窗口快捷键 handler）。</summary>
        private static void SendKeyDown(VisualElement target, KeyCode keyCode, EventModifiers modifiers)
        {
            Assert.That(target, Is.Not.Null);
            Assert.That(target.panel, Is.Not.Null, "SendKeyDown: target 不在 panel 中，无法走真实派发");
            using (var evt = KeyboardEventBase<KeyDownEvent>.GetPooled('\0', keyCode, modifiers))
            {
                target.SendEvent(evt);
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
