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
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 窗口级交互回归：节点拖动/拉边时的时间轴鼠标指针，以及窗口纯纵向缩放时的根容器/内部布局自适应。
    /// 驱动真实 <see cref="ActEditorWindow"/> 实例与真实指针事件（PointerDown → PointerMove → PointerUp），
    /// 断言指针样式、手势状态与布局几何。
    /// </summary>
    [TestFixture]
    public class ActEditorWindowInteractionTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const string SidebarTabSelectedClass = "act-sidebar-tab--selected";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private bool _windowWasOpen;
        private Rect _savedWindowPosition;
        private bool _hasSavedWindowPosition;
        private string _folder;
        private string _assetPath;
        private EditorWindow _window;
        private ActEditorSession _session;
        private bool _cleanedUp;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            // 左栏页签默认 ACT 文件：清掉会话值，让本 fixture 总是从文件面板（本文件断言的控件）开始。
            SessionState.EraseString(SidebarTabKey);
            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            _windowWasOpen = existing.Length > 0;
            if (_windowWasOpen)
            {
                _savedWindowPosition = existing[0].position;
                _hasSavedWindowPosition = true;
            }

            _cleanedUp = false;

            _folder = "Assets/__ActInteractionTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
            _assetPath = _folder + "/InteractionRegression.asset";

            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var track = ActTrack.CreateDefault(1);
            var node = new ActTransformNode
            {
                id = "interaction-rot",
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
                if (_window != null && _hasSavedWindowPosition)
                {
                    _window.position = _savedWindowPosition;
                }
            }
            catch (Exception)
            {
                // 恢复窗口位置失败不应掩盖测试结果。
            }

            try
            {
                if (_window != null && !_windowWasOpen)
                {
                    _window.Close();
                    _window = null;
                    _session = null;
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
            var method = window.GetType().GetMethod("IsTimelineGestureBusy", Flags);
            Assert.That(method, Is.Not.Null, "IsTimelineGestureBusy not found");
            return (bool)method.Invoke(window, null);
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

        private static void SendWheel(VisualElement target, float deltaY)
        {
            var evt = new WheelEvent();
            typeof(WheelEvent).GetProperty("delta", Flags).SetValue(evt, new Vector3(0f, deltaY, 0f));
            typeof(WheelEvent).GetProperty("mousePosition", Flags).SetValue(evt,
                new Vector2(target.worldBound.center.x, target.worldBound.center.y));
            target.SendEvent(evt);
        }

        private static PropertyInfo DefaultCursorIdProperty()
        {
            var property = typeof(UnityEngine.UIElements.Cursor).GetProperty("defaultCursorId", Flags);
            Assert.That(property, Is.Not.Null, "UIElements.Cursor.defaultCursorId 不再存在：无法读取鼠标指针形状");
            return property;
        }

        /// <summary>读取元素上显式设置的 UI Toolkit 光标 id（MouseCursor 枚举值）；未设置时为 0（默认箭头）。</summary>
        private static int CursorId(VisualElement element)
        {
            Assert.That(element, Is.Not.Null, "CursorId: element is null");
            var style = element.style.cursor;
            if (style.keyword == StyleKeyword.Null)
            {
                return 0;
            }

            return (int)DefaultCursorIdProperty().GetValue(style.value, null);
        }

        private static string DescribeCursor(VisualElement element)
        {
            var style = element.style.cursor;
            return style.keyword == StyleKeyword.Null ? "default(arrow)" : "id=" + CursorId(element);
        }

        private static void AssertCursor(VisualElement element, MouseCursor expected, string because)
        {
            Assert.That(CursorId(element), Is.EqualTo((int)expected),
                because + "（实际 " + DescribeCursor(element) + "，期望 " + expected + "=" + (int)expected + "）");
        }

        private static void AssertDefaultCursor(VisualElement element, string because)
        {
            Assert.That(CursorId(element), Is.EqualTo((int)MouseCursor.Arrow),
                because + "（实际 " + DescribeCursor(element) + "）");
        }

        /// <summary>打开/取出真实窗口、让面板挂上（ShowTab）并打开测试 Act。</summary>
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
                if (root != null && root.panel != null && ruler != null && ruler.panel != null && ruler.worldBound.width > 100f &&
                    FindByName(root, "ActSidebarTab_ActFiles") != null)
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

            // 新布局下左栏同时只显示一个页签：若窗口此前被留在节点库页签，先经真实指针点回 ACT 文件页签
            // （本 fixture 断言的是文件面板里的标题/输入框/按钮），再继续原有断言。
            yield return EnsureActFilesTabActive();

            // 测试基线使用足够宽/高的窗口，保证节点块（含拖动后的右缘）与右侧空白都落在时间轴可见视口内；
            // 各测试若需要最小尺寸/压矮/贴边，会在自己的场景里显式设置窗口尺寸。
            var baseline = _window.position;
            if (baseline.width < 1283f || baseline.height < 780f)
            {
                _window.position = new Rect(baseline.x, baseline.y, Mathf.Max(baseline.width, 1283f), Mathf.Max(baseline.height, 780f));
                for (var i = 0; i < 12; i++)
                {
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
            }

            _session = (ActEditorSession)ReadField(_window, "_session");
            Assert.That(_session, Is.Not.Null, "session 未建立");

            PointerCaptureHelper.ReleasePointer(root.panel, PointerId);
            CancelTimelineGesture(_window);

            Assert.That(_session.Open(_assetPath), Is.True, "session.Open 测试 Act 失败：" + _assetPath);

            for (var i = 0; i < 180; i++)
            {
                var canvas = Canvas(_window);
                if (canvas != null && canvas.panel != null && canvas.worldBound.width >= 100f && canvas.worldBound.height > 20f)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            var readyCanvas = Canvas(_window);
            Assert.That(readyCanvas, Is.Not.Null, "时间轴画布未建立");
            Assert.That(readyCanvas.worldBound.width, Is.GreaterThanOrEqualTo(100f), "时间轴布局未刷新");
            Assert.That(readyCanvas.worldBound.height, Is.GreaterThan(20f), "时间轴行高为 0（布局未刷新）");
        }

        private IEnumerator EnsureActFilesTabActive()
        {
            var root = _window.rootVisualElement;
            var filesTab = FindByName(root, "ActSidebarTab_ActFiles");
            Assert.That(filesTab, Is.Not.Null, "左栏缺少 ACT 文件页签");
            if (filesTab.ClassListContains(SidebarTabSelectedClass))
            {
                yield break;
            }

            var center = filesTab.worldBound.center;
            SendDown(filesTab, center.x, center.y);
            SendUp(filesTab, center.x, center.y);
            yield return WaitFrames(4);
            Assert.That(filesTab.ClassListContains(SidebarTabSelectedClass), Is.True,
                "点击 ACT 文件页签后应回到文件面板（可见页签选中态）");
        }

        private static void CancelTimelineGesture(EditorWindow window)
        {
            var method = window.GetType().GetMethod("CancelTimelineGesture", Flags);
            if (method != null)
            {
                method.Invoke(window, null);
            }
        }

        private static VisualElement FindByName(VisualElement root, string name)
        {
            if (root == null)
            {
                return null;
            }

            for (var i = 0; i < root.Children().Count(); i++)
            {
                var child = root.Children().ElementAt(i);
                if (child.name == name)
                {
                    return child;
                }

                var nested = FindByName(child, name);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static IEnumerator WaitFrames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        // ------------------------------------------------------------------ cursor regression

        [UnityTest]
        public IEnumerator NodeBodyAndEdges_UseMoveAndResizeCursors_WhileHoveringAndDragging()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var canvas = Canvas(_window);
            var asset = _session.CurrentAsset;
            Assert.That(asset, Is.Not.Null);
            Assert.That(asset.tracks.Count, Is.EqualTo(1));
            var node = asset.tracks[0].nodes[0];

            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            Assert.That(pps, Is.GreaterThan(0f));
            var rect = ActSelectionEdits.NodeBlockRect(node, 0, ActTimelineLayout.RowHeight, pps, 0f);
            Assert.That(rect.width, Is.GreaterThanOrEqualTo(8f), "节点块太窄，无法区分边缘手柄");

            var origin = canvas.worldBound.position;
            var bodyX = origin.x + rect.center.x;
            var rowY = origin.y + rect.center.y;
            var leftEdgeX = origin.x + rect.xMin + 1.5f;
            var rightEdgeX = origin.x + rect.xMax - 1.5f;
            var blankX = origin.x + rect.xMax + 40f;
            Assert.That(blankX, Is.LessThanOrEqualTo(canvas.worldBound.xMax - 1f), "节点块右侧需要留空白点");

            // -- 悬停：节点主体 → 移动指针；左右边缘 → 水平拉伸指针；离开节点 → 默认箭头。
            SendMove(canvas, bodyX, rowY);
            AssertCursor(canvas, MouseCursor.MoveArrow, "悬停节点主体应显示移动指针");

            SendMove(canvas, leftEdgeX, rowY);
            AssertCursor(canvas, MouseCursor.ResizeHorizontal, "悬停节点左缘应显示水平拉伸指针");

            SendMove(canvas, rightEdgeX, rowY);
            AssertCursor(canvas, MouseCursor.ResizeHorizontal, "悬停节点右缘应显示水平拉伸指针");

            SendMove(canvas, blankX, rowY);
            AssertDefaultCursor(canvas, "离开节点块应恢复默认箭头指针");

            // -- 拖动节点主体：悬停与拖动期间都是移动指针（指针在窗口根上被捕获）。
            SendMove(canvas, bodyX, rowY);
            SendDown(canvas, bodyX, rowY);
            Assert.That(ReadBool(_window, "_nodeDragPointerDown"), Is.True, "按下节点主体应进入拖动候选");
            AssertCursor(root, MouseCursor.MoveArrow, "按下节点主体后应显示移动指针");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.True, "节点拖动应捕获在窗口根上");

            var startBefore = node.start;
            var moveDeltaX = Mathf.Max(1f, 0.5f * pps);
            SendMove(root, bodyX + moveDeltaX, rowY);
            Assert.That(ReadBool(_window, "_nodeDragStarted"), Is.True, "超过阈值后应进入节点拖动");
            AssertCursor(root, MouseCursor.MoveArrow, "拖动节点主体期间应保持移动指针");

            SendMove(root, bodyX + moveDeltaX, rowY + 1f);
            AssertCursor(root, MouseCursor.MoveArrow, "拖动节点主体过程中移动指针不应被默认指针覆盖");

            SendUp(root, bodyX + moveDeltaX, rowY + 1f);
            Assert.That(IsGestureBusy(_window), Is.False, "松开后手势必须复位");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "松开后指针捕获必须释放");

            // 松手后指针仍停在被移动的节点主体上：根上的手势指针已清掉，画布应是移动指针。
            AssertDefaultCursor(root, "拖动结束后窗口根上的手势指针应恢复默认");
            AssertCursor(canvas, MouseCursor.MoveArrow, "拖动结束后指针仍停在移动后的节点主体上，应显示移动指针");
            Assert.That(node.start, Is.GreaterThan(startBefore), "拖动应实际移动节点（start 增加）");

            pps = (float)ReadField(_window, "_pixelsPerSecond");
            rect = ActSelectionEdits.NodeBlockRect(node, 0, ActTimelineLayout.RowHeight, pps, 0f);
            blankX = origin.x + rect.xMax + 40f;
            Assert.That(blankX, Is.LessThanOrEqualTo(canvas.worldBound.xMax - 1f), "移动后的节点块右侧需要留空白点");
            SendMove(canvas, blankX, rowY);
            AssertDefaultCursor(canvas, "拖动结束后离开节点块应恢复默认箭头指针");

            // -- 拖动右缘：水平拉伸指针在按下、拖动、松手后（指针停在新的右缘）都正确。
            pps = (float)ReadField(_window, "_pixelsPerSecond");
            rect = ActSelectionEdits.NodeBlockRect(node, 0, ActTimelineLayout.RowHeight, pps, 0f);
            bodyX = origin.x + rect.center.x;
            rightEdgeX = origin.x + rect.xMax - 1.5f;
            var lengthBefore = node.length;

            SendMove(canvas, rightEdgeX, rowY);
            AssertCursor(canvas, MouseCursor.ResizeHorizontal, "悬停（移动后的）节点右缘应显示水平拉伸指针");
            SendDown(canvas, rightEdgeX, rowY);
            Assert.That(ReadBool(_window, "_nodeDragPointerDown"), Is.True);
            AssertCursor(root, MouseCursor.ResizeHorizontal, "按下节点右缘后应显示水平拉伸指针");

            var resizeDeltaX = Mathf.Max(1f, 0.4f * pps);
            SendMove(root, rightEdgeX + resizeDeltaX, rowY);
            Assert.That(ReadBool(_window, "_nodeDragStarted"), Is.True, "拉边超过阈值应开始拉伸");
            AssertCursor(root, MouseCursor.ResizeHorizontal, "拉伸节点时长期间应保持水平拉伸指针");

            SendUp(root, rightEdgeX + resizeDeltaX, rowY);
            Assert.That(IsGestureBusy(_window), Is.False, "松开后拉伸手势必须复位");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "松开后指针捕获必须释放");
            Assert.That(node.length, Is.GreaterThan(lengthBefore), "拖动右缘应实际增加节点时长");
            AssertDefaultCursor(root, "拉伸结束后窗口根上的手势指针应恢复默认");
            AssertCursor(canvas, MouseCursor.ResizeHorizontal, "拉伸结束后指针仍停在新右缘，应显示水平拉伸指针");

            // -- 回到节点主体再离开，验证指针随着悬停目标变化。
            pps = (float)ReadField(_window, "_pixelsPerSecond");
            rect = ActSelectionEdits.NodeBlockRect(node, 0, ActTimelineLayout.RowHeight, pps, 0f);
            bodyX = origin.x + rect.center.x;
            blankX = origin.x + rect.xMax + 40f;
            Assert.That(blankX, Is.LessThanOrEqualTo(canvas.worldBound.xMax - 1f));
            SendMove(canvas, bodyX, rowY);
            AssertCursor(canvas, MouseCursor.MoveArrow, "拉伸后悬停节点主体应恢复移动指针");
            SendMove(canvas, blankX, rowY);
            AssertDefaultCursor(canvas, "再次离开节点块应恢复默认箭头指针");
        }

        // ------------------------------------------------------------------ vertical resize regression

        private static void AssertRootFillsHost(VisualElement root, string when)
        {
            var host = root.parent;
            Assert.That(host, Is.Not.Null, when + "：根容器未挂到宿主面板");
            Assert.That(root.layout.yMax, Is.EqualTo(host.layout.height).Within(1.0f),
                when + "：内容根容器底边应与宿主底边对齐，不得留下底部空带（root=" + root.layout + "，host=" + host.layout + "）");
            Assert.That(root.worldBound.yMax, Is.EqualTo(host.worldBound.yMax).Within(1.0f),
                when + "：内容根容器 worldBound 底边应与宿主底边对齐（root=" + root.worldBound + "，host=" + host.worldBound + "）");
        }

        [UnityTest]
        public IEnumerator VerticalOnlyResize_RefitsRootAndTimelineBody_ForGrowAndShrink()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var host = root.parent;
            var savedPosition = _window.position;
            // 固定一个足够高的基线，避免前一个测试把窗口留在最小高度时影响“拉高/压矮”的判定。
            _window.position = new Rect(savedPosition.x, savedPosition.y, savedPosition.width, Mathf.Max(savedPosition.height, 800f));
            yield return WaitFrames(8);
            var original = _window.position;
            var canvas = Canvas(_window);
            var body = FindByName(root, "ActEditorBody");
            var timelineScroll = (ScrollView)ReadField(_window, "_timelineScroll");
            var timelinePanel = FindByName(root, "ActTimelinePanel");
            Assert.That(body, Is.Not.Null, "找不到 ActEditorBody");
            Assert.That(timelinePanel, Is.Not.Null, "找不到 ActTimelinePanel");
            AssertRootFillsHost(root, "初始打开时");

            var baseRootHeight = root.layout.height;
            var baseBodyHeight = body.layout.height;
            var baseScrollHeight = timelineScroll.layout.height;
            var baseHostHeight = host.layout.height;

            // -- 只增大高度（宽度保持不变）：这是旧实现里根容器不会收到 GeometryChangedEvent 的路径。
            _window.position = new Rect(original.x, original.y, original.width, original.height + 150f);
            yield return WaitFrames(8);

            var afterGrow = _window.position;
            Assert.That(afterGrow.height, Is.GreaterThan(original.height + 100f), "测试前提：窗口高度确实增大了");
            Assert.That(host.layout.height, Is.GreaterThan(baseHostHeight + 100f), "测试前提：宿主面板高度确实增大了");
            AssertRootFillsHost(root, "只拉高窗口后");
            Assert.That(root.layout.height, Is.GreaterThan(baseRootHeight + 100f), "只拉高窗口后根容器高度应跟随宿主增长（不得留下底部黑带）");
            Assert.That(timelineScroll.layout.height, Is.GreaterThan(baseScrollHeight + 100f), "只拉高窗口后时间轴 ScrollView 高度应跟随增长");
            Assert.That(body.layout.height, Is.GreaterThan(baseBodyHeight + 100f), "只拉高窗口后主体区高度应跟随增长");
            Assert.That(body.layout.yMax, Is.LessThanOrEqualTo(root.layout.height + 1.0f), "只拉高窗口后主体区底边不得超出根容器");

            // -- 只缩小高度（宽度保持不变）：根容器必须缩短，底部元素不得被窗口裁掉。
            var beforeShrink = root.layout.height;
            var shrinkTarget = Mathf.Max(_window.minSize.y, original.height - 90f);
            _window.position = new Rect(original.x, original.y, original.width, shrinkTarget);
            yield return WaitFrames(8);

            var afterShrink = _window.position;
            Assert.That(afterShrink.height, Is.EqualTo(shrinkTarget).Within(2f), "测试前提：窗口高度确实缩小到目标值（不低于最小高度）");
            Assert.That(afterShrink.height, Is.LessThan(beforeShrink - 60f), "测试前提：窗口高度相对拉高后的状态确实缩小了");
            Assert.That(host.layout.height, Is.LessThan(baseHostHeight), "测试前提：宿主面板高度确实缩小了");
            AssertRootFillsHost(root, "只压矮窗口后");
            Assert.That(root.layout.height, Is.LessThan(beforeShrink - 60f), "只压矮窗口后根容器高度必须跟随缩短（否则底部被裁）");
            Assert.That(body.layout.yMax, Is.LessThanOrEqualTo(root.layout.height + 1.0f), "只压矮窗口后主体区底边不得超出根容器");
            Assert.That(timelinePanel.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1.0f), "只压矮窗口后时间轴面板不得被窗口底部裁掉");
            Assert.That(timelineScroll.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 1.0f), "只压矮窗口后时间轴滚动区不得超出根容器底部");
            Assert.That(canvas.worldBound.y, Is.GreaterThanOrEqualTo(root.worldBound.y), "时间轴画布应在根容器内");

            // -- 还原窗口高度后，根容器与宿主再次对齐。
            _window.position = savedPosition;
            yield return WaitFrames(8);
            AssertRootFillsHost(root, "还原窗口高度后");

            // 不能留下手势/捕获残留。
            Assert.That(IsGestureBusy(_window), Is.False, "缩放窗口不应留下时间轴手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "缩放窗口不应留下指针捕获");
        }

        // ------------------------------------------------------------------ narrow-height file panel regression

        private static readonly string[] FilePanelControlNames =
        {
            "ActRootField", "ActApplyRootButton", "ActSearchField",
            "ActCreateButton", "ActDuplicateButton", "ActRenameButton", "ActDeleteButton", "ActPingButton"
        };

        [UnityTest]
        public IEnumerator MinimumWindowHeight_FilePanelControlsKeepUsableHeight()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var original = _window.position;
            var panel = FindByName(root, "ActFilePanel");
            var feedback = FindByName(root, "ActFeedbackLabel");
            Assert.That(panel, Is.Not.Null, "找不到 ActFilePanel");
            Assert.That(feedback, Is.Not.Null, "找不到 ActFeedbackLabel");

            // 先在宽松高度下记录每个控件的自然高度。
            _window.position = new Rect(original.x, original.y, original.width, 1000f);
            yield return WaitFrames(8);
            var natural = new Dictionary<string, float>();
            for (var i = 0; i < FilePanelControlNames.Length; i++)
            {
                var name = FilePanelControlNames[i];
                var control = FindByName(root, name);
                Assert.That(control, Is.Not.Null, "找不到控件 " + name);
                natural[name] = control.layout.height;
                Assert.That(natural[name], Is.GreaterThan(12f), "测试前提：宽松高度下 " + name + " 有可用高度");
            }

            // 只把窗口压到允许的最小高度（1080×620）：所有控件必须保持自然高度，不得被 flex 压扁。
            _window.position = new Rect(original.x, original.y, 1080f, 620f);
            yield return WaitFrames(10);
            Assert.That(_window.position.height, Is.LessThanOrEqualTo(620.5f), "测试前提：窗口确实缩到了最小高度");

            // 左栏页签在最小窗口下必须完整留在窗口内（不被裁切、不被压缩）。
            var tabBar = FindByName(root, "ActSidebarTabs");
            var filesTabButton = FindByName(root, "ActSidebarTab_ActFiles");
            Assert.That(tabBar, Is.Not.Null, "找不到 ActSidebarTabs");
            Assert.That(filesTabButton, Is.Not.Null, "找不到 ACT 文件页签");
            Assert.That(tabBar.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f),
                "最小窗口高度下左栏页签条不应被窗口底部裁掉");
            Assert.That(filesTabButton.layout.height, Is.GreaterThanOrEqualTo(24f), "最小窗口高度下页签不应被压扁");
            var sidebarScroll = FindByName(root, "ActSidebarScroll") as ScrollView;
            Assert.That(sidebarScroll, Is.Not.Null, "左栏页签下方应有内部滚动视口 ActSidebarScroll");
            Assert.That(sidebarScroll.verticalScrollerVisibility, Is.EqualTo(ScrollerVisibility.Auto));

            for (var i = 0; i < FilePanelControlNames.Length; i++)
            {
                var name = FilePanelControlNames[i];
                var control = FindByName(root, name);
                Assert.That(control.layout.height, Is.GreaterThanOrEqualTo(natural[name] * 0.9f - 0.01f),
                    "最小窗口高度下 " + name + " 被压扁（height=" + control.layout.height + "，自然高度=" + natural[name] + "）；按钮/输入框必须保持可用高度");
                Assert.That(control.worldBound.height, Is.GreaterThanOrEqualTo(natural[name] * 0.9f - 0.01f),
                    "最小窗口高度下 " + name + " 的 worldBound 高度被压扁");
            }

            // 触发一条真实反馈文案（「已打开：…」），确认底部反馈行在最小高度下同样不被压扁/裁掉。
            var showFeedback = _window.GetType().GetMethod("ShowFeedback", Flags);
            Assert.That(showFeedback, Is.Not.Null, "找不到 ShowFeedback");
            showFeedback.Invoke(_window, new object[] { "已打开：" + _assetPath, false });
            yield return WaitFrames(6);

            var actionsRow = FindByName(root, "ActCreateButton").parent;
            Assert.That(actionsRow.layout.height, Is.GreaterThan(12f), "ACT 文件操作按钮行被压扁");
            Assert.That(actionsRow.worldBound.yMax, Is.LessThanOrEqualTo(feedback.worldBound.yMin + 0.5f),
                "操作按钮行不得与底部反馈文字重叠（actions=" + actionsRow.worldBound + "，feedback=" + feedback.worldBound + "）");
            Assert.That(feedback.layout.height, Is.GreaterThanOrEqualTo(12f), "底部反馈文字被压扁");
            Assert.That(feedback.worldBound.yMax, Is.LessThanOrEqualTo(panel.worldBound.yMax + 0.5f),
                "底部反馈文字应在 ACT 文件面板内");
            Assert.That(panel.worldBound.yMax, Is.LessThanOrEqualTo(sidebarScroll.contentContainer.worldBound.yMax + 0.5f),
                "ACT 文件面板应在左栏滚动内容范围内");

            // 最小高度下内容在页签下方内部滚动：滚到底可到达反馈行，且页签条保持不动。
            Assert.That(sidebarScroll.contentContainer.layout.height,
                Is.GreaterThan(sidebarScroll.contentViewport.layout.height + 1f),
                "最小窗口高度下左栏内容应高于视口并可内部纵向滚动");
            sidebarScroll.scrollOffset = new Vector2(0f, 100000f);
            yield return WaitFrames(6);
            Assert.That(feedback.worldBound.yMax, Is.LessThanOrEqualTo(sidebarScroll.contentViewport.worldBound.yMax + 1f),
                "滚动到底后底部反馈文字应位于左栏视口内（可到达、不被裁掉）");
            Assert.That(tabBar.worldBound.yMax, Is.LessThanOrEqualTo(sidebarScroll.worldBound.yMin + 0.5f),
                "滚动左栏内容不应把页签条滚出窗口");
            Assert.That(tabBar.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f));
            sidebarScroll.scrollOffset = Vector2.zero;
            yield return WaitFrames(4);

            _window.position = original;
            yield return WaitFrames(8);
        }

        [UnityTest]
        public IEnumerator TightVerticalSpace_LeftColumnScrollsInsteadOfCrushingFilePanelControls()
        {
            yield return PrepareWindowAndAsset();

            var root = _window.rootVisualElement;
            var original = _window.position;
            var details = FindByName(root, "ActValidationDetails");
            var createButton = FindByName(root, "ActCreateButton");
            var feedback = FindByName(root, "ActFeedbackLabel");
            Assert.That(details, Is.Not.Null, "找不到 ActValidationDetails");
            Assert.That(createButton, Is.Not.Null, "找不到 ActCreateButton");
            Assert.That(feedback, Is.Not.Null, "找不到 ActFeedbackLabel");

            var detailsDisplay = details.style.display;
            try
            {
                _window.position = new Rect(original.x, original.y, 1080f, 620f);
                yield return WaitFrames(8);

                // 展开校验详情（最多 92px）会把主体区进一步压到约 409px：空间不足时左栏应出现纵向滚动。
                details.style.display = DisplayStyle.Flex;
                var detailsContent = details as ScrollView;
                var content = detailsContent != null ? detailsContent.contentContainer : details;
                for (var i = 0; i < 8; i++)
                {
                    var row = new Label("Problem row " + i);
                    row.style.fontSize = 11f;
                    content.Add(row);
                }

                yield return WaitFrames(10);
                Assert.That(details.layout.height, Is.GreaterThan(20f), "测试前提：校验详情确实占用了纵向空间");
                Assert.That(createButton.layout.height, Is.GreaterThanOrEqualTo(14f),
                    "纵向空间被挤压时「新建」按钮仍应保持可用高度，不应被压成 0");

                var scroll = FindByName(root, "ActSidebarScroll") as ScrollView;
                Assert.That(scroll, Is.Not.Null, "左栏需要页签下方的内部纵向 ScrollView：空间不足时应滚动而不是压缩控件");
                Assert.That(scroll.verticalScrollerVisibility, Is.EqualTo(ScrollerVisibility.Auto));
                Assert.That(scroll.contentContainer.worldBound.height,
                    Is.GreaterThan(scroll.contentViewport.layout.height + 1f), "左栏内容应超出视口并产生滚动范围");
                var tabBarInTight = FindByName(root, "ActSidebarTabs");
                Assert.That(tabBarInTight, Is.Not.Null, "找不到 ActSidebarTabs");
                Assert.That(tabBarInTight.worldBound.yMax, Is.LessThanOrEqualTo(scroll.worldBound.yMin + 0.5f),
                    "页签条应固定在左栏滚动视口上方，不随内容滚动");
                Assert.That(tabBarInTight.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax + 0.5f),
                    "纵向空间最紧时页签仍应留在窗口内");

                scroll.scrollOffset = Vector2.zero;
                yield return WaitFrames(2);
                var listInTight = FindByName(root, "ActFileList");
                Assert.That(listInTight, Is.Not.Null, "找不到 ActFileList");
                SendWheel(listInTight, 1f);
                yield return WaitFrames(2);
                Assert.That(scroll.scrollOffset.y, Is.GreaterThan(0.5f), "左栏 ScrollView 应响应滚轮滚动（鼠标滚轮不能失效）");

                scroll.scrollOffset = new Vector2(0f, 100000f);
                yield return WaitFrames(4);
                Assert.That(scroll.scrollOffset.y, Is.GreaterThan(1f), "左栏应可纵向滚动到底部");
                Assert.That(feedback.worldBound.yMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax + 1f),
                    "滚动到底后 ACT 文件面板底部反馈文字应位于视口内（可到达、不被裁掉）");
                Assert.That(createButton.layout.height, Is.GreaterThanOrEqualTo(14f),
                    "滚动后「新建」按钮仍保持可用高度");
            }
            finally
            {
                var detailsScroll = details as ScrollView;
                var contentContainer = detailsScroll != null ? detailsScroll.contentContainer : details;
                contentContainer.Clear();
                details.style.display = detailsDisplay;
                _window.position = original;
            }

            yield return WaitFrames(8);
        }
    }
}
