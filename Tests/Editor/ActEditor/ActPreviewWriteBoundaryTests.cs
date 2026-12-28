using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 08 EditMode 写入边界测试（控制器层，不依赖 VisualElement）：
    /// 预览自动写入/停止还原与真实 Unity Undo、脏标记、场景保存、临时 ActRunner 的边界。
    /// 覆盖：自动写入不产生 Undo/Redo 条目且不改写已有手动历史；停止还原后场景仍脏（含开始前干净、还原后与磁盘一致）；
    /// 预览中通过 Unity 标准保存入口写盘不移动本轮基线；保存文件/重载中不含临时 ActRunner（普通目标与 Prefab 实例）；
    /// 手动改目标根（字段/Transform/增删组件）被停止还原，子对象/同场景其他对象的手工改动保留且仍可正常 Undo/Redo；
    /// 下一次有效预览动作才按当时状态取新基线。窗口 Ctrl+Z / Ctrl+S 的真实快捷键路径见
    /// <see cref="ActEditorWindowWriteBoundaryTests"/>。
    /// 夹具的磁盘场景只放内置组件（BoxCollider/CapsuleCollider），不把测试程序集 MonoBehaviour 写进会被重载验证的
    /// 场景文件（Editor 测试组件重载时不可靠）；需要数值/自定义探针字段的用例在内存中临时添加测试组件。
    /// </summary>
    [TestFixture]
    public class ActPreviewWriteBoundaryTests
    {
        private const string RunnerScriptGuid = "5d27b2108fe8429b861789405e6d79e1";

        private ActPreviewSceneScope _scope;
        private Scene _dedicatedScene;
        private Scene _workScene;
        private GameObject _target;
        private GameObject _targetChild;
        private GameObject _otherTarget;
        private ActPreviewController _controller;
        private readonly List<string> _undoRedoNames = new List<string>();
        private readonly List<bool> _undoRedoRedos = new List<bool>();

        private static Vector3 InitialTargetPosition => new Vector3(1f, 2f, 3f);

        [SetUp]
        public void SetUp()
        {
            Selection.activeObject = null;
            _undoRedoNames.Clear();
            _undoRedoRedos.Clear();
            Undo.undoRedoEvent += OnUndoRedoEvent;

            _scope = ActPreviewSceneScope.Begin("__Act08BoundaryTests_");
            _workScene = _scope.CreateWorkScene();
            _dedicatedScene = _scope.CreateDedicatedScene();

            var cameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, _dedicatedScene);
            cameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            cameraObject.AddComponent<Camera>();

            _target = new GameObject("PreviewTarget");
            SceneManager.MoveGameObjectToScene(_target, _dedicatedScene);
            _target.transform.localPosition = InitialTargetPosition;
            _target.transform.localRotation = Quaternion.identity;
            _target.transform.localScale = Vector3.one;
            var targetBox = _target.AddComponent<BoxCollider>();
            targetBox.size = new Vector3(2f, 3f, 4f);
            var targetCapsule = _target.AddComponent<CapsuleCollider>();
            targetCapsule.radius = 0.8f;

            _targetChild = new GameObject("Visual");
            SceneManager.MoveGameObjectToScene(_targetChild, _dedicatedScene);
            _targetChild.transform.SetParent(_target.transform, false);
            _targetChild.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            _targetChild.AddComponent<BoxCollider>().size = new Vector3(1f, 1f, 1f);

            _otherTarget = new GameObject("StageOther");
            SceneManager.MoveGameObjectToScene(_otherTarget, _dedicatedScene);
            _otherTarget.transform.localPosition = new Vector3(-2f, 0f, 0f);

            _scope.SaveDedicatedScene(_dedicatedScene);
            _scope.OpenWorkAdditive();
            _controller = new ActPreviewController();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.undoRedoEvent -= OnUndoRedoEvent;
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
                _scope?.End();
                _scope = null;
                _undoRedoNames.Clear();
                _undoRedoRedos.Clear();
            }
        }

        private void OnUndoRedoEvent(in UndoRedoInfo info)
        {
            _undoRedoNames.Add(info.undoName ?? string.Empty);
            _undoRedoRedos.Add(info.isRedo);
        }

        // ------------------------------------------------------------------ helpers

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

        private ActAsset BuildMoveAsset(float length = 1f, Vector3? to = null)
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, length, Vector3.zero, to ?? new Vector3(4f, 0f, 0f)));
            return asset;
        }

        private GameObject FindRoot(Scene scene, string name)
        {
            var roots = scene.GetRootGameObjects();
            for (var i = 0; i < roots.Length; i++)
            {
                if (roots[i].name == name)
                {
                    return roots[i];
                }
            }

            return null;
        }

        private Scene ReloadDedicatedScene()
        {
            // 让仍打开的临时场景全部卸载后从磁盘重新读入，验证真实保存文件内容（不依赖 hideFlags 假定）。
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var reopened = EditorSceneManager.OpenScene(_scope.DedicatedScenePath, OpenSceneMode.Single);
            Assert.That(reopened.IsValid() && reopened.isLoaded, Is.True, "重载：临时专用场景应从磁盘成功打开");
            return reopened;
        }

        private void AssertOnlyDedicatedSceneDirty()
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.handle == _dedicatedScene.handle)
                {
                    Assert.That(scene.isDirty, Is.True, "保存前专用场景应处于脏状态");
                }
                else
                {
                    Assert.That(scene.isDirty, Is.False,
                        "SaveOpenScenes 前其它已加载场景必须干净，避免保存无关场景：" + scene.path);
                }
            }
        }

        // ------------------------------------------------------------------ 1. 纯自动预览 → 停止后仍脏、无 Undo、无自动保存

        [Test]
        public void PureAutoPreview_ThenStop_KeepsSceneDirty_WhenStartWasCleanAndRestoredStateMatchesDisk_WithoutAutoSaveOrUndo()
        {
            Assert.That(_dedicatedScene.isDirty, Is.False, "前置：专用场景夹具保存后应为干净");
            var scenePath = _scope.DedicatedScenePath;
            var diskBytes = File.ReadAllBytes(scenePath);
            var diskWriteTime = File.GetLastWriteTimeUtc(scenePath);
            var undoGroupBefore = Undo.GetCurrentGroup();
            var undoGroupNameBefore = Undo.GetCurrentGroupName();

            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.HasBaseline, Is.False, "仅选目标不取基线");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_dedicatedScene.isDirty, Is.False, "仅选目标不得标脏专用场景");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore));

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_dedicatedScene.isDirty, Is.True, "有效预览轮开始后专用场景应正常标脏");

            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "预览自动写入真实目标 Transform");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "有效动作后挂载临时 Runner");
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "预览自动写入不得新增 Undo 条目/组");
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo(undoGroupNameBefore), "预览自动写入不得改变当前 Undo 组");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(0), "预览自动写入不得触发 undo/redo 事件");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止把目标根还原到轮初基线（与磁盘内容一致）");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_dedicatedScene.isDirty, Is.True, "开始前干净且还原后与磁盘一致时，停止后仍必须保持脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(diskBytes), "不得自动保存/改写场景文件");
            Assert.That(File.GetLastWriteTimeUtc(scenePath), Is.EqualTo(diskWriteTime).Within(TimeSpan.FromMilliseconds(2)), "不得自动写盘（磁盘修改时间不变）");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "自动还原也不得新增 Undo 条目/组");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(0), "停止还原不得触发 undo/redo 事件");
        }

        // ------------------------------------------------------------------ 2. 手动编辑 Undo/Redo 与预览自动写入互不污染

        [Test]
        public void ManualInspectorAndSceneEdits_UndoRedoStillWork_AfterPreviewWrites_AndPreviewAddsNoUndoEntries()
        {
            var probe = _target.AddComponent<ActPreviewSnapshotProbe>();
            probe.label = "initial";
            probe.flag = true;
            var undoBeforeManual = Undo.GetCurrentGroup();
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 手动编辑");
            Undo.RecordObject(probe, "08 手动编辑");
            Undo.RecordObject(_target.transform, "08 手动编辑");
            probe.label = "manual-inspector";
            probe.flag = false;
            _target.transform.localPosition = new Vector3(3f, 2f, 3f);
            Undo.FlushUndoRecordObjects();
            var manualGroup = Undo.GetCurrentGroup();
            Assert.That(manualGroup, Is.Not.EqualTo(undoBeforeManual), "测试前提：手动编辑进入新的 Undo 组");
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("08 手动编辑"));
            Assert.That(_dedicatedScene.isDirty, Is.True, "测试前提：手动编辑使场景变脏");

            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "预览写入覆盖了手动 Transform（同一字段）");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(manualGroup), "预览自动写入不得新增 Undo 组");
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("08 手动编辑"), "预览自动写入不得改写已有 Undo 组");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(0));

            // 真实 Undo API：一次 Undo 只撤掉此前手动编辑，不是预览自动写入条目。
            // Unity 撤销按「本次手动改动过的属性」回退：transform.x 回到编辑前的 1；y/z 被预览自动写入覆盖的当前值
            // （与 spec「Ctrl+Z 撤销手动编辑；被撤销字段可在下次求值再被覆盖」一致），不要求整向量回退。
            Undo.PerformUndo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(1), "一次 Undo 只产生一次 undo 事件");
            Assert.That(_undoRedoNames[0], Is.EqualTo("08 手动编辑"), "撤销的是此前手动编辑组，而非预览自动写入");
            Assert.That(_undoRedoRedos[0], Is.False);
            Assert.That(probe.label, Is.EqualTo("initial"));
            Assert.That(probe.flag, Is.True);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(InitialTargetPosition.x).Within(1e-3f),
                "手动编辑的 Transform x 被真实撤销回编辑前状态（1）");
            Assert.That(_controller.IsRoundOpen, Is.True, "Undo 不结束预览轮");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing), "Undo 不暂停/停止预览");

            // 预览继续求值：下一次求值可再次写入被撤销的字段。
            _controller.Tick(0.2f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2.8f).Within(1e-3f), "继续求值后预览重写被撤销的字段");
            Assert.That(_controller.IsRoundOpen, Is.True);

            // Redo 仍可用（预览未清空 redo 历史），恢复手动编辑的值。
            Undo.PerformRedo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(2));
            Assert.That(_undoRedoNames[1], Is.EqualTo("08 手动编辑"));
            Assert.That(_undoRedoRedos[1], Is.True);
            Assert.That(probe.label, Is.EqualTo("manual-inspector"), "Redo 恢复手动编辑字段");
            Assert.That(probe.flag, Is.False);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(3f).Within(1e-3f), "Redo 恢复手动编辑的 Transform x");

            var groupBeforeStop = Undo.GetCurrentGroup();
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(3f, 2f, 3f)), "停止还原到本轮基线（手动编辑后的状态）");
            Assert.That(probe.label, Is.EqualTo("manual-inspector"));
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(groupBeforeStop), "停止自动还原未新增 Undo 组");
        }

        [Test]
        public void InspectorStyleSerializedEdit_CanUndoAndRedoDuringPreview_WithoutPreviewAddingUndoEntries()
        {
            var box = _target.GetComponent<BoxCollider>();
            Assert.That(box.size, Is.EqualTo(new Vector3(2f, 3f, 4f)));
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 Inspector 编辑 BoxCollider");
            var serialized = new SerializedObject(box);
            serialized.FindProperty("m_Size").vector3Value = new Vector3(5f, 6f, 7f);
            serialized.ApplyModifiedProperties(); // 正常 Inspector 编辑路径：SerializedObject + ApplyModifiedProperties 会登记 Undo
            Undo.FlushUndoRecordObjects();
            var manualGroup = Undo.GetCurrentGroup();
            Assert.That(box.size, Is.EqualTo(new Vector3(5f, 6f, 7f)));
            Assert.That(Undo.GetCurrentGroup(), Is.Not.EqualTo(0));

            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "预览自动写入真实 Transform");
            Assert.That(box.size, Is.EqualTo(new Vector3(5f, 6f, 7f)), "预览不写未被节点驱动的字段");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(manualGroup), "预览自动写入不得新增 Undo 组");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(0), "预览自动写入不得触发 undo/redo 事件");

            // 一次 Undo 撤回 Inspector 式手动编辑；预览轮保持开放，自动求值可继续写它自己的字段。
            Undo.PerformUndo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(1));
            Assert.That(_undoRedoNames[0], Is.Not.Null.Or.Empty);
            Assert.That(_undoRedoRedos[0], Is.False);
            Assert.That(box.size, Is.EqualTo(new Vector3(2f, 3f, 4f)), "Inspector 式手动编辑被真实撤销回编辑前值");
            Assert.That(_controller.IsRoundOpen, Is.True, "Undo 不结束预览轮");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Playing));

            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(3f).Within(1e-3f), "Undo 后预览继续求值并写入目标字段");
            Assert.That(_controller.IsRoundOpen, Is.True);

            Undo.PerformRedo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(2));
            Assert.That(_undoRedoRedos[1], Is.True);
            Assert.That(box.size, Is.EqualTo(new Vector3(5f, 6f, 7f)), "Redo 恢复 Inspector 式手动编辑");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原到本轮基线（Inspector 编辑后的状态）");
            Assert.That(box.size, Is.EqualTo(new Vector3(5f, 6f, 7f)), "本轮基线包含 Inspector 编辑后的 BoxCollider 字段");
            Assert.That(_dedicatedScene.isDirty, Is.True);
        }

        [Test]
        public void ExistingMultiLevelUndoRedoHistory_SurvivesPreviewRound_AndIsNotTruncated()
        {
            // 两级手动编辑：A（其他对象）→ B（目标根），制造两级可撤销历史与 redo 栈。
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 手动编辑 A");
            Undo.RecordObject(_otherTarget.transform, "08 手动编辑 A");
            _otherTarget.transform.localPosition = new Vector3(-5f, 0f, 0f);
            Undo.FlushUndoRecordObjects();

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 手动编辑 B");
            Undo.RecordObject(_target.transform, "08 手动编辑 B");
            _target.transform.localPosition = new Vector3(7f, 2f, 3f);
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("08 手动编辑 B"));

            Undo.PerformUndo();
            Undo.PerformUndo();
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "B 已撤销");
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(-2f, 0f, 0f)), "A 已撤销");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(2));
            Assert.That(_undoRedoNames[0], Is.EqualTo("08 手动编辑 B"));
            Assert.That(_undoRedoNames[1], Is.EqualTo("08 手动编辑 A"));
            Assert.That(_undoRedoRedos[0], Is.False);
            Assert.That(_undoRedoRedos[1], Is.False);
            var groupBeforePreview = Undo.GetCurrentGroup();
            var nameBeforePreview = Undo.GetCurrentGroupName();

            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(_undoRedoNames.Count, Is.EqualTo(2), "预览轮不得触发 undo/redo 事件");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(groupBeforePreview), "预览轮不得新增 Undo 组");
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo(nameBeforePreview), "预览轮不得改写当前 Undo 组名");

            // Redo 历史仍在：按序重做 A、B（若预览新增了 Undo 条目或截断 redo，这里会失败）。
            Undo.PerformRedo();
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(-5f, 0f, 0f)), "预览轮后第一级 redo 仍成功（A）");
            Undo.PerformRedo();
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 2f, 3f)), "预览轮后第二级 redo 仍成功（B）");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(4));
            Assert.That(_undoRedoNames[2], Is.EqualTo("08 手动编辑 A"));
            Assert.That(_undoRedoNames[3], Is.EqualTo("08 手动编辑 B"));
            Assert.That(_undoRedoRedos[2], Is.True);
            Assert.That(_undoRedoRedos[3], Is.True);
        }

        // ------------------------------------------------------------------ 3. 预览中保存：写盘当前画面、不移动基线、停止还原仍脏

        [Test]
        public void SaveDuringPreview_WritesCurrentPicture_DoesNotMoveBaseline_StopRestoresInitialAndKeepsDirty_NextRoundUsesCurrentState()
        {
            Assert.That(_dedicatedScene.isDirty, Is.False, "前置：专用场景干净");
            var scenePath = _scope.DedicatedScenePath;
            var initialBytes = File.ReadAllBytes(scenePath);

            var asset = BuildMoveAsset(1f, new Vector3(4f, 0f, 0f));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            var savedRound = _controller.RoundSerial;
            var undoGroup = Undo.GetCurrentGroup();

            // 预览进行中通过 Unity 标准保存入口写盘（当时画面：根 x=2）。
            Assert.That(EditorSceneManager.SaveScene(_dedicatedScene), Is.True, "Unity SaveScene 应成功");
            Assert.That(_dedicatedScene.isDirty, Is.False, "Unity 正常保存后场景变干净（无 sticky latch）");
            var savedBytes = File.ReadAllBytes(scenePath);
            Assert.That(savedBytes, Is.Not.EqualTo(initialBytes), "保存应写入当前预览画面");
            var savedText = System.Text.Encoding.UTF8.GetString(savedBytes);
            Assert.That(savedText, Does.Contain("m_LocalPosition: {x: 2, y: 0, z: 0}"), "磁盘记录的是当时预览画面（根 Transform x=2）");
            Assert.That(savedText.IndexOf("ActRunner", StringComparison.Ordinal), Is.EqualTo(-1), "保存文件不得含临时 ActRunner");
            Assert.That(savedText.IndexOf(RunnerScriptGuid, StringComparison.Ordinal), Is.EqualTo(-1));

            // 保存不移动本轮基线/时间/轮次，也不打断预览。
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(savedRound));
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f), "保存不得重置或推进预览时间");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "保存不得还原/改动当前画面");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "保存不打断临时 Runner 会话");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "保存不得新增 Undo 组");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止仍还原到本轮最初基线，而不是保存过的末帧");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.True, "停止后场景相对刚保存内容有变化并保持脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(savedBytes), "停止不得改写磁盘（磁盘仍是刚保存的预览画面）");
            Assert.That(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(scenePath)),
                Does.Contain("m_LocalPosition: {x: 2, y: 0, z: 0}"));

            // 下一次有效预览动作才按当时状态取新基线：先手动把目标改成新状态。
            _target.transform.localPosition = new Vector3(7f, 7f, 7f);
            var baselineBox = _target.GetComponent<BoxCollider>();
            baselineBox.size = new Vector3(6f, 6f, 6f);
            Assert.That(_controller.HasBaseline, Is.False, "上一轮已结束，当前无基线");

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(savedRound + 1), "下一次有效预览动作开始新轮");
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-3f), "新一轮从当时状态开始求值");

            // SaveOpenScenes：另一条 Unity 标准保存入口同样写当前画面且不移动基线。
            AssertOnlyDedicatedSceneDirty();
            Assert.That(EditorSceneManager.SaveOpenScenes(), Is.True, "Unity SaveOpenScenes 应成功");
            Assert.That(_dedicatedScene.isDirty, Is.False);
            var secondSavedBytes = File.ReadAllBytes(scenePath);
            Assert.That(System.Text.Encoding.UTF8.GetString(secondSavedBytes), Does.Contain("m_LocalPosition: {x: 1, y: 0, z: 0}"),
                "SaveOpenScenes 写入当时画面");
            Assert.That(System.Text.Encoding.UTF8.GetString(secondSavedBytes).IndexOf("ActRunner", StringComparison.Ordinal), Is.EqualTo(-1),
                "SaveOpenScenes 保存文件不得含临时 ActRunner");
            Assert.That(_controller.RoundSerial, Is.EqualTo(savedRound + 1), "SaveOpenScenes 不换轮");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.Time, Is.EqualTo(0.25f).Within(1e-3f), "SaveOpenScenes 不移动基线/时间");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 7f, 7f)), "第二轮停止回到第二轮基线（当时当前状态）");
            Assert.That(_target.GetComponent<BoxCollider>().size, Is.EqualTo(new Vector3(6f, 6f, 6f)), "第二轮基线包含当时根组件状态");
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(secondSavedBytes), "第二轮停止不改写磁盘");
            Assert.That(System.Text.Encoding.UTF8.GetString(secondSavedBytes), Does.Contain("m_LocalPosition: {x: 1, y: 0, z: 0}"));
        }

        [Test]
        public void Stop_KeepsSceneDirty_AfterMidRoundSaveThatMatchesBaselineContent_AndNoAutoSaveHappens()
        {
            Assert.That(_dedicatedScene.isDirty, Is.False, "前置：专用场景干净");
            var scenePath = _scope.DedicatedScenePath;
            var initialBytes = File.ReadAllBytes(scenePath);

            var asset = BuildMoveAsset(1f, new Vector3(4f, 0f, 0f));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(_dedicatedScene.isDirty, Is.True);

            // 让当前画面回到（与轮初基线完全一致的）初始状态，再中途保存：Unity 保存后场景干净，磁盘与基线一致。
            _target.transform.localPosition = InitialTargetPosition;
            _controller.Pause();
            Assert.That(EditorSceneManager.SaveScene(_dedicatedScene), Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.False, "Unity 保存后干净");
            var savedBytes = File.ReadAllBytes(scenePath);
            Assert.That(savedBytes, Is.EqualTo(initialBytes), "保存内容与最初磁盘/轮初基线完全一致");
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.IsRoundOpen, Is.True, "保存不结束本轮");

            // 停止：还原后的内容与磁盘一致，但本轮有效开始过 → 必须保持脏，不得自动保存/标净。
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(_dedicatedScene.isDirty, Is.True, "中途保存过且还原内容与磁盘一致，停止后仍必须保持脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(initialBytes), "停止不得自动保存或改写磁盘");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
        }

        // ------------------------------------------------------------------ 4. 临时 ActRunner 不落盘（真实保存文件 + 重载）

        [Test]
        public void TemporaryRunner_IsNeverWrittenIntoSceneFile_AndAfterReloadRootHasNoRunnerWhileUserChangesPersist()
        {
            Assert.That(_dedicatedScene.isDirty, Is.False, "前置：专用场景干净");
            var scenePath = _scope.DedicatedScenePath;
            var childBox = _targetChild.GetComponent<BoxCollider>();
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "前置：目标原本没有 ActRunner");

            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            var runner = _target.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null);
            Assert.That(_controller.Runner, Is.SameAs(runner));
            Assert.That(_controller.RunnerIsTemporary, Is.True);
            _controller.Tick(0.4f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-3f), "预览已写入目标根");

            // 用户对根外对象的手工改动（应与预览画面一起保存）：子对象位置 + 组件字段，场景其它对象位置 + 新增组件。
            _targetChild.transform.localPosition = new Vector3(9f, 9f, 9f);
            childBox.size = new Vector3(4.25f, 4.25f, 4.25f);
            _otherTarget.transform.localPosition = new Vector3(-8f, 0f, 0f);
            var otherBody = _otherTarget.AddComponent<Rigidbody>();
            otherBody.mass = 3.25f;

            // 临时 Runner 仍挂在内存中的目标上时做标准保存。
            Assert.That(EditorSceneManager.SaveScene(_dedicatedScene), Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.False);
            var savedBytes = File.ReadAllBytes(scenePath);
            var savedText = System.Text.Encoding.UTF8.GetString(savedBytes);
            Assert.That(savedText.IndexOf("ActRunner", StringComparison.Ordinal), Is.EqualTo(-1), "保存的场景文件不得含 ActRunner 名称/序列化");
            Assert.That(savedText.IndexOf(RunnerScriptGuid, StringComparison.Ordinal), Is.EqualTo(-1), "保存的场景文件不得含 ActRunner 脚本 GUID");
            Assert.That(savedText, Does.Contain("m_LocalPosition: {x: 1.6, y: 0, z: 0}"), "保存写入预览驱动后的目标根");
            Assert.That(savedText, Does.Contain("m_LocalPosition: {x: 9, y: 9, z: 9}"), "保存写入用户其它手工改动");
            Assert.That(_target.GetComponent<ActRunner>(), Is.SameAs(runner), "保存后内存中的预览会话/临时 Runner 仍在");

            // 保存后预览仍继续工作（同一临时 Runner 未被保存破坏）。
            _controller.Tick(0.2f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2.4f).Within(1e-3f), "保存后继续 Tick 仍驱动真实目标");

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "停止还原内存目标根到轮初基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "停止移除临时 Runner");
            Assert.That(_dedicatedScene.isDirty, Is.True, "停止后场景仍脏");
            Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(savedBytes), "停止不改写已保存的场景文件");
            Assert.That(_targetChild.transform.localPosition, Is.EqualTo(new Vector3(9f, 9f, 9f)), "停止不还原子对象手工改动");

            // 重新从磁盘加载：重载结果无临时 Runner，正常组件与用户改动仍在；根是保存时的预览画面。
            _controller.Dispose();
            _controller = null;
            var reopened = ReloadDedicatedScene();
            Assert.That(reopened.isDirty, Is.False);
            var root = FindRoot(reopened, "PreviewTarget");
            Assert.That(root, Is.Not.Null);
            Assert.That(root.GetComponents<ActRunner>().Length, Is.EqualTo(0), "重载后根上没有工具临时 ActRunner");
            var rootBox = root.GetComponent<BoxCollider>();
            Assert.That(rootBox, Is.Not.Null, "正常已有的内置组件保留");
            Assert.That(rootBox.size, Is.EqualTo(new Vector3(2f, 3f, 4f)), "已有组件基线字段保留");
            Assert.That(root.GetComponent<CapsuleCollider>(), Is.Not.Null, "根上其它既有组件保留");
            Assert.That(root.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-3f),
                "重载后根是保存时的预览画面（x=1.6），不是停止还原后的内存状态（x=1）");
            Assert.That(root.transform.localPosition.y, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(root.transform.localPosition.z, Is.EqualTo(0f).Within(1e-3f));
            var reloadedChild = root.transform.Find("Visual");
            Assert.That(reloadedChild, Is.Not.Null, "子对象随场景保存");
            Assert.That(reloadedChild.localPosition.x, Is.EqualTo(9f).Within(1e-3f));
            var reloadedChildBox = reloadedChild.GetComponent<BoxCollider>();
            Assert.That(reloadedChildBox, Is.Not.Null);
            Assert.That(reloadedChildBox.size.x, Is.EqualTo(4.25f).Within(1e-5f), "用户手工组件改动随保存保留");
            var reloadedOther = FindRoot(reopened, "StageOther");
            Assert.That(reloadedOther, Is.Not.Null);
            Assert.That(reloadedOther.transform.localPosition.x, Is.EqualTo(-8f).Within(1e-3f));
            var reloadedBody = reloadedOther.GetComponent<Rigidbody>();
            Assert.That(reloadedBody, Is.Not.Null, "用户其它对象上新增的组件随保存保留");
            Assert.That(reloadedBody.mass, Is.EqualTo(3.25f).Within(1e-5f));
        }

        [Test]
        public void PrefabInstanceTarget_SaveAndReload_KeepsPrefabLinkAndSavedOverrides_WithoutTemporaryRunner()
        {
            Assert.That(_dedicatedScene.isDirty, Is.False, "前置：专用场景干净");
            var source = new GameObject("BoundaryPrefabSource");
            SceneManager.MoveGameObjectToScene(source, _dedicatedScene);
            source.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, 2f);
            var prefabPath = _scope.TempFolder + "/BoundaryPrefab.prefab";
            var prefabAsset = PrefabUtility.SaveAsPrefabAsset(source, prefabPath);
            Object.DestroyImmediate(source);
            Assert.That(prefabAsset, Is.Not.Null, "夹具：临时 Prefab 资产");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset, _dedicatedScene);
            instance.name = "BoundaryPrefabInstance";
            instance.transform.localPosition = new Vector3(5f, 0f, 0f);
            Assert.That(EditorSceneManager.SaveScene(_dedicatedScene), Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.False);
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(instance), Is.True);

            var undoGroupBefore = Undo.GetCurrentGroup();
            var asset = BuildMoveAsset(1f, new Vector3(4f, 0f, 0f));
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(instance), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            var runner = instance.GetComponent<ActRunner>();
            Assert.That(runner, Is.Not.Null, "Prefab 实例根上临时挂 Runner");
            _controller.Tick(0.5f);
            Assert.That(instance.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f), "预览驱动 Prefab 实例根 Transform");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(instance), Is.True, "预览写入后实例仍是 Prefab 实例");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "Prefab 实例目标的自动写入不新增 Undo 组");

            // 用户手工改实例上的组件字段与场景其他对象；保存时目标根是当前预览画面。
            var box = instance.GetComponent<BoxCollider>();
            box.size = new Vector3(4f, 4f, 4f);
            _otherTarget.transform.localPosition = new Vector3(-8f, 0f, 0f);
            Assert.That(EditorSceneManager.SaveScene(_dedicatedScene), Is.True);
            Assert.That(_dedicatedScene.isDirty, Is.False);
            var savedText = File.ReadAllText(_scope.DedicatedScenePath);
            Assert.That(savedText.IndexOf("ActRunner", StringComparison.Ordinal), Is.EqualTo(-1), "场景文件不得写入临时 ActRunner");
            Assert.That(savedText.IndexOf(RunnerScriptGuid, StringComparison.Ordinal), Is.EqualTo(-1));
            var savedBytes = File.ReadAllBytes(_scope.DedicatedScenePath);
            Assert.That(_controller.HasBaseline, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(instance.transform.localPosition.x, Is.EqualTo(5f).Within(1e-3f), "停止还原本轮最初基线（Prefab 实例根 x=5）");
            Assert.That(box.size.x, Is.EqualTo(2f).Within(1e-3f), "停止还原根上手工改动到基线");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(instance), Is.True);
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(instance), Is.Not.Null);
            Assert.That(_dedicatedScene.isDirty, Is.True);
            Assert.That(File.ReadAllBytes(_scope.DedicatedScenePath), Is.EqualTo(savedBytes), "停止不改写已保存场景");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "Prefab 实例目标停止还原不新增 Undo 组");

            _controller.Dispose();
            _controller = null;
            var reopened = ReloadDedicatedScene();
            var reloadedInstance = FindRoot(reopened, "BoundaryPrefabInstance");
            Assert.That(reloadedInstance, Is.Not.Null, "重载后 Prefab 实例仍存在");
            Assert.That(reloadedInstance.GetComponents<ActRunner>().Length, Is.EqualTo(0), "重载后 Prefab 实例根上没有临时 ActRunner");
            Assert.That(PrefabUtility.IsPartOfPrefabInstance(reloadedInstance), Is.True, "重载后仍是场景 Prefab 实例");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(reloadedInstance), Is.Not.Null, "重载后仍对应回 Prefab 源");
            Assert.That(PrefabUtility.GetPrefabInstanceStatus(reloadedInstance), Is.EqualTo(PrefabInstanceStatus.Connected));
            Assert.That(reloadedInstance.transform.localPosition.x, Is.EqualTo(2f).Within(1e-3f),
                "重载后是保存时的预览画面（x=2），不是停止还原后的内存状态（x=5）");
            var reloadedBox = reloadedInstance.GetComponent<BoxCollider>();
            Assert.That(reloadedBox, Is.Not.Null);
            Assert.That(reloadedBox.size.x, Is.EqualTo(4f).Within(1e-3f), "保存时根上的手工改动作为 Prefab override 落盘");
            var reloadedOther = FindRoot(reopened, "StageOther");
            Assert.That(reloadedOther, Is.Not.Null);
            Assert.That(reloadedOther.transform.localPosition.x, Is.EqualTo(-8f).Within(1e-3f));

            // Prefab 源资产不得被预览写入。
            var prefabReloaded = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefabReloaded, Is.Not.Null);
            Assert.That(prefabReloaded.GetComponent<BoxCollider>().size.x, Is.EqualTo(2f).Within(1e-3f), "Prefab 源资产保持原值");
            Assert.That(prefabReloaded.transform.localPosition, Is.EqualTo(Vector3.zero), "Prefab 源资产 Transform 不被写");
        }

        // ------------------------------------------------------------------ 5. 手改根被还原、根外保留且可 Undo

        [Test]
        public void ManualRootEdits_AreRestoredByStop_WhileChildSiblingAndOtherSceneEditsPersistAndRemainUndoable()
        {
            var probe = _target.AddComponent<ActPreviewSnapshotProbe>();
            probe.label = "initial";
            probe.flag = true;
            probe.count = 1;
            var childProbe = _targetChild.AddComponent<ActPreviewTestTarget>();
            childProbe.speed = 1f;
            var box = _target.GetComponent<BoxCollider>();
            var baselineCapsule = _target.GetComponent<CapsuleCollider>();
            Assert.That(baselineCapsule, Is.Not.Null);

            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, 1f, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Probe", new ActPreviewProbeNode { start = 0f, length = 1f, fromValue = 10, toValue = 20, spawnChild = false });
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.3f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-3f));
            Assert.That(probe.count, Is.EqualTo(13), "探针节点改根上数值字段");

            // 预览中用户手动编辑：目标根（字段/Transform/启用状态/增删组件）+ 子对象 + 同场景其他对象。
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("08 手动编辑根与根外");
            Undo.RecordObject(probe, "08 手动编辑根与根外");
            Undo.RecordObject(_target.transform, "08 手动编辑根与根外");
            Undo.RecordObject(box, "08 手动编辑根与根外");
            Undo.RecordObject(_targetChild.transform, "08 手动编辑根与根外");
            Undo.RecordObject(childProbe, "08 手动编辑根与根外");
            Undo.RecordObject(_otherTarget.transform, "08 手动编辑根与根外");
            probe.label = "manual-root";
            probe.flag = false;
            box.enabled = false;
            box.size = Vector3.one;
            _target.transform.localPosition = new Vector3(8f, 8f, 8f);
            _targetChild.transform.localPosition = new Vector3(6f, 6f, 6f);
            childProbe.speed = 4.5f;
            _otherTarget.transform.localPosition = new Vector3(-9f, 0f, 0f);
            var added = _target.AddComponent<Rigidbody>();
            Object.DestroyImmediate(baselineCapsule);
            Undo.FlushUndoRecordObjects();
            var manualGroup = Undo.GetCurrentGroup();
            Assert.That(_dedicatedScene.isDirty, Is.True);

            Assert.That(_controller.Stop(), Is.True);
            // 根回轮初快照：节点写入、手改字段/Transform/启用状态、根上增删组件全部还原。
            Assert.That(probe.count, Is.EqualTo(1));
            Assert.That(probe.label, Is.EqualTo("initial"));
            Assert.That(probe.flag, Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(box.enabled, Is.True, "根组件启用状态回到基线");
            Assert.That(box.size, Is.EqualTo(new Vector3(2f, 3f, 4f)), "根组件字段回到基线");
            Assert.That(added == null, Is.True);
            Assert.That(_target.GetComponent<Rigidbody>() == null, Is.True, "根上轮中新增组件被移除");
            Assert.That(_target.GetComponent<CapsuleCollider>(), Is.Not.Null, "根上轮中删除的原组件被重建");
            Assert.That(_target.GetComponent<CapsuleCollider>().radius, Is.EqualTo(0.8f).Within(1e-4f));
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            // 根外：子对象/同场景其他对象手工改动保留。
            Assert.That(_targetChild.transform.localPosition, Is.EqualTo(new Vector3(6f, 6f, 6f)));
            Assert.That(childProbe.speed, Is.EqualTo(4.5f).Within(1e-5f));
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(-9f, 0f, 0f)));
            Assert.That(_scope.WorkTarget.transform.localPosition, Is.EqualTo(Vector3.zero), "工作场景对象不被写");
            Assert.That(_dedicatedScene.isDirty, Is.True, "停止后仍脏");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(manualGroup), "预览自动写入/还原未新增 Undo 组");
            Assert.That(_undoRedoNames.Count, Is.EqualTo(0));

            // 手动编辑仍可按 Unity 正常规则 Undo/Redo。
            Undo.PerformUndo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(1));
            Assert.That(_undoRedoNames[0], Is.EqualTo("08 手动编辑根与根外"));
            Assert.That(_targetChild.transform.localPosition, Is.EqualTo(new Vector3(0f, 0.5f, 0f)), "子对象手改可正常 Undo");
            Assert.That(childProbe.speed, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(-2f, 0f, 0f)), "同场景其他对象手改可正常 Undo");
            Assert.That(probe.label, Is.EqualTo("initial"), "根字段手改也被 Undo 撤回");
            Undo.PerformRedo();
            Assert.That(_undoRedoNames.Count, Is.EqualTo(2));
            Assert.That(_undoRedoRedos[1], Is.True);
            Assert.That(_targetChild.transform.localPosition, Is.EqualTo(new Vector3(6f, 6f, 6f)));
            Assert.That(childProbe.speed, Is.EqualTo(4.5f).Within(1e-5f));
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(-9f, 0f, 0f)));
        }

        // ------------------------------------------------------------------ 6. 临时 Runner 在所有 07 结束/清理路径移除（无 Undo）

        [Test]
        public void TemporaryRunner_RemovedOnStopSwitchTargetSwitchActClearTargetAndDispose_WithoutAddingUndoEntries()
        {
            var undoGroup = Undo.GetCurrentGroup();
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);

            // 1) Stop
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "Stop 后临时 Runner 移除");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "Stop 清理不新增 Undo 组");

            // 2) 换到另一个有效目标：旧目标先停并还原、临时 Runner 移除。
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.SetTarget(_otherTarget), Is.True, _controller.LastActionMessage);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "换目标后旧目标临时 Runner 移除");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "换目标先还原旧目标");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "换目标清理不新增 Undo 组");

            // 3) 切换 Act：目标上的临时 Runner 移除、目标保留。
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_otherTarget.GetComponent<ActRunner>(), Is.Not.Null);
            var secondAsset = NewAsset();
            AddTrack(secondAsset, "Move2", PositionNode(0f, 1f, Vector3.zero, new Vector3(2f, 0f, 0f)));
            _controller.SetAsset(secondAsset);
            Assert.That(_otherTarget.GetComponent<ActRunner>() == null, Is.True, "切 Act 后临时 Runner 移除");
            Assert.That(_controller.Target, Is.SameAs(_otherTarget), "切 Act 保留仍在专用场景的目标");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "切 Act 清理不新增 Undo 组");

            // 4) 清目标
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_otherTarget.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.ClearTarget(), Is.True);
            Assert.That(_otherTarget.GetComponent<ActRunner>() == null, Is.True, "清目标后临时 Runner 移除");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "清目标清理不新增 Undo 组");

            // 5) Dispose
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.1f);
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null);
            _controller.Dispose();
            _controller = null;
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "Dispose 后临时 Runner 移除");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "Dispose 还原本轮基线");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroup), "Dispose 清理不新增 Undo 组");
        }
    }
}
