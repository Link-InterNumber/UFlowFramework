using System;
using System.Collections.Generic;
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
    /// Ticket 09 EditMode 控制器生命周期测试（不依赖 VisualElement）：
    /// 换目标/清目标/切 Act/离场/关闭专用场景/改路径/关窗/重载/清理入口都经轮次模型的同一命令执行器收口——
    /// 旧目标根还原、时间归 0、目标/Act 按规格保留或清空、无旧轮继续写、回来不自动播、新轮取自己的基线；
    /// 无效目标赋值不误结束有效轮；重复停止/播完再停止/多入口先后到达幂等；已有 ActRunner 同实例临时接管与完整还原
    /// （原播放被停、Loop/Speed/enabled/AutoUpdate/IgnoreTimeScale/EditModePreviewGate、不改 loader、保留订阅者与真实事件）；
    /// 临时 Runner 在所有结束入口后移除；EnterPlay/ExitPlay 域中性入口（供 ticket 10 复用，本票不进入真实 Play）。
    /// </summary>
    [TestFixture]
    public class ActPreviewControllerLifecycleTests
    {
        private ActPreviewSceneScope _scope;
        private Scene _dedicatedScene;
        private Scene _workScene;
        private GameObject _target;
        private GameObject _otherTarget;
        private ActPreviewController _controller;

        private static Vector3 InitialTargetPosition => new Vector3(1f, 2f, 3f);

        [SetUp]
        public void SetUp()
        {
            ActAudioNode.ResetDiagnostics();
            ActVfxPrefabNode.ResetDiagnostics();
            ActAnimationNode.ResetDiagnostics();
            ActRigidbodyForceNode.ResetDiagnostics();
            ActRigidbody2DForceNode.ResetDiagnostics();
            Selection.activeObject = null;

            _scope = ActPreviewSceneScope.Begin("__Act09LifecycleTests_");
            _workScene = _scope.CreateWorkScene();
            _dedicatedScene = _scope.CreateDedicatedScene();

            var cameraObject = new GameObject("StageCamera");
            SceneManager.MoveGameObjectToScene(cameraObject, _dedicatedScene);
            cameraObject.transform.localPosition = new Vector3(0f, 1f, -10f);
            cameraObject.AddComponent<Camera>();

            _target = new GameObject("LifecycleTargetA");
            SceneManager.MoveGameObjectToScene(_target, _dedicatedScene);
            _target.transform.localPosition = InitialTargetPosition;
            _target.transform.localRotation = Quaternion.identity;
            _target.transform.localScale = Vector3.one;
            _target.AddComponent<ActPreviewTestTarget>();
            _target.AddComponent<ActPreviewSnapshotProbe>();

            _otherTarget = new GameObject("LifecycleTargetB");
            SceneManager.MoveGameObjectToScene(_otherTarget, _dedicatedScene);
            _otherTarget.transform.localPosition = new Vector3(5f, 0f, 0f);
            _otherTarget.AddComponent<ActPreviewTestTarget>();

            _scope.SaveDedicatedScene(_dedicatedScene);
            _scope.OpenWorkAdditive();
            _workScene = _scope.WorkScene; // OpenWorkAdditive 重新加载后的新 Scene 句柄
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
                _scope?.End();
                _scope = null;
                ActAudioNode.ResetDiagnostics();
                ActVfxPrefabNode.ResetDiagnostics();
                ActAnimationNode.ResetDiagnostics();
                ActRigidbodyForceNode.ResetDiagnostics();
                ActRigidbody2DForceNode.ResetDiagnostics();
            }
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

        private static ActAsset BuildMoveAsset(float length = 1f, float toX = 4f,
            ActTransformEndBehavior endBehavior = ActTransformEndBehavior.Restore)
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, length, Vector3.zero, new Vector3(toX, 0f, 0f), endBehavior));
            return asset;
        }

        private static ActAsset BuildEventAsset(string key = "evt", float length = 1f, float eventStart = 0.2f, float eventLength = 0.2f)
        {
            var asset = NewAsset();
            AddTrack(asset, "Move", PositionNode(0f, length, Vector3.zero, new Vector3(4f, 0f, 0f), ActTransformEndBehavior.Keep));
            AddTrack(asset, "Events", EventNode(eventStart, eventLength, key, ActEventTrigger.Enter));
            return asset;
        }

        private GameObject NewDedicatedTarget(string name, Vector3 position)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, _dedicatedScene);
            go.transform.localPosition = position;
            return go;
        }

        private static ActRunner NewExistingRunner(GameObject go, bool loop = false, float speed = 2.5f, bool enabled = false,
            bool autoUpdate = true, bool ignoreTimeScale = false, bool editModePreviewGate = false)
        {
            var runner = go.AddComponent<ActRunner>();
            runner.Loop = loop;
            runner.Speed = speed;
            runner.enabled = enabled;
            runner.AutoUpdate = autoUpdate;
            runner.IgnoreTimeScale = ignoreTimeScale;
            runner.EditModePreviewGate = editModePreviewGate;
            return runner;
        }

        // ------------------------------------------------------------------ 1. 换目标 / 清目标 / 无效赋值

        [Test]
        public void SwitchValidTarget_MidRound_RestoresOldTargetZeroesTime_NewTargetHasNoBaselineUntilFirstAction()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.5f);
            Assert.That(_controller.Time, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f), "前置：旧目标已被求值");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));

            // 预览中换成另一个有效目标：先停并还原旧目标、时间归 0，再换目标；新目标尚无基线、不被写入。
            Assert.That(_controller.SetTarget(_otherTarget), Is.True, _controller.LastActionMessage);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "换目标先还原旧目标根到轮初基线");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "换目标移除旧目标上的临时 Runner");
            Assert.That(_controller.Target, Is.SameAs(_otherTarget));
            Assert.That(_controller.Time, Is.EqualTo(0f), "换目标后时间归 0");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False, "新目标尚无基线");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "结束旧轮后序号保留，新轮才开始递增");
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(5f, 0f, 0f)), "新目标仅被选中，不被写");
            Assert.That(_otherTarget.GetComponent<ActRunner>() == null, Is.True, "新目标未开始前不挂 Runner");
            Assert.That(_controller.Asset, Is.SameAs(asset), "换目标保留当前 Act");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "结束旧轮清空日志");

            // 旧轮结束后继续 Tick/EditorUpdate 不再写旧目标，也不写新目标。
            _controller.Tick(0.5f);
            _controller.EditorUpdate(0.5f);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "旧轮已结束，不再写旧目标");
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(5f, 0f, 0f)), "未开始的新目标不被写");

            // 新目标的首个有效动作才取基线。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2), "新目标的首个动作开新一轮");
            Assert.That(_controller.HasBaseline, Is.True);
            _controller.Tick(0.25f);
            Assert.That(_otherTarget.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f), "新轮按自己的求值推进");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_otherTarget.transform.localPosition, Is.EqualTo(new Vector3(5f, 0f, 0f)), "新目标停止还原到它自己的轮初状态");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "旧目标不被重复还原/覆盖");
        }

        [Test]
        public void ClearTarget_MidRound_RestoresOldTargetZeroesTimeClearsTargetKeepsAct_AndStopsWriting()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));

            // null 字段/清除目标按钮同一条清目标规则。
            Assert.That(_controller.SetTarget(null), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "清目标先还原旧目标");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "清目标移除临时 Runner");
            Assert.That(_controller.Asset, Is.SameAs(asset), "清目标保留当前 Act");
            Assert.That(_controller.Events.Count, Is.EqualTo(0));

            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "清目标后旧轮不再写");
            Assert.That(_controller.ClearTarget(), Is.False, "无目标时清目标幂等空操作");

            // 重新选回同一目标：新轮才取基线。
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
            _controller.Tick(0.3f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
        }

        [Test]
        public void InvalidTargetAssignment_DoesNotEndRoundRestoreTargetOrChangeTime_AndContinuesWriting()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            var serial = _controller.RoundSerial;
            var time = _controller.Time;
            var x = _target.transform.localPosition.x;

            // 其他已加载场景对象（工作场景）。
            Assert.That(_controller.SetTarget(_scope.WorkTarget), Is.False, "工作场景对象必须被拒绝");
            Assert.That(_controller.Target, Is.SameAs(_target), "无效赋值不顶掉当前有效目标");
            Assert.That(_controller.LastActionMessage, Is.Not.Null.And.Not.Empty, "拒绝应有可读原因");
            Assert.That(_controller.IsRoundOpen, Is.True, "无效赋值不结束当前轮");
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.Time, Is.EqualTo(time).Within(1e-4f), "无效赋值不动时间");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(x).Within(1e-4f), "无效赋值不触发还原");
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "无效赋值不移除临时 Runner");

            // Project 内的 Prefab 资产。
            var source = new GameObject("TempPrefabSource");
            SceneManager.MoveGameObjectToScene(source, _dedicatedScene);
            source.AddComponent<BoxCollider>();
            var prefabPath = _scope.TempFolder + "/LifecyclePrefab.prefab";
            var prefabAsset = PrefabUtility.SaveAsPrefabAsset(source, prefabPath);
            Object.DestroyImmediate(source);
            Assert.That(prefabAsset, Is.Not.Null);
            Assert.That(_controller.SetTarget(prefabAsset), Is.False, "Project Prefab 资产必须被拒绝");
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_controller.IsRoundOpen, Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_controller.Time, Is.EqualTo(time).Within(1e-4f));

            // 旧轮继续按原基线推进，没有被误还原。
            _controller.Tick(0.2f);
            Assert.That(_controller.Time, Is.EqualTo(0.6f).Within(1e-3f));
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2.4f).Within(1e-2f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
        }

        // ------------------------------------------------------------------ 2. 切 Act

        [Test]
        public void SwitchAct_MidRound_RestoresOldTarget_KeepsTarget_ZeroesTime_ThenNewRoundUsesNewAssetAndBaseline()
        {
            var asset1 = BuildMoveAsset(1f, 4f);
            var asset2 = BuildMoveAsset(1f, 8f);
            _controller.SetAsset(asset1);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));

            _controller.SetAsset(asset2);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切 Act 先还原旧轮目标到其基线");
            Assert.That(_controller.Target, Is.SameAs(_target), "目标仍在当前专用场景 → 保留目标");
            Assert.That(_controller.Asset, Is.SameAs(asset2));
            Assert.That(_controller.Time, Is.EqualTo(0f), "切 Act 后时间归 0");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "切 Act 清理临时 Runner");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));

            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "切 Act 后旧轮不再写");

            // 新 Act 的首个有效动作开新轮、取当时状态为基线。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2), "切 Act 后新轮新序号");
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f), "新 Act 的求值生效（0→8 线性）");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(_controller.Asset, Is.SameAs(asset2));

            // SetAsset(null) 同样收口并保留目标/清 Act。
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.25f);
            _controller.SetAsset(null);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "SetAsset(null) 也先还原旧轮");
            Assert.That(_controller.Target, Is.SameAs(_target), "清 Act 但目标仍有效 → 保留目标");
            Assert.That(_controller.Asset, Is.Null);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Play(), Is.False, "无 Act 不能播放");
        }

        [Test]
        public void SwitchAct_WhenTargetDestroyedOrMovedOutMidRound_ClearsTargetSafelyWithoutThrowing_KeepsAct()
        {
            var asset1 = BuildMoveAsset(1f, 4f);
            var asset2 = BuildMoveAsset(1f, 8f);
            var disposable = NewDedicatedTarget("SwitchActDisposable", new Vector3(2f, 0f, 0f));
            _controller.SetAsset(asset1);
            Assert.That(_controller.SetTarget(disposable), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.3f);
            Assert.That(disposable.transform.localPosition.x, Is.EqualTo(1.2f).Within(1e-2f), "前置：移动节点把根位置从 0 写到 4（0.3s → 1.2）");

            // 轮中目标被销毁，然后切 Act：不得抛异常；安全收口，清目标，保留新 Act，时间 0。
            Object.DestroyImmediate(disposable);
            Assert.DoesNotThrow(() => _controller.SetAsset(asset2));
            Assert.That(_controller.Target, Is.Null, "目标已销毁 → 切 Act 清空目标");
            Assert.That(_controller.Asset, Is.SameAs(asset2), "新 Act 仍生效");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.Runner, Is.Null);

            // 目标被移到别的已加载场景（不再位于活动专用场景）：切 Act 同样清目标。
            var moved = NewDedicatedTarget("SwitchActMoved", new Vector3(1f, 0f, 0f));
            Assert.That(_controller.SetTarget(moved), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.2f);
            _controller.SetAsset(asset1);
            Assert.That(_controller.Target, Is.SameAs(moved), "目标仍在专用场景 → 切 Act 保留目标");
            SceneManager.MoveGameObjectToScene(moved, _workScene);
            _controller.SetAsset(asset2);
            Assert.That(_controller.Target, Is.Null, "目标已移出活动专用场景 → 切 Act 清空目标");
            Assert.That(_controller.Asset, Is.SameAs(asset2));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(moved.GetComponent<ActRunner>() == null, Is.True, "移出场景的旧目标不残留临时 Runner");
        }

        // ------------------------------------------------------------------ 3. 自然播完 / 重复停止 / 多轮基线

        [Test]
        public void NaturalCompletionThenStop_RestoresOriginalBaseline_RepeatedStopDoesNotRestoreAgain_NextRoundUsesCurrentState()
        {
            var asset = BuildMoveAsset(1f, 4f, ActTransformEndBehavior.Keep);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(1.2f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed), "自然播完进入完成态");
            Assert.That(_controller.IsRoundOpen, Is.True, "自然播完仍是同一未结束轮");
            Assert.That(_controller.HasBaseline, Is.True, "原基线保留");
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(4f).Within(1e-2f), "末帧保留");
            var serial = _controller.RoundSerial;

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial));
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "播完再停止仍还原最初基线");
            Assert.That(_controller.Target, Is.SameAs(_target), "停止保留目标");

            // 停止后用户手动改目标根，再点停止（重复停止）不得二次还原覆盖用户改动。
            _target.transform.localPosition = new Vector3(7f, 0f, 0f);
            Assert.That(_controller.Stop(), Is.False, "重复停止幂等空操作（不还原、不归零）");
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)), "重复停止不得覆盖停止后的用户手改");

            // 下一轮以当时状态为新基线。
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(serial + 1), "停止后再播开新一轮");
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f), "新一轮从自身基线开始求值");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(7f, 0f, 0f)), "新一轮还原到它自己的轮初状态");
        }

        [Test]
        public void PauseScrubSpeedLoopThenStop_RestoresOriginalBaseline_ThenSecondRoundTakesItsOwnBaseline()
        {
            var asset = BuildMoveAsset(1f, 4f);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.2f);
            Assert.That(_controller.Pause(), Is.True);
            Assert.That(_controller.ScrubTo(0.8f), Is.True, _controller.LastActionMessage);
            _controller.SetSpeed(2f);
            _controller.SetLoop(true);
            Assert.That(_controller.Play(), Is.True, "暂停后继续同一轮");
            _controller.Tick(0.1f);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "暂停/擦洗/调速/循环/继续不换轮");
            Assert.That(_controller.IsRoundOpen, Is.True);

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "中途动作不换基线，停止仍回最初状态");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            _controller.SetLoop(false);
            _controller.SetSpeed(1f);

            // 手动改目标到另一个状态 → 第二轮基线取它自己首次动作前的状态。
            _target.transform.localPosition = new Vector3(3f, 0f, 0f);
            _target.GetComponent<ActPreviewSnapshotProbe>().count = 42;
            Assert.That(_controller.Play(), Is.True);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(3f, 0f, 0f)), "第二轮还原到自己首次动作前的状态");
            Assert.That(_target.GetComponent<ActPreviewSnapshotProbe>().count, Is.EqualTo(42), "第二轮还原不含上一轮 Keep/值残留");
        }

        // ------------------------------------------------------------------ 4. 关闭专用场景 / 改路径

        [Test]
        public void CloseDedicatedScene_WhenSceneStillLoaded_RestoresZeroesClearsTargetKeepsAct_IsIdempotent()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));

            // 真实关闭场景前（sceneClosing 时机）：场景仍加载可写。
            Assert.That(_controller.CloseDedicatedScene(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "关闭场景前先还原目标根");
            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.Target, Is.Null, "关闭专用场景清空目标");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "关闭场景移除临时 Runner");
            Assert.That(_controller.Asset, Is.SameAs(asset), "关闭专用场景保留当前 Act");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "结束轮清空事件日志");

            // 重复/迟到的关闭通知（sceneClosed/sceneUnloaded/activeSceneChanged 之后）幂等。
            Assert.That(_controller.CloseDedicatedScene(), Is.False, "重复关闭通知幂等");
            Assert.That(_controller.LeaveDedicatedScene(), Is.False, "已失活后切走通知幂等");

            // 场景真正关闭后 Sync 不抛异常。
            Assert.That(EditorSceneManager.CloseScene(SceneManager.GetSceneByPath(_scope.DedicatedScenePath), true), Is.True);
            Assert.That(_controller.SyncDedicatedSceneState(), Is.False, "场景关闭后的重复 Sync 幂等");
            Assert.That(_controller.Asset, Is.SameAs(asset), "场景关闭后仍保留 Act");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
        }

        [Test]
        public void ChangeScenePath_EndsRoundRestoresClearsTargetKeepsAct_OldSceneStillLoaded_OldTargetRejected()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1.6f).Within(1e-2f));

            var activeSceneBefore = SceneManager.GetActiveScene().handle;
            var sceneCountBefore = SceneManager.sceneCount;
            Assert.That(_controller.ChangeScenePath(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "改路径先还原旧轮目标");
            Assert.That(_controller.Target, Is.Null, "改路径后旧目标失效清空");
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset), "改路径保留当前 Act");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "改路径移除临时 Runner");
            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(sceneCountBefore), "改路径不关闭/不切换场景");
            Assert.That(SceneManager.GetActiveScene().handle, Is.EqualTo(activeSceneBefore), "改路径不改活动场景");
            Assert.That(_target != null && _target.scene.IsValid(), Is.True, "旧场景与对象仍留在原地");
            Assert.That(_controller.ChangeScenePath(), Is.False, "已失活/无目标/无轮时 ChangeScenePath 幂等");

            // 与 06 的真实改路径入口一致：收口后立即持久化新路径；旧路径下已加载场景从此不再被认作专用场景。
            var newPath = _scope.TempFolder + "/Elsewhere/LifecycleStage.unity";
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(newPath, out var error), Is.True, error);
            Assert.That(ActPreviewSceneService.IsDedicatedScenePath(_scope.DedicatedScenePath), Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedScene(_target.scene), Is.False);
            Assert.That(ActPreviewSceneService.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.SetTarget(_target), Is.False, "旧路径下已加载场景不再被认作专用场景，旧目标被拒");
            Assert.That(_controller.Play(), Is.False);
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Asset, Is.SameAs(asset), "改路径后保留当前 Act");
        }

        [Test]
        public void ChangeScenePath_ViaDirectSettingsChange_IsDetectedByNextSync_AndRestoresBeforeBecomingInactive()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);

            var newPath = _scope.TempFolder + "/Elsewhere/Stage.unity";
            Assert.That(ActEditorSettings.Load().TrySetActPreviewScenePath(newPath, out var error), Is.True, error);
            // 未显式调用 ChangeScenePath：下一次 Sync 必须识别路径变化，在旧场景仍加载时结束并还原。
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "路径变化兜底收口也先还原旧目标");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Asset, Is.SameAs(asset), "保留 Act");
            Assert.That(_controller.SetTarget(_target), Is.False, "旧目标不接受");
        }

        // ------------------------------------------------------------------ 5. 关窗 / 重载 / 清理入口

        [Test]
        public void CloseWindow_RestoresTempRunnerTargetClearsTargetZeroesTimeKeepsAct_AndIsIdempotent()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);

            Assert.That(_controller.CloseWindow(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "关窗先还原目标根");
            Assert.That(_controller.Target, Is.Null, "关窗清空目标");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "关窗移除临时 Runner");
            Assert.That(_controller.Runner, Is.Null);
            Assert.That(_controller.Asset, Is.SameAs(asset), "关窗保留当前 Act（窗口重开重新开始）");
            Assert.That(_controller.Events.Count, Is.EqualTo(0));
            Assert.That(_controller.IsDisposed, Is.False);

            Assert.That(_controller.CloseWindow(), Is.False, "重复关窗幂等");
            Assert.That(_controller.ReloadScripts(), Is.False, "无轮无目标时重载收口幂等");
            Assert.That(_controller.CleanupWindow(), Is.False, "清理入口幂等");
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "重复入口不重复还原/不破坏状态");
        }

        [Test]
        public void ReloadScripts_MidRound_RestoresTargetAndTakeover_RemovesTempRunner_ClearsTargetKeepsAct()
        {
            // 临时 Runner 目标。
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_controller.ReloadScripts(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition));
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "正常脚本重载收口移除临时 Runner");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Asset, Is.SameAs(asset), "重载收口保留当前 Act");
            Assert.That(_controller.IsDisposed, Is.False, "ReloadScripts 不置 disposed（真正 Dispose 由宿主/重载后新实例负责）");

            // 已接管 Runner 目标：同实例与设置恢复。
            var runnerTarget = NewDedicatedTarget("ReloadRunnerTarget", new Vector3(2f, 0f, 0f));
            var existing = NewExistingRunner(runnerTarget);
            _controller.Dispose();
            _controller = new ActPreviewController();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(runnerTarget), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.3f);
            Assert.That(_controller.ReloadScripts(), Is.True);
            Assert.That(runnerTarget.GetComponent<ActRunner>(), Is.SameAs(existing), "重载收口撤销接管但保留原 Runner 实例");
            Assert.That(existing.Loop, Is.False);
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(existing.enabled, Is.False);
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(existing.CurrentTime, Is.EqualTo(0f));
            Assert.That(runnerTarget.transform.localPosition, Is.EqualTo(new Vector3(2f, 0f, 0f)), "接管目标根还原");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Asset, Is.SameAs(asset));
        }

        [Test]
        public void CleanupWindow_AndDispose_AreIdempotent_AndRestoreExistingRunnerWithoutDisposingIt()
        {
            var asset = BuildMoveAsset();
            var runnerTarget = NewDedicatedTarget("CleanupRunnerTarget", new Vector3(3f, 0f, 0f));
            var existing = NewExistingRunner(runnerTarget, loop: true, speed: 3f, enabled: true);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(runnerTarget), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.4f);
            Assert.That(_controller.CleanupWindow(), Is.True);
            Assert.That(runnerTarget.GetComponent<ActRunner>(), Is.SameAs(existing));
            Assert.That(existing.Loop, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(3f).Within(1e-5f));
            Assert.That(existing.enabled, Is.True);
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset));
            Assert.That(_controller.IsDisposed, Is.False);

            Assert.That(_controller.Play(), Is.False, "清理后目标已清，需重新选目标");
            Assert.That(_controller.SetTarget(runnerTarget), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.2f);
            _controller.Dispose();
            _controller = null;
            Assert.That(runnerTarget.GetComponent<ActRunner>(), Is.SameAs(existing), "Dispose 不得销毁已有 Runner");
            Assert.That(existing.Loop, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(3f).Within(1e-5f));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(runnerTarget.transform.localPosition, Is.EqualTo(new Vector3(3f, 0f, 0f)), "Dispose 前先按基线还原");
        }

        // ------------------------------------------------------------------ 6. 临时 Runner 的所有结束入口

        [Test]
        public void TemporaryRunner_RemovedOnEveryEndEntry_SwitchTargetClearTargetSwitchActLeaveCloseSceneChangePathCloseWindowDispose()
        {
            var asset = BuildMoveAsset();
            var other = BuildMoveAsset(1f, 8f);
            _controller.SetAsset(asset);

            // 1) 换目标
            var a = NewDedicatedTarget("TempA", new Vector3(1f, 0f, 0f));
            var b = NewDedicatedTarget("TempB", new Vector3(2f, 0f, 0f));
            Assert.That(_controller.SetTarget(a), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(a.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.SetTarget(b), Is.True);
            Assert.That(a.GetComponent<ActRunner>() == null && b.GetComponent<ActRunner>() == null, Is.True, "换目标后旧目标临时 Runner 移除，新目标未挂");
            Assert.That(a.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));

            // 2) 清目标
            Assert.That(_controller.Play(), Is.True);
            Assert.That(b.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.SetTarget(null), Is.True);
            Assert.That(b.GetComponent<ActRunner>() == null, Is.True, "清目标移除临时 Runner");

            // 3) 切 Act
            var c = NewDedicatedTarget("TempC", new Vector3(3f, 0f, 0f));
            Assert.That(_controller.SetTarget(c), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(c.GetComponent<ActRunner>(), Is.Not.Null);
            _controller.SetAsset(other);
            Assert.That(c.GetComponent<ActRunner>() == null, Is.True, "切 Act 移除临时 Runner");
            Assert.That(_controller.Target, Is.SameAs(c));

            // 4) 关闭/切走专用场景
            Assert.That(_controller.Play(), Is.True);
            Assert.That(c.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.CloseDedicatedScene(), Is.True);
            Assert.That(c.GetComponent<ActRunner>() == null, Is.True, "关闭专用场景移除临时 Runner");
            Assert.That(c.transform.localPosition, Is.EqualTo(new Vector3(3f, 0f, 0f)), "关闭前还原目标根");
            // 重新进入本仍活动的专用场景继续后面的入口。
            Assert.That(_controller.SyncDedicatedSceneState(), Is.True);
            Assert.That(_controller.IsDedicatedSceneActive, Is.True);

            // 5) 改路径
            Assert.That(_controller.SetTarget(c), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(c.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.ChangeScenePath(), Is.True);
            Assert.That(c.GetComponent<ActRunner>() == null, Is.True, "改路径移除临时 Runner");

            // 6) 关窗
            var d = NewDedicatedTarget("TempD", new Vector3(4f, 0f, 0f));
            Assert.That(_controller.SetTarget(d), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(d.GetComponent<ActRunner>(), Is.Not.Null);
            Assert.That(_controller.CloseWindow(), Is.True);
            Assert.That(d.GetComponent<ActRunner>() == null, Is.True, "关窗移除临时 Runner");
            Assert.That(d.transform.localPosition, Is.EqualTo(new Vector3(4f, 0f, 0f)));

            // 7) Dispose
            Assert.That(_controller.SetTarget(d), Is.True);
            Assert.That(_controller.Play(), Is.True);
            Assert.That(d.GetComponent<ActRunner>(), Is.Not.Null);
            _controller.Dispose();
            _controller = null;
            Assert.That(d.GetComponent<ActRunner>() == null, Is.True, "Dispose 移除临时 Runner");
            Assert.That(d.transform.localPosition, Is.EqualTo(new Vector3(4f, 0f, 0f)));
        }

        // ------------------------------------------------------------------ 7. 已有 Runner 接管矩阵

        [Test]
        public void ExistingRunner_TakeoverOnPlay_StopsOldSession_AppliesPreviewSettings_KeepsSubscribersAndLog_ThenStopRestoresBeforeTakeoverValues()
        {
            var target = NewDedicatedTarget("TakeoverTarget", new Vector3(1f, 0f, 0f));
            var existing = NewExistingRunner(target, loop: false, speed: 2.5f, enabled: false, autoUpdate: true,
                ignoreTimeScale: false, editModePreviewGate: false);

            var received = new List<string>();
            var raised = new List<string>();
            existing.Subscribe("evt", context => received.Add(context.Key));
            Action<ActEventContext> onRaised = context => raised.Add(context.Key);
            existing.EventRaised += onRaised;

            // 原播放会话（另一个 Act，有不同的事件键）正在运行。
            var oldAsset = BuildEventAsset("old-evt", 2f, 0.5f, 0.2f);
            Assert.That(existing.Play(oldAsset), Is.True);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Playing), "前置：原 Runner 正在播放自己的会话");

            // 仅选目标 + 尚未开始的预览设置：不得篡改已有 Runner 的 Inspector 原值。
            var asset = BuildEventAsset("evt", 1f, 0.2f, 0.2f);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
            _controller.SetLoop(true);
            _controller.SetSpeed(3f);
            Assert.That(existing.Loop, Is.False, "尚未开始预览时不得改已有 Runner 的 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f), "尚未开始预览时不得改已有 Runner 的 Speed");
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1));

            // 首次有效动作：接管同一实例，先停原播放会话，再应用当轮预览设置。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Runner, Is.SameAs(existing), "复用同一个 ActRunner 实例");
            Assert.That(_controller.RunnerIsTemporary, Is.False, "已有 Runner 不是临时挂载");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1), "不得为同对象再造第二个 Runner");
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Playing), "接管后由预览会话驱动");
            Assert.That(existing.AutoUpdate, Is.False, "接管后关闭自动更新，由控制器手动 Tick");
            Assert.That(existing.EditModePreviewGate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.True);
            Assert.That(existing.Loop, Is.True, "接管后应用当轮 Loop 设置");
            Assert.That(existing.Speed, Is.EqualTo(3f).Within(1e-5f), "接管后应用当轮 Speed 设置");
            Assert.That(existing.enabled, Is.False, "接管全程保持原 enabled 状态（不擅自启用/禁用）");

            _controller.Tick(0.3f);
            Assert.That(received, Is.EquivalentTo(new[] { "evt" }), "原 key 订阅者收到预览期间的真实事件（旧会话已停，不出现 old-evt）");
            Assert.That(raised, Is.EquivalentTo(new[] { "evt" }), "原 EventRaised 订阅者同样收到真实事件");
            Assert.That(_controller.Events.Count, Is.EqualTo(1), "预览日志仍正确记录");
            Assert.That(_controller.Events[0].Key, Is.EqualTo("evt"));
            Assert.That(raised.Count, Is.EqualTo(1));

            // 轮中改 Loop/Speed 后停止：恢复接管前原值（不是预览最后设置）。
            _controller.SetLoop(false);
            _controller.SetSpeed(2f);
            Assert.That(existing.Loop, Is.False);
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-5f));

            Assert.That(_controller.Stop(), Is.True);
            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing), "停止不得移除已有 Runner，实例保持");
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1));
            Assert.That(existing.Loop, Is.False, "恢复接管前 Loop（false），不是预览最后设置");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f), "恢复接管前 Speed（2.5），不是预览最后设置");
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(existing.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(existing.CurrentTime, Is.EqualTo(0f));
            Assert.That(_controller.Target, Is.SameAs(target), "停止保留目标");
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "停止清空预览日志");

            // 业务订阅未被工具退订：原 Runner 自己再播一次仍触发订阅者，且预览已不再记日志。
            var eventsBefore = _controller.Events.Count;
            var receivedBefore = received.Count;
            Assert.That(existing.Play(asset), Is.True, "停止后原 Runner 仍可直接播放 Act");
            existing.Tick(0.3f);
            Assert.That(received.Count, Is.EqualTo(receivedBefore + 1), "停止后业务 key 订阅仍在，原 Runner 自播仍能触发订阅者");
            Assert.That(received[received.Count - 1], Is.EqualTo("evt"));
            Assert.That(raised[raised.Count - 1], Is.EqualTo("evt"), "EventRaised 订阅也仍在");
            Assert.That(_controller.Events.Count, Is.EqualTo(eventsBefore), "预览 handler 已退订，不再记录业务会话的事件");
            existing.Stop();

            // 停止后（已选目标、无轮）的 SetLoop/SetSpeed 仍不得改写已有 Runner 的原值；下一轮播放时再临时应用。
            _controller.SetLoop(true);
            _controller.SetSpeed(4f);
            Assert.That(existing.Loop, Is.False, "无轮时调速/循环只影响下一次预览，不写已有 Runner");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(_controller.Play(), Is.True);
            Assert.That(existing.Loop, Is.True, "下一轮首个动作才重新应用预览设置");
            Assert.That(existing.Speed, Is.EqualTo(4f).Within(1e-5f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(existing.Loop, Is.False, "再次停止仍回到接管前原值");
            Assert.That(existing.Speed, Is.EqualTo(2.5f).Within(1e-5f));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.EditModePreviewGate, Is.False);

            existing.EventRaised -= onRaised;
        }

        [Test]
        public void ExistingRunner_IsRestoredOnClearTarget_SwitchTarget_AutomaticCompletion_CloseWindow_AndChangeScenePath()
        {
            var asset = BuildMoveAsset();
            var targetA = NewDedicatedTarget("TakeoverA", new Vector3(1f, 0f, 0f));
            var targetB = NewDedicatedTarget("TakeoverB", new Vector3(2f, 0f, 0f));
            var runnerA = NewExistingRunner(targetA, loop: true, speed: 2f, enabled: false);
            var runnerB = NewExistingRunner(targetB, loop: false, speed: 5f, enabled: true);
            _controller.SetAsset(asset);
            _controller.SetLoop(false);
            _controller.SetSpeed(1.5f);

            void AssertRestored(ActRunner runner, bool loop, float speed, bool enabled)
            {
                Assert.That(runner.Loop, Is.EqualTo(loop), "还原接管前 Loop");
                Assert.That(runner.Speed, Is.EqualTo(speed).Within(1e-5f), "还原接管前 Speed");
                Assert.That(runner.enabled, Is.EqualTo(enabled), "还原接管前 enabled");
                Assert.That(runner.AutoUpdate, Is.True, "还原接管前 AutoUpdate");
                Assert.That(runner.IgnoreTimeScale, Is.False, "还原接管前 IgnoreTimeScale");
                Assert.That(runner.EditModePreviewGate, Is.False, "还原接管前 EditModePreviewGate");
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(runner.CurrentTime, Is.EqualTo(0f));
            }

            // 清目标
            Assert.That(_controller.SetTarget(targetA), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(runnerA.AutoUpdate, Is.False);
            Assert.That(runnerA.Loop, Is.False);
            Assert.That(runnerA.Speed, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(_controller.SetTarget(null), Is.True);
            AssertRestored(runnerA, true, 2f, false);
            Assert.That(targetA.GetComponent<ActRunner>(), Is.SameAs(runnerA));
            Assert.That(targetA.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));

            // 切换目标：旧目标（已有 Runner A）还原，新目标 B 到首次动作才接管。
            Assert.That(_controller.SetTarget(targetA), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(_controller.SetTarget(targetB), Is.True);
            AssertRestored(runnerA, true, 2f, false);
            Assert.That(targetA.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));
            Assert.That(runnerB.Loop, Is.False, "仅换目标不接管新目标已有 Runner");
            Assert.That(runnerB.Speed, Is.EqualTo(5f).Within(1e-5f));
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.2f);
            Assert.That(runnerB.AutoUpdate, Is.False, "新目标首次动作才接管");
            Assert.That(runnerB.Loop, Is.False);
            Assert.That(runnerB.Speed, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(_controller.Stop(), Is.True);
            AssertRestored(runnerB, false, 5f, true);
            Assert.That(targetB.transform.localPosition, Is.EqualTo(new Vector3(2f, 0f, 0f)));

            // 自然播完之后关窗：仍处于同一未结束轮，也需还原接管、清理并移除不了已有 Runner。
            Assert.That(_controller.SetTarget(targetB), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(1.2f);
            Assert.That(_controller.PlaybackPhase, Is.EqualTo(ActPreviewPlaybackPhase.Completed));
            Assert.That(runnerB.AutoUpdate, Is.False, "自然播完仍处于接管中");
            Assert.That(_controller.CloseWindow(), Is.True);
            AssertRestored(runnerB, false, 5f, true);
            Assert.That(targetB.GetComponent<ActRunner>(), Is.SameAs(runnerB), "关窗撤销接管但保持原 Runner 实例");
            Assert.That(targetB.transform.localPosition, Is.EqualTo(new Vector3(2f, 0f, 0f)));
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Asset, Is.SameAs(asset), "关窗保留 Act");

            // 改路径：旧场景仍加载时撤销接管并保留实例。
            Assert.That(_controller.SetTarget(targetB), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.2f);
            Assert.That(runnerB.AutoUpdate, Is.False);
            Assert.That(_controller.ChangeScenePath(), Is.True);
            AssertRestored(runnerB, false, 5f, true);
            Assert.That(targetB.GetComponent<ActRunner>(), Is.SameAs(runnerB));
            Assert.That(targetB.transform.localPosition, Is.EqualTo(new Vector3(2f, 0f, 0f)));
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Asset, Is.SameAs(asset));
        }

        [Test]
        public void ExistingRunner_DeletedDuringRound_IsRebuiltByRootSnapshot_AndTakeoverSettingsReappliedToLiveInstance()
        {
            var target = NewDedicatedTarget("TakeoverDeletedRunner", new Vector3(4f, 0f, 0f));
            var original = NewExistingRunner(target, loop: true, speed: 2f, enabled: false);
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.3f);
            Assert.That(original.AutoUpdate, Is.False);
            Assert.That(original.EditModePreviewGate, Is.True);

            // 轮中用户删掉原已有 Runner（根快照记录了它，停止时会重建同类型新实例）。
            Object.DestroyImmediate(original);
            Assert.That(target.GetComponent<ActRunner>() == null, Is.True);

            Assert.DoesNotThrow(() => _controller.Stop());
            var rebuilt = target.GetComponent<ActRunner>();
            Assert.That(rebuilt, Is.Not.Null, "根快照按原组件类型重建了被删的已有 Runner");
            Assert.That(rebuilt, Is.Not.SameAs(original));
            Assert.That(rebuilt.Loop, Is.True, "重建后的活实例被补写接管前 Loop");
            Assert.That(rebuilt.Speed, Is.EqualTo(2f).Within(1e-5f), "重建后的活实例被补写接管前 Speed");
            Assert.That(rebuilt.AutoUpdate, Is.True, "AutoUpdate 恢复为接管前原值");
            Assert.That(rebuilt.IgnoreTimeScale, Is.False);
            Assert.That(rebuilt.EditModePreviewGate, Is.False, "非序列化的 EditModePreviewGate 也恢复到接管前原值");
            Assert.That(rebuilt.enabled, Is.False, "enabled 恢复为接管前原值");
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(4f, 0f, 0f)), "目标根仍按基线还原");
        }

        // ------------------------------------------------------------------ 8. Play 域中性入口（10 复用；本票不进真实 Play）

        [Test]
        public void EnterPlay_EndsAndRestoresOpenEditModeRound_KeepsTarget_DoesNotAutoStart_ThenExitPlayCleansWithoutSnapshotRestore()
        {
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.Play(), Is.True);
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f));
            Assert.That(_controller.RoundSerial, Is.EqualTo(1));

            // 进入 Play 前的域中性入口：结束并还原本轮、清理临时设施、时间 0、保留目标；不取基线、不开始 Play 域轮。
            Assert.That(_controller.EnterPlay(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(InitialTargetPosition), "进入 Play 前先还原 EditMode 轮");
            Assert.That(_controller.Target, Is.SameAs(_target), "进入 Play 保留目标选择");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "进入 Play 前清理临时 Runner");
            Assert.That(_controller.Asset, Is.SameAs(asset));
            Assert.That(EditorApplication.isPlaying, Is.False, "本票不进入真实 Unity Play");
            Assert.That(_controller.EnterPlay(), Is.False, "已在 Play 域时重复进入幂等");
            Assert.That(_controller.IsRoundOpen, Is.False, "进入 Play 域不自动开始/不提前开轮");
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "进入 Play 不开始新轮");

            // 退出 Play 的域中性收口：不套快照还原、时间 0、清理、不自动播；目标仍有效则保留。
            _target.transform.localPosition = new Vector3(9f, 9f, 9f);
            Assert.That(_controller.ExitPlay(true), Is.True);
            Assert.That(_controller.Target, Is.SameAs(_target), "退出 Play 目标仍有效则保留");
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(9f, 9f, 9f)), "退出 Play 不额外套快照还原（Unity 自己回滚）");
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "退出 Play 不自动开始新轮");
            Assert.That(_controller.ExitPlay(true), Is.False, "重复退出 Play 通知幂等");
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(9f, 9f, 9f)), "重复退出不还原");

            // 退出 Play 后停在干净初始态：用户再点播放才开新轮，基线取退出后的当前状态。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2), "退出 Play 后的首个播放才开新轮");
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f));
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(new Vector3(9f, 9f, 9f)), "退出 Play 后新轮基线取当时当前状态");

            // 目标失效时退出 Play 清空目标；保留 Act。
            Assert.That(_controller.EnterPlay(), Is.True);
            Assert.That(_controller.ExitPlay(false), Is.True);
            Assert.That(_controller.Target, Is.Null, "目标已不是同一对象时退出 Play 清空目标");
            Assert.That(_controller.Asset, Is.SameAs(asset));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.ExitPlay(true), Is.False, "已在 EditMode 域时退出 Play 幂等");
        }

        [Test]
        public void ExitPlay_WithOpenPlayDomainRound_DiscardsBaselineWithoutSnapshotRestore_RemovesTempRunner_AndKeepsValidTarget()
        {
            var asset = BuildMoveAsset(1f, 4f, ActTransformEndBehavior.Keep);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.EnterPlay(), Is.True);

            // Play 域里的预览轮（10 会经真实 Play 生命周期驱动；本测试只验证 09 的域中性收口命令）。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(1), "Play 域首个动作开第一轮");
            _controller.Tick(0.5f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(2f).Within(1e-2f), "前置：Play 域求值写入真实目标");
            var evaluatedPosition = _target.transform.localPosition;
            Assert.That(_target.GetComponent<ActRunner>(), Is.Not.Null, "前置：Play 域临时 Runner 在目标上");

            // 退出 Play：不套快照还原（Unity 自己回滚场景），只清理、归零、保留仍有同一目标的当前对象。
            Assert.That(_controller.ExitPlay(true), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(evaluatedPosition), "退出 Play 不额外用快照还原（不发生二次写入）");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "退出 Play 清理临时 Runner");
            Assert.That(_controller.Target, Is.SameAs(_target), "退出 Play 目标仍是同一对象则保留");
            Assert.That(_controller.Target, Is.SameAs(_target));
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.HasBaseline, Is.False);
            Assert.That(_controller.Asset, Is.SameAs(asset));
            Assert.That(_controller.Events.Count, Is.EqualTo(0), "退出 Play 清空日志");

            // 退出后的下一次播放（EditMode 下）是全新一轮：不拿 Play 域旧基线，按当时当前状态取基线。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2), "退出 Play 后再播是新轮新序号");
            _controller.Tick(0.25f);
            Assert.That(_target.transform.localPosition.x, Is.EqualTo(1f).Within(1e-2f), "新轮从 0 秒开始按节点求值");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(evaluatedPosition), "新轮停止还原到它自己的基线（退出 Play 时的当前状态）");
        }

        [Test]
        public void PlayDomain_LeaveCloseOrChangePath_CleansWithoutSnapshotRestore_AndClearsTarget()
        {
            var asset = BuildMoveAsset(1f, 4f, ActTransformEndBehavior.Keep);
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(_target), Is.True);
            Assert.That(_controller.EnterPlay(), Is.True);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.4f);
            var evaluated = _target.transform.localPosition;
            Assert.That(evaluated.x, Is.EqualTo(1.6f).Within(1e-2f));

            // Play 域内切走/关闭专用场景：不套 EditMode 快照还原、清理临时 Runner、归零、清目标、保留 Act。
            Assert.That(_controller.LeaveDedicatedScene(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(evaluated), "Play 域离场不套快照还原");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True, "Play 域离场清理临时 Runner");
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.IsRoundOpen, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset), "Play 域离场保留当前 Act");
            Assert.That(_controller.ExitPlay(true), Is.True);

            // Play 域内关窗：同样只清理/归零/清目标，不还原快照；保留 Act。
            _controller.EnterPlay();
            _controller.SyncDedicatedSceneState();
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.2f);
            var beforeClose = _target.transform.localPosition;
            Assert.That(_controller.CloseWindow(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(beforeClose), "Play 域关窗不套快照还原");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset), "Play 域关窗保留当前 Act");
            Assert.That(_controller.ExitPlay(true), Is.True);

            // Play 域内改路径：只清理/归零/清目标 + 场景失活，不套快照还原；保留 Act。
            _controller.EnterPlay();
            _controller.SyncDedicatedSceneState();
            Assert.That(_controller.SetTarget(_target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.2f);
            var beforePath = _target.transform.localPosition;
            Assert.That(_controller.ChangeScenePath(), Is.True);
            Assert.That(_target.transform.localPosition, Is.EqualTo(beforePath), "Play 域改路径不套快照还原");
            Assert.That(_target.GetComponent<ActRunner>() == null, Is.True);
            Assert.That(_controller.Target, Is.Null);
            Assert.That(_controller.IsDedicatedSceneActive, Is.False);
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.Asset, Is.SameAs(asset), "Play 域改路径保留当前 Act");
            Assert.That(_controller.ExitPlay(true), Is.True);
        }

        [Test]
        public void SwitchAct_WithExistingRunner_RestoresTakeoverKeepsInstanceAndTarget_NewRoundTakesOverAgain()
        {
            var target = NewDedicatedTarget("TakeoverSwitchAct", new Vector3(1f, 0f, 0f));
            var existing = NewExistingRunner(target, loop: true, speed: 2f, enabled: false);
            var assetA = BuildMoveAsset(1f, 4f);
            var assetB = BuildMoveAsset(1f, 8f);
            _controller.SetAsset(assetA);
            _controller.SetLoop(false);
            _controller.SetSpeed(1.5f);
            Assert.That(_controller.SetTarget(target), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            _controller.Tick(0.4f);
            Assert.That(existing.AutoUpdate, Is.False);
            Assert.That(existing.Loop, Is.False);
            Assert.That(existing.Speed, Is.EqualTo(1.5f).Within(1e-5f));

            _controller.SetAsset(assetB);
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)), "切 Act 先还原旧轮目标");
            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing), "切 Act 撤销接管但保留同一实例");
            Assert.That(existing.Loop, Is.True, "恢复接管前 Loop");
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-5f), "恢复接管前 Speed");
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.IgnoreTimeScale, Is.False);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(_controller.Target, Is.SameAs(target), "目标仍在专用场景 → 保留");
            Assert.That(_controller.Asset, Is.SameAs(assetB));
            Assert.That(_controller.Time, Is.EqualTo(0f));
            Assert.That(_controller.IsRoundOpen, Is.False);

            // 新 Act 的首个动作再接管同一实例并按新轮设置应用，停止回到接管前原值。
            Assert.That(_controller.Play(), Is.True, _controller.LastActionMessage);
            Assert.That(_controller.RoundSerial, Is.EqualTo(2));
            Assert.That(existing.AutoUpdate, Is.False);
            Assert.That(existing.Loop, Is.False);
            Assert.That(existing.Speed, Is.EqualTo(1.5f).Within(1e-5f));
            _controller.Tick(0.25f);
            Assert.That(_controller.Time, Is.EqualTo(0.375f).Within(1e-3f), "速度 1.5 下 Tick(0.25) 推进 0.375s");
            Assert.That(target.transform.localPosition.x, Is.EqualTo(8f * _controller.Time).Within(0.05f),
                "新 Act：0→8 线性，0.375s 为 3");
            Assert.That(_controller.Stop(), Is.True);
            Assert.That(target.transform.localPosition, Is.EqualTo(new Vector3(1f, 0f, 0f)));
            Assert.That(existing.Loop, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-5f));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.EditModePreviewGate, Is.False);
            Assert.That(existing.enabled, Is.False);
            Assert.That(target.GetComponent<ActRunner>(), Is.SameAs(existing));
            Assert.That(target.GetComponents<ActRunner>().Length, Is.EqualTo(1));
        }

        [Test]
        public void EnterPlay_WithNoOpenRound_KeepsTarget_AndExitPlay_CleansTakeoverWithoutRestore()
        {
            var target = NewDedicatedTarget("PlayHookExistingRunner", new Vector3(2f, 0f, 0f));
            var existing = NewExistingRunner(target, loop: true, speed: 2f, enabled: false);
            var asset = BuildMoveAsset();
            _controller.SetAsset(asset);
            Assert.That(_controller.SetTarget(target), Is.True);

            Assert.That(_controller.EnterPlay(), Is.True);
            Assert.That(_controller.Target, Is.SameAs(target), "仅选目标时进入 Play 保留目标");
            Assert.That(_controller.IsRoundOpen, Is.False, "进入 Play 不自动开轮");
            Assert.That(existing.Loop, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-5f));
            Assert.That(_controller.ExitPlay(true), Is.True);
            Assert.That(_controller.Target, Is.SameAs(target));
            Assert.That(existing.AutoUpdate, Is.True);
            Assert.That(existing.Speed, Is.EqualTo(2f).Within(1e-5f));
        }
    }
}
