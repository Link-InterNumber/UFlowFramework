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
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 左栏页签（ACT 文件 / 节点库）的真实窗口级回归：驱动真实 <see cref="ActEditorWindow"/> 与
    /// UI Toolkit 原生 Button 的真实指针 down → up，读 display / worldBound / scrollOffset / 文本 / 选中态，
    /// 覆盖可见性、布局占满、最小窗口内部滚动、窗口局部状态与 SessionState 活动页签两份生命周期、
    /// 隐藏页签数据刷新、节点库拖入回归与不写本地持久化存储的静态检查。
    /// Window-level regression for the left sidebar tabs: real pointer clicks, measured layout, window-local
    /// state vs session-persisted active tab, hidden-tab refresh, and the node-library drag regression.
    /// </summary>
    [TestFixture]
    public class ActEditorWindowSidebarTests
    {
        private const string AssetKey = "UFlow.ActEditor.CurrentAssetPath";
        private const string SelectionKey = "UFlow.ActEditor.Selection";
        private const string SidebarTabKey = "UFlow.ActEditor.ActiveSidebarTab";
        private const string SelectedTabClass = "act-sidebar-tab--selected";
        private const int PointerId = 0;
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private const BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly Color CategorySelectedColor = new Color(0.2f, 0.42f, 0.68f, 1f);
        private static readonly Color CategoryIdleColor = new Color(0.18f, 0.2f, 0.24f, 1f);

        private string _savedAssetPath;
        private string _savedSelection;
        private string _savedSidebarTab;
        private string _savedRoot;
        private bool _windowWasOpen;
        private Rect _savedWindowPosition;
        private bool _hasSavedWindowPosition;
        private string _folder;
        private string _assetPath;
        private EditorWindow _window;
        private ActEditorSession _session;
        private ActPreviewController _preview;
        private ActEditorSidebarModel _sidebarModel;
        private GameObject _source;
        private ActPreviewSceneScope _scope;
        private bool _cleanedUp;
        private Array _savedRegistryEntries;
        private IReadOnlyList<string> _savedRegistryCategories;
        private bool _registrySaved;

        [SetUp]
        public void SetUp()
        {
            _savedAssetPath = SessionState.GetString(AssetKey, string.Empty);
            _savedSelection = SessionState.GetString(SelectionKey, string.Empty);
            _savedSidebarTab = SessionState.GetString(SidebarTabKey, string.Empty);
            SessionState.EraseString(SidebarTabKey);

            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            _windowWasOpen = existing.Length > 0;
            if (_windowWasOpen)
            {
                _savedWindowPosition = existing[0].position;
                _hasSavedWindowPosition = true;
            }

            _cleanedUp = false;
            _registrySaved = false;

            _savedRoot = ActEditorSettings.Load().ActRootDirectory;
            _folder = "Assets/__ActSidebarTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
            Assert.That(ActEditorSettings.Load().TrySetRootDirectory(_folder, out var rootError), Is.True, rootError);

            _assetPath = _folder + "/InteractionRegression.asset";
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            var track = ActTrack.CreateDefault(1);
            var node = new ActTransformNode
            {
                id = "sidebar-rot",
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

            // Ticket 07：真实目标必须在当前活动专用 ACT 场景里（不再克隆工作场景对象）。
            _scope = ActPreviewSceneScope.Begin("__ActSidebarStage_");
            _scope.CreateWorkScene();
            var dedicated = _scope.CreateDedicatedScene();
            _source = new GameObject("ActSidebarTestSource");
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
                RestoreRegistry();
            }
            catch (Exception)
            {
                // 注册表恢复不应掩盖测试的真实断言。
            }

            try
            {
                if (_window != null)
                {
                    _window.Close();
                    _window = null;
                    _session = null;
                    _preview = null;
                    _sidebarModel = null;
                }
            }
            catch (Exception)
            {
                // 关窗尽力而为。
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

            try
            {
                var settings = ActEditorSettings.Load();
                settings.TrySetRootDirectory(_savedRoot, out _);
            }
            catch (Exception)
            {
                // 同上。
            }

            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            AssetDatabase.Refresh();

            if (_windowWasOpen)
            {
                try
                {
                    var reopened = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                    reopened.Show();
                    if (_hasSavedWindowPosition)
                    {
                        reopened.position = _savedWindowPosition;
                    }
                }
                catch (Exception)
                {
                    // 恢复原有窗口失败不应掩盖测试结果。
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        private static object ReadField(object target, string name)
        {
            Assert.That(target, Is.Not.Null, "ReadField(" + name + "): target is null");
            var type = target as Type ?? target.GetType();
            var field = type.GetField(name, Flags);
            Assert.That(field, Is.Not.Null, "field " + name + " not found on " + type.Name);
            return target is Type ? field.GetValue(null) : field.GetValue(target);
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

        /// <summary>向真实控件中心派发完整 down → move → up（真实 UI Toolkit 派发与 Clickable 路径）。</summary>
        private static void ClickElement(VisualElement target)
        {
            Assert.That(target, Is.Not.Null, "ClickElement: target is null");
            Assert.That(target.panel, Is.Not.Null, "ClickElement: target is not attached to a panel");
            Assert.That(target.worldBound.width, Is.GreaterThan(1f), "ClickElement: target has no width: " + target.name);
            Assert.That(target.worldBound.height, Is.GreaterThan(1f), "ClickElement: target has no height: " + target.name);
            var center = target.worldBound.center;
            SendDown(target, center.x, center.y);
            SendMove(target, center.x, center.y);
            SendUp(target, center.x, center.y);
        }

        private static VisualElement FindByName(VisualElement root, string name)
        {
            if (root == null)
            {
                return null;
            }

            var children = root.Children();
            for (var i = 0; i < children.Count(); i++)
            {
                var child = children.ElementAt(i);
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

        private static Label FindLabel(VisualElement root, string text)
        {
            if (root == null)
            {
                return null;
            }

            var children = root.Children();
            for (var i = 0; i < children.Count(); i++)
            {
                var child = children.ElementAt(i);
                var label = child as Label;
                if (label != null && label.text == text)
                {
                    return label;
                }

                var nested = FindLabel(child, text);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static string RectText(string label, VisualElement element)
        {
            if (element == null)
            {
                return label + "=null";
            }

            return label + "=" + element.worldBound + " layout=" + element.layout + " display=" + element.resolvedStyle.display;
        }

        private static void AssertWithin(VisualElement child, VisualElement parent, string what, float tolerance = 1.5f)
        {
            Assert.That(child.worldBound.yMin, Is.GreaterThanOrEqualTo(parent.worldBound.yMin - tolerance),
                what + " 顶边超出容器：" + RectText("child", child) + " parent=" + parent.worldBound);
            Assert.That(child.worldBound.yMax, Is.LessThanOrEqualTo(parent.worldBound.yMax + tolerance),
                what + " 底边超出容器：" + RectText("child", child) + " parent=" + parent.worldBound);
            Assert.That(child.worldBound.xMin, Is.GreaterThanOrEqualTo(parent.worldBound.xMin - tolerance),
                what + " 左边超出容器：" + RectText("child", child) + " parent=" + parent.worldBound);
            Assert.That(child.worldBound.xMax, Is.LessThanOrEqualTo(parent.worldBound.xMax + tolerance),
                what + " 右边超出容器：" + RectText("child", child) + " parent=" + parent.worldBound);
        }

        // ------------------------------------------------------------------ window preparation

        private IEnumerator PrepareWindowAndAsset(bool withPreviewState)
        {
            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            for (var i = 0; i < existing.Length; i++)
            {
                if (existing[i] != null)
                {
                    existing[i].Close();
                }
            }

            if (existing.Length > 0)
            {
                yield return WaitFrames(3);
            }

            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            EditorApplication.QueuePlayerLoopUpdate();

            var baseline = _window.position;
            _window.position = new Rect(baseline.x, baseline.y, Mathf.Max(baseline.width, 1283f), Mathf.Max(baseline.height, 780f));

            VisualElement root = null;
            VisualElement ruler = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                ruler = Ruler(_window);
                if (root != null && root.panel != null && ruler != null && ruler.panel != null &&
                    ruler.worldBound.width > 100f && ReadField(_window, "_sidebarModel") != null &&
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
            Assert.That(FindByName(root, "ActSidebarTabs"), Is.Not.Null, "左栏页签条未建立");

            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            _sidebarModel = (ActEditorSidebarModel)ReadField(_window, "_sidebarModel");
            Assert.That(_session, Is.Not.Null, "session 未建立");
            Assert.That(_preview, Is.Not.Null, "preview 未建立");
            Assert.That(_sidebarModel, Is.Not.Null, "sidebar model 未建立");

            if (!string.Equals(_session.RootDirectory, _folder, StringComparison.Ordinal))
            {
                Assert.That(_session.TrySetRootDirectory(_folder, out var rootError), Is.True, rootError);
                _sidebarModel.SetFileRootDirectoryDraft(_session.RootDirectory);
                var rootField = ReadField(_window, "_rootField") as TextField;
                if (rootField != null)
                {
                    rootField.SetValueWithoutNotify(_session.RootDirectory);
                }
            }

            PointerCaptureHelper.ReleasePointer(root.panel, PointerId);
            CancelTimelineGesture(_window);

            Assert.That(_session.Open(_assetPath), Is.True, "session.Open 测试 Act 失败：" + _assetPath);
            yield return WaitFrames(4);

            if (withPreviewState)
            {
                Assert.That(_preview.SetTarget(_source), Is.True, "预览目标选择失败：" + _preview.LastActionMessage);
                for (var i = 0; i < 180; i++)
                {
                    if (_preview.State == ActPreviewState.Idle && _preview.Target != null)
                    {
                        break;
                    }

                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }

                Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Idle), "选定源后应为 Idle：" + _preview.GateReason);
                Assert.That(_preview.Target, Is.SameAs(_source), "预览目标应为专用场景里的真实对象");
            }

            for (var i = 0; i < 120; i++)
            {
                var canvas = Canvas(_window);
                if (canvas != null && canvas.panel != null && canvas.worldBound.width >= 100f && canvas.worldBound.height > 20f)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        private Button FilesTab()
        {
            return FindByName(_window.rootVisualElement, "ActSidebarTab_ActFiles") as Button;
        }

        private Button NodesTab()
        {
            return FindByName(_window.rootVisualElement, "ActSidebarTab_NodeLibrary") as Button;
        }

        private void AssertTabSelected(Button button, bool expected, string because)
        {
            Assert.That(button, Is.Not.Null, because + "：页签按钮不存在");
            Assert.That(button.ClassListContains(SelectedTabClass), Is.EqualTo(expected),
                because + "：选中 class 与期望不符（" + button.name + "）");
            Assert.That(button.style.unityFontStyleAndWeight.value, Is.EqualTo(expected ? FontStyle.Bold : FontStyle.Normal),
                because + "：选中字重应符合状态");
            if (expected)
            {
                Assert.That(button.style.color.value, Is.EqualTo(Color.white), because + "：选中文字颜色应高亮");
            }
            else
            {
                Assert.That(button.style.color.value, Is.Not.EqualTo(Color.white), because + "：未选中文字颜色应弱化");
            }
        }

        private void AssertOnlyPanelVisible(ActSidebarTab expected)
        {
            var root = _window.rootVisualElement;
            var filePanel = FindByName(root, "ActFilePanel");
            var nodePanel = FindByName(root, "ActNodeLibrary");
            Assert.That(filePanel, Is.Not.Null, "缺少 ActFilePanel");
            Assert.That(nodePanel, Is.Not.Null, "缺少 ActNodeLibrary");
            var filesActive = expected == ActSidebarTab.ActFiles;
            Assert.That(filePanel.resolvedStyle.display, Is.EqualTo(filesActive ? DisplayStyle.Flex : DisplayStyle.None),
                "ActFilePanel 可见性与活动页签不符");
            Assert.That(nodePanel.resolvedStyle.display, Is.EqualTo(filesActive ? DisplayStyle.None : DisplayStyle.Flex),
                "ActNodeLibrary 可见性与活动页签不符");
            Assert.That(filePanel.style.display.value, Is.EqualTo(filesActive ? DisplayStyle.Flex : DisplayStyle.None));
            Assert.That(nodePanel.style.display.value, Is.EqualTo(filesActive ? DisplayStyle.None : DisplayStyle.Flex));
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(expected), "模型活动页签与可见面板不符");
            Assert.That(FilesTab().text, Is.EqualTo(ActSidebarTabs.ActFilesLabel));
            Assert.That(NodesTab().text, Is.EqualTo(ActSidebarTabs.NodeLibraryLabel));
            AssertTabSelected(FilesTab(), filesActive, "ACT 文件页签");
            AssertTabSelected(NodesTab(), !filesActive, "节点库页签");
        }

        private int FileRowCount()
        {
            var scroll = (ScrollView)ReadField(_window, "_listScroll");
            return scroll.contentContainer.Children().Count(c => c.name.StartsWith("ActFileRow_", StringComparison.Ordinal));
        }

        private int NodeRowCount()
        {
            var scroll = (ScrollView)ReadField(_window, "_nodeListScroll");
            return scroll.contentContainer.Children().Count(c => c.name.StartsWith("ActNodeRow_", StringComparison.Ordinal));
        }

        private string RunActSnapshot()
        {
            var asset = _session == null ? null : _session.CurrentAsset;
            var selection = ReadField(_window, "_selection") as ICollection;
            return "asset=" + (_session == null ? "null" : _session.CurrentAssetPath) +
                   "|assetId=" + (asset == null ? 0 : asset.GetInstanceID()) +
                   "|selection=" + (selection == null ? -1 : selection.Count) +
                   "|track=" + ReadField(_window, "_selectedTrack") +
                   "|node=" + ReadField(_window, "_selectedNode") +
                   "|playhead=" + ((float)ReadField(_window, "_playheadTime")).ToString("0.000") +
                   "|preview=" + (_preview == null ? "null" : _preview.State + "@" + _preview.Time.ToString("0.000")) +
                   "|dirty=" + (asset != null && EditorUtility.IsDirty(asset));
        }

        private void AssertWorkspaceUnchanged(string before, string context)
        {
            var after = RunActSnapshot();
            Assert.That(after, Is.EqualTo(before), context + "：切页签不得改变当前 Act、时间轴选择、播放头或预览状态");
        }

        // ------------------------------------------------------------------ 1. real pointer clicks

        [UnityTest]
        public IEnumerator TabClicks_RealPointerEvents_OnlySwitchVisibility_AndPreserveWorkspaceState()
        {
            yield return PrepareWindowAndAsset(true);

            var root = _window.rootVisualElement;
            var filesTab = FilesTab();
            var nodesTab = NodesTab();
            Assert.That(filesTab, Is.InstanceOf<Button>(), "ACT 文件页签应为 UI Toolkit 原生 Button");
            Assert.That(nodesTab, Is.InstanceOf<Button>(), "节点库页签应为 UI Toolkit 原生 Button");
            Assert.That(filesTab.text, Is.EqualTo("ACT 文件"));
            Assert.That(nodesTab.text, Is.EqualTo("节点库"));
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(string.Empty),
                "无会话记录时构造模型不应回写 SessionState");
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            // -- 建立工作上下文：预览中、播放头 1.0 s、时间轴选中节点。
            var ruler = Ruler(_window);
            var canvas = Canvas(_window);
            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            var rulerY = ruler.worldBound.y + ruler.worldBound.height * 0.5f;
            SendDown(ruler, ruler.worldBound.x + 1.0f * pps, rulerY);
            SendUp(root, ruler.worldBound.x + 1.0f * pps, rulerY);
            yield return WaitFrames(2);

            var rowCenterY = canvas.worldBound.y + ActTimelineLayout.RowHeight * 0.5f;
            SendDown(canvas, canvas.worldBound.x + 0.5f * pps, rowCenterY);
            SendUp(root, canvas.worldBound.x + 0.5f * pps, rowCenterY);
            yield return WaitFrames(2);

            Assert.That(_preview.State, Is.EqualTo(ActPreviewState.Paused), "测试前提：预览应暂停在擦洗时刻");
            Assert.That(_preview.Time, Is.EqualTo(1.0f).Within(0.011f), "测试前提：预览时间应为 1.0 s");
            Assert.That((float)ReadField(_window, "_playheadTime"), Is.EqualTo(1.0f).Within(0.011f));
            Assert.That(((ICollection)ReadField(_window, "_selection")).Count, Is.EqualTo(1), "测试前提：应选中节点");

            var workspaceBefore = RunActSnapshot();
            var asset = _session.CurrentAsset;
            var jsonBefore = EditorJsonUtility.ToJson(asset);
            var undoGroupBefore = Undo.GetCurrentGroup();
            var fileRowsBefore = FileRowCount();
            var assetFilesBefore = Directory.GetFiles(Path.Combine(ProjectRoot(), _folder), "*.asset", SearchOption.TopDirectoryOnly).Length;

            // -- 真实指针点击「节点库」：down 之后还未切换（Clickable 在 up 激活），up 后切换可见性与选中样式。
            var nodeCenter = nodesTab.worldBound.center;
            SendDown(nodesTab, nodeCenter.x, nodeCenter.y);
            yield return WaitFrames(1);
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles), "仅 pointer down 不应提前切换页签");
            SendUp(nodesTab, nodeCenter.x, nodeCenter.y);
            yield return WaitFrames(4);

            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.NodeLibraryToken),
                "切换后 SessionState 应只记录活动页签 token");
            AssertWorkspaceUnchanged(workspaceBefore, "ACT 文件 → 节点库");
            Assert.That(EditorJsonUtility.ToJson(_session.CurrentAsset), Is.EqualTo(jsonBefore), "切页签不得修改 Act 数据");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "切页签不应登记 Undo 操作");
            Assert.That(FileRowCount(), Is.EqualTo(fileRowsBefore), "切页签不应重建/清空文件列表或触发文件操作");
            Assert.That(Directory.GetFiles(Path.Combine(ProjectRoot(), _folder), "*.asset", SearchOption.TopDirectoryOnly).Length,
                Is.EqualTo(assetFilesBefore), "切页签不应创建/删除 Act 文件");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "点击页签后不得残留指针捕获");
            Assert.That(IsGestureBusy(_window), Is.False, "点击页签后不得残留时间轴手势");
            Assert.That(ReadBool(_window, "_dragActive"), Is.False);
            Assert.That(ReadBool(_window, "_dragCandidate"), Is.False);
            Assert.That(FindByName(root, "ActLibraryDragGhost"), Is.Null);

            // -- 点回「ACT 文件」：恢复文件面板并触发一次文件列表重建（新行为允许刷新隐藏期间数据）。
            var fileCenter = filesTab.worldBound.center;
            SendDown(filesTab, fileCenter.x, fileCenter.y);
            SendUp(filesTab, fileCenter.x, fileCenter.y);
            yield return WaitFrames(5);
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.ActFilesToken));
            AssertWorkspaceUnchanged(workspaceBefore, "节点库 → ACT 文件");

            // -- 重复点击当前页签：幂等无操作，不重建列表（行对象保持同一引用）、不写会话、不改状态。
            var rowBeforeRepeat = ((ScrollView)ReadField(_window, "_listScroll")).contentContainer.Children()
                .FirstOrDefault(c => c.name.StartsWith("ActFileRow_", StringComparison.Ordinal));
            Assert.That(rowBeforeRepeat, Is.Not.Null, "文件列表应有行");
            ClickElement(filesTab);
            yield return WaitFrames(3);
            var rowAfterRepeat = ((ScrollView)ReadField(_window, "_listScroll")).contentContainer.Children()
                .FirstOrDefault(c => c.name.StartsWith("ActFileRow_", StringComparison.Ordinal));
            Assert.That(rowAfterRepeat, Is.SameAs(rowBeforeRepeat), "重复点击当前页签应幂等，不应重建列表");
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.ActFilesToken));
            AssertWorkspaceUnchanged(workspaceBefore, "重复点击 ACT 文件");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False);
            Assert.That(IsGestureBusy(_window), Is.False);

            // -- 再切到节点库并立即点回：反复切换仍正确切回且状态不被触碰。
            ClickElement(nodesTab);
            yield return WaitFrames(3);
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            AssertWorkspaceUnchanged(workspaceBefore, "再次切到节点库");
            ClickElement(nodesTab);
            yield return WaitFrames(2);
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            ClickElement(filesTab);
            yield return WaitFrames(3);
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
            AssertWorkspaceUnchanged(workspaceBefore, "反复切换后");
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undoGroupBefore), "反复切页签不应登记 Undo 操作");
            Assert.That(EditorJsonUtility.ToJson(_session.CurrentAsset), Is.EqualTo(jsonBefore), "反复切页签不得修改 Act 数据");
        }

        // ------------------------------------------------------------------ 2. layout

        [UnityTest]
        public IEnumerator Layout_VisiblePanelFillsLeftColumn_AndMinimumWindowKeepsControlsUsableWithInternalScroll()
        {
            yield return PrepareWindowAndAsset(false);

            var root = _window.rootVisualElement;
            var leftColumn = FindByName(root, "ActLeftColumn");
            var tabBar = FindByName(root, "ActSidebarTabs");
            var sidebarScroll = FindByName(root, "ActSidebarScroll") as ScrollView;
            var filePanel = FindByName(root, "ActFilePanel");
            var nodePanel = FindByName(root, "ActNodeLibrary");
            Assert.That(leftColumn, Is.Not.Null);
            Assert.That(tabBar, Is.Not.Null);
            Assert.That(sidebarScroll, Is.Not.Null, "左栏内部应有可纵向滚动的内容视口 ActSidebarScroll");
            Assert.That(filePanel, Is.Not.Null);
            Assert.That(nodePanel, Is.Not.Null);

            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
            Assert.That(tabBar.worldBound.yMax, Is.LessThanOrEqualTo(filePanel.worldBound.yMin + 1.5f), "页签条应在可见功能栏上方");
            Assert.That(sidebarScroll.worldBound.yMax, Is.EqualTo(leftColumn.worldBound.yMax).Within(1.5f),
                "内容滚动视口应占满页签下方左栏剩余高度");
            Assert.That(filePanel.worldBound.yMax, Is.EqualTo(sidebarScroll.worldBound.yMax).Within(1.5f),
                "高窗口下 ACT 文件面板底边应铺满页签下方左栏（可见栏占满可用高度）");
            AssertWithin(filePanel, leftColumn, "ACT 文件面板在左栏内");
            Assert.That(filePanel.worldBound.height, Is.GreaterThan(400f), "高窗口下 ACT 文件面板应占满左栏可用高度");
            Assert.That(nodePanel.worldBound.height, Is.LessThan(2f), "隐藏的节点库不应占据纵向空间");

            // -- 切到节点库：同一布局约束同样成立。
            ClickElement(NodesTab());
            yield return WaitFrames(4);
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            Assert.That(nodePanel.worldBound.yMin, Is.GreaterThanOrEqualTo(tabBar.worldBound.yMax - 1f), "节点库应在页签下方");
            Assert.That(nodePanel.worldBound.yMax, Is.EqualTo(sidebarScroll.worldBound.yMax).Within(1.5f),
                "节点库面板底边应铺满页签下方左栏");
            Assert.That(filePanel.worldBound.height, Is.LessThan(2f), "隐藏的 ACT 文件面板不应占据纵向空间");
            AssertWithin(nodePanel, leftColumn, "节点库面板在左栏内");

            ClickElement(FilesTab());
            yield return WaitFrames(4);
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            // 用真实点击文件行产生一条反馈文案，让底部反馈行有内容可量高度（空 Label 的自然高度为 0）。
            var firstFileRow = FindByName(root, "ActFileRow_InteractionRegression");
            Assert.That(firstFileRow, Is.Not.Null, "应找到当前测试 Act 的列表行");
            ClickElement(firstFileRow);
            yield return WaitFrames(4);
            var feedbackProbe = FindByName(root, "ActFeedbackLabel") as Label;
            Assert.That(feedbackProbe, Is.Not.Null);
            Assert.That(feedbackProbe.text, Does.StartWith("已打开"), "点击文件行应显示真实反馈文案");

            // -- 记录宽松高度下各控件的自然高度。
            var fileControls = new[]
            {
                "ActRootField", "ActApplyRootButton", "ActSearchField", "ActCreateButton",
                "ActDuplicateButton", "ActRenameButton", "ActDeleteButton", "ActPingButton", "ActFeedbackLabel"
            };
            var naturalFile = new Dictionary<string, float>();
            for (var i = 0; i < fileControls.Length; i++)
            {
                var control = FindByName(root, fileControls[i]);
                Assert.That(control, Is.Not.Null, "找不到控件 " + fileControls[i]);
                naturalFile[fileControls[i]] = control.layout.height;
                Assert.That(naturalFile[fileControls[i]], Is.GreaterThan(11f), "宽松高度下 " + fileControls[i] + " 应有可用高度");
            }

            var nodeControls = new[] { "ActNodeSearchField", "ActNodeCountLabel" };
            var naturalNode = new Dictionary<string, float>();
            ClickElement(NodesTab());
            yield return WaitFrames(4);
            for (var i = 0; i < nodeControls.Length; i++)
            {
                var control = FindByName(root, nodeControls[i]);
                Assert.That(control, Is.Not.Null, "找不到控件 " + nodeControls[i]);
                naturalNode[nodeControls[i]] = control.layout.height;
                Assert.That(naturalNode[nodeControls[i]], Is.GreaterThan(11f), "宽松高度下 " + nodeControls[i] + " 应有可用高度");
            }

            ClickElement(FilesTab());
            yield return WaitFrames(4);
            var original = _window.position;

            // -- 最小窗口 1080×620：页签完整留在窗口内，控件保持自然高度；空间不足由左栏内部滚动承担。
            _window.position = new Rect(original.x, original.y, 1080f, 620f);
            yield return WaitFrames(10);
            Assert.That(_window.position.height, Is.LessThanOrEqualTo(620.5f), "测试前提：窗口确实缩到了最小高度");
            Assert.That(_window.position.width, Is.LessThanOrEqualTo(1080.5f), "测试前提：窗口确实缩到了最小宽度");

            var filesTab = FilesTab();
            var nodesTab = NodesTab();
            AssertWithin(filesTab, root, "最小窗口下 ACT 文件页签");
            AssertWithin(nodesTab, root, "最小窗口下节点库页签");
            Assert.That(filesTab.worldBound.height, Is.GreaterThan(24f), "最小窗口下页签不得被压缩");
            Assert.That(nodesTab.worldBound.height, Is.GreaterThan(24f), "最小窗口下页签不得被压缩");
            Assert.That(tabBar.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下页签条应在窗口内");
            Assert.That(sidebarScroll.worldBound.yMax, Is.EqualTo(leftColumn.worldBound.yMax).Within(1.5f));
            Assert.That(sidebarScroll.contentContainer.layout.height, Is.GreaterThan(sidebarScroll.contentViewport.layout.height + 1f),
                "最小窗口下左栏内容应高于视口并可内部纵向滚动（content=" + sidebarScroll.contentContainer.layout +
                " viewport=" + sidebarScroll.contentViewport.layout + "）");

            for (var i = 0; i < fileControls.Length; i++)
            {
                var name = fileControls[i];
                var control = FindByName(root, name);
                Assert.That(control.layout.height, Is.GreaterThanOrEqualTo(naturalFile[name] * 0.9f - 0.01f),
                    "最小窗口下 " + name + " 被压扁（height=" + control.layout.height + "，自然高度=" + naturalFile[name] + "）");
                Assert.That(control.worldBound.height, Is.GreaterThanOrEqualTo(naturalFile[name] * 0.9f - 0.01f),
                    "最小窗口下 " + name + " 的 worldBound 高度被压扁");
            }

            // 页签、标题、根目录输入框、搜索框与操作按钮在滚动顶部即可用（位于窗口内，不被裁切）。
            var fileHeading = FindLabel(filePanel, "ACT 文件");
            Assert.That(fileHeading, Is.Not.Null, "ACT 文件面板内应有「ACT 文件」标题");
            Assert.That(fileHeading.layout.height, Is.GreaterThanOrEqualTo(10f), "最小窗口下 ACT 文件标题不得被压扁");
            Assert.That(fileHeading.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下 ACT 文件标题不得被裁掉");
            Assert.That(FindByName(root, "ActRootField").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下根目录输入框不得被裁掉");
            Assert.That(FindByName(root, "ActSearchField").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下搜索框不得被裁掉");
            Assert.That(FindByName(root, "ActSearchField").worldBound.width, Is.GreaterThan(120f), "最小窗口下搜索框应保持可用宽度");
            Assert.That(FindByName(root, "ActCreateButton").worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下操作按钮应可到达");
            Assert.That(FindByName(root, "ActCreateButton").layout.height, Is.GreaterThanOrEqualTo(14f), "最小窗口下「新建」按钮仍应保持可用高度");

            // 滚轮在可见栏内部滚动；滚到底可到达反馈行且仍在视口内。
            sidebarScroll.scrollOffset = Vector2.zero;
            yield return WaitFrames(2);
            var wheelTarget = FindByName(root, "ActFileList");
            var wheelEvent = new WheelEvent();
            typeof(WheelEvent).GetProperty("delta", Flags).SetValue(wheelEvent, new Vector3(0f, 1f, 0f));
            typeof(WheelEvent).GetProperty("mousePosition", Flags).SetValue(wheelEvent,
                new Vector2(wheelTarget.worldBound.center.x, wheelTarget.worldBound.center.y));
            wheelTarget.SendEvent(wheelEvent);
            yield return WaitFrames(3);
            Assert.That(sidebarScroll.scrollOffset.y, Is.GreaterThan(0.5f),
                "最小窗口下在可见栏内滚轮应滚动左栏内容（实际 offset=" + sidebarScroll.scrollOffset + "）");

            sidebarScroll.scrollOffset = new Vector2(0f, 100000f);
            yield return WaitFrames(5);
            Assert.That(sidebarScroll.scrollOffset.y, Is.GreaterThan(1f), "左栏内容应可纵向滚动到底部");
            var feedback = FindByName(root, "ActFeedbackLabel");
            Assert.That(feedback.worldBound.yMax, Is.LessThanOrEqualTo(sidebarScroll.contentViewport.worldBound.yMax + 1f),
                "滚动到底后 ACT 文件反馈文字应位于视口内（可到达、不被裁掉）");
            Assert.That(FindByName(root, "ActCreateButton").layout.height, Is.GreaterThanOrEqualTo(14f),
                "滚动后操作按钮仍保持可用高度");
            sidebarScroll.scrollOffset = Vector2.zero;
            yield return WaitFrames(3);

            // -- 最小窗口切到节点库：分类页签、搜索框、节点列表仍可用，列表自身也可滚动。
            ClickElement(nodesTab);
            yield return WaitFrames(5);
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            for (var i = 0; i < nodeControls.Length; i++)
            {
                var name = nodeControls[i];
                var control = FindByName(root, name);
                Assert.That(control.layout.height, Is.GreaterThanOrEqualTo(naturalNode[name] * 0.9f - 0.01f),
                    "最小窗口下 " + name + " 被压扁");
            }

            var nodeSearch = FindByName(root, "ActNodeSearchField");
            Assert.That(nodeSearch.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下节点库搜索框不得被裁掉");
            var nodeHeading = FindLabel(nodePanel, "节点库");
            Assert.That(nodeHeading, Is.Not.Null, "节点库面板内应有「节点库」标题");
            Assert.That(nodeHeading.layout.height, Is.GreaterThanOrEqualTo(10f), "最小窗口下节点库标题不得被压扁");
            Assert.That(nodeHeading.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下节点库标题不得被裁掉");
            var allCategoryTab = FindByName(root, "ActNodeTab_All");
            Assert.That(allCategoryTab, Is.Not.Null, "节点库分类页签应存在");
            Assert.That(allCategoryTab.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax), "最小窗口下分类页签不得被裁掉");
            var nodeList = FindByName(root, "ActNodeList") as ScrollView;
            Assert.That(nodeList, Is.Not.Null);
            Assert.That(nodeList.worldBound.height, Is.GreaterThan(80f), "最小窗口下节点列表应有可用高度");
            Assert.That(nodeList.worldBound.yMax, Is.LessThanOrEqualTo(sidebarScroll.contentViewport.worldBound.yMax + 40f),
                "最小窗口下节点列表应在左栏滚动内容内");
            Assert.That(nodeList.contentContainer.layout.height, Is.GreaterThan(nodeList.contentViewport.layout.height + 1f),
                "当前 17 个节点的列表内容应超过视口并可滚动");
            nodeList.scrollOffset = new Vector2(0f, 60f);
            yield return WaitFrames(3);
            Assert.That(nodeList.scrollOffset.y, Is.GreaterThan(10f), "节点列表自身应可纵向滚动");

            _window.position = original;
            yield return WaitFrames(8);
            Assert.That(IsGestureBusy(_window), Is.False, "缩放窗口不应留下时间轴手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "缩放窗口不应留下指针捕获");
        }

        // ------------------------------------------------------------------ 3. per-tab window-local state

        private void CreateExtraActAssets(int startIndex, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var asset = ActAsset.CreateNew();
                asset.tracks.Clear();
                asset.tracks.Add(ActTrack.CreateDefault(1));
                AssetDatabase.CreateAsset(asset, _folder + "/InteractionRegressionExtra" + (startIndex + i).ToString("00") + ".asset");
            }

            AssetDatabase.SaveAssets();
            ActCatalog.NotifyAssetDatabaseChanged();
        }

        private static void SetSearchValue(ToolbarSearchField field, string value)
        {
            Assert.That(field, Is.Not.Null, "search field is null");
            field.value = value;
        }

        private IEnumerator SwitchToNodeTabAndWait()
        {
            ClickElement(NodesTab());
            yield return WaitFrames(4);
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
        }

        private IEnumerator SwitchToFileTabAndWait()
        {
            ClickElement(FilesTab());
            yield return WaitFrames(4);
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
        }

        [UnityTest]
        public IEnumerator SwitchingTabs_PreservesFileSearchScroll_NodeSearchCategoryAndScroll()
        {
            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;

            CreateExtraActAssets(0, 22);
            yield return WaitFrames(4);

            var searchField = (ToolbarSearchField)ReadField(_window, "_searchField");
            SetSearchValue(searchField, "Regression");
            yield return WaitFrames(3);
            Assert.That(FileRowCount(), Is.EqualTo(23), "搜索“Regression”应匹配基础资产 + 22 个新增资产");
            Assert.That(searchField.value, Is.EqualTo("Regression"));
            Assert.That(_sidebarModel.FileTab.SearchText, Is.EqualTo("Regression"), "文件搜索词应由窗口模型持有");

            var listScroll = (ScrollView)ReadField(_window, "_listScroll");
            Assert.That(listScroll.contentContainer.layout.height, Is.GreaterThan(listScroll.contentViewport.layout.height + 1f),
                "文件列表内容应超过视口并可滚动");
            listScroll.scrollOffset = new Vector2(0f, 180f);
            yield return WaitFrames(4);
            var fileScroll = listScroll.scrollOffset.y;
            Assert.That(fileScroll, Is.GreaterThan(30f), "测试前提：ACT 文件列表应实际滚动（offset=" + fileScroll + "）");

            yield return SwitchToNodeTabAndWait();
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty), "节点库初始搜索词为空");
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.Null, "节点库初始分类为全部");
            Assert.That(_sidebarModel.NodeLibraryTab.Scroll.Y, Is.EqualTo(0f));

            // 模拟当前节点注册表变化（17 个条目都成为「示例」分类）后，再点「示例」分类并输入搜索词：
            // 分类 + 搜索 AND 过滤后的 17 条结果足以让节点结果列表滚动。
            FillRegistryWithSampleCategory();
            var sampleTab = FindByName(root, "ActNodeTab_示例") as Button;
            Assert.That(sampleTab, Is.Not.Null, "应有「示例」分类页签");
            ClickElement(sampleTab);
            yield return WaitFrames(4);
            var nodeSearch = (ToolbarSearchField)ReadField(_window, "_nodeSearchField");
            SetSearchValue(nodeSearch, "示例");
            yield return WaitFrames(3);
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"), "点击分类后模型分类应为「示例」");
            Assert.That(nodeSearch.value, Is.EqualTo("示例"));
            var expectedSampleRows = NodeRowCount();
            Assert.That(expectedSampleRows, Is.EqualTo(17), "测试前提：注册表变化后「示例」分类应有 17 个结果");
            Assert.That(expectedSampleRows, Is.EqualTo(CountSampleCategoryNodes()),
                "搜索 + 分类 AND 过滤后应列出当前注册表中全部「示例」条目");

            var nodeListScroll = (ScrollView)ReadField(_window, "_nodeListScroll");
            Assert.That(nodeListScroll.contentContainer.layout.height, Is.GreaterThan(nodeListScroll.contentViewport.layout.height + 1f),
                "节点结果内容应超过视口并可滚动");
            nodeListScroll.scrollOffset = new Vector2(0f, 140f);
            yield return WaitFrames(4);
            var nodeScroll = nodeListScroll.scrollOffset.y;
            Assert.That(nodeScroll, Is.GreaterThan(30f), "测试前提：节点库结果应实际滚动（offset=" + nodeScroll + "）");
            Assert.That(nodeSearch.value, Is.EqualTo("示例"));

            // -- 切回 ACT 文件：搜索词、行数与滚动位置原样保留。
            yield return SwitchToFileTabAndWait();
            yield return WaitFrames(3);
            Assert.That(searchField.value, Is.EqualTo("Regression"), "切回 ACT 文件后搜索词应保留");
            Assert.That(_sidebarModel.FileTab.SearchText, Is.EqualTo("Regression"));
            Assert.That(FileRowCount(), Is.EqualTo(23), "切回 ACT 文件后按搜索词过滤的结果数应保留");
            Assert.That(listScroll.scrollOffset.y, Is.EqualTo(fileScroll).Within(3f),
                "切回 ACT 文件后列表滚动位置应保留（实际=" + listScroll.scrollOffset + "，期望=" + fileScroll + "）");

            // -- 再切到节点库：搜索、分类与滚动同样原样保留。
            yield return SwitchToNodeTabAndWait();
            yield return WaitFrames(3);
            Assert.That(nodeSearch.value, Is.EqualTo("示例"), "切回节点库后搜索词应保留");
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo("示例"));
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"), "切回节点库后分类应保留");
            Assert.That(NodeRowCount(), Is.EqualTo(expectedSampleRows), "切回节点库后结果数/筛选应保留");
            Assert.That(FindByName(root, "ActNodeTab_示例").style.backgroundColor.value, Is.EqualTo(CategorySelectedColor),
                "选中分类样式应对应「示例」");
            Assert.That(FindByName(root, "ActNodeTab_All").style.backgroundColor.value, Is.EqualTo(CategoryIdleColor),
                "未选中的「全部」分类不应显示选中样式");
            Assert.That(nodeListScroll.scrollOffset.y, Is.EqualTo(nodeScroll).Within(3f),
                "切回节点库后结果滚动位置应保留（实际=" + nodeListScroll.scrollOffset + "，期望=" + nodeScroll + "）");

            // -- 再往返一次（幂等）：两边的本地状态继续保留，活动页签 token 只在真实切换时写入。
            yield return SwitchToFileTabAndWait();
            Assert.That(FileRowCount(), Is.EqualTo(23));
            Assert.That(listScroll.scrollOffset.y, Is.EqualTo(fileScroll).Within(3f));
            yield return SwitchToNodeTabAndWait();
            Assert.That(nodeSearch.value, Is.EqualTo("示例"));
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"));
            Assert.That(NodeRowCount(), Is.EqualTo(expectedSampleRows));
            Assert.That(nodeListScroll.scrollOffset.y, Is.EqualTo(nodeScroll).Within(3f));
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.NodeLibraryToken));
        }

        private int CountSampleCategoryNodes()
        {
            return ActNodeRegistry.Search("示例", "示例").Count();
        }

        // ------------------------------------------------------------------ 4. session vs window lifetime

        [UnityTest]
        public IEnumerator SessionAndWindowLifetime_RestoresOnlyActiveTab_ResetsWindowLocalState()
        {
            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles), "无会话记录默认 ACT 文件");
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            // 在第一个窗口实例里留下两边的局部状态，然后把活动页签切到节点库（会话持久值）。
            var searchField = (ToolbarSearchField)ReadField(_window, "_searchField");
            SetSearchValue(searchField, "Regression");
            yield return WaitFrames(3);

            yield return SwitchToNodeTabAndWait();
            var nodeSearch = (ToolbarSearchField)ReadField(_window, "_nodeSearchField");
            SetSearchValue(nodeSearch, "示例");
            ClickElement(FindByName(root, "ActNodeTab_示例"));
            yield return WaitFrames(4);
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"));
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.NodeLibraryToken));

            var firstWindow = _window;
            firstWindow.Close();
            _window = null;
            _session = null;
            _preview = null;
            _sidebarModel = null;
            yield return WaitFrames(4);

            // 新窗口对象：活动页签经 SessionState 恢复为节点库；两个页签的搜索/分类/滚动回到初值。
            yield return ReopenWindowAndWait();
            Assert.That(_window, Is.Not.SameAs(firstWindow), "重开窗口应得到新的窗口实例");
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary), "重开后应恢复上次活动页签");
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.NodeLibraryToken));
            var reopenedNodeSearch = (ToolbarSearchField)ReadField(_window, "_nodeSearchField");
            var reopenedFileSearch = (ToolbarSearchField)ReadField(_window, "_searchField");
            Assert.That(reopenedNodeSearch.value, Is.EqualTo(string.Empty), "新窗口实例的节点库搜索词应为初值");
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.Null, "新窗口实例的节点库分类应回到全部");
            Assert.That(_sidebarModel.NodeLibraryTab.Scroll.Y, Is.EqualTo(0f), "新窗口实例的节点库滚动应为 0");
            Assert.That(((ScrollView)ReadField(_window, "_nodeListScroll")).scrollOffset.y, Is.EqualTo(0f).Within(0.5f));
            Assert.That(FindByName(_window.rootVisualElement, "ActNodeTab_All").style.backgroundColor.value,
                Is.EqualTo(CategorySelectedColor), "新窗口实例应回到「全部」分类选中样式");
            Assert.That(FindByName(_window.rootVisualElement, "ActNodeTab_示例").style.backgroundColor.value,
                Is.EqualTo(CategoryIdleColor), "新窗口实例不应保留上一实例的「示例」分类选中样式");
            Assert.That(reopenedFileSearch.value, Is.EqualTo(string.Empty), "新窗口实例的 ACT 文件搜索词应为初值");
            Assert.That(_sidebarModel.FileTab.SearchText, Is.EqualTo(string.Empty));
            Assert.That(_sidebarModel.FileTab.Scroll.Y, Is.EqualTo(0f));
            Assert.That(_sidebarModel.FileTab.RootDirectoryDraft, Is.EqualTo(_session.RootDirectory),
                "根目录草稿初值应为新窗口当前有效扫描根目录");
            Assert.That(((TextField)ReadField(_window, "_rootField")).value, Is.EqualTo(_session.RootDirectory));

            // 再切回 ACT 文件并重开：此时会话值为 ActFiles，新窗口应恢复 ACT 文件。
            ClickElement(FilesTab());
            yield return WaitFrames(4);
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.ActFilesToken));
            var secondWindow = _window;
            secondWindow.Close();
            _window = null;
            _session = null;
            _preview = null;
            _sidebarModel = null;
            yield return WaitFrames(4);
            yield return ReopenWindowAndWait();
            Assert.That(_window, Is.Not.SameAs(secondWindow));
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles), "重开应恢复 ACT 文件页签");
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            // 非法/损坏的会话值回退默认 ACT 文件（窗口级验证）。
            _window.Close();
            _window = null;
            _session = null;
            _preview = null;
            _sidebarModel = null;
            yield return WaitFrames(3);
            SessionState.SetString(SidebarTabKey, "NotATab");
            yield return ReopenWindowAndWait();
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles), "损坏的会话值应回退 ACT 文件");
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);
        }

        private IEnumerator ReopenWindowAndWait()
        {
            _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
            _window.Show();
            _window.ShowTab();
            var pos = _window.position;
            _window.position = new Rect(pos.x, pos.y, Mathf.Max(pos.width, 1283f), Mathf.Max(pos.height, 780f));
            VisualElement root = null;
            for (var i = 0; i < 300; i++)
            {
                _window = EditorWindow.GetWindow<ActEditorWindow>("Act Editor");
                root = _window.rootVisualElement;
                if (root != null && root.panel != null && ReadField(_window, "_sidebarModel") != null &&
                    FindByName(root, "ActSidebarTabs") != null && Ruler(_window) != null &&
                    Ruler(_window).worldBound.width > 100f)
                {
                    break;
                }

                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }

            Assert.That(root, Is.Not.Null);
            Assert.That(root.panel, Is.Not.Null, "重开窗口的 UI 未挂到面板");
            _session = (ActEditorSession)ReadField(_window, "_session");
            _preview = (ActPreviewController)ReadField(_window, "_preview");
            _sidebarModel = (ActEditorSidebarModel)ReadField(_window, "_sidebarModel");
            Assert.That(_session, Is.Not.Null);
            Assert.That(_sidebarModel, Is.Not.Null);

            var existing = Resources.FindObjectsOfTypeAll<ActEditorWindow>();
            Assert.That(existing.Length, Is.GreaterThanOrEqualTo(1), "重开后应存在 ActEditorWindow 实例");
            yield return WaitFrames(6);
        }

        // ------------------------------------------------------------------ 5. hidden-tab data changes

        private void SaveRegistry()
        {
            if (_registrySaved)
            {
                return;
            }

            var type = typeof(ActNodeRegistry);
            // ActNodeRegistry.All/Search 读取的是同一个 Entries 数组引用（JIT 内联只读静态字段），
            // 所以测试中的“注册表变化”必须原地改写该数组元素，而不是替换字段引用。
            _savedRegistryEntries = (Array)((Array)type.GetField("Entries", StaticFlags).GetValue(null)).Clone();
            _savedRegistryCategories = (IReadOnlyList<string>)type.GetField("<Categories>k__BackingField", StaticFlags).GetValue(null);
            _registrySaved = true;
        }

        private void RestoreRegistry()
        {
            if (!_registrySaved)
            {
                return;
            }

            var type = typeof(ActNodeRegistry);
            var entries = (Array)type.GetField("Entries", StaticFlags).GetValue(null);
            Assert.That(entries.Length, Is.EqualTo(_savedRegistryEntries.Length), "注册表条目数组长度应保持不变（原地恢复前提）");
            for (var i = 0; i < entries.Length; i++)
            {
                entries.SetValue(_savedRegistryEntries.GetValue(i), i);
            }

            type.GetField("<Categories>k__BackingField", StaticFlags).SetValue(null, _savedRegistryCategories);
            _registrySaved = false;
        }

        /// <summary>
        /// 模拟隐藏期间的注册表变化：把当前 17 个条目全部换成「示例」分类的条目并只保留该分类（页面刷新应看到 17 条）。
        /// 通过原地改写 Entries 数组元素实现，不改产品代码、不新增节点类型。
        /// </summary>
        private void FillRegistryWithSampleCategory()
        {
            SaveRegistry();
            var type = typeof(ActNodeRegistry);
            var entries = (Array)type.GetField("Entries", StaticFlags).GetValue(null);
            object sample = null;
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries.GetValue(i);
                if (sample == null && string.Equals((string)entry.GetType().GetProperty("Category").GetValue(entry, null), "示例", StringComparison.Ordinal))
                {
                    sample = entry;
                }
            }

            Assert.That(sample, Is.Not.Null, "注册表中应存在「示例」分类节点");
            for (var i = 0; i < entries.Length; i++)
            {
                entries.SetValue(sample, i);
            }

            type.GetField("<Categories>k__BackingField", StaticFlags).SetValue(null, Array.AsReadOnly(new[] { "示例" }));
            Assert.That(ActNodeRegistry.All.Count, Is.EqualTo(17), "测试前提：注册表应仍为 17 个条目");
            Assert.That(ActNodeRegistry.Categories.Count, Is.EqualTo(1), "测试前提：注册表分类应只剩「示例」");
        }

        [UnityTest]
        public IEnumerator HiddenTabDataChanges_RefreshOnReturn_WithFilterAndScrollPreserved()
        {
            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;

            CreateExtraActAssets(0, 22);
            yield return WaitFrames(4);
            var searchField = (ToolbarSearchField)ReadField(_window, "_searchField");
            SetSearchValue(searchField, "Regression");
            yield return WaitFrames(3);
            Assert.That(FileRowCount(), Is.EqualTo(23));
            var listScroll = (ScrollView)ReadField(_window, "_listScroll");
            listScroll.scrollOffset = new Vector2(0f, 160f);
            yield return WaitFrames(4);
            var fileScroll = listScroll.scrollOffset.y;
            Assert.That(fileScroll, Is.GreaterThan(30f));

            // 节点库：注册表先变为 17 个「示例」条目，设置搜索 + 分类 + 滚动，然后切到 ACT 文件（节点库隐藏）。
            FillRegistryWithSampleCategory();
            yield return SwitchToNodeTabAndWait();
            var nodeSearch = (ToolbarSearchField)ReadField(_window, "_nodeSearchField");
            SetSearchValue(nodeSearch, "示例");
            yield return WaitFrames(3);
            ClickElement(FindByName(root, "ActNodeTab_示例"));
            yield return WaitFrames(4);
            var nodeListScroll = (ScrollView)ReadField(_window, "_nodeListScroll");
            nodeListScroll.scrollOffset = new Vector2(0f, 100f);
            yield return WaitFrames(4);
            var nodeScroll = nodeListScroll.scrollOffset.y;
            Assert.That(nodeScroll, Is.GreaterThan(20f));
            var rowsBeforeHiddenChanges = NodeRowCount();
            Assert.That(rowsBeforeHiddenChanges, Is.EqualTo(17), "注册表变化后「示例」应有 17 个结果");

            // -- 隐藏期间：文件目录新增 2 个资产；节点注册表恢复为 17 个原始条目（其中「示例」8 个）。
            yield return SwitchToFileTabAndWait();
            Assert.That(FileRowCount(), Is.EqualTo(23));
            CreateExtraActAssets(22, 2);
            RestoreRegistry();
            yield return WaitFrames(5);

            yield return SwitchToNodeTabAndWait();
            yield return WaitFrames(3);
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo("示例"), "隐藏期间注册表变化不得重置搜索词");
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"), "隐藏期间注册表变化不得重置分类");
            Assert.That(nodeSearch.value, Is.EqualTo("示例"));
            Assert.That(NodeRowCount(), Is.EqualTo(8),
                "隐藏期间注册表变化（17→8 个「示例」条目）后，切回应按当前注册表显示 8 条");
            var maxScrollAfterShrink = Mathf.Max(0f,
                nodeListScroll.contentContainer.layout.height - nodeListScroll.contentViewport.layout.height);
            var expectedClampedScroll = Mathf.Min(nodeScroll, maxScrollAfterShrink);
            Assert.That(nodeListScroll.scrollOffset.y, Is.EqualTo(expectedClampedScroll).Within(3f),
                "隐藏期间数据变化后切回，滚动位置应尽量保留并在新内容范围内钳制（实际=" + nodeListScroll.scrollOffset.y +
                "，期望=" + expectedClampedScroll + "，保存值=" + nodeScroll + "，max=" + maxScrollAfterShrink + "）");
            var nodeCountLabel = FindByName(root, "ActNodeCountLabel") as Label;
            Assert.That(nodeCountLabel, Is.Not.Null);
            Assert.That(nodeCountLabel.text, Is.EqualTo("8 / 17 个"),
                "隐藏期间注册表变化后计数应反映当前注册表（实际=" + nodeCountLabel.text + "）");

            yield return SwitchToFileTabAndWait();
            yield return WaitFrames(3);
            Assert.That(searchField.value, Is.EqualTo("Regression"), "隐藏期间目录变化不得重置搜索词");
            Assert.That(FileRowCount(), Is.EqualTo(25), "隐藏期间新增的 2 个匹配资产应在切回后出现（含目录变化刷新）");
            var countLabel = FindByName(root, "ActCountLabel") as Label;
            Assert.That(countLabel, Is.Not.Null);
            Assert.That(countLabel.text, Is.EqualTo("25 / 25 个"), "隐藏期间目录变化后文件计数应反映当前目录");
            Assert.That(listScroll.scrollOffset.y, Is.EqualTo(fileScroll).Within(3f));

            // -- 节点库：清空搜索、选中「别的分类」后，隐藏期间该分类从注册表消失，切回应回退「全部」且保留搜索词。
            yield return SwitchToNodeTabAndWait();
            SetSearchValue(nodeSearch, string.Empty);
            yield return WaitFrames(3);
            ClickElement(FindByName(root, "ActNodeTab_别的分类"));
            yield return WaitFrames(4);
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("别的分类"));
            yield return SwitchToFileTabAndWait();
            FillRegistryWithSampleCategory();
            yield return SwitchToNodeTabAndWait();
            yield return WaitFrames(4);
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.Null, "已不存在的分类应回退到「全部」");
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo(string.Empty), "分类回退不应清空当前（空）搜索词");
            Assert.That(nodeSearch.value, Is.EqualTo(string.Empty));
            Assert.That(NodeRowCount(), Is.EqualTo(17), "回退「全部」后应列出当前注册表全部 17 个节点");
            Assert.That(nodeCountLabel.text, Is.EqualTo("17 个"),
                "分类回退后计数应与当前注册表一致（实际=" + nodeCountLabel.text + "）");
            var allTab = FindByName(root, "ActNodeTab_All");
            var sampleTabAfter = FindByName(root, "ActNodeTab_示例");
            Assert.That(allTab.style.backgroundColor.value, Is.EqualTo(CategorySelectedColor),
                "回退后「全部」应处于选中样式");
            Assert.That(sampleTabAfter.style.backgroundColor.value, Is.EqualTo(CategoryIdleColor),
                "回退后「示例」不应处于选中样式");
            Assert.That(FindByName(root, "ActNodeTab_别的分类"), Is.Null, "已不在注册表的分类页签不应继续显示");
        }

        // ------------------------------------------------------------------ 6. node library drag regression

        [UnityTest]
        public IEnumerator NodeLibraryDrag_FromTabToTimeline_InsertsNode_AndLeavesNoPointerState()
        {
            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;
            yield return SwitchToNodeTabAndWait();
            yield return WaitFrames(4);

            var asset = _session.CurrentAsset;
            Assert.That(asset, Is.Not.Null);
            var nodesBefore = asset.tracks[0].nodes.Count;
            var canvas = Canvas(_window);
            var pps = (float)ReadField(_window, "_pixelsPerSecond");
            var row = FindByName(root, "ActNodeRow_数值属性");
            Assert.That(row, Is.Not.Null, "节点库应显示「数值属性」条目");
            Assert.That(row.worldBound.height, Is.GreaterThan(15f));

            var start = row.worldBound.center;
            var dropX = canvas.worldBound.x + 2.5f * pps;
            var dropY = canvas.worldBound.y + ActTimelineLayout.RowHeight * 0.5f;

            SendDown(row, start.x, start.y);
            Assert.That(ReadBool(_window, "_dragCandidate"), Is.True, "按下节点库条目应进入拖动候选");
            SendMove(root, start.x + 12f, start.y + 4f);
            Assert.That(ReadBool(_window, "_dragActive"), Is.True, "超过阈值后应进入节点库拖动");
            var ghost = FindByName(root, "ActLibraryDragGhost");
            Assert.That(ghost, Is.Not.Null, "拖动中应显示幽灵标签");
            SendMove(root, dropX, dropY);
            var dropPreview = ReadField(_window, "_dropPreview");
            Assert.That(dropPreview, Is.Not.Null, "拖到轨道行应产生落点预览");
            SendUp(root, dropX, dropY);
            yield return WaitFrames(4);

            Assert.That(asset.tracks[0].nodes.Count, Is.EqualTo(nodesBefore + 1), "从节点库页签拖入时间轴应新增一个节点");
            var inserted = asset.tracks[0].nodes[asset.tracks[0].nodes.Count - 1];
            Assert.That(inserted.start, Is.EqualTo(2.5f).Within(0.06f), "落点时间应按吸附步长落在 2.5 s 附近");
            Assert.That(ReadBool(_window, "_dragActive"), Is.False, "松手后拖动态必须复位");
            Assert.That(ReadBool(_window, "_dragCandidate"), Is.False, "松手后拖动候选必须复位");
            Assert.That(FindByName(root, "ActLibraryDragGhost"), Is.Null, "松手后幽灵标签应移除");
            Assert.That(IsGestureBusy(_window), Is.False, "拖入后不得残留时间轴手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "拖入后不得残留指针捕获");
            Assert.That(((ICollection)ReadField(_window, "_selection")).Count, Is.EqualTo(1), "落点新建节点应被选中");
            var libraryFeedback = FindByName(root, "ActNodeLibraryFeedback") as Label;
            Assert.That(libraryFeedback, Is.Not.Null);
            Assert.That(libraryFeedback.text, Does.Contain("已添加"), "拖入成功后节点库应显示添加反馈");
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.NodeLibrary), "拖入后应仍停留在节点库页签");
            AssertOnlyPanelVisible(ActSidebarTab.NodeLibrary);
            Assert.That(ReadBool(_window, "_nodeDragPointerDown"), Is.False);
            Assert.That(ReadBool(_window, "_scrubActive"), Is.False);
            Assert.That(ReadBool(_window, "_marqueePointerDown"), Is.False);
            Assert.That(ReadBool(_window, "_panActive"), Is.False);
        }

        // ------------------------------------------------------------------ 6b. original file operations through the new tab layout

        [UnityTest]
        public IEnumerator FileOperations_FromActFilesTab_NewAndDuplicateStillWork_WithRealButtonClicks()
        {
            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;
            var folderFull = Path.Combine(ProjectRoot(), _folder);
            Assert.That(FileRowCount(), Is.EqualTo(1), "测试前提：初始目录只有 1 个 Act");

            // 先在节点库页签，再经真实指针点击回到 ACT 文件页签，验证原有文件操作在新布局下仍可用。
            yield return SwitchToNodeTabAndWait();
            yield return SwitchToFileTabAndWait();
            yield return WaitFrames(3);

            var createButton = FindByName(root, "ActCreateButton");
            var duplicateButton = FindByName(root, "ActDuplicateButton");
            Assert.That(createButton, Is.Not.Null, "找不到新建按钮");
            Assert.That(duplicateButton, Is.Not.Null, "找不到复制按钮");
            Assert.That(createButton.enabledSelf, Is.True);
            Assert.That(duplicateButton.enabledSelf, Is.True, "已打开 Act 时复制按钮应可用");

            ClickElement(createButton);
            yield return WaitFrames(6);
            var createdPath = _session.CurrentAssetPath;
            Assert.That(createdPath, Does.StartWith(_folder + "/"), "新建应在当前扫描根目录内创建并打开 Act（实际=" + createdPath + "）");
            Assert.That(File.Exists(Path.Combine(folderFull, Path.GetFileName(createdPath))), Is.True, "新建应产生真实 Act 资产文件");
            Assert.That(FileRowCount(), Is.EqualTo(2), "新建后 ACT 文件列表应出现新条目");
            var countLabel = FindByName(root, "ActCountLabel") as Label;
            Assert.That(countLabel, Is.Not.Null);
            Assert.That(countLabel.text, Is.EqualTo("2 个"));
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            ClickElement(duplicateButton);
            yield return WaitFrames(6);
            var duplicatedPath = _session.CurrentAssetPath;
            Assert.That(duplicatedPath, Is.Not.EqualTo(createdPath), "复制应打开新的独立资产");
            Assert.That(File.Exists(Path.Combine(folderFull, Path.GetFileName(duplicatedPath))), Is.True, "复制应产生真实 Act 资产文件");
            Assert.That(FileRowCount(), Is.EqualTo(3), "复制后 ACT 文件列表应有 3 个条目");
            Assert.That(countLabel.text, Is.EqualTo("3 个"));
            Assert.That(_sidebarModel.ActiveTab, Is.EqualTo(ActSidebarTab.ActFiles));
            AssertOnlyPanelVisible(ActSidebarTab.ActFiles);

            var searchField = (ToolbarSearchField)ReadField(_window, "_searchField");
            SetSearchValue(searchField, "InteractionRegression");
            yield return WaitFrames(4);
            Assert.That(FileRowCount(), Is.EqualTo(1), "新建/复制后既有搜索过滤仍按名称生效");
            Assert.That(countLabel.text, Is.EqualTo("1 / 3 个"));
            Assert.That(_sidebarModel.FileTab.SearchText, Is.EqualTo("InteractionRegression"));

            Assert.That(IsGestureBusy(_window), Is.False, "点击文件操作按钮不应残留时间轴手势");
            Assert.That(PointerCaptureHelper.HasPointerCapture(root, PointerId), Is.False, "点击文件操作按钮不应残留指针捕获");
            Assert.That(ReadBool(_window, "_dragActive"), Is.False);
            Assert.That(ReadBool(_window, "_dragCandidate"), Is.False);
        }

        // ------------------------------------------------------------------ 7. persistence boundary

        private static string ProjectRoot()
        {
            return Path.GetDirectoryName(Application.dataPath);
        }

        private static string ReadProjectFile(string relativePath)
        {
            var path = Path.Combine(ProjectRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.Exists(path), Is.True, "找不到源文件：" + path);
            return File.ReadAllText(path);
        }

        [UnityTest]
        public IEnumerator SidebarLocalState_DoesNotWriteSessionStatePrefsOrSettings()
        {
            var modelSources = new[]
            {
                "Assets/UFlowFramework/Editor/ActEditor/ActEditorSidebarModel.cs",
                "Assets/UFlowFramework/Editor/ActEditor/ActSidebarState.cs",
                "Assets/UFlowFramework/Editor/ActEditor/ActSidebarTab.cs"
            };
            var forbiddenModelTokens = new[] { "UnityEditor", "UnityEngine", "SessionState", "EditorPrefs", "PlayerPrefs", "AssetDatabase", "ActEditorSettings" };
            for (var i = 0; i < modelSources.Length; i++)
            {
                var source = ReadProjectFile(modelSources[i]);
                for (var j = 0; j < forbiddenModelTokens.Length; j++)
                {
                    Assert.That(source, Does.Not.Contain(forbiddenModelTokens[j]),
                        modelSources[i] + " 不应依赖/持久化 " + forbiddenModelTokens[j]);
                }
            }

            var sidebarSource = ReadProjectFile("Assets/UFlowFramework/Editor/ActEditor/ActEditorWindow.Sidebar.cs");
            Assert.That(sidebarSource, Does.Not.Contain("EditorPrefs"), "页签接入文件不得写 EditorPrefs");
            Assert.That(sidebarSource, Does.Not.Contain("PlayerPrefs"), "页签接入文件不得写 PlayerPrefs");
            Assert.That(sidebarSource, Does.Not.Contain("ActEditorSettings"), "页签接入文件不得读写设置资产");
            var sessionLines = sidebarSource.Split('\n').Where(l => l.Contains("SessionState.")).ToArray();
            Assert.That(sessionLines.Length, Is.GreaterThan(0), "应只有活动页签适配器访问 SessionState");
            for (var i = 0; i < sessionLines.Length; i++)
            {
                Assert.That(sessionLines[i], Does.Contain("SidebarTabSessionKey"),
                    "页签接入中只有活动页签 token 可以写入 SessionState，实际行：" + sessionLines[i].Trim());
            }

            // ACT 文件搜索仍用既有窗口内存 session.SearchText（ActEditorSession.SearchText），不落任何持久化存储。
            var windowSource = ReadProjectFile("Assets/UFlowFramework/Editor/ActEditor/ActEditorWindow.cs");
            Assert.That(windowSource, Does.Not.Contain("EditorPrefs"), "ActEditorWindow 不得写 EditorPrefs");
            Assert.That(windowSource, Does.Not.Contain("PlayerPrefs"), "ActEditorWindow 不得写 PlayerPrefs");

            yield return PrepareWindowAndAsset(false);
            var root = _window.rootVisualElement;
            var settingsPath = ActEditorSettings.SettingsAssetPath;
            var settingsBefore = AssetDatabase.LoadAssetAtPath<ActEditorSettings>(settingsPath);
            Assert.That(settingsBefore, Is.Not.Null);
            var settingsTextBefore = File.ReadAllText(Path.Combine(ProjectRoot(), settingsPath));

            var searchField = (ToolbarSearchField)ReadField(_window, "_searchField");
            SetSearchValue(searchField, "Regression");
            yield return WaitFrames(2);
            yield return SwitchToNodeTabAndWait();
            var nodeSearch = (ToolbarSearchField)ReadField(_window, "_nodeSearchField");
            SetSearchValue(nodeSearch, "示例");
            ClickElement(FindByName(root, "ActNodeTab_示例"));
            yield return WaitFrames(3);
            var nodeListScroll = (ScrollView)ReadField(_window, "_nodeListScroll");
            nodeListScroll.scrollOffset = new Vector2(0f, 50f);
            yield return WaitFrames(3);

            var settingsTextAfter = File.ReadAllText(Path.Combine(ProjectRoot(), settingsPath));
            Assert.That(settingsTextAfter, Is.EqualTo(settingsTextBefore),
                "搜索、分类、滚动不得写入设置资产（ActEditorSettings.asset 内容应保持不变）");
            Assert.That(EditorUtility.IsDirty(ActEditorSettings.Load()), Is.False, "设置资产不应因页签局部状态变脏");

            Assert.That(SessionState.GetString(SidebarTabKey, string.Empty), Is.EqualTo(ActSidebarTabs.NodeLibraryToken),
                "SessionState 只记录活动页签");
            Assert.That(SessionState.GetString(AssetKey, string.Empty), Is.EqualTo(_assetPath),
                "当前 Act 会话键应保持原有语义不变");
            Assert.That(_sidebarModel.NodeLibraryTab.SearchText, Is.EqualTo("示例"));
            Assert.That(_sidebarModel.NodeLibraryTab.Category, Is.EqualTo("示例"));
        }
    }
}
