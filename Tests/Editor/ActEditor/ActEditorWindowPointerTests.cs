using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 窗口级指针手势回归（retro P0-2）：驱动真实 <see cref="ActEditorWindow"/>，
    /// 向刻度尺/时间轴画布 SendEvent 完整 PointerDown → PointerMove → PointerUp（走真实派发、指针捕获、冒泡），
    /// 断言时间、克隆 Transform、手势标志复位与指针捕获释放。
    ///
    /// 覆盖的回归：旧实现把指针捕获到 _rulerCanvas/_timelineCanvas 子元素，而 move/up 处理器挂在 rootVisualElement 上；
    /// UI Toolkit 在存在捕获时只把后续 move/up 派给捕获元素本身（不冒泡到祖先），于是拖动时播放头不跟随、预览不求值，
    /// 松手也收不到 up，_scrubActive 永不释放 → 整个窗口点不动，直到焦点移出再移入。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowPointerTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private bool _windowWasOpen;
        private string _folder;
        private string _assetPath;
        private GameObject _source;
        private ActPreviewSceneScope _scope;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private bool _cleanedUp;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            SessionState.EraseString(SidebarTabKey);
            _windowWasOpen = Resources.FindObjectsOfTypeAll<EditorWindow>().Any(w => w != null && w.GetType() == typeof(ActEditorWindow));
            _cleanedUp = false;

            _folder = "Assets/__ActPointerTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
            _assetPath = _folder + "/PointerGesture.asset";

            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var track = ActTrack.CreateDefault(1);
            var node = new ActTransformNode
            {
                id = "gesture-rot",
                start = 0f,
                length = 2f,
                channel = ActTransformChannel.EulerRotation,
                space = ActTransformSpace.Local,
                fromValue = Vector3.zero,
                toValue = new Vector3(0f, 0f, 90f),
                curve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                endBehavior = ActTransformEndBehavior.Keep
            };
            track.nodes.Add(node);
            asset.tracks.Add(track);
            AssetDatabase.CreateAsset(asset, _assetPath);
            AssetDatabase.SaveAssets();

            // Ticket 07：预览目标必须是当前活动专用 ACT 场景里的真实对象——用临时专用场景夹具替代旧的工作场景克隆源。
            _scope = ActPreviewSceneScope.Begin("__ActPointerStage_");
            _scope.CreateWorkScene();
            var dedicated = _scope.CreateDedicatedScene();
            _source = new GameObject("ActPointerGestureSource");
            _source.transform.position = Vector3.zero;
            _scope.SaveDedicatedScene(dedicated);
        }

        [TearDown]
        public void TearDown()
        {
            Cleanup();
        }

        private void Cleanup()
        {
            if (_cleanedUp)
            {
                return;
            }

            _cleanedUp = true;
            try
            {
                _preview?.Stop();
            }
            catch (Exception)
            {
                // 清理尽力而为；测试的真实断言已在测试体内完成。
            }

            try
            {
                if (_window != null && !_windowWasOpen)
                {
                    _window.Close();
                    _window = null;
                    _session = null;
                    _preview = null;
                }
                else if (_window != null && _session != null && !string.IsNullOrEmpty(_savedAssetPath))
                {
                    _session.Open(_savedAssetPath);
                }
            }
            catch (Exception)
            {
                // 同上：恢复会话状态不应掩盖测试结果。
            }

            try
            {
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

            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            AssetDatabase.Refresh();
        }

        // ------------------------------------------------------------------ helpers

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

        private static VisualElement Ruler(EditorWindow window)
        {
            return ReadField(window, "_rulerCanvas") as VisualElement;
        }

        private static VisualElement Canvas(EditorWindow window)
        {
            return ReadField(window, "_timelineCanvas") as VisualElement;
        }

        private static bool IsGestureBusy(EditorWindow window)
        {
            var type = window.GetType();
            var method = type.GetMethod("IsTimelineGestureBusy", Flags);
            Assert.That(method, Is.Not.Null, "IsTimelineGestureBusy not found");
            return (bool)method.Invoke(window, null);
        }

        private static void CancelTimelineGesture(EditorWindow window)
        {
            var method = window.GetType().GetMethod("CancelTimelineGesture", Flags);
            if (method != null)
            {
                method.Invoke(window, null);
            }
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

        private static float RulerTimeX(VisualElement ruler, float pixelsPerSecond, float time)
        {
            return ruler.worldBound.x + time * pixelsPerSecond;
        }

        private static void AssertEulerZ(GameObject clone, float expected, string because)
        {
            Assert.That(clone, Is.Not.Null, because + "：克隆不存在");
            var z = clone.transform.eulerAngles.z;
            Assert.That(z, Is.EqualTo(expected).Within(0.6f), because + "（eulerZ=" + z.ToString("0.0") + "，期望 " + expected.ToString("0.0") + "）");
        }

        /// <summary>打开/取出真实窗口、让它的面板挂上（ShowTab），等待 UI 构建完成并打开测试 Act、选定预览源。</summary>
        private IEnumerator PrepareWindowAndAsset()
        {
            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();

            VisualElement root = null;
            VisualElement ruler = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                ruler = Ruler(_window);
                if (root != null && root.panel != null && ruler != null && ruler.panel != null && ruler.worldBound.width > 100f)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(root, Is.Not.Null, "窗口 rootVisualElement 为空");
            Assert.That(root.panel, Is.Not.Null, "窗口 UI 未挂到面板（ShowTab 失败？）");
            Assert.That(ruler, Is.Not.Null, "刻度尺画布未建立（窗口 UI 尚未构建）");
            Assert.That(ruler.worldBound.width, Is.GreaterThan(100f), "刻度尺宽度为 0（布局未完成）");

            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            Assert.That(_session, Is.Not.Null);
            Assert.That(_preview, Is.Not.Null);

            // 清掉遗留在 pointerId=0 上的捕获/手势，保证测试从干净状态开始。
            PointerCaptureHelper.ReleasePointer(root.panel, PointerId);
            CancelTimelineGesture(_window);

            Assert.That(_session.Open(_assetPath), Is.True, "session.Open 测试 Act 失败：" + _assetPath);
            Assert.That(_preview.SetTarget(_source), Is.True, "预览目标选择失败：" + _preview.LastActionMessage);

            for (var i = 0; i < 180; i++)
            {
                ruler = Ruler(_window);
                if (ruler != null && ruler.panel != null && ruler.worldBound.width >= 200f &&
                    _preview.State == ActPreviewState.Idle && _preview.Target != null)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle), "选定源后应为 Idle：" + _preview.GateReason);
            Assert.That(_preview.Target, Is.SameAs(_source), "预览目标应为专用场景里的真实对象");
            Assert.That(ruler.worldBound.width, Is.GreaterThanOrEqualTo(200f), "新 Act 时间轴布局未刷新");
            Assert.That(_source.transform.eulerAngles.z, Is.EqualTo(0f).Within(0.6f), "目标初始旋转应为 0");
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator RulerDrag_RealPointerEvents_UpdatesPreviewAndReleasesCaptureAndGesture()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var ruler = Ruler(_window);
            var canvas = Canvas(_window);
            var target = _preview.Target;
            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            var rulerY = ruler.worldBound.y + ruler.worldBound.height * 0.5f;

            Assert.That(pps, Is.GreaterThan(0f));

            // -- PointerDown 刻度尺 1.0 s：立即求值到 45°，捕获落在窗口根（move/up 处理器所在元素）。
            SendDown(ruler, RulerTimeX(ruler, pps, 1.0f), rulerY);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.True, "按下刻度尺应进入擦洗手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.True, "指针捕获必须在 rootVisualElement 上（否则 move/up 收不到）");
            Assert.That(PointerCaptureHelper.HasPointerCapture(ruler, PointerId), Is.False, "不得捕获刻度尺子元素");
            Assert.That(PointerCaptureHelper.HasPointerCapture(canvas, PointerId), Is.False, "不得捕获时间轴子元素");
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused), "擦洗后应暂停在被擦洗时刻：" + _preview.LastActionMessage);
            Assert.That(_preview.Time, Is.EqualTo(1.0f).Within(0.011f), "按下 1.0 s 的刻度尺后时间应为 1.0 s");
            AssertEulerZ(target, 45f, "1.0 s 时 0→90° 线性旋转应为 45°");

            // -- PointerMove 到 1.5 s：修复前 move 被捕获吞掉，时间/克隆停在 1.0 s。
            SendMove(root, RulerTimeX(ruler, pps, 1.5f), rulerY);
            Assert.That(_preview.Time, Is.EqualTo(1.5f).Within(0.011f), "拖动到 1.5 s 时时间应跟随（move 必须到达 root 上的处理器）");
            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused));
            AssertEulerZ(target, 67.5f, "1.5 s 时旋转应为 67.5°");

            // -- PointerUp：手势复位、捕获释放（修复前 up 收不到，_scrubActive 一直为 true）。
            SendUp(root, RulerTimeX(ruler, pps, 1.5f), rulerY);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.False, "松开后 _scrubActive 必须复位");
            Assert.That(IsGestureBusy(_window), Is.False, "松开后不应再处于时间轴手势中");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "松开后指针捕获必须释放");
            Assert.That(_preview.Time, Is.EqualTo(1.5f).Within(0.011f));
            AssertEulerZ(target, 67.5f, "松开时应保留 1.5 s 的旋转");

            // -- 松手后窗口仍可交互：能点中节点块并选中它（修复前整个窗口点不动）。
            var rowCenterY = canvas.worldBound.y + ActTimelineLayout.RowHeight * 0.5f;
            SendDown(canvas, canvas.worldBound.x + 0.5f * pps, rowCenterY);
            Assert.That(ReadBool(_window, "_nodeDragPointerDown"), Is.True, "按下节点块应进入节点拖动手势");
            Assert.That(((System.Collections.ICollection)ReadField(_window, "_selection")).Count, Is.EqualTo(1), "点击节点块应选中该节点");
            SendUp(root, canvas.worldBound.x + 0.5f * pps, rowCenterY);
            Assert.That(ReadBool(_window, "_nodeDragPointerDown"), Is.False, "节点点击松开后手势复位");
            Assert.That(IsGestureBusy(_window), Is.False);
            Assert.That(ReadField(_window, "_selectedTrack"), Is.EqualTo(0));
            Assert.That(ReadField(_window, "_selectedNode"), Is.EqualTo(0));

            // -- 再点空白：清空选择并把播放头移到 0.75 s（再次证明窗口已恢复可操作）。
            //    注意：预览求值被钳制到 Act 时长（2 s），OnPreviewChanged 的 SyncPlayheadFromPreview 会把播放头同步回
            //    预览时间，所以点击时长之外的空白最终会停在 duration；这里点在时长之内。
            //    空白 = 轨道行下方的底部留白（BottomPadding），不能点轨道行本身——该行 0..2 s 被节点块占满。
            var blankY = canvas.worldBound.y + ActTimelineLayout.RowHeight + 12f;
            SendDown(canvas, canvas.worldBound.x + 0.75f * pps, blankY);
            SendUp(root, canvas.worldBound.x + 0.75f * pps, blankY);
            Assert.That(ReadBool(_window, "_marqueePointerDown"), Is.False);
            Assert.That(IsGestureBusy(_window), Is.False);
            Assert.That(((System.Collections.ICollection)ReadField(_window, "_selection")).Count, Is.EqualTo(0), "点击空白应清空选择");
            Assert.That((float)ReadField(_window, "_playheadTime"), Is.EqualTo(0.75f).Within(0.011f), "点击空白应把播放头移动到 0.75 s");
            Assert.That(_preview.Time, Is.EqualTo(0.75f).Within(0.011f));
            AssertEulerZ(target, 33.75f, "0.75 s 时旋转应为 33.75°");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False);
        }

        [UnityTest]
        public IEnumerator CaptureLostWithoutPointerUp_CancelsGesture_AndWindowRemainsUsable()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var ruler = Ruler(_window);
            var canvas = Canvas(_window);
            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            var rulerY = ruler.worldBound.y + ruler.worldBound.height * 0.5f;

            SendDown(ruler, RulerTimeX(ruler, pps, 1.0f), rulerY);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.True);
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.True);

            // 模拟编辑器失焦/系统弹窗把捕获收走、up 永远不会到来：PointerCaptureOutEvent 应取消手势、复位标志。
            // UI Toolkit 在下一次指针事件派发时处理捕获变化并派发 PointerCaptureOutEvent（实测：ReleasePointer 后
            // 直接查标志仍为 true，派发一次普通 PointerMove 后就复位）；编辑器里下一次鼠标移动即扮演这个角色。
            PointerCaptureHelper.ReleasePointer(root, PointerId);
            SendMove(root, ruler.worldBound.x + 30f, ruler.worldBound.y + ruler.worldBound.height * 0.5f);
            EditorApplication.QueuePlayerLoopUpdate();
            yield return null;

            Assert.That(ReadBool(_window, "_scrubActive"), Is.False, "捕获被收回而没有 up 时，_scrubActive 必须被 PointerCaptureOut 处理器复位");
            Assert.That(IsGestureBusy(_window), Is.False, "捕获被收回后手势应已取消，不再卡住后续操作");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False);

            // 手势取消后窗口可继续操作：点空白能把播放头移到 0.5 s（在 2 s 时长之内）。
            // 空白 = 轨道行下方的底部留白（BottomPadding）。
            var blankY = canvas.worldBound.y + ActTimelineLayout.RowHeight + 12f;
            SendDown(canvas, canvas.worldBound.x + 0.5f * pps, blankY);
            SendUp(root, canvas.worldBound.x + 0.5f * pps, blankY);
            Assert.That(IsGestureBusy(_window), Is.False);
            Assert.That((float)ReadField(_window, "_playheadTime"), Is.EqualTo(0.5f).Within(0.011f), "捕获中断后仍应能点击空白移动播放头");
            Assert.That(_preview.Time, Is.EqualTo(0.5f).Within(0.011f));
            AssertEulerZ(_preview.Target, 22.5f, "0.5 s 时旋转应为 22.5°");
        }
    }
}
